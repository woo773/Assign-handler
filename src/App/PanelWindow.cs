using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using GongmunHelper.Automation.Logging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GongmunHelper.App
{
    /// <summary>
    /// 도우미 패널. 문서관리카드 오른쪽에 붙어 다니는 창(붙음 모드)이거나,
    /// 트레이에서 연 보통 창(단독 모드)이다. 내용은 WebView2(ui/dist)로 그린다.
    /// 창이 떠도 포커스를 빼앗지 않는다 (ShowActivated = false).
    /// </summary>
    internal sealed class PanelWindow : Window
    {
        public const string Host = "app.gongmun.local";
        private const double DockWidthDip = 380;

        private readonly WebView2 _web = new WebView2();
        private readonly string _uiDir;
        private readonly string _userDataDir;
        private readonly bool _devTools;
        private readonly Queue<string> _pending = new Queue<string>();
        private bool _uiReady;
        private IntPtr _hwnd;

        public event Action<JObject> MessageReceived;

        /// <summary>참이면 창을 닫을 때 숨기지 않고 정말 닫는다 (프로그램 끝낼 때).</summary>
        public bool AllowClose { get; set; }

        /// <summary>지금 붙어 있는 문서관리카드 창</summary>
        public IntPtr DockedTo { get; private set; }

        public PanelWindow(string uiDir, string userDataDir, bool devTools)
        {
            _uiDir = uiDir;
            _userDataDir = userDataDir;
            _devTools = devTools;

            Title = "공문 배부 도우미";
            Width = DockWidthDip;
            Height = 640;
            MinWidth = 320;
            MinHeight = 420;
            ShowInTaskbar = false;
            ShowActivated = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Background = SystemParameters.HighContrast ? SystemColors.WindowBrush : new SolidColorBrush(Color.FromRgb(0xF3, 0xF4, 0xF7));
            Content = _web;
            SetStandaloneStyle();

            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                NativeUi.RoundCorners(_hwnd);
                HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
            };
            // 숨긴 상태에서 크기가 바뀌면 WebView2가 옛 크기로 남는 문제 → 보일 때·크기 바뀔 때 다시 배치
            IsVisibleChanged += (s, e) => { if (IsVisible) RefreshWebLayout(); };
            SizeChanged += (s, e) => RefreshWebLayout();
            Closing += (s, e) =>
            {
                if (AllowClose) return;
                e.Cancel = true;
                HidePanel();
            };
        }

        private void RefreshWebLayout()
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                // 크기를 1 DIP 흔들어 HwndHost가 실제 창 크기를 다시 계산하게 한다
                _web.Margin = new Thickness(0, 0, 0, 0.01);
                _web.UpdateLayout();
                _web.Margin = new Thickness(0);
                _web.UpdateLayout();
            }));
        }

        public IntPtr Handle => _hwnd != IntPtr.Zero ? _hwnd : (_hwnd = new WindowInteropHelper(this).EnsureHandle());

        // ── 단축키 (F8: 패널 보기/닫기) ──
        // 다른 프로그램(한글의 F8 등)을 막지 않도록, 공문 창·에듀파인 크롬 창이 앞에 있을 때만 등록한다 (HostController가 켜고 끔)
        private const int HotkeyId = 0x6748;
        private bool _hotkeyOn, _hotkeyWarned;

        /// <summary>F8을 눌렀다 (UI 스레드)</summary>
        public event Action HotkeyPressed;

        public void SetHotkey(bool on)
        {
            if (on == _hotkeyOn || Handle == IntPtr.Zero) return;
            if (on)
            {
                if (NativeUi.RegisterHotKey(Handle, HotkeyId, NativeUi.MOD_NOREPEAT, NativeUi.VK_F8)) _hotkeyOn = true;
                else if (!_hotkeyWarned) { _hotkeyWarned = true; Log.Warn("panel.hotkey_taken"); }   // 다른 프로그램이 F8을 쓰는 중
            }
            else
            {
                NativeUi.UnregisterHotKey(Handle, HotkeyId);
                _hotkeyOn = false;
            }
        }

        // ── 단축키 F7: 기안 문서 결재 (2026-12-10 사용자 지시) ──
        // 기안 문서 창이 바로 앞에 있을 때만 등록한다 (HostController가 켜고 끔)
        private const int ApproveHotkeyId = 0x6749;
        private bool _approveOn, _approveWarned;

        /// <summary>F7을 눌렀다 (UI 스레드)</summary>
        public event Action ApproveHotkeyPressed;

        public void SetApproveHotkey(bool on)
        {
            if (on == _approveOn || Handle == IntPtr.Zero) return;
            if (on)
            {
                if (NativeUi.RegisterHotKey(Handle, ApproveHotkeyId, NativeUi.MOD_NOREPEAT, NativeUi.VK_F7)) _approveOn = true;
                else if (!_approveWarned) { _approveWarned = true; Log.Warn("panel.approve_hotkey_taken"); }
            }
            else
            {
                NativeUi.UnregisterHotKey(Handle, ApproveHotkeyId);
                _approveOn = false;
            }
        }

        // ── 단축키 Enter: 패널의 [지정하기] (2026-12-10 사용자 지시) ──
        // 패널은 포커스를 빼앗지 않아 공문 창이 앞에 있으면 Enter가 패널로 오지 않는다 → 그 공문 창이 바로 앞에 있고
        // [지정하기]를 누를 수 있을 때만 등록한다 (HostController가 켜고 끔). 입력칸에 커서가 있으면 지정하지 않는다.
        private const int AssignHotkeyId = 0x674A;
        private bool _assignOn;

        /// <summary>Enter를 눌렀다 (UI 스레드)</summary>
        public event Action AssignHotkeyPressed;

        public void SetAssignHotkey(bool on)
        {
            if (on == _assignOn || Handle == IntPtr.Zero) return;
            if (on) _assignOn = NativeUi.RegisterHotKey(Handle, AssignHotkeyId, NativeUi.MOD_NOREPEAT, NativeUi.VK_RETURN);
            else { NativeUi.UnregisterHotKey(Handle, AssignHotkeyId); _assignOn = false; }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeUi.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                handled = true;
                HotkeyPressed?.Invoke();
            }
            else if (msg == NativeUi.WM_HOTKEY && wParam.ToInt32() == ApproveHotkeyId)
            {
                handled = true;
                ApproveHotkeyPressed?.Invoke();
            }
            else if (msg == NativeUi.WM_HOTKEY && wParam.ToInt32() == AssignHotkeyId)
            {
                handled = true;
                AssignHotkeyPressed?.Invoke();
            }
            return IntPtr.Zero;
        }

        public async Task InitAsync()
        {
            var opts = new CoreWebView2EnvironmentOptions
            {
                // 외부 통신 줄이기: 백그라운드 네트워크·구성요소 업데이트 끄기
                AdditionalBrowserArguments = "--disable-background-networking --disable-component-update --disable-sync --no-pings",
            };
            Directory.CreateDirectory(_userDataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, _userDataDir, opts);
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;

            var st = core.Settings;
            st.AreDevToolsEnabled = _devTools;
            st.AreDefaultContextMenusEnabled = _devTools;
            st.IsStatusBarEnabled = false;
            st.IsZoomControlEnabled = false;
            st.AreBrowserAcceleratorKeysEnabled = _devTools;
            st.IsGeneralAutofillEnabled = false;
            st.IsPasswordAutosaveEnabled = false;

            core.SetVirtualHostNameToFolderMapping(Host, _uiDir, CoreWebView2HostResourceAccessKind.Deny);

            // 우리 화면(app.gongmun.local) 밖으로는 나가지 않는다
            core.NavigationStarting += (s, e) =>
            {
                if (!IsOwnUrl(e.Uri)) { e.Cancel = true; Log.Warn("panel.nav_blocked"); }
            };
            core.NewWindowRequested += (s, e) => { e.Handled = true; };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (s, e) =>
            {
                if (!IsOwnUrl(e.Request.Uri))
                    e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
            };

            core.WebMessageReceived += (s, e) =>
            {
                JObject msg;
                try { msg = JObject.Parse(e.WebMessageAsJson); }
                catch { Log.Warn("panel.bad_message"); return; }
                if ((string)msg["type"] == "ready") { _uiReady = true; Flush(); }
                MessageReceived?.Invoke(msg);
            };
            core.ProcessFailed += (s, e) => Log.Error("panel.webview_failed", e.ProcessFailedKind);
            core.NavigationCompleted += (s, e) => { if (!e.IsSuccess) Log.Error("panel.nav_failed", e.WebErrorStatus); };

            _uiReady = false;
            core.Navigate($"https://{Host}/index.html");
        }

        private static bool IsOwnUrl(string uri) =>
            uri != null && (uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("data:", StringComparison.Ordinal));

        /// <summary>UI로 메시지 보내기. UI가 아직 준비 전이면 모아 두었다가 보낸다. UI 스레드에서 부를 것.</summary>
        public void Post(object message)
        {
            string json = message as string ?? JsonConvert.SerializeObject(message);
            if (!_uiReady || _web.CoreWebView2 == null) { _pending.Enqueue(json); return; }
            _web.CoreWebView2.PostWebMessageAsJson(json);
        }

        /// <summary>UI가 새로 읽히면(ready) 이전에 쌓인 상태 메시지는 버리고 본체가 새 상태를 보낸다.</summary>
        public void ClearPending() => _pending.Clear();

        private void Flush()
        {
            while (_pending.Count > 0 && _web.CoreWebView2 != null)
                _web.CoreWebView2.PostWebMessageAsJson(_pending.Dequeue());
        }

        // ── 위치·모양 ───────────────────────────────────────────

        private void SetDockedStyle()
        {
            if (WindowStyle == WindowStyle.None) return;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(8) });
        }

        private void SetStandaloneStyle()
        {
            if (WindowStyle == WindowStyle.ToolWindow) return;
            WindowChrome.SetWindowChrome(this, null);
            WindowStyle = WindowStyle.ToolWindow;
            ResizeMode = ResizeMode.CanResize;
        }

        /// <summary>
        /// 문서관리카드 오른쪽에 붙여서 보인다 (포커스는 옮기지 않음).
        /// makeRoom: 오른쪽에 자리가 없으면 카드를 한 번 살짝 줄여 패널 자리를 만든다 (패널을 닫으면 되돌림).
        /// </summary>
        public void DockTo(IntPtr card, bool makeRoom = false)
        {
            if (card != DockedTo && (_cardRoom == null || _cardRoom.Win != card)) RestoreRoom(ref _cardRoom);
            DockedTo = card;
            SetDockedStyle();
            if (!IsVisible) Show();
            if (makeRoom) MakeRoom(card, ref _cardRoom);
            Reposition();
            BringAboveCard();
            StartZWatch();
        }

        /// <summary>
        /// 크롬(또는 에듀파인 PWA)의 결재대기·접수대기 목록 옆에 붙인다. 창이 화면 오른쪽 끝까지 차 있으면 패널 너비만큼 줄여
        /// 메뉴·목록을 가리지 않게 한다. 공문 창으로 옮겨 가도 줄인 채로 두고, 패널을 닫으면 원래 크기로 되돌린다.
        /// </summary>
        public void DockToList(IntPtr web)
        {
            if (_listRoom != null && _listRoom.Win != web) RestoreRoom(ref _listRoom);
            DockTo(web);
            MakeRoom(web, ref _listRoom);
            Reposition();
        }

        /// <summary>
        /// 공문 창 옆에 패널을 보일 때 에듀파인 크롬 창도 패널 너비만큼 왼쪽으로 밀어 둔다 (붙지는 않음).
        /// 패널을 닫으면 원래 크기로 되돌린다.
        /// </summary>
        public void MakeRoomBeside(IEnumerable<IntPtr> webs)
        {
            IntPtr dock = DockedTo;
            if (dock == IntPtr.Zero || webs == null) return;
            IntPtr mon = NativeUi.MonitorFromWindow(dock, NativeUi.MONITOR_DEFAULTTONEAREST);
            foreach (var web in webs)
            {
                if (web == IntPtr.Zero || web == dock) continue;
                if (NativeUi.MonitorFromWindow(web, NativeUi.MONITOR_DEFAULTTONEAREST) != mon) continue;   // 다른 화면의 창은 두기
                if (_cardRoom?.Win == web || _listRoom?.Win == web || _extraRooms.Exists(r => r.Win == web)) continue;
                Room made = null;
                MakeRoom(web, ref made);
                if (made != null) _extraRooms.Add(made);
            }
        }

        // ── 겹침 순서 지키기 ──
        // 인증서·과제카드·저장 창이 닫힐 때 Windows가 공문 창을 '활성화 알림 없이' 위로 올리는 경우가 있어
        // 패널이 (공문 창 옆을 덮고 있는) 크롬 밑에 남는다. 0.5초마다 '패널이 붙은 창보다 아래에 있으면' 그 창 바로 위로 옮긴다.
        // 맨 위가 아니라 공문 창 바로 위라서, 사용자가 크롬을 앞으로 가져오면 패널도 공문 창과 함께 그 밑에 있다.
        private DispatcherTimer _zTimer;

        private void StartZWatch()
        {
            if (_zTimer == null)
            {
                _zTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
                _zTimer.Tick += (s, e) => KeepAboveCard();
            }
            if (!_zTimer.IsEnabled) _zTimer.Start();
        }

        private void KeepAboveCard()
        {
            IntPtr card = DockedTo;
            if (card == IntPtr.Zero || !IsVisible || !NativeUi.IsWindow(card)) { _zTimer?.Stop(); return; }
            if (NativeUi.IsIconic(card) || !NativeUi.IsWindowVisible(card)) return;
            IntPtr me = Handle;
            if (me == IntPtr.Zero) return;
            // 패널 위쪽으로 올라가며 붙은 창을 만나면 = 공문 창이 패널보다 위 → 패널을 공문 창 바로 위로
            IntPtr h = me;
            for (int i = 0; i < 2000; i++)
            {
                h = NativeUi.GetWindow(h, NativeUi.GW_HWNDPREV);
                if (h == IntPtr.Zero) return;           // 끝까지 없음 = 패널이 이미 공문 창보다 위
                if (h != card) continue;
                IntPtr above = NativeUi.GetWindow(card, NativeUi.GW_HWNDPREV);
                NativeUi.SetWindowPos(me, above == IntPtr.Zero || NativeUi.IsTopmost(above) ? NativeUi.HWND_TOP : above, 0, 0, 0, 0,
                    NativeUi.SWP_NOMOVE | NativeUi.SWP_NOSIZE | NativeUi.SWP_NOACTIVATE);
                return;
            }
        }

        // 자리를 만들려고 줄인 창과 원래 크기 (패널을 닫으면 되돌린다). 공문 창용과 목록(크롬)용을 따로 둔다
        private sealed class Room { public IntPtr Win; public NativeUi.RECT Orig, Set; public bool Zoomed; }
        private Room _cardRoom, _listRoom;
        /// <summary>패널 보기(F8·트레이)로 함께 민 에듀파인 창들</summary>
        private readonly List<Room> _extraRooms = new List<Room>();
        private const double MinCardWidthDip = 900;

        /// <summary>창이 화면 오른쪽 끝까지 차 있으면 패널 너비만큼 왼쪽으로 줄인다 (창마다 한 번, 활성화 없이).</summary>
        private void MakeRoom(IntPtr win, ref Room room)
        {
            if ((room != null && room.Win == win) || !NativeUi.IsWindow(win) || NativeUi.IsIconic(win)) return;
            bool zoomed = NativeUi.IsZoomed(win);
            if (!NativeUi.GetWindowRect(win, out var r)) return;
            var work = NativeUi.WorkAreaOf(win);
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int w = (int)Math.Round(DockWidthDip * scale);
            int right = work.Right - w;
            if (!zoomed && r.Right <= right) return;               // 이미 오른쪽에 자리가 있음
            int left = Math.Max(work.Left, zoomed ? work.Left : r.Left);
            int minW = (int)Math.Round(MinCardWidthDip * scale);
            if (right - left < minW) left = Math.Max(work.Left, right - minW);
            if (right - left < minW) return;                        // 화면이 좁음 → 예전처럼 겹쳐서
            int top = zoomed ? work.Top : r.Top, bottom = zoomed ? work.Bottom : r.Bottom;

            if (zoomed) NativeUi.ShowWindow(win, NativeUi.SW_SHOWNOACTIVATE);   // 최대화 풀기 (활성화하지 않음)
            if (!NativeUi.SetWindowPos(win, IntPtr.Zero, left, top, right - left, bottom - top,
                    NativeUi.SWP_NOACTIVATE | NativeUi.SWP_NOZORDER)) return;
            var made = new Room { Win = win, Orig = zoomed ? work : r, Zoomed = zoomed };
            NativeUi.GetWindowRect(win, out made.Set);
            room = made;
            Log.Info("panel.made_room", zoomed);
        }

        /// <summary>줄였던 창을 원래 크기로. 그사이 사람이 창 크기를 바꿨으면 건드리지 않는다.</summary>
        /// <summary>
        /// 다른 공문 창으로 옮겨 갈 때: 원래 크기로만 (최대화는 창을 활성화해 새 공문 창을 가리므로 하지 않는다).
        /// </summary>
        private static void RestoreRoom(ref Room room)
        {
            var rm = room;
            room = null;
            if (!Untouched(rm)) return;
            var o = rm.Orig;
            NativeUi.SetWindowPos(rm.Win, IntPtr.Zero, o.Left, o.Top, o.Width, o.Height, NativeUi.SWP_NOACTIVATE | NativeUi.SWP_NOZORDER);
        }

        /// <summary>줄인 뒤 사람이 크기·위치를 바꾸지 않았는가 (바꿨으면 건드리지 않는다)</summary>
        private static bool Untouched(Room rm)
        {
            if (rm == null || !NativeUi.IsWindow(rm.Win) || NativeUi.IsIconic(rm.Win) || NativeUi.IsZoomed(rm.Win)) return false;
            if (!NativeUi.GetWindowRect(rm.Win, out var now)) return false;
            var set = rm.Set;
            return now.Left == set.Left && now.Top == set.Top && now.Right == set.Right && now.Bottom == set.Bottom;
        }

        /// <summary>
        /// 패널을 닫을 때: 줄였던 창을 모두 원래대로. 최대화였던 창은 다시 최대화한다.
        /// 최대화는 창을 활성화하므로 ① 앞에 있던 창을 마지막에 최대화하고 ② 끝나고 앞에 있던 창이 그대로 있으면 다시 앞으로 돌려놓고 확인한다.
        /// </summary>
        private void RestoreAllRooms()
        {
            // 아래에 있던 창부터: 함께 민 창 → 목록 창 → 공문 창
            var rooms = new List<Room>(_extraRooms);
            if (_listRoom != null) rooms.Add(_listRoom);
            if (_cardRoom != null) rooms.Add(_cardRoom);
            _extraRooms.Clear();
            _listRoom = _cardRoom = null;

            IntPtr fg = NativeUi.GetForegroundWindow();
            IntPtr me = _hwnd;
            bool fgIsMine = fg == IntPtr.Zero || fg == me || NativeUi.IsOwnedBy(fg, me);
            var maximize = new List<Room>();
            foreach (var rm in rooms)
            {
                if (!Untouched(rm)) continue;
                if (rm.Zoomed) { maximize.Add(rm); continue; }
                var o = rm.Orig;
                NativeUi.SetWindowPos(rm.Win, IntPtr.Zero, o.Left, o.Top, o.Width, o.Height, NativeUi.SWP_NOACTIVATE | NativeUi.SWP_NOZORDER);
            }
            if (maximize.Count == 0) return;

            // 앞에 있던 창(또는 그 창의 주인)을 마지막에 → 겹침 순서가 그대로
            int front = fgIsMine ? -1 : maximize.FindIndex(r => NativeUi.IsOwnedBy(fg, r.Win));
            if (front >= 0) { var f = maximize[front]; maximize.RemoveAt(front); maximize.Add(f); }
            foreach (var rm in maximize) NativeUi.ShowWindow(rm.Win, NativeUi.SW_SHOWMAXIMIZED);
            Log.Info("panel.restore_max", maximize.Count);

            // 앞에 있던 창(과제카드 창 등)이 그대로 있으면 다시 앞으로 (직전 확인 + 직후 검증)
            if (!fgIsMine && NativeUi.IsWindow(fg) && NativeUi.IsWindowVisible(fg) && NativeUi.GetForegroundWindow() != fg)
            {
                NativeUi.SetForegroundWindow(fg);
                if (NativeUi.GetForegroundWindow() != fg) Log.Warn("panel.restore_fg_lost");
            }
        }

        /// <summary>붙은 카드의 위치·크기에 맞춰 옮긴다. 카드가 최소화되면 숨긴다.</summary>
        public void Reposition()
        {
            IntPtr card = DockedTo;
            if (card == IntPtr.Zero) return;
            if (!NativeUi.IsWindow(card)) { HidePanel(); return; }
            if (NativeUi.IsIconic(card) || !NativeUi.IsWindowVisible(card))
            {
                if (IsVisible) Hide();
                return;
            }
            if (!IsVisible) Show();
            if (!NativeUi.GetWindowRect(card, out var r)) return;
            var work = NativeUi.WorkAreaOf(card);
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int w = (int)Math.Round(DockWidthDip * scale);
            int minH = (int)Math.Round(MinHeight * scale);

            int x;
            if (r.Right + w <= work.Right) x = r.Right;                // 오른쪽에 자리 있음
            else if (r.Left - w >= work.Left) x = r.Left - w;          // 왼쪽에 자리 있음
            else x = Math.Max(work.Left, Math.Min(r.Right, work.Right) - w); // 화면이 좁음 → 카드 오른쪽 끝에 겹침

            int y = Math.Max(r.Top, work.Top);
            int h = Math.Min(r.Bottom, work.Bottom) - y;
            if (h < minH) { h = minH; if (y + h > work.Bottom) y = Math.Max(work.Top, work.Bottom - h); }

            NativeUi.SetWindowPos(Handle, IntPtr.Zero, x, y, w, h, NativeUi.SWP_NOACTIVATE | NativeUi.SWP_NOZORDER);
        }

        /// <summary>겹침 순서만 카드 바로 위로 (활성화하지 않음).</summary>
        public void BringAboveCard()
        {
            if (!IsVisible) return;
            NativeUi.SetWindowPos(Handle, NativeUi.HWND_TOP, 0, 0, 0, 0,
                NativeUi.SWP_NOMOVE | NativeUi.SWP_NOSIZE | NativeUi.SWP_NOACTIVATE);
        }

        /// <summary>트레이에서 열 때: 카드와 상관없이 화면 가운데 보통 창으로 보이고 활성화한다.</summary>
        public void ShowStandalone()
        {
            RestoreAllRooms();
            DockedTo = IntPtr.Zero;
            SetStandaloneStyle();
            Width = 420; Height = 680;
            var wa = SystemParameters.WorkArea;
            Left = wa.Left + (wa.Width - Width) / 2;
            Top = wa.Top + (wa.Height - Height) / 2;
            if (!IsVisible) Show();
            Activate();
        }

        public void HidePanel()
        {
            RestoreAllRooms();
            DockedTo = IntPtr.Zero;
            if (IsVisible) Hide();
        }
    }
}
