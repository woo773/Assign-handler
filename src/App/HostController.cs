using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using GongmunHelper.Automation.Alerts;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Logging;
using GongmunHelper.Automation.Reading;
using GongmunHelper.Automation.Scenarios;
using GongmunHelper.Automation.Steps;
using GongmunHelper.Automation.Web;
using GongmunHelper.Automation.Windows;
using GongmunHelper.Data;
using Newtonsoft.Json.Linq;

namespace GongmunHelper.App
{
    /// <summary>
    /// 본체의 중심: 창 감시 → 정보 읽기 → 패널(UI)로 전달, UI의 [지정] → 결재선 시나리오 실행.
    /// 규칙: COM(공문 창) 접근은 STA 작업 스레드에서만, 패널 조작은 UI 스레드에서만.
    /// </summary>
    internal sealed class HostController : IDisposable
    {
        private readonly bool _demo;
        private readonly bool _devTools;
        private readonly Dispatcher _ui;
        private readonly string _baseDir;

        private Selectors _sel;
        private AlertRules _rules;
        private JToken _deptDict;
        private JToken _dutyDict;
        private AppData _data;
        private PanelWindow _panel;
        private WindowWatcher _watcher;
        private Tray _tray;

        // UI 스레드에서만 읽고 쓴다
        private IntPtr _active;
        private string _activeCardId;
        private object _activeDoc;
        private object _activeBody;   // 본문은 메모리에만 (UI가 다시 읽힐 때 재전송용)
        private volatile bool _bodyBusy;
        private bool _running;
        /// <summary>지금 공문 창이 기안 문서(결재선에 '기안' 줄, '접수' 줄 없음)인가 — 추천 대신 [결재하기](F7)</summary>
        private bool _activeDrafted;
        /// <summary>패널의 [지정하기]를 지금 누를 수 있는 공문 창 (UI가 assign:ready로 알려 줌). Enter 단축키를 켤 때 씀</summary>
        private string _assignReadyCard;
        /// <summary>공람그룹 목록 (공람지정 창에서 한 번 읽어 프로그램이 켜져 있는 동안만 쓴다. 저장하지 않음)</summary>
        private object _viewerGroups;
        private int _viewerGroupTries;

        private int _moveQueued;
        private NativeUi.WinEventDelegate _fgProc;
        private IntPtr _fgHook;

        // 크롬 목록에서 바로 배부 — 주무관: [접수대기], 교감: [결재대기] (UI 스레드에서만 읽고 쓴다)
        private EdufineWebList _web;
        private IntPtr _webWin;
        private List<WebRow> _webRows = new List<WebRow>();
        private string _webSig;
        /// <summary>크롬 목록에서 체크된 줄들 (바뀌었을 때만 패널에 알림)</summary>
        private string _webCheckSig;
        /// <summary>패널에서 체크를 바꾼 때 (그보다 먼저 시작한 목록 읽기의 체크 상태는 옛것이라 쓰지 않음)</summary>
        private DateTime _webCheckSetAt = DateTime.MinValue;
        private bool _webHiddenByUser;
        private int _webBusy;
        /// <summary>읽는 중에 들어온 '새로 읽기' 요청 (차례로 열기가 기다리는 목록이 빠지지 않게, 끝나면 한 번 더 읽음)</summary>
        private bool _webAgain;
        private DispatcherTimer _webTimer;
        /// <summary>목록에서 [지정]을 눌러 공문 창이 열리기를 기다리는 중</summary>
        private ListOpen _pendingOpen;
        private DispatcherTimer _openTimer;

        private sealed class ListOpen
        {
            public WebRow Row;
            /// <summary>열릴 창이 접수대기 문서관리카드(접수 전)인가</summary>
            public bool ReceiptCard;
            public ApprovalLinePlan Plan;
            public HistoryRecord Record;
        }

        // 과제카드 편철 (UI 스레드에서만 읽고 쓴다)
        /// <summary>지금 열려 있는 과제카드 창과 그 주인 공문 창</summary>
        private IntPtr _tkDlg, _tkCard;
        /// <summary>지금 과제카드 창의 주인이 문서관리카드가 아닌 창(결재대기 [일괄과제결재])인가</summary>
        private bool _tkBatch;
        /// <summary>과제카드 창이 열릴 때 문서관리카드 과제카드 칸 글자 (사람이 직접 고른 것을 알아보려고)</summary>
        private string _tkBefore;
        private bool _tkRunning;
        /// <summary>편철 시나리오가 [확인]으로 닫은 창 (닫힘 알림을 '직접 고름'으로 오해하지 않게)</summary>
        private IntPtr _tkSelfClosed;
        /// <summary>마지막으로 보낸 과제카드 목록 (UI가 다시 읽힐 때 재전송)</summary>
        private object _tkList;

        public string Version { get; } = typeof(HostController).Assembly.GetName().Version.ToString(3);

        // 업데이트 (UI 스레드에서만 읽고 쓴다)
        private DispatcherTimer _updTimer;
        private bool _updBusy;
        private UpdateInfo _update;
        private string _updFile;
        private bool _updNotified;
        private object _updState;
        private DateTime _updLastCheck = DateTime.MinValue;

        /// <summary>프로그램을 끈 뒤 실행할 설치 파일 (Program.Main이 단일 실행 잠금을 푼 다음 실행)</summary>
        public string PendingInstall { get; private set; }
        /// <summary>설치 직전 다시 확인할 서명된 해시·크기</summary>
        public UpdateInfo PendingInstallInfo { get; private set; }

        public HostController(bool demo, bool devTools)
        {
            _demo = demo;
            _devTools = devTools;
            _ui = Dispatcher.CurrentDispatcher;
            _baseDir = AppDomain.CurrentDomain.BaseDirectory;
        }

        public async Task StartAsync()
        {
            _sel = Selectors.Load(Path.Combine(_baseDir, "data", "selectors.json"));
            _rules = AlertRules.Load(Path.Combine(_baseDir, "data", "alerts.json"));
            _deptDict = LoadDeptDict(Path.Combine(_baseDir, "data", "dept-dictionary.json"));
            _dutyDict = LoadDeptDict(Path.Combine(_baseDir, "data", "duty-dictionary.json"));

            string root = _demo
                ? Path.Combine(Path.GetDirectoryName(SecureStore.DefaultRoot), "demo")
                : SecureStore.DefaultRoot;
            _data = new AppData(new SecureStore(root));
            if (_demo)
            {
                _data.SaveStaff(Demo.Staff());   // 시연 모드는 시작할 때마다 시연 명단으로
                if (string.IsNullOrEmpty(_data.Settings.OrgName))
                {
                    var st = _data.Settings.Normalized();
                    st.OrgName = "서울북부초";
                    _data.SaveSettings(st);
                }
            }

            string local = Path.GetDirectoryName(SecureStore.DefaultRoot);
            _panel = new PanelWindow(Path.Combine(_baseDir, "ui"), Path.Combine(local, "webview"), _devTools);
            _panel.MessageReceived += OnUiMessage;

            // WebView2는 창 핸들이 있어야 준비되므로 화면 밖에 잠깐 띄워서 초기화
            _panel.Left = -20000; _panel.Top = -20000;
            _panel.Show();
            await _panel.InitAsync();
            _panel.Hide();

            _tray = new Tray(_demo);
            _tray.ShowPanel += ShowPanelFromTray;
            _tray.ShowStaff += () => { ShowPanelFromTray(); _panel.Post(new { type = "show", view = "staff" }); };
            _tray.ShowSettings += () => { ShowPanelFromTray(); _panel.Post(new { type = "show", view = "settings" }); };
            _tray.OpenLogs += () => { try { Directory.CreateDirectory(Log.Directory); System.Diagnostics.Process.Start("explorer.exe", Log.Directory); } catch { } };
            _tray.Exit += () => System.Windows.Application.Current.Shutdown();
            _panel.HotkeyPressed += TogglePanel;
            _panel.ApproveHotkeyPressed += OnApproveHotkey;
            _panel.AssignHotkeyPressed += OnAssignHotkey;

            if (_demo)
            {
                _panel.SetHotkey(true);   // 시연: 공문 창이 없으니 늘 켜 둔다
                _panel.ShowStandalone();
                _tray.Balloon("시연 모드로 실행했어요. 실제 공문 창은 건드리지 않아요.");
            }
            else
            {
                _watcher = new WindowWatcher(_sel);
                _watcher.DocCardOpened += OnCardOpened;
                _watcher.DocCardClosed += h => _ui.BeginInvoke(new Action(() => OnCardClosed(h)));
                _watcher.DocCardMoved += OnCardMoved;
                _watcher.TaskCardOpened += (dlg, owner) => _ui.BeginInvoke(new Action(() => OnTaskCardOpened(dlg, owner)));
                _watcher.TaskCardClosed += h => _ui.BeginInvoke(new Action(() => OnTaskCardClosed(h)));
                _watcher.CertDialogOpened += (dlg, owner) => _ui.BeginInvoke(new Action(() => OnCertDialog(dlg, owner)));
                _watcher.Start();

                _fgProc = OnForeground;
                _fgHook = NativeUi.SetWinEventHook(NativeUi.EVENT_SYSTEM_FOREGROUND, NativeUi.EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero, _fgProc, 0, 0, NativeUi.WINEVENT_OUTOFCONTEXT | NativeUi.WINEVENT_SKIPOWNPROCESS);

                // 주무관·교감: 에듀파인 크롬 창이 앞에 있을 때만 목록이 바뀌었는지 가볍게 본다
                _web = new EdufineWebList(_sel);
                if (_web.Enabled)
                {
                    // 크롬에서 줄을 체크하면 패널에도 곧 보이도록 2초마다 (예전 3초)
                    _webTimer = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromSeconds(2) };
                    _webTimer.Tick += (s, e) => { if (WebFgActive()) RefreshList(false); };
                    _webTimer.Start();
                }
                UpdateHotkey(NativeUi.GetForegroundWindow());

                if (_data.Staff.Count == 0)
                    _tray.Balloon("담당자 명단이 비어 있어요. 아이콘을 눌러 담당자를 먼저 등록해 주세요.");

                StartUpdates();
            }
            Log.Info("app.started", _demo);
        }

        // ── 업데이트 (GitHub Releases) ───────────────────────────

        private static readonly TimeSpan UpdateEvery = TimeSpan.FromHours(6);

        /// <summary>켠 뒤 20초에 한 번, 그 뒤 6시간마다 확인. 받아 둔 새 버전은 1분마다 '쉬는 중'인지 보고 설치한다.</summary>
        private void StartUpdates()
        {
            UpdState("idle");
            _updTimer = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromSeconds(20) };
            _updTimer.Tick += (s, e) =>
            {
                _updTimer.Interval = TimeSpan.FromMinutes(1);
                if (_updFile != null) { if (_data.Settings.AutoUpdate) TryApplyUpdate(false); return; }
                if (DateTime.UtcNow - _updLastCheck >= UpdateEvery) CheckUpdate(false, false);
            };
            _updTimer.Start();
        }

        /// <summary>manual = 설정의 [지금 확인]. install = 받은 뒤 바로 설치 (설정의 [업데이트 설치]).</summary>
        private void CheckUpdate(bool manual, bool install)
        {
            if (_demo) { UpdState("latest", null, "시연 모드에서는 업데이트를 확인하지 않아요."); return; }
            if (_updBusy) return;
            if (_updFile != null) { if (install) TryApplyUpdate(true); else UpdState("ready", _update); return; }
            _updBusy = true;
            _updLastCheck = DateTime.UtcNow;
            UpdState("checking");
            var current = typeof(HostController).Assembly.GetName().Version;
            bool auto = _data.Settings.AutoUpdate;
            Task.Run(() =>
            {
                UpdateInfo info = null;
                string file = null, err = null;
                try
                {
                    info = Updater.Check(current);
                    if (info != null && (auto || install))
                    {
                        _ui.BeginInvoke(new Action(() => UpdState("downloading", info)));
                        file = Updater.Download(info);
                    }
                }
                catch (UpdateException ex) { err = ex.UserMessage; Log.Warn("update." + ex.Code); }
                catch (Exception ex) when (ex is System.Net.WebException || ex is IOException || ex is UnauthorizedAccessException || ex is Newtonsoft.Json.JsonException)
                {
                    err = "업데이트 서버(GitHub)에 연결하지 못했어요. 인터넷 연결을 확인해 주세요.";
                    Log.Warn("update.net_failed");
                }
                catch (Exception) { err = "업데이트를 확인하지 못했어요."; Log.Error("update.unexpected"); }

                _ui.BeginInvoke(new Action(() =>
                {
                    _updBusy = false;
                    if (err != null) { UpdState("failed", info, err); return; }
                    if (info == null) { UpdState("latest"); if (manual) Log.Info("update.latest"); return; }
                    _update = info;
                    Log.Info("update.found", info.Version.Major, info.Version.Minor, info.Version.Build);
                    if (file == null)
                    {
                        UpdState("available", info);
                        if (!_updNotified) { _updNotified = true; _tray.Balloon($"새 버전 {info.Version.ToString(3)}이 나왔어요. 설정에서 업데이트할 수 있어요."); }
                        return;
                    }
                    _updFile = file;
                    UpdState("ready", info);
                    if (install) TryApplyUpdate(true);
                    else if (auto) TryApplyUpdate(false);
                }));
            });
        }

        /// <summary>
        /// 받아 둔 설치 파일로 업데이트: 프로그램을 끄고, 잠금이 풀린 뒤 설치 파일을 조용히 실행 → 설치 뒤 다시 켜진다.
        /// 자동일 때는 공문 창·지정·과제카드 작업이 없고 패널도 닫혀 있을 때만 (하던 일·고치던 명단이 날아가지 않게).
        /// </summary>
        private void TryApplyUpdate(bool userAsked)
        {
            if (_updFile == null || !File.Exists(_updFile)) { _updFile = null; UpdState("idle"); return; }
            bool working = _running || _pendingOpen != null || _tkRunning || _bodyBusy;
            if (userAsked && working)
            {
                _panel.Post(new { type = "error", message = "지정하는 중이에요. 끝난 뒤 다시 눌러 주세요." });
                return;
            }
            if (!userAsked && (working || _active != IntPtr.Zero || _panel.IsVisible)) return;

            if (_update == null || !Updater.StillValid(_updFile, _update.Sha256, _update.Size))
            {
                Log.Warn("update.file_changed");
                try { File.Delete(_updFile); } catch { }
                _updFile = null;
                UpdState("failed", _update, "받아 둔 설치 파일이 바뀌어 있어서 버렸어요. 다시 확인해 주세요.");
                return;
            }
            Log.Info("update.apply", userAsked);
            UpdState("installing", _update);
            PendingInstall = _updFile;
            PendingInstallInfo = _update;
            _tray.Balloon("새 버전으로 업데이트해요. 잠시 뒤 다시 켜져요.");
            System.Windows.Application.Current.Shutdown();
        }

        private void UpdState(string state, UpdateInfo info = null, string message = null)
        {
            _updState = new
            {
                type = "update",
                state,
                current = Version,
                latest = (info ?? _update)?.Version.ToString(3),
                message,
            };
            _panel?.Post(_updState);
        }

        /// <summary>
        /// 패널 보기 (트레이·F8). 공문 창이 있으면 그 옆에, 없으면 에듀파인 크롬 창 옆에 붙인다.
        /// 공문 창과 에듀파인 창이 화면 오른쪽 끝까지 차 있으면 패널 너비만큼 왼쪽으로 밀고, 패널을 닫으면 되돌린다.
        /// </summary>
        private void ShowPanelFromTray()
        {
            IntPtr web = EdufineWin();
            if (_active != IntPtr.Zero && NativeUi.IsWindow(_active))
            {
                _panel.DockTo(_active, makeRoom: true);
                _panel.MakeRoomBeside(EdufineWins());
            }
            else if (web != IntPtr.Zero)
            {
                _webHiddenByUser = false;
                _panel.DockToList(web);
                _panel.MakeRoomBeside(EdufineWins());   // 같은 화면의 다른 에듀파인 창(PWA·크롬)도 함께
                if (ListMode) RefreshList(true);
            }
            else { _panel.ShowStandalone(); if (ListMode) RefreshList(true); }
        }

        /// <summary>보이는 에듀파인 크롬·PWA 창 모두</summary>
        private List<IntPtr> EdufineWins() =>
            _demo || _web == null || !_web.Enabled ? new List<IntPtr>() : _web.Windows();

        /// <summary>에듀파인 크롬 창: 읽어 둔 목록 창 → 앞에 있는 창 → 처음 찾은 창 (없으면 Zero)</summary>
        private IntPtr EdufineWin()
        {
            if (_demo || _web == null || !_web.Enabled) return IntPtr.Zero;
            if (_webWin != IntPtr.Zero && NativeUi.IsWindow(_webWin) && NativeUi.IsWindowVisible(_webWin)) return _webWin;
            IntPtr fg = NativeUi.GetForegroundWindow();
            if (_web.LooksLikeEdufine(fg)) return fg;
            return _web.Windows().FirstOrDefault();
        }

        /// <summary>F8: 패널이 보이면 닫고(밀었던 창은 되돌림), 숨어 있으면 보인다.</summary>
        private void TogglePanel()
        {
            bool show = !_panel.IsVisible;
            Log.Info("panel.hotkey", show);
            if (show) ShowPanelFromTray();
            else HidePanelByUser();
        }

        private void HidePanelByUser()
        {
            if (_panel.DockedTo != IntPtr.Zero && _panel.DockedTo == _webWin) _webHiddenByUser = true;
            _panel.HidePanel();
        }

        /// <summary>공문 창(과 그 창이 띄운 창)이나 에듀파인 크롬 창이 앞에 있을 때만 F8을 가져온다. 그 밖에서는 F8을 그 프로그램에 둔다.</summary>
        private void UpdateHotkey(IntPtr fg)
        {
            bool on = fg != IntPtr.Zero && (_watcher.IsWxsWindow(fg) || (_web != null && _web.LooksLikeEdufine(fg)));
            _panel.SetHotkey(on);
            // F7 (기안 문서 결재): 그 기안 문서 창이 바로 앞에 있을 때만 (다른 창·프로그램의 F7은 막지 않음)
            _panel.SetApproveHotkey(fg != IntPtr.Zero && fg == _active && _activeDrafted && !_running);
            // Enter ([지정하기]): 그 공문 창이 바로 앞에 있고 [지정하기]를 누를 수 있을 때만
            _panel.SetAssignHotkey(fg != IntPtr.Zero && fg == _active && !_activeDrafted && !_running
                                   && _assignReadyCard != null && _assignReadyCard == _activeCardId);
        }

        // ── 크롬 목록에서 배부 (주무관: 접수대기, 교감: 결재대기) ──────

        /// <summary>역할별 목록 화면: 주무관 = receipt(접수대기), 교감·부장·교사 = sanctn(결재대기). 교사는 [열기]·차례로 열기만 (지정 없음)</summary>
        private string ListPageKey =>
            _data.Settings.Role == "clerk" ? "receipt"
            : _data.Settings.Role == "vp" || _data.Settings.Role == "head" || _data.Settings.Role == "teacher"
              || _data.Settings.Role == "officer" || _data.Settings.Role == "lead" ? "sanctn" : null;

        /// <summary>목록에서 배부하는 역할이고 그 목록 설정이 있는가</summary>
        private bool ListMode => !_demo && _web != null && _web.Page(ListPageKey) != null;

        /// <summary>지금 에듀파인 크롬 창이 앞에 있고, 공문 창·지정 작업이 없는가</summary>
        private bool WebFgActive()
        {
            if (!ListMode || _running || _pendingOpen != null) return false;
            if (_active != IntPtr.Zero && NativeUi.IsWindow(_active)) return false;
            return _web.IsEdufineWindow(NativeUi.GetForegroundWindow());
        }

        /// <summary>
        /// 목록을 읽어 UI로 보낸다. force = 사용자가 [새로 읽기]를 눌렀거나 공문 창을 닫은 뒤 (못 읽어도 알려 줌).
        /// UIA는 작업 스레드 풀(MTA)에서 읽는다. 제목·이름은 로그에 남기지 않는다.
        /// </summary>
        /// <param name="search">공문 창을 닫고 목록으로 돌아온 경우: 읽기 전에 크롬 목록의 [조회]를 한 번 눌러 목록을 새로 불러온다
        /// (2026-12-10 사용자 지시, 모든 역할). [조회]만 누르고 다른 버튼은 누르지 않는다.</param>
        private void RefreshList(bool force, bool search = false)
        {
            if (!ListMode) return;
            if (Interlocked.Exchange(ref _webBusy, 1) == 1) { if (force) _webAgain = true; return; }
            IntPtr only = force ? IntPtr.Zero : NativeUi.GetForegroundWindow();
            IntPtr searchWin = search && _webWin != IntPtr.Zero && NativeUi.IsWindow(_webWin) ? _webWin : IntPtr.Zero;
            string pageKey = ListPageKey;
            if (force) _panel.Post(new { type = "list:reading" });
            DateTime readAt = DateTime.UtcNow;
            Task.Run(() =>
            {
                if (searchWin != IntPtr.Zero)
                {
                    try { Log.Info("list.search", _web.ClickRefresh(pageKey, searchWin) ? "ok" : "skip"); }
                    catch (Exception) { Log.Warn("list.search_failed"); }
                    readAt = DateTime.UtcNow;
                }
                WebListResult res;
                try { res = _web.Read(pageKey, only); }
                catch (Exception) { Log.Warn("list.read_failed"); res = new WebListResult(); }
                _ui.BeginInvoke(new Action(() =>
                {
                    Interlocked.Exchange(ref _webBusy, 0);
                    if (_webAgain) { _webAgain = false; _ui.BeginInvoke(new Action(() => RefreshList(true))); }
                    if (pageKey != ListPageKey) return;   // 읽는 사이 역할이 바뀜
                    if (!res.OnPage)
                    {
                        if (force) _panel.Post(new { type = "list", page = pageKey, state = res.Window == IntPtr.Zero ? "noBrowser" : "notOnPage", rows = new object[0] });
                        return;
                    }
                    _webWin = res.Window;
                    _webRows = res.Rows;
                    string sig = string.Join("\n", res.Rows.Select(r => r.Key));
                    bool changed = sig != _webSig;
                    if (changed) { _webSig = sig; _webHiddenByUser = false; Log.Info("list.read", res.Rows.Count); }
                    string checkSig = CheckSig(res.Rows);
                    bool staleChecks = readAt < _webCheckSetAt;   // 패널에서 체크를 바꾸기 전에 시작한 읽기
                    if (changed || force)
                        _panel.Post(new { type = "list", page = pageKey, state = "ok", rows = res.Rows.Select(RowDto).ToList() });
                    else if (checkSig != _webCheckSig && !staleChecks)
                        PostChecks(res.Rows);   // 크롬에서 체크만 바꿈 → 패널 체크도 맞춘다
                    if (!staleChecks || changed || force) _webCheckSig = checkSig;
                    bool cardOpen = _active != IntPtr.Zero && NativeUi.IsWindow(_active);
                    if (!cardOpen && !_running && !_webHiddenByUser && (changed || force || _panel.DockedTo != _webWin))
                        _panel.DockToList(_webWin);
                }));
            });
        }

        private static object RowDto(WebRow r) => new
        {
            key = r.Key, title = r.Title, docNo = r.DocNo, dept = r.Dept, drafter = r.Drafter, received = r.Received, kind = r.Kind ?? "",
            @checked = r.Checked,
            approval = r.Approval,
        };

        private static string CheckSig(IEnumerable<WebRow> rows) => string.Join("\n", rows.Where(r => r.Checked).Select(r => r.Key));

        private void PostChecks(IEnumerable<WebRow> rows) =>
            _panel.Post(new { type = "list:checks", keys = rows.Where(r => r.Checked).Select(r => r.Key).ToList() });

        /// <summary>
        /// 패널에서 체크한 줄을 크롬 목록 선택 체크박스에도 맞춘다 (2026-12-08 사용자 지시: 둘을 연동).
        /// 줄 맨 앞 체크박스만 누른다. 일괄결재 등 크롬 목록의 다른 버튼은 누르지 않는다.
        /// </summary>
        private void OnListCheck(JObject m)
        {
            if (!ListMode || _running || _pendingOpen != null || _webWin == IntPtr.Zero) return;
            var want = new Dictionary<string, bool>();
            foreach (var it in (m["items"] as JArray) ?? new JArray())
            {
                string key = (string)it["key"];
                if (key != null && _webRows.Any(r => r.Key == key)) want[key] = (bool?)it["on"] ?? false;
            }
            if (want.Count == 0) return;
            _webCheckSetAt = DateTime.UtcNow;
            IntPtr win = _webWin;
            string pageKey = ListPageKey;
            Task.Run(() =>
            {
                List<WebRow> rows = null;
                try { rows = _web.SetChecked(pageKey, win, want); }
                catch (Exception) { Log.Warn("list.check_failed"); }
                _ui.BeginInvoke(new Action(() =>
                {
                    if (rows == null || pageKey != ListPageKey) return;
                    // 크롬이 실제로 체크한 상태를 패널에 다시 알려 둘을 맞춘다
                    if (string.Join("\n", rows.Select(r => r.Key)) == _webSig)
                    {
                        _webRows = rows;
                        _webCheckSig = CheckSig(rows);
                        PostChecks(rows);
                    }
                }));
            });
        }

        private WebRow RowOf(JObject m)
        {
            string key = (string)m["key"];
            return key == null ? null : _webRows.FirstOrDefault(r => r.Key == key);
        }

        /// <summary>목록에서 [열어서 볼게요]: 제목만 눌러 공문 창을 연다 (그다음은 평소 흐름).</summary>
        private void OnListOpen(JObject m)
        {
            if (_running || _pendingOpen != null || !ListMode) return;
            var row = RowOf(m);
            if (row == null) { _panel.Post(new { type = "error", message = "목록이 바뀌었어요. 목록을 새로 읽어 주세요." }); return; }
            IntPtr win = _webWin;
            string pageKey = ListPageKey;
            Task.Run(() =>
            {
                try { _web.RefreshAndOpen(pageKey, win, row); Log.Info("list.open"); }
                catch (StopException ex) { _ui.BeginInvoke(new Action(() => _panel.Post(new { type = "error", message = ex.UserMessage }))); }
                catch (Exception) { Log.Warn("list.open_failed"); _ui.BeginInvoke(new Action(() => _panel.Post(new { type = "error", message = "공문을 열지 못했어요. 제목을 직접 눌러 주세요." }))); }
            });
        }

        /// <summary>
        /// 목록에서 [지정]: ① 이미 열린 같은 공문 창이 있으면 그 창, 없으면 제목 링크를 눌러 연다
        /// ② 창 감시가 그 종류(접수대기·결재대기)의 공문 창을 알아채면 제목이 같은지 확인 ③ 결재경로 지정.
        /// [접수]·[결재올림]은 누르지 않는다.
        /// </summary>
        private void OnListAssign(JObject m)
        {
            if (_running || _pendingOpen != null) return;
            if (!ListMode && !_demo) return;
            // 교사·장학사·팀장은 배부하지 않는다 (목록에서는 열기만)
            if (_data.Settings.Role == "teacher" || _data.Settings.Role == "officer" || _data.Settings.Role == "lead") return;
            var row = _demo ? new WebRow { Title = "", DocNo = "" } : RowOf(m);
            if (row == null) { _panel.Post(new { type = "error", message = "목록이 바뀌었어요. 목록을 새로 읽어 주세요." }); return; }
            if (row.Approval) { _panel.Post(new { type = "error", message = "결재할 문서라서 배부하지 않아요. 제목을 눌러 열어 결재해 주세요." }); return; }
            var plan = BuildPlan(m);
            if (plan == null) return;
            var record = m["record"]?.ToObject<HistoryRecord>();
            _running = true;
            Log.Info("app.list_assign_start", plan.People.Count, plan.StopBeforeConfirm);
            OpenStep("running");
            if (_demo) { _ = DemoListAssignAsync(plan, record); return; }

            string pageKey = ListPageKey;
            bool receiptCard = _web.Page(pageKey).ReceiptCard;
            _pendingOpen = new ListOpen { Row = row, ReceiptCard = receiptCard, Plan = plan, Record = record };
            _openTimer?.Stop();
            _openTimer = new DispatcherTimer(DispatcherPriority.Normal, _ui) { Interval = TimeSpan.FromMilliseconds(_sel.WebList.OpenTimeoutMs) };
            _openTimer.Tick += (s, e) =>
            {
                _openTimer.Stop();
                if (_pendingOpen == null) return;
                _pendingOpen = null;
                OpenStep("stopped");
                Stopped("list.open", StopCode.VerifyTimeout, "공문 창이 열리지 않았어요. 크롬에 알림창이 떴는지 확인하고, 제목을 직접 눌러 열어 주세요.", null);
            };
            _openTimer.Start();

            IntPtr win = _webWin;
            var t = new Thread(() =>
            {
                try
                {
                    // 이미 열려 있는 같은 공문 창이 있으면 그 창을 쓴다 (같은 공문을 두 번 열지 않음)
                    var wins = new WxsWindows(_sel);
                    var reader = new DocCardReader(_sel);
                    var open = wins.FindDocCards().FirstOrDefault(c =>
                        _sel.DocCard.IsReceiptUrl(c.Page.Url) == receiptCard && SameTitle(reader.Read(c.Page).Title, row.Title));
                    if (open != null)
                    {
                        _ui.BeginInvoke(new Action(() => StartListAssign(open.TopHwnd, null)));
                        return;
                    }
                    // UIA Invoke는 MTA 스레드에서
                    Task.Run(() => _web.RefreshAndOpen(pageKey, win, row)).GetAwaiter().GetResult();
                    Log.Info("list.open");
                }
                catch (StopException ex)
                {
                    _ui.BeginInvoke(new Action(() => FailListOpen(ex.Code, ex.UserMessage)));
                }
                catch (Exception)
                {
                    Log.Warn("list.open_failed");
                    _ui.BeginInvoke(new Action(() => FailListOpen(StopCode.Unexpected, "공문을 열지 못했어요. 제목을 직접 눌러 열어 주세요.")));
                }
            }) { IsBackground = true, Name = "gh-list-open" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        private void FailListOpen(StopCode code, string message)
        {
            if (_pendingOpen == null) return;
            _pendingOpen = null;
            _openTimer?.Stop();
            OpenStep("stopped");
            Stopped("list.open", code, message, null);
        }

        /// <summary>'공문 여는 중' 단계 표시 (지정 단계들 앞의 0번)</summary>
        private void OpenStep(string state) =>
            _panel.Post(new { type = "assign:step", step = new { index = 0, total = 0, label = "공문 여는 중", state } });

        /// <summary>공백 차이는 무시하고 제목이 같은가</summary>
        internal static bool SameTitle(string a, string b)
        {
            string N(string s) => string.Join(" ", (s ?? "").Split(new[] { ' ', '\t', '\r', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries));
            string x = N(a), y = N(b);
            return x.Length > 0 && x == y;
        }

        /// <summary>UI 스레드. 기다리던 공문 창이 열렸다 → 그 창에서 결재경로 지정을 시작한다.</summary>
        private void StartListAssign(IntPtr hwnd, object dto)
        {
            var p = _pendingOpen;
            if (p == null) return;
            _pendingOpen = null;
            _openTimer?.Stop();
            _active = hwnd;
            _activeCardId = CardId(hwnd);
            _activeDoc = dto;
            _activeDrafted = false;
            _activeBody = null;
            _panel.DockTo(hwnd, makeRoom: true);
            _panel.Post(new { type = "list:opened", cardId = _activeCardId });
            OpenStep("done");
            _assignPlan = p.Plan;
            var th = new Thread(() => RunAssign(hwnd, p.Plan, p.Record, 1)) { IsBackground = true, Name = "gh-assign" };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        // ── 창 감시 이벤트 ───────────────────────────────────────

        /// <summary>작업 스레드(STA)에서 호출됨. 정보 읽기는 여기서(같은 아파트에서) 한다.</summary>
        private void OnCardOpened(WxsScreen card, long readyMs)
        {
            IntPtr hwnd = card.TopHwnd;
            string id = CardId(hwnd);
            // 접수대기(접수 전) 공문은 주무관만 배부한다. 다른 역할은 결재대기 공문에서만 돕는다.
            bool receipt = _sel.DocCard.IsReceiptUrl(card.Page.Url);

            // 목록에서 [지정]을 눌러 열기를 기다리던 공문인가 → 제목을 확인하고 바로 결재경로 지정
            WebRow want = null;
            bool wantReceipt = false;
            _ui.Invoke(new Action(() => { want = _pendingOpen?.Row; wantReceipt = _pendingOpen?.ReceiptCard ?? false; }));
            if (want != null && receipt == wantReceipt)
            {
                DocInfo got = null;
                try { got = new DocCardReader(_sel).Read(card.Page); } catch (Exception) { Log.Warn("app.read_failed"); }
                bool same = got != null && SameTitle(got.Title, want.Title);
                Log.Info("list.card_opened", (int)readyMs, same);
                _ui.BeginInvoke(new Action(() =>
                {
                    if (_pendingOpen == null || _pendingOpen.Row != want) return;
                    if (same) { StartListAssign(hwnd, DocDto(got, receipt, false)); return; }
                    FailListOpen(StopCode.PreconditionFailed, "열린 공문 창이 목록에서 고른 공문과 달라서 지정하지 않고 멈췄어요. 공문 창을 확인해 주세요.");
                }));
                return;
            }

            bool busy = false;
            _ui.Invoke(new Action(() =>
            {
                if (receipt && _data.Settings.Role != "clerk") { busy = true; return; }
                if (_running) { busy = true; return; }   // 지정 중에는 다른 공문으로 바꾸지 않음
                _active = hwnd;
                _activeCardId = id;
                _activeDoc = null;
                _activeDrafted = false;
                _panel.Post(new { type = "doc:reading", cardId = id });
                _panel.DockTo(hwnd, makeRoom: true);
            }));
            if (busy) return;

            DocInfo info;
            try { info = new DocCardReader(_sel).Read(card.Page); }
            catch (Exception) { Log.Warn("app.read_failed"); return; }
            bool drafted = !receipt && Drafted(info);
            object dto = DocDto(info, receipt, drafted);
            Log.Info("app.doc_read", (int)info.ElapsedMs, info.Missing.Count, receipt, drafted);

            // 기안 문서는 배부하지 않으니 본문·공람그룹을 읽지 않는다 (결재만)
            bool readBody = _data.Settings.AutoBody && !drafted;
            // 공람그룹 목록: 프로그램을 켠 뒤 아직 못 읽었으면 이 공문 창의 공람지정 창에서 한 번 읽는다 (접수대기 카드는 [공람지정]이 있을 때만)
            bool readGroups = !drafted && _sel.CnrsAppn != null;
            _ui.Invoke(new Action(() =>
            {
                if (_active != hwnd) { readBody = false; readGroups = false; return; }
                _activeDoc = dto;
                _activeDrafted = drafted;
                _activeBody = null;
                _panel.Post(new { type = "doc", cardId = id, info = dto });
                UpdateHotkey(NativeUi.GetForegroundWindow());
                // 저장해 둔 목록이 있으면 그대로 쓰고, 없거나 설정에서 [새로 불러오기]를 눌렀을 때만 공람지정 창에서 읽는다 (2026-12-11)
                readGroups = readGroups && (_viewerGroups == null || _data.RefreshFlags.ViewerGroups) && _viewerGroupTries < 3 && !_running;
                if (readBody && !_running) { _bodyBusy = true; _panel.Post(new { type = "doc:body", cardId = id, state = "reading" }); }
                else readBody = false;
                if (readGroups) { _bodyBusy = true; _viewerGroupTries++; _panel.Post(new { type = "vgroups", state = "reading" }); }
            }));
            if (!readBody && !readGroups) return;

            // 본문 읽기 ([본문복사] → 클립보드 → 복원). 이 스레드(STA)에서 한다.
            if (readBody)
            {
                BodyResult body;
                try { body = new BodyReader(_sel, new WxsWindows(_sel), _rules).Read(card); }
                catch (Exception) { body = new BodyResult { Ok = false, FailCode = "body.error", UserMessage = "본문을 읽지 못했어요." }; }
                _ui.Invoke(new Action(() =>
                {
                    if (!readGroups) _bodyBusy = false;
                    if (_active != hwnd) { readGroups = false; _bodyBusy = false; return; }
                    _activeBody = new { type = "doc:body", cardId = id, state = body.Ok ? "ok" : "failed", text = body.Ok ? body.Text : null, message = body.UserMessage };
                    _panel.Post(_activeBody);
                    if (!body.ClipboardRestored)
                        _panel.Post(new { type = "error", message = "본문을 읽은 뒤 원래 클립보드 내용을 되돌리지 못했어요. 복사해 둔 내용이 있었다면 다시 복사해 주세요." });
                }));
            }
            if (!readGroups) { _ui.BeginInvoke(new Action(() => { if (_viewerGroups == null) _panel.Post(new { type = "vgroups", state = "none" }); })); return; }

            // 공람그룹 읽기 ([공람지정] → 공람지정 창 → 그룹 이름만 읽고 [닫기]). 이 스레드(STA)에서 한다.
            List<ViewerGroup> groups = null;
            try
            {
                var wins = new WxsWindows(_sel);
                if (card.IsAlive) groups = new ViewerGroupReader(_sel, wins, new AlertGuard(wins, _rules)).Read(card);
            }
            catch (Exception) { Log.Warn("vgroup.error"); }
            _ui.BeginInvoke(new Action(() =>
            {
                _bodyBusy = false;
                if (groups != null && groups.Count > 0)
                {
                    var saved = _data.SaveViewerGroups(groups.Select(g => new SavedViewerGroup { Id = g.Id, Name = g.Name, Tree = g.Tree }));
                    _viewerGroups = VGroupsDto(saved);
                    PostListsState();
                }
                // 새로 읽지 못했으면 저장해 둔 목록을 그대로 쓴다
                _panel.Post(_viewerGroups ?? new { type = "vgroups", state = "failed" });
            }));
        }

        private void OnCardClosed(IntPtr h)
        {
            if (h != _active) return;
            if (_running) return; // 시나리오가 스스로 '창 닫힘'으로 멈춘다
            _panel.Post(new { type = "doc:closed", cardId = _activeCardId });
            _active = IntPtr.Zero;
            _activeCardId = null;
            _activeDoc = null;
            _activeDrafted = false;
            _activeBody = null;
            UpdateHotkey(NativeUi.GetForegroundWindow());
            // 주무관·교감: [접수]·[결재올림] 뒤 공문 창을 닫으면 크롬 목록 옆으로 돌아가 목록을 새로 읽는다
            if (ListMode && _webWin != IntPtr.Zero && NativeUi.IsWindow(_webWin) && !_webHiddenByUser)
            {
                _panel.DockToList(_webWin);
                RefreshList(true, search: true);
                return;
            }
            _panel.HidePanel();
        }

        /// <summary>훅 스레드에서 호출됨. UI 스레드로 한 번만 넘긴다(쌓이지 않게).</summary>
        private void OnCardMoved(IntPtr h)
        {
            if (Interlocked.Exchange(ref _moveQueued, 1) == 1) return;
            _ui.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                Interlocked.Exchange(ref _moveQueued, 0);
                if (_panel.DockedTo != IntPtr.Zero) _panel.Reposition();
            }));
        }

        private void OnForeground(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            // 공문 창이나 그 창이 띄운 창(과제카드·문서처리·PC저장·인증서)이 앞으로 오면 패널도 그 위로.
            // (사이에 크롬이 올라와 있으면 공문 창 옆의 패널이 크롬 밑에 가려진다)
            if (hwnd != IntPtr.Zero && NativeUi.IsOwnedBy(hwnd, _panel.DockedTo)) _panel.BringAboveCard();
            UpdateHotkey(hwnd);
            if (_webTimer != null && WebFgActive()) RefreshList(false);
        }

        // ── UI 메시지 ───────────────────────────────────────────

        private void OnUiMessage(JObject m)
        {
            try
            {
                switch ((string)m["type"])
                {
                    case "ready": OnUiReady(); break;
                    case "assign": OnAssign(m); break;
                    case "staff:save":
                        _data.SaveStaff(m["staff"]?.ToObject<List<StaffMember>>() ?? new List<StaffMember>());
                        _panel.Post(new { type = "staff:saved", staff = _data.Staff });
                        break;
                    case "settings:save":
                    {
                        var prev = _data.Settings;
                        _data.SaveSettings(m["settings"]?.ToObject<AppSettings>());
                        // 역할·본인·기관이 바뀌면(다른 사람으로 작업) 과제카드 목록도 그 사람 것으로 새로 읽는다
                        var now = _data.Settings;
                        if (prev == null || prev.Role != now.Role || prev.Me != now.Me || prev.OrgKind != now.OrgKind)
                        {
                            _data.ClearTaskCardList();
                            _panel.Post(new { type = "tkcrd:cache", at = "", cards = new object[0], stale = false });
                            // 공람그룹도 학교·부서마다 다르다
                            _data.ClearViewerGroups();
                            _viewerGroups = null;
                            _viewerGroupTries = 0;
                            _panel.Post(new { type = "vgroups", state = "none" });
                            PostListsState();
                        }
                    }
                        _panel.Post(new { type = "settings:saved", settings = _data.Settings });
                        _panel.Post(new { type = "history:saved", history = _data.History });
                        // 역할이 바뀌면 읽을 목록 화면도 바뀐다
                        _webSig = null; _webCheckSig = null; _webRows = new List<WebRow>();
                        if (ListMode) RefreshList(true);
                        break;
                    case "update:check": CheckUpdate(true, false); break;
                    case "update:install": CheckUpdate(true, true); break;
                    case "history:clear":
                        _data.ClearHistory();
                        _panel.Post(new { type = "history:saved", history = _data.History });
                        _panel.Post(new { type = "tkcrd:history", records = _data.TaskCards });
                        break;
                    case "history:add":
                        // 배부하지 않고 처리한 공문 (직접 처리·게시 종결·내 업무). 제목 낱말만 들어 있다.
                        _data.AddHistory(m["record"]?.ToObject<HistoryRecord>());
                        _panel.Post(new { type = "history:saved", history = _data.History });
                        break;
                    case "history:import":
                    {
                        int n = _data.ImportRegisterHistory(m["records"]?.ToObject<List<HistoryRecord>>() ?? new List<HistoryRecord>());
                        Log.Info("app.register_imported", n);
                        _panel.Post(new { type = "history:saved", history = _data.History });
                        break;
                    }
                    case "register:open": OpenRegister(); break;
                    case "staff:import": ImportRoster(); break;
                    case "attach:open": OpenAttachments(m); break;
                    case "attach:pick":
                        PickAttachments((string)m["cardId"], (m["names"] as JArray ?? new JArray()).Select(x => (string)x).Where(x => !string.IsNullOrWhiteSpace(x)).ToList());
                        break;
                    case "panel:hide": HidePanelByUser(); break;
                    case "list:refresh": RefreshList(true); break;
                    case "lists:refresh":
                        // 설정의 [새로 불러오기]: 다음 업무 때 과제카드·공람그룹 목록을 새로 읽는다 (그 전까지는 지금 목록 그대로)
                        _data.MarkListsForRefresh();
                        _viewerGroupTries = 0;
                        { var tl = _data.LoadTaskCardList(); _panel.Post(tl != null ? (object)new { type = "tkcrd:cache", at = tl.At, cards = tl.Cards, stale = true } : new { type = "tkcrd:cache", at = "", cards = new object[0], stale = true }); }
                        PostListsState();
                        Log.Info("lists.refresh_marked");
                        break;
                    case "list:open": OnListOpen(m); break;
                    case "list:check": OnListCheck(m); break;
                    case "self:prepare": OnSelfPrepare(m); break;
                    case "viewers:apply": OnViewersApply(m); break;
                    case "draft:approve": OnDraftApprove(m); break;
                    case "assign:ready":
                        _assignReadyCard = (bool?)m["on"] == true ? (string)m["cardId"] : null;
                        if (!_demo) UpdateHotkey(NativeUi.GetForegroundWindow());
                        break;
                    case "list:assign": OnListAssign(m); break;
                    case "finish:read": OnFinishRead(m); break;
                    case "finish:process": OnFinishProcess(m); break;
                    case "tkcrd:open": OnTaskCardOpen(m); break;
                    case "tkcrd:apply": OnTaskCardApply(m); break;
                    case "cert:save":
                        _data.SaveCertPassword((string)m["password"] ?? "");
                        PostCertState();
                        break;
                    case "cert:clear":
                        _data.SaveCertPassword("");
                        PostCertState();
                        break;
                    case "doc:savepc": OnSavePc(m); break;
                    case "doc:savepc:skip": _saveSkip = true; break;
                    case "tkcrd:learn":
                        // 사람이 과제카드 창에서 직접 고른 카드 (제목 낱말과 카드만)
                        _data.AddTaskCard(m["record"]?.ToObject<TaskCardRecord>());
                        _panel.Post(new { type = "tkcrd:history", records = _data.TaskCards });
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Error("app.ui_message_failed");
                _panel.Post(new { type = "error", message = ex is StoreException || ex is IOException
                    ? "저장하지 못했어요. 잠시 뒤 다시 시도해 주세요."
                    : "요청을 처리하지 못했어요." });
            }
        }

        private void OnUiReady()
        {
            _panel.ClearPending();
            if (!_demo && _viewerGroups == null) _viewerGroups = VGroupsDto(_data.LoadViewerGroups());
            _panel.Post(new { type = "init", version = Version, demo = _demo, staff = _data.Staff, history = _data.History, settings = _data.Settings, dict = _deptDict, duty = _dutyDict, taskCards = _data.TaskCards, taskCardOn = _demo || _sel.TaskCard != null, tkCache = _demo ? null : TkCacheDto(_data.LoadTaskCardList()) });
            PostCertState();
            PostListsState();
            if (_viewerGroups != null) _panel.Post(_viewerGroups);
            if (_tkList != null) _panel.Post(_tkList);
            if (_updState != null) _panel.Post(_updState);
            if (_demo) _panel.Post(new { type = "list", page = _data.Settings.Role == "vp" ? "sanctn" : "receipt", state = "ok", rows = Demo.ListRows(_data.Settings.Role == "vp") });
            else if (ListMode && _webSig != null) _panel.Post(new { type = "list", page = ListPageKey, state = "ok", rows = _webRows.Select(RowDto).ToList() });
            if (_demo && _activeCardId == null)
            {
                _ = DemoOpenCardAsync();
                return;
            }
            if (_activeDoc != null)
            {
                _panel.Post(new { type = "doc", cardId = _activeCardId, info = _activeDoc });
                if (_activeBody != null) _panel.Post(_activeBody);
                else if (_bodyBusy) _panel.Post(new { type = "doc:body", cardId = _activeCardId, state = "reading" });
            }
            else if (_activeCardId != null) _panel.Post(new { type = "doc:reading", cardId = _activeCardId });
        }

        private void OnAssign(JObject m)
        {
            if (_running) return;
            if (_bodyBusy)
            {
                // 본문복사 알림과 결재선 지정이 겹치면 지정이 멈추므로 기다린다
                _panel.Post(new { type = "error", message = "본문·공람그룹을 읽는 중이에요. 잠시 뒤 다시 눌러 주세요." });
                return;
            }
            string cardId = (string)m["cardId"];
            if (cardId == null || cardId != _activeCardId)
            {
                _panel.Post(new { type = "error", message = "공문 창이 바뀌었어요. 공문을 다시 열어 주세요." });
                return;
            }

            var plan = BuildPlan(m);
            if (plan == null) return;
            var viewers = BuildViewerPlan(m["viewers"] as JObject);

            var record = m["record"]?.ToObject<HistoryRecord>();
            _running = true;
            Log.Info("app.assign_start", plan.People.Count, plan.StopBeforeConfirm);

            if (_demo) { _ = DemoAssignAsync(plan, record); return; }

            IntPtr hwnd = _active;
            var th = new Thread(() => RunAssign(hwnd, plan, record, 0, viewers)) { IsBackground = true, Name = "gh-assign" };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        /// <summary>UI가 보낸 공람(그룹 ID·이름, 사람 사용자ID·이름). 없으면 null.</summary>
        private static ViewerPlan BuildViewerPlan(JObject v)
        {
            if (v == null) return null;
            var plan = new ViewerPlan();
            foreach (var g in (v["groups"] as JArray) ?? new JArray())
            {
                string id = (string)g["id"], name = (string)g["name"];
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name) && !plan.Groups.Any(x => x.Key == id))
                    plan.Groups.Add(new KeyValuePair<string, string>(id, name));
            }
            foreach (var p in (v["people"] as JArray) ?? new JArray())
            {
                string id = ((string)p["userId"] ?? "").Trim(), name = ((string)p["name"] ?? "").Trim();
                if (id.Length == 0 && name.Length == 0) continue;
                plan.People.Add(new KeyValuePair<string, string>(id, name));
            }
            return plan.IsEmpty ? null : plan;
        }

        /// <summary>
        /// 본인 접수 전에 공람만 지정 (2026-12-11 사용자 지시). 과제카드·[문서처리] 전에 UI가 부른다.
        /// 끝나면 viewers:result(ok/failed/skipped)를 보낸다. 멈추면 화면은 그대로 둔다.
        /// </summary>
        /// <summary>
        /// 공문을 열 때 뒤에서 공람그룹·본문을 읽는 중이면 끝날 때까지 기다린다.
        /// 공람그룹을 읽느라 같은 공람지정 창을 열고 닫는 중에 지정을 시작하면 창이 바뀌어 응답이 끊긴다 (2026-12-11 멈춤)
        /// </summary>
        private void WaitBackgroundRead()
        {
            if (!_bodyBusy) return;
            if (!Waiter.Until(() => !_bodyBusy, 30000, 200))
                throw new StopException(StopCode.PreconditionFailed, "공문 내용을 아직 읽는 중이라 공람을 지정하지 못했어요. 잠시 뒤 다시 눌러 주세요.");
        }

        private void OnViewersApply(JObject m)
        {
            string cardId = (string)m["cardId"];
            var viewers = BuildViewerPlan(m["viewers"] as JObject);
            Action<object> reply = o => _ui.BeginInvoke(new Action(() => _panel.Post(o)));
            if (viewers == null) { _panel.Post(new { type = "viewers:result", cardId, state = "skipped" }); return; }
            if (_running || cardId == null || cardId != _activeCardId || _active == IntPtr.Zero)
            {
                _panel.Post(new { type = "viewers:result", cardId, state = "failed", message = "지금은 공람을 지정할 수 없어요. 공람은 직접 지정해 주세요." });
                return;
            }
            _running = true;
            IntPtr hwnd = _active;
            var th = new Thread(() =>
            {
                object result;
                try
                {
                    var wins = new WxsWindows(_sel);
                    var card = wins.FindDocCards().FirstOrDefault(c => c.TopHwnd == hwnd);
                    if (card == null) throw new StopException(StopCode.WindowClosed, "공문 창을 찾지 못해서 멈췄어요.");
                    if (!ViewerAppoint.Applicable(_sel, card))
                        throw new StopException(StopCode.PreconditionFailed, "이 공문 창에는 [공람지정] 버튼이 없어요. 공람은 직접 지정해 주세요.");
                    WaitBackgroundRead();
                    var va = new ViewerAppoint(_sel, wins, new AlertGuard(wins, _rules));
                    va.Progress += e => reply(new { type = "viewers:step", cardId, label = e.Step.Label, state = e.State.ToString().ToLowerInvariant() });
                    var r = va.Run(card, viewers);
                    result = new { type = "viewers:result", cardId, state = "ok", added = r.Added, notFound = r.NotFound };
                }
                catch (StopException ex)
                {
                    result = new { type = "viewers:result", cardId, state = "failed", message = ex.UserMessage };
                }
                catch (Exception)
                {
                    Log.Error("viewer.unexpected");
                    result = new { type = "viewers:result", cardId, state = "failed", message = "공람을 지정하지 못했어요. 공람은 직접 지정해 주세요." };
                }
                _ui.BeginInvoke(new Action(() =>
                {
                    _running = false;
                    _panel.Post(result);
                    EnsureVisibleAfterRun();
                    UpdateHotkey(NativeUi.GetForegroundWindow());
                }));
            }) { IsBackground = true, Name = "gh-viewers" };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        /// <summary>UI가 보낸 사람들로 결재선 계획을 만든다. 문제가 있으면 멈춤을 알리고 null.</summary>
        private ApprovalLinePlan BuildPlan(JObject m)
        {
            var plan = new ApprovalLinePlan
            {
                // [확인] 자동 여부는 UI가 보낸 값이 아니라 저장된 설정을 따른다
                StopBeforeConfirm = !_data.Settings.AutoConfirm,
                People = (m["people"] as JArray ?? new JArray()).Select(p => new LinePerson
                {
                    UserId = ((string)p["userId"] ?? "").Trim(),
                    ExpectedTitle = (string)p["expectedTitle"],
                    StaffKey = (string)p["key"] ?? "",
                    Role = (string)p["role"] == "Handler" ? LineRole.Handler : LineRole.Manager,
                }).ToList(),
            };
            _assignPlan = plan;
            // 명단에 없는 사람은 지정하지 않음. 사용자ID가 없는 사람은 명단의 이름으로 찾는다.
            for (int i = 0; i < plan.People.Count; i++)
            {
                var p = plan.People[i];
                StaffMember s = p.HasUserId
                    ? _data.Staff.FirstOrDefault(x => string.Equals(x.UserId, p.UserId, StringComparison.OrdinalIgnoreCase))
                    : _data.Staff.FirstOrDefault(x => string.IsNullOrEmpty(x.UserId) && AppData.KeyOf(x) == p.StaffKey);
                if (s == null)
                {
                    Stopped("plan", StopCode.PreconditionFailed, "담당자 명단에 없는 사람이 있어서 멈췄어요.", null);
                    return null;
                }
                p.StaffKey = AppData.KeyOf(s);
                if (p.HasUserId) continue;
                p.SearchName = s.Name;
                // 명단 안에서 이미 이름이 같은 사람이 있으면 에듀파인에서도 가려낼 수 없으니 ID부터 받는다
                if (_data.Staff.Count(x => x != s && x.Name == s.Name) > 0)
                {
                    Stopped("plan", StopCode.Ambiguous,
                        $"{i + 1}번째 사람과 이름이 같은 사람이 명단에 있어요. 담당자 탭에서 이 사람의 에듀파인 사용자ID를 넣어 주세요.", null, i);
                    return null;
                }
            }
            string invalid = plan.Validate();
            if (invalid != null) { Stopped("plan", StopCode.PreconditionFailed, invalid, null); return null; }
            return plan;
        }

        /// <summary>작업 스레드(STA). 카드를 이 스레드에서 다시 찾아서 시나리오를 돌린다.
        /// offset: 앞에 붙은 단계 수 ('공문 여는 중' 단계가 있으면 1)</summary>
        private void RunAssign(IntPtr hwnd, ApprovalLinePlan plan, HistoryRecord record, int offset, ViewerPlan viewers = null)
        {
            try
            {
                var wins = new WxsWindows(_sel);
                var card = wins.FindDocCards().FirstOrDefault(c => c.TopHwnd == hwnd);
                if (card == null) throw new StopException(StopCode.WindowClosed, "공문 창을 찾지 못해서 멈췄어요.");

                // 주무관이 접수대기 공문에서 지정하면 결재경로 [확인] 뒤 [접수]까지 누른다
                bool pressReceipt = _data.Settings.Role == "clerk" && _sel.DocCard.IsReceiptUrl(card.Page.Url) && !plan.StopBeforeConfirm;
                // 교감·부장이 결재대기 공문에서 지정하면 결재경로 [확인] 뒤 [문서처리] → 문서처리 창(결재) [확인]까지
                string role = _data.Settings.Role;
                bool pressSanctn = !pressReceipt && (role == "vp" || role == "head") && !plan.StopBeforeConfirm
                                   && SanctnFinish.Applicable(_sel, card);
                var guard = new AlertGuard(wins, _rules);
                // 공람 (2026-12-11 사용자 지시): [확인]까지 자동이면 결재경로 [확인] 뒤·[접수]/[문서처리] 앞,
                // 결재경로 [확인]을 사람이 누르면(설정 끔) 결재경로설정 창을 열기 전에 지정한다
                bool doViewers = viewers != null && !viewers.IsEmpty && ViewerAppoint.Applicable(_sel, card);
                bool viewersFirst = doViewers && plan.StopBeforeConfirm;
                int vCount = doViewers ? ViewerAppoint.StepCount : 0;
                ViewerResult vres = null;
                Action<int> runViewers = at =>
                {
                    WaitBackgroundRead();
                    var va = new ViewerAppoint(_sel, wins, guard);
                    va.Progress += e => _ui.BeginInvoke(new Action(() => _panel.Post(new
                    {
                        type = "assign:step",
                        step = new { index = at + e.Index, total = at + e.Total, label = e.Step.Label, state = e.State.ToString().ToLowerInvariant() },
                    })));
                    vres = va.Run(card, viewers);
                };
                if (viewersFirst) { runViewers(offset); offset += vCount; }
                var sc = new ApprovalLineScenario(_sel, wins, guard);
                int lineTotal = 0;
                sc.Progress += e =>
                {
                    lineTotal = e.Total;
                    int extra = (pressReceipt || pressSanctn ? 2 : 0) + (doViewers && !viewersFirst ? vCount : 0);
                    _ui.BeginInvoke(new Action(() => _panel.Post(new
                    {
                        type = "assign:step",
                        step = new { index = e.Index + offset, total = e.Total + offset + extra, label = e.Step.Label, state = e.State.ToString().ToLowerInvariant() },
                    })));
                };
                var r = sc.Run(card, plan);
                if (doViewers && !viewersFirst && r.Applied)
                {
                    runViewers(lineTotal + offset);
                    offset += vCount;
                }
                bool received = false;
                if (pressReceipt && r.Applied)
                {
                    var rp = new ReceiptPress(_sel, wins, guard);
                    rp.Progress += e => _ui.BeginInvoke(new Action(() => _panel.Post(new
                    {
                        type = "assign:step",
                        step = new { index = lineTotal + offset + e.Index, total = lineTotal + offset + e.Total, label = e.Step.Label, state = e.State.ToString().ToLowerInvariant() },
                    })));
                    rp.Run(card);
                    received = true;
                }
                else if (pressSanctn && r.Applied)
                {
                    var sf = new SanctnFinish(_sel, wins, guard);
                    sf.Progress += e => _ui.BeginInvoke(new Action(() => _panel.Post(new
                    {
                        type = "assign:step",
                        step = new { index = lineTotal + offset + e.Index, total = lineTotal + offset + e.Total, label = e.Step.Label, state = e.State.ToString().ToLowerInvariant() },
                    })));
                    sf.Run(card);
                    received = true;   // 끝까지 처리함 (UI·일괄 배부에서는 '마침'으로 본다)
                }
                var vr = vres;
                _ui.BeginInvoke(new Action(() => Finished(r.Applied, r.StoppedBeforeConfirm, guard.AutoHandled, r.ElapsedMs, record, received, vr)));
            }
            catch (StopException ex)
            {
                _ui.BeginInvoke(new Action(() => Stopped(ex.StepCode, ex.Code, ex.UserMessage, ex.Detail, ex.PersonIndex)));
            }
            catch (Exception)
            {
                Log.Error("app.assign_unexpected");
                _ui.BeginInvoke(new Action(() => Stopped(null, StopCode.Unexpected, "예상하지 못한 오류로 멈췄어요.", null)));
            }
        }

        /// <summary>
        /// 본인 접수 전에: 결재대기 공문에서 내가 '업무관리자'로 들어와 있으면 결재경로설정에서 나를 '업무담당자'로 바꾸고
        /// [확인]까지 누른다 (업무관리자는 과제카드 돋보기가 꺼져 있어 편철할 수 없다. 2026-12-08 사용자 지시).
        /// 다른 사람은 넣거나 빼지 않는다. 끝나면 self:prepared(ok/changed/failed)를 보낸다.
        /// </summary>
        private void OnSelfPrepare(JObject m)
        {
            string cardId = (string)m["cardId"];
            Action<string, string> reply = (state, msg) => _panel.Post(new { type = "self:prepared", cardId, state, message = msg });
            if (_demo || _data.Settings.Role == "clerk") { reply("ok", null); return; }
            if (_running) { reply("failed", "다른 작업을 하는 중이에요. 잠시 뒤 다시 눌러 주세요."); return; }
            if (cardId == null || cardId != _activeCardId || _active == IntPtr.Zero)
            {
                reply("failed", "공문 창이 바뀌었어요. 공문을 다시 열어 주세요.");
                return;
            }
            IntPtr hwnd = _active;
            string meKey = _data.Settings.Me ?? "";
            _running = true;
            var th = new Thread(() =>
            {
                string state = "ok", msg = null;
                IntPtr tkOpen = IntPtr.Zero;
                try
                {
                    var wins = new WxsWindows(_sel);
                    var card = wins.FindDocCards().FirstOrDefault(c => c.TopHwnd == hwnd);
                    if (card == null) throw new StopException(StopCode.WindowClosed, "공문 창을 찾지 못했어요.");
                    if (_sel.DocCard.IsReceiptUrl(card.Page.Url)) { state = "ok"; return; }   // 접수 전 공문은 해당 없음
                    var reader = new DocCardReader(_sel);
                    var step = DocCardReader.FindCurrentStep(reader.ApprLineCells(card.Page));
                    string manager = _sel.ReportCours.Option("chargeManager"), handler = _sel.ReportCours.Option("chargeHandler");
                    // 업무관리자가 아니면 그대로 (로그에는 이름 없이 판단만)
                    Log.Info("self.check", step == null ? "unknown" : step.Method == manager ? "manager" : step.Method == handler ? "handler" : "other");
                    if (step == null || step.Method != manager) { state = "ok"; return; }

                    // 나: 결재선의 처리자 이름. 명단의 '나'와 이름이 같으면 그 사용자ID로, 아니면 명단에서 이름이 하나뿐인 사람, 그래도 없으면 이름 검색
                    string name = step.Name;
                    var me = _data.Staff.FirstOrDefault(x => AppData.KeyOf(x) == meKey && x.Name == name)
                             ?? (_data.Staff.Count(x => x.Name == name) == 1 ? _data.Staff.First(x => x.Name == name) : null);
                    var plan = new ApprovalLinePlan { StopBeforeConfirm = false };
                    plan.People.Add(new LinePerson
                    {
                        UserId = (me?.UserId ?? "").Trim(), SearchName = name, Role = LineRole.Handler,
                        StaffKey = me != null ? AppData.KeyOf(me) : "",
                    });
                    Log.Info("self.to_handler_start");
                    var guard = new AlertGuard(wins, _rules);
                    var sc = new ApprovalLineScenario(_sel, wins, guard);
                    sc.Progress += e => _ui.BeginInvoke(new Action(() => _panel.Post(new { type = "self:step", cardId, label = e.Step.Label })));
                    var r = sc.Run(card, plan);
                    if (!r.Applied) throw new StopException(StopCode.VerifyTimeout, "결재경로가 반영되지 않았어요.");
                    // 사후 검증: 이제 내 차례 줄이 업무담당자인가
                    bool ok = Waiter.Until(() =>
                    {
                        var now = DocCardReader.FindCurrentStep(reader.ApprLineCells(card.Page));
                        return now != null && now.Method == handler;
                    }, 5000, 200);
                    if (!ok) throw new StopException(StopCode.VerifyTimeout, "결재경로에서 업무담당자로 바뀌었는지 확인하지 못했어요.");
                    Log.Info("self.to_handler_done", (int)r.ElapsedMs);
                    state = "changed";
                    // 업무담당자가 되면 에듀파인이 과제카드선택 창을 스스로 띄울 때가 있다 → 이 창을 패널 추천으로 이어받는다
                    // (지정 중이라 창 감시가 넘긴 창이다. 그대로 두면 사람이 거기서 한 번, 패널에서 또 한 번 고르게 된다)
                    Waiter.Until(() => (tkOpen = TaskCardScenario.FindDialog(_sel, wins, hwnd)?.TopHwnd ?? IntPtr.Zero) != IntPtr.Zero, 1500, 150);
                    if (tkOpen != IntPtr.Zero) Log.Info("self.tkcrd_auto_opened");
                }
                catch (StopException ex)
                {
                    Log.Warn("self.to_handler_stopped", ex.StepCode ?? "");
                    state = "failed";
                    msg = ex.UserMessage + " 결재경로설정에서 나를 업무담당자로 바꾼 뒤 과제카드를 골라 주세요.";
                }
                catch (Exception)
                {
                    Log.Error("self.to_handler_unexpected");
                    state = "failed";
                    msg = "업무담당자로 바꾸지 못했어요. 결재경로설정에서 나를 업무담당자로 바꾼 뒤 과제카드를 골라 주세요.";
                }
                finally
                {
                    string st = state, ms = msg;
                    IntPtr dlg = tkOpen;
                    _ui.BeginInvoke(new Action(() =>
                    {
                        _running = false;
                        reply(st, ms);
                        if (dlg != IntPtr.Zero && NativeUi.IsWindow(dlg) && _tkDlg != dlg) OnTaskCardOpened(dlg, hwnd);
                    }));
                }
            }) { IsBackground = true, Name = "gh-self-handler" };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        /// <summary>
        /// Enter: 공문 창이 앞에 있을 때 패널의 [지정하기]. 공문 창의 입력칸(키워드·문서요지 등)에 커서가 있으면
        /// 지정하지 않고 알린다 (Enter는 이 프로그램이 받았으므로 그 칸에는 들어가지 않는다).
        /// </summary>
        private void OnAssignHotkey()
        {
            IntPtr hwnd = _active;
            string cardId = _activeCardId;
            if (_running || hwnd == IntPtr.Zero || cardId == null || _assignReadyCard != cardId) return;
            RunSta("gh-enter", () =>
            {
                bool typing = true;
                var card = new WxsWindows(_sel).FindDocCards().FirstOrDefault(c => c.TopHwnd == hwnd);
                if (card != null) typing = card.Page.ActiveElementEditable();
                Log.Info("assign.hotkey", typing);
                _ui.BeginInvoke(new Action(() =>
                {
                    if (_activeCardId != cardId || _running) return;
                    if (typing) { _panel.Post(new { type = "error", message = "공문 창의 입력칸에 커서가 있어서 Enter로 지정하지 않았어요. 빈 곳을 한 번 누른 뒤 Enter를 누르거나 [지정하기]를 눌러 주세요." }); return; }
                    _panel.Post(new { type = "assign:hotkey", cardId });
                }));
            });
        }

        // ── 기안 문서 결재 (2026-12-10 사용자 지시) ─────────────────

        /// <summary>F7: 기안 문서 창이 앞에 있을 때. 패널을 보이고 UI에 알린다 (UI가 그 공문의 [결재하기]와 같은 흐름을 보냄).</summary>
        private void OnApproveHotkey()
        {
            if (!_activeDrafted || _running || _active == IntPtr.Zero || !NativeUi.IsWindow(_active)) return;
            Log.Info("draft.hotkey");
            if (!_panel.IsVisible || _panel.DockedTo != _active) _panel.DockTo(_active, makeRoom: true);
            _panel.Post(new { type = "draft:hotkey", cardId = _activeCardId });
        }

        /// <summary>
        /// 기안 문서 [결재하기]: [문서처리] → 문서처리 창(처리구분 '결재'가 골라짐, 의견 빈칸) [확인] → "문서를 결재하시겠습니까 ?".
        /// 사용자가 패널의 버튼이나 F7을 눌렀을 때만. 누르기 직전에 결재선을 다시 읽어 기안 문서인지 확인한다.
        /// [결재올림](sanctndoc)은 누르지 않는다. 다른 처리구분·의견·허용 목록에 없는 알림창이면 멈춘다.
        /// </summary>
        private void OnDraftApprove(JObject m)
        {
            string cardId = (string)m["cardId"];
            Action<string, string> reply = (state, msg) => _panel.Post(new { type = "draft:result", cardId, state, message = msg });
            if (_demo) { reply("done", "결재를 마쳤어요. (시연)"); return; }
            if (_running || _tkRunning || _saveRunning || _finishRunning || _bodyBusy) { reply("failed", "다른 작업을 하는 중이에요. 잠시 뒤 다시 눌러 주세요."); return; }
            if (cardId == null || cardId != _activeCardId || _active == IntPtr.Zero || !_activeDrafted)
            {
                reply("failed", "공문 창이 바뀌었어요. 공문을 다시 열어 주세요.");
                return;
            }
            IntPtr hwnd = _active;
            _running = true;
            _finishRunning = true;   // 이 사이에 뜨는 인증서 창에는 암호를 넣지 않는다
            UpdateHotkey(NativeUi.GetForegroundWindow());
            Log.Info("draft.approve_start");
            RunSta("gh-draft", () =>
            {
                string state = "failed", msg = null;
                try
                {
                    var wins = new WxsWindows(_sel);
                    var card = wins.FindDocCards().FirstOrDefault(c => c.TopHwnd == hwnd);
                    if (card == null) throw new StopException(StopCode.WindowClosed, "공문 창을 찾지 못했어요.");
                    // 사전조건: 결재대기 카드이고, 지금도 결재선이 기안 문서 모양인가
                    if (_sel.DocCard.IsReceiptUrl(card.Page.Url)) throw new StopException(StopCode.PreconditionFailed, "접수 전 공문이라 결재하지 않았어요.");
                    var methods = DocCardReader.LineMethods(new DocCardReader(_sel).ApprLineCells(card.Page));
                    if (!DocCardReader.IsDrafted(methods, _sel.DocCard.OptionOr("lineMethodDraft", "기안"), _sel.DocCard.OptionOr("lineMethodReceipt", "접수")))
                        throw new StopException(StopCode.PreconditionFailed, "기안 문서인지 확인하지 못해서 누르지 않았어요. 직접 처리해 주세요.");
                    if (!SanctnFinish.Applicable(_sel, card))
                        throw new StopException(StopCode.PreconditionFailed, "이 공문 창에는 [문서처리] 버튼이 없어요. 직접 처리해 주세요.");
                    var sf = new SanctnFinish(_sel, wins, new AlertGuard(wins, _rules));
                    sf.Progress += e => _ui.BeginInvoke(new Action(() => _panel.Post(new
                    {
                        type = "draft:step", cardId,
                        step = new { index = e.Index, total = e.Total, label = e.Step.Label, state = e.State.ToString().ToLowerInvariant() },
                    })));
                    sf.Run(card);
                    state = "done";
                    msg = "결재를 마쳤어요.";
                    Log.Info("draft.approve_done");
                }
                catch (StopException ex)
                {
                    Log.Warn("draft.approve_stopped", ex.StepCode ?? "");
                    msg = ex.UserMessage + (ex.Detail != null ? " (" + ex.Detail + ")" : "");
                }
                catch (Exception)
                {
                    Log.Error("draft.approve_unexpected");
                    msg = "결재하지 못했어요. 공문 창에서 직접 처리해 주세요.";
                }
                string st = state, ms = msg;
                _ui.BeginInvoke(new Action(() =>
                {
                    _running = false;
                    _finishRunning = false;
                    reply(st, ms);
                    // 결재해서 공문 창이 닫혔으면 평소 '창 닫힘'과 같이 (목록 옆으로 돌아가 새로 읽기). 지정 중이라 미뤄 둔 처리
                    if (_active == hwnd && !NativeUi.IsWindow(hwnd)) OnCardClosed(hwnd);
                    else EnsureVisibleAfterRun();
                    UpdateHotkey(NativeUi.GetForegroundWindow());
                }));
            });
        }

        /// <summary>지금(또는 방금) 돌린 결재선 계획. 멈춘 사람의 열쇠·이름 검색으로 알아낸 ID를 꺼낼 때 씀.</summary>
        private ApprovalLinePlan _assignPlan;

        /// <summary>
        /// 이름 검색으로 알아낸 사용자ID를 명단에 저장한다 (다음부터는 ID로 바로 찾음).
        /// 지정이 끝까지 가지 못하고 멈춰도, 찾은 사람의 ID는 맞으므로 저장한다. 이름·ID는 로그에 남기지 않는다.
        /// </summary>
        private Dictionary<string, string> SaveLearnedIds()
        {
            var plan = _assignPlan;
            var moved = new Dictionary<string, string>();
            if (plan == null || _demo) return moved;
            var learned = plan.People
                .Where(p => p.ResolvedByName && p.HasUserId && !string.IsNullOrEmpty(p.StaffKey))
                .GroupBy(p => p.StaffKey)
                .ToDictionary(g => g.Key, g => g.First().UserId.Trim());
            if (learned.Count == 0) return moved;
            try
            {
                moved = _data.LearnUserIds(learned);
                Log.Info("app.ids_learned", moved.Count);
                if (moved.Count > 0)
                {
                    _panel.Post(new { type = "staff:saved", staff = _data.Staff });
                    _panel.Post(new { type = "history:saved", history = _data.History });
                    _panel.Post(new { type = "settings:saved", settings = _data.Settings });
                }
            }
            catch (Exception) { Log.Warn("app.ids_learn_failed"); }
            return moved;
        }

        private void Finished(bool applied, bool beforeConfirm, List<string> alerts, long ms, HistoryRecord record, bool received = false, ViewerResult viewers = null)
        {
            _running = false;
            var moved = SaveLearnedIds();
            try
            {
                if (record != null && record.HandlerId != null && moved.TryGetValue(record.HandlerId, out var nk)) record.HandlerId = nk;
                _data.AddHistory(record);
                _panel.Post(new { type = "history:saved", history = _data.History });
            }
            catch (Exception) { Log.Warn("app.history_save_failed"); }
            _panel.Post(new { type = "assign:done", result = new { applied, stoppedBeforeConfirm = beforeConfirm, alerts, ms, received,
                viewers = viewers == null ? null : new { added = viewers.Added, notFound = viewers.NotFound } } });
            EnsureVisibleAfterRun();
        }

        private void Stopped(string step, StopCode code, string message, string detail, int personIndex = -1)
        {
            _running = false;
            var moved = SaveLearnedIds();
            // 누구 때문에 멈췄는지 (담당자 탭에서 그 사람을 바로 보여 주려고). 이 사이에 ID를 배웠으면 새 열쇠로.
            var plan = _assignPlan;
            string personKey = plan != null && personIndex >= 0 && personIndex < plan.People.Count ? plan.People[personIndex].StaffKey : null;
            if (personKey != null && moved.TryGetValue(personKey, out var nk)) personKey = nk;
            _panel.Post(new { type = "assign:stopped", stop = new { message, step = step ?? "", code = code.ToString(), detail, personKey } });
            EnsureVisibleAfterRun();
        }

        /// <summary>지정 중 공문 창이 닫혔으면 결과를 볼 수 있게 패널을 단독 창으로 띄운다.</summary>
        private void EnsureVisibleAfterRun()
        {
            if (_demo) return;
            if (_active != IntPtr.Zero && NativeUi.IsWindow(_active)) { _panel.Reposition(); return; }
            _active = IntPtr.Zero;
            // 목록에서 배부하던 중이면(접수 뒤 공문 창이 닫힘) 크롬 목록 옆으로 — 일괄 배부 중 패널이 튀지 않게, 포커스도 빼앗지 않음
            if (ListMode && _webWin != IntPtr.Zero && NativeUi.IsWindow(_webWin))
            {
                _panel.DockToList(_webWin);
                // 처리 뒤 공문 창이 닫혔으면 크롬 목록 [조회]를 눌러 처리한 공문이 남아 보이지 않게 (2026-12-10 사용자 지시)
                if (_pendingOpen == null) RefreshList(true, search: true);
                return;
            }
            _panel.ShowStandalone();
        }

        // ── 과제카드 편철 ───────────────────────────────────────

        // ── 인증서 암호 자동 입력 (2026-12-04 사용자 지시) ─────────────

        private bool _finishRunning;

        /// <summary>저장해 둔 과제카드·공람그룹 목록 상태 (설정 화면에 보임)</summary>
        private void PostListsState()
        {
            if (_demo) return;
            var tk = _data.LoadTaskCardList();
            var vg = _data.LoadViewerGroups();
            var f = _data.RefreshFlags;
            _panel.Post(new
            {
                type = "lists:state",
                tk = new { at = tk?.At ?? "", count = tk?.Cards.Count ?? 0, stale = f.TaskCards },
                vg = new { at = vg?.At ?? "", count = vg?.Groups.Count ?? 0, stale = f.ViewerGroups },
            });
        }

        private static object VGroupsDto(ViewerGroupList l) =>
            l == null ? null : new { type = "vgroups", state = "ok", at = l.At, groups = l.Groups.Select(g => new { id = g.Id, name = g.Name, tree = g.Tree }).ToList() };

        private object TkCacheDto(TaskCardList l) =>
            l == null ? null : new { at = l.At, cards = l.Cards, stale = _data.RefreshFlags.TaskCards };

        private void PostCertState()
        {
            var (saved, paused) = _data.CertState();
            _panel.Post(new { type = "cert:state", saved, paused, available = _sel.CertLogin != null });
        }

        /// <summary>
        /// 인증서 로그인 창이 떴다. 공문 창을 여는 중에 뜬 창에만 암호를 넣는다:
        /// 주인 창이 문서관리카드이고, 문서처리 창이 없고, 이 프로그램이 [문서처리]를 누르는 중이 아닐 때.
        /// (결재·서명 단계에서 뜨는 인증서 창은 사람이 넣는다)
        /// </summary>
        private void OnCertDialog(IntPtr dlg, IntPtr owner)
        {
            if (_demo || _sel.CertLogin == null) return;
            // 암호를 (자동이든 직접이든) 넣어 창이 닫히면 공문을 다시 읽는다 — 잠긴 동안 읽은 정보에는 제목이 없다
            WatchCertClosed(dlg, owner);
            string pw = _data.CertPasswordForUse();
            if (pw == null) { Log.Info("cert.not_set"); return; }
            if (_finishRunning) { Log.Info("cert.skip_finishing"); return; }
            RunSta("gh-cert", () =>
            {
                var wins = new WxsWindows(_sel);
                // 주인 창: 결재대기·접수대기 문서관리카드, 또는 기안한문서·접수한문서에서 연 문서관리카드 조회 창 (2026-12-07 사용자 지시)
                bool ownerIsCard = owner != IntPtr.Zero && (wins.FindPage(owner, _sel.DocCard) != null || IsInquireCard(wins, owner));
                bool processOpen = _sel.DocProcess != null && wins.FindDialog(_sel.DocProcess) != null;
                Log.Info("cert.owner", ownerIsCard, processOpen);
                if (!ownerIsCard || processOpen)
                {
                    _ui.BeginInvoke(new Action(() => _tray.Balloon("인증서 암호 창이 떴어요. 공문을 여는 창이 아니라서 직접 넣어 주세요.")));
                    return;
                }
                if (!CertLogin.IsCertWindow(_sel, wins, dlg, out var page)) return;
                var r = new CertLogin(_sel).Run(new WxsScreen(dlg, page), pw, 15000, 20000, _sel.Timeouts.PollMs);
                pw = null;
                _ui.BeginInvoke(new Action(() =>
                {
                    if (r.Outcome == CertLoginOutcome.Rejected)
                    {
                        _data.PauseCertPassword();
                        PostCertState();
                    }
                    if (r.Outcome != CertLoginOutcome.Done && r.Code != "cert.closed" && r.UserMessage != null)
                    {
                        _panel.Post(new { type = "error", message = r.UserMessage });
                        _tray.Balloon(r.UserMessage);
                    }
                }));
            });
        }

        /// <summary>이 창이 문서관리카드 조회 창(기안한문서·접수한문서에서 연 공문)인가</summary>
        private bool IsInquireCard(WxsWindows wins, IntPtr top)
        {
            foreach (var srv in wins.IeServers(top))
            {
                var page = Automation.Dom.IePage.FromServer(srv, _sel);
                if (page != null && _sel.DocCard.IsInquireUrl(page.Url)) return true;
            }
            return false;
        }

        /// <summary>
        /// 인증서 창이 닫히면(최대 10분) 그 주인 공문 창이 다 읽히고 제목이 보일 때까지 기다린 뒤 공문 정보를 다시 읽어 패널로 보낸다.
        /// 목록에서 [본인 접수]로 연 공문이면 이 다시 읽은 정보(제목)로 과제카드 추천이 이어진다.
        /// </summary>
        private void WatchCertClosed(IntPtr dlg, IntPtr owner)
        {
            if (owner == IntPtr.Zero) return;
            RunSta("gh-cert-after", () =>
            {
                Waiter.Until(() => !NativeUi.IsWindow(dlg) || !NativeUi.IsWindowVisible(dlg), 10 * 60 * 1000, 300);
                if (!NativeUi.IsWindow(owner)) return;
                var wins = new WxsWindows(_sel);
                var dc = _sel.DocCard;
                WxsScreen card = null;
                bool ready = Waiter.Until(() =>
                {
                    if (!NativeUi.IsWindow(owner)) return true;
                    card = wins.FindDocCards().FirstOrDefault(c => c.TopHwnd == owner);
                    return card != null && card.Page.IsComplete && !string.IsNullOrWhiteSpace(card.Page.Text(dc.Id("title")));
                }, 30000, 250);
                if (!ready || card == null || !NativeUi.IsWindow(owner)) { Log.Warn("cert.reread_timeout"); return; }
                bool mine = false;
                _ui.Invoke(new Action(() => mine = _active == owner && !_running));
                if (!mine) return;
                Log.Info("cert.reread");
                OnCardOpened(card, 0);
            });
        }

        // ── PC저장 → (사람이 저장) → 이어서 접수 ─────────────────────

        private volatile bool _saveSkip;
        private bool _saveRunning;

        /// <summary>
        /// 문서관리카드의 [PC저장](💾)을 눌러 저장 창을 띄우고, 사람이 저장을 마쳐 그 창들이 모두 닫힐 때까지 기다린다.
        /// 저장 창 안의 선택·폴더·알림은 누르지 않는다. 본인 접수 '저장 후 편철'에서 과제카드를 편철한 뒤에 부른다
        /// (업무담당자는 과제카드가 없으면 에듀파인이 PC저장 전에 과제카드선택 창을 먼저 띄워서 두 번 고르게 됐다. 2026-12-09 요청).
        /// </summary>
        private void OnSavePc(JObject m)
        {
            string cardId = (string)m["cardId"];
            if (_running || _tkRunning || _saveRunning || _finishRunning) return;
            if (_demo)
            {
                _ = Task.Delay(1500).ContinueWith(_ => _ui.BeginInvoke(new Action(() => _panel.Post(new { type = "savepc:result", cardId, state = "done", message = "PC저장을 마쳤어요. (시연)" }))));
                return;
            }
            IntPtr card = CardById(cardId);
            if (card == IntPtr.Zero) { _panel.Post(new { type = "savepc:result", cardId, state = "failed", message = "공문 창이 바뀌었어요. 공문을 다시 열어 주세요." }); return; }
            _saveRunning = true;
            _saveSkip = false;
            Log.Info("savepc.start");
            RunSta("gh-savepc", () =>
            {
                string state = "failed", message;
                try
                {
                    var wins = new WxsWindows(_sel);
                    var doc = wins.FindDocCards().FirstOrDefault(c => c.TopHwnd == card);
                    if (doc == null) throw new StopException(StopCode.WindowClosed, "공문 창을 찾지 못했어요.");
                    var before = new HashSet<IntPtr>(wins.TopWindows());
                    string token = doc.Page.PostCall(_sel.DocCard.Script("savePc"));
                    // 1) 저장 창이 뜰 때까지
                    bool opened = Waiter.Until(() => !doc.IsAlive || wins.TopWindows().Any(h => !before.Contains(h)) || doc.Page.PostResult(token) == false,
                        _sel.Timeouts.OpenLineDialogMs, 150);
                    if (!doc.IsAlive) throw new StopException(StopCode.WindowClosed, "공문 창이 닫혔어요.");
                    if (!opened || !wins.TopWindows().Any(h => !before.Contains(h)))
                        throw new StopException(StopCode.VerifyTimeout, "PC저장 창이 열리지 않았어요. 💾 버튼을 직접 눌러 주세요.");
                    _ui.BeginInvoke(new Action(() => _panel.Post(new { type = "savepc:result", cardId, state = "waiting", message = "PC저장 창에서 저장을 마쳐 주세요. 창이 모두 닫히면 공개 여부를 보여 드려요." })));
                    // 2) 사람이 저장을 마치고 새로 뜬 창(저장·폴더 고르기·알림)이 모두 닫힐 때까지. 1.5초 동안 조용해야 끝으로 본다
                    var quiet = System.Diagnostics.Stopwatch.StartNew();
                    bool finished = Waiter.Until(() =>
                    {
                        if (!doc.IsAlive || _saveSkip) return true;
                        if (wins.TopWindows().Any(h => !before.Contains(h))) { quiet.Restart(); return false; }
                        return quiet.ElapsedMilliseconds >= 1500;
                    }, 30 * 60 * 1000, 250);
                    if (!doc.IsAlive) throw new StopException(StopCode.WindowClosed, "공문 창이 닫혔어요.");
                    if (_saveSkip) { state = "skipped"; message = "저장을 기다리지 않고 넘어갔어요."; }
                    else if (!finished) throw new StopException(StopCode.VerifyTimeout, "PC저장 창이 30분 동안 닫히지 않아 멈췄어요.");
                    else { state = "done"; message = "PC저장 창이 닫혔어요."; }
                    Log.Info("savepc." + state);
                }
                catch (StopException ex) { message = ex.UserMessage; Log.Warn("savepc.stop", ex.Code); }
                catch (Exception) { message = "PC저장을 열지 못했어요. 💾 버튼을 직접 눌러 주세요."; Log.Error("savepc.unexpected"); }
                _ui.BeginInvoke(new Action(() => { _saveRunning = false; _panel.Post(new { type = "savepc:result", cardId, state, message }); }));
            });
        }

        private static void RunSta(string name, Action work)
        {
            var th = new Thread(() =>
            {
                try { work(); }
                catch (Exception) { Log.Error(name + ".unexpected"); }
            }) { IsBackground = true, Name = name };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        /// <summary>
        /// 과제카드 창이 떴다 (사람이 돋보기를 눌렀거나 [과제카드 추천받기]). 목록을 읽어 UI로 보낸다.
        /// 카드 이름·공문 제목은 메모리로만 넘기고 로그에 남기지 않는다.
        /// </summary>
        private void OnTaskCardOpened(IntPtr dlg, IntPtr owner)
        {
            if (_tkRunning || _running) return;   // 편철·지정 중에 연 창은 그 시나리오가 다룬다
            if (_saveRunning || _finishRunning) { Log.Info("tkcrd.ignored_busy"); return; }   // 저장·문서처리 중에 늦게 뜬 창은 목록으로 되돌리지 않음
            IntPtr card = owner != IntPtr.Zero && NativeUi.IsWindow(owner) ? owner : _active;
            if (card == IntPtr.Zero) return;
            _tkDlg = dlg;
            _tkCard = card;
            _tkBatch = false;
            _tkList = null;
            string cardId = CardId(card);
            _panel.Post(new { type = "tkcrd:reading", cardId });
            if (_panel.DockedTo != card) _panel.DockTo(card, makeRoom: true);
            else _panel.BringAboveCard();

            var dc = _sel.DocCard;
            RunSta("gh-tkcrd-read", () =>
            {
                var wins = new WxsWindows(_sel);
                var doc = wins.FindTaskCardOwner(card);
                var screen = TaskCardScenario.FindDialog(_sel, wins, card);
                if (screen != null && screen.TopHwnd != dlg) screen = null;
                string title = doc?.Page.Text(dc.Id("title")) ?? "";
                string dept = doc?.Page.Text(dc.Id("origDraftDept")) ?? "";
                string before = (doc == null ? null : doc.Page.Text(dc.TaskCardInfoId(doc.Page.Url))) ?? "";
                // 주인 창이 문서관리카드가 아님 = 결재대기 [일괄과제결재] 등 여러 공문을 한꺼번에 편철하는 창.
                // 그 창에 보이는 글자 줄을 읽어 UI가 고른 공문 제목을 찾는다 (메모리로만 넘김)
                bool batch = doc == null && owner != IntPtr.Zero && card == owner;
                List<string> lines = null;
                if (batch)
                {
                    try { lines = TaskCardScenario.ReadOwnerLines(_sel, wins, card); }
                    catch (Exception) { lines = null; }
                    Log.Info("tkcrd.batch_lines", lines?.Count ?? -1);
                }
                var rows = screen == null ? null : TaskCardScenario.ReadCards(_sel, screen, _sel.Timeouts.OpenDialogMs * 2, _sel.Timeouts.PollMs);
                Log.Info("tkcrd.read", rows?.Count ?? -1);
                _ui.BeginInvoke(new Action(() =>
                {
                    if (_tkDlg != dlg) return;
                    _tkBefore = before;
                    _tkBatch = batch;
                    if (rows == null)
                    {
                        _panel.Post(new { type = "tkcrd:failed", cardId, message = "과제카드 목록을 읽지 못했어요. 과제카드 창에서 직접 골라 주세요." });
                        return;
                    }
                    _tkList = new
                    {
                        type = "tkcrd:list", cardId, title, origDept = dept, current = before,
                        cards = rows.Select(r => new { id = r.Id, name = r.Name, period = r.Period }).ToList(),
                        batch, lines = batch ? (lines ?? new List<string>()) : null,
                    };
                    _panel.Post(_tkList);
                    // 다음 공문부터는 창을 열지 않고 이 목록으로 바로 추천한다
                    try
                    {
                        var saved = _data.SaveTaskCardList(rows.Select(r => new SavedTaskCard { Id = r.Id, Name = r.Name, Period = r.Period }));
                        if (saved != null) { _panel.Post(new { type = "tkcrd:cache", at = saved.At, cards = saved.Cards, stale = false }); PostListsState(); }
                    }
                    catch (Exception) { Log.Warn("tkcrd.cache_save_failed"); }
                }));
            });
        }

        private void OnTaskCardClosed(IntPtr h)
        {
            if (h != _tkDlg) return;
            IntPtr card = _tkCard;
            string before = _tkBefore ?? "";
            bool wasBatch = _tkBatch;
            _tkBatch = false;
            _tkDlg = IntPtr.Zero;
            _tkList = null;
            if (_tkRunning || h == _tkSelfClosed) return;   // 편철 시나리오가 닫은 창
            string cardId = CardId(card);
            _panel.Post(new { type = "tkcrd:closed", cardId });
            if (wasBatch) return;   // 일괄과제결재 창은 구조를 몰라 사람이 고른 카드를 읽지 않는다
            // 사람이 직접 골라 [확인]했으면 그 카드를 배운다 (문서관리카드의 과제카드 칸이 바뀌었는지)
            var dc = _sel.DocCard;
            RunSta("gh-tkcrd-after", () =>
            {
                string now = null;
                bool draft = false;
                var wins = new WxsWindows(_sel);
                Waiter.Until(() =>
                {
                    var doc = wins.FindTaskCardOwner(card);
                    if (doc == null) return true;
                    draft = dc.IsDraftUrl(doc.Page.Url);
                    now = doc.Page.Text(dc.TaskCardInfoId(doc.Page.Url));
                    return now != null && now != before;
                }, 2000, 150);
                if (string.IsNullOrWhiteSpace(now) || now == before) return;
                _ui.BeginInvoke(new Action(() => _panel.Post(new { type = "tkcrd:picked", cardId, text = now, draft })));
            });
        }

        /// <summary>[과제카드 추천받기]: 문서관리카드의 돋보기를 눌러 과제카드 창을 연다 (그다음은 창 감지 흐름).</summary>
        private void OnTaskCardOpen(JObject m)
        {
            string cardId = (string)m["cardId"];
            if (_demo) { _ = DemoTaskCardListAsync(cardId); return; }
            if (_running || _tkRunning) return;
            if (_tkDlg != IntPtr.Zero && NativeUi.IsWindow(_tkDlg))
            {
                if (_tkList != null) _panel.Post(_tkList);
                return;
            }
            IntPtr card = _active;
            if (card == IntPtr.Zero || cardId != CardId(card))
            {
                _panel.Post(new { type = "error", message = "공문 창이 바뀌었어요. 공문을 다시 열어 주세요." });
                return;
            }
            var dc = _sel.DocCard;
            RunSta("gh-tkcrd-open", () =>
            {
                // 과제카드 창이 이미 떠 있으면(결재경로를 바꾼 뒤 에듀파인이 스스로 띄운 창 등) 돋보기를 또 누르지 않고 그 창을 읽는다.
                // 모달이 떠 있는 동안 돋보기를 누르면 창이 닫힌 뒤에 하나 더 뜬다.
                var open = TaskCardScenario.FindDialog(_sel, new WxsWindows(_sel), card);
                if (open != null)
                {
                    Log.Info("tkcrd.open_adopt");
                    _ui.BeginInvoke(new Action(() => OnTaskCardOpened(open.TopHwnd, card)));
                    return;
                }
                var doc = new WxsWindows(_sel).FindDocCards().FirstOrDefault(c => c.TopHwnd == card);
                string problem = null;
                if (doc == null) problem = "공문 창을 찾지 못했어요.";
                else if (!doc.Page.Exists(dc.Id("chooseTaskCard"))) problem = "이 공문 창에는 과제카드 돋보기가 없어요. 접수한 뒤에 다시 눌러 주세요.";
                else
                {
                    // 공문 창을 막 연 뒤에는 에듀파인의 돋보기 함수가 창을 띄우지 않고 조용히 끝날 때가 있다.
                    // 클릭 스크립트가 '끝났는데' 창이 없을 때만 잠시 뒤 다시 누른다 (모달은 동기라, 창이 떠 있으면 끝나지 않음
                    // → 두 번 열지 않음). 알림창이 뜨면 누르지 않고 알린다.
                    var wins = new WxsWindows(_sel);
                    var guard = new AlertGuard(wins, _rules);
                    try
                    {
                        for (int attempt = 1; attempt <= 4 && problem == null; attempt++)
                        {
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            string token = doc.Page.PostClick(dc.Id("chooseTaskCard"));
                            Log.Info("tkcrd.open", attempt);
                            bool? ran = null;
                            bool opened = false;
                            // 창이 뜨거나, 클릭 스크립트가 (창 없이) 끝날 때까지 기다린다. 모달이 뜨면 스크립트는 창이 닫힐 때까지 끝나지 않는다.
                            Waiter.Until(() =>
                            {
                                if (!doc.IsAlive) { problem = "공문 창이 닫혔어요."; return true; }
                                if (TaskCardScenario.FindDialog(_sel, wins, card) != null) { opened = true; return true; }
                                if (guard.Current().Count > 0) { problem = "알림창이 떠서 과제카드 창을 열지 못했어요. 알림 내용을 확인해 주세요."; return true; }
                                ran = doc.Page.PostResult(token);
                                if (ran != null)
                                {
                                    // 끝났는데 창이 없음 → 창이 막 만들어지는 중일 수 있어 잠깐 더 본다
                                    // 느린 PC에서는 스크립트가 끝나고 몇 초 뒤에 창이 뜬다 (바로 다시 누르면 창이 두 개 뜸)
                                    if (Waiter.Until(() => TaskCardScenario.FindDialog(_sel, wins, card) != null || !doc.IsAlive, 6000, 100)) opened = TaskCardScenario.FindDialog(_sel, wins, card) != null;
                                    return true;
                                }
                                return false;
                            }, 12000, 100);
                            Log.Info(opened ? "tkcrd.open_shown" : ran == null ? "tkcrd.open_pending" : "tkcrd.open_silent", attempt, (int)sw.ElapsedMilliseconds, ran == false ? "err" : "");
                            if (opened || problem != null) break;
                            if (ran == null)
                            {
                                // 12초가 지나도 클릭이 처리되지 않음 → 겹쳐 누르지 않고 알린다 (나중에 창이 뜨면 창 감시가 이어받음)
                                problem = "에듀파인이 바빠서 과제카드 창이 아직 열리지 않았어요. 잠시 기다리거나 돋보기를 직접 눌러 주세요.";
                                break;
                            }
                            if (attempt == 4) problem = "과제카드 창이 열리지 않았어요. 공문이 다 열린 뒤 돋보기를 직접 눌러 주세요.";
                            else Waiter.Until(() => !doc.IsAlive, 1500, 100);   // 공문이 마저 읽히도록 잠깐 기다림
                        }
                    }
                    catch (Exception) { problem = "과제카드 창을 열지 못했어요. 돋보기를 직접 눌러 주세요."; }
                }
                if (problem != null) _ui.BeginInvoke(new Action(() => _panel.Post(new { type = "tkcrd:failed", cardId, message = problem })));
            });
        }

        /// <summary>[이 과제카드로 편철]: 과제카드 창에서 그 카드를 골라 [확인]까지 하고, 문서관리카드에 들어갔는지 확인한다.</summary>
        private void OnTaskCardApply(JObject m)
        {
            string cardId = (string)m["cardId"];
            string id = ((string)m["id"] ?? "").Trim();
            string name = ((string)m["name"] ?? "").Trim();
            var record = m["record"]?.ToObject<TaskCardRecord>();
            if (_running || _tkRunning || _saveRunning || _finishRunning || id.Length == 0 || name.Length == 0) return;
            if (_demo) { _ = DemoTaskCardApplyAsync(cardId, name, record); return; }

            IntPtr card = _tkDlg != IntPtr.Zero && CardId(_tkCard) == cardId ? _tkCard
                        : _active != IntPtr.Zero && CardId(_active) == cardId ? _active : IntPtr.Zero;
            if (card == IntPtr.Zero || !NativeUi.IsWindow(card))
            {
                _panel.Post(new { type = "tkcrd:stopped", cardId, message = "공문 창이 바뀌었어요. 공문을 다시 열어 주세요." });
                return;
            }
            bool batch = _tkBatch && card == _tkCard;
            var records = (m["records"] as JArray)?.ToObject<List<TaskCardRecord>>();
            _tkRunning = true;
            _tkSelfClosed = _tkDlg;
            Log.Info("tkcrd.apply_start", batch ? "batch" : "");
            RunSta("gh-tkcrd", () =>
            {
                try
                {
                    var wins = new WxsWindows(_sel);
                    var doc = batch ? null : wins.FindTaskCardOwner(card);
                    if (doc == null && !batch) throw new StopException(StopCode.WindowClosed, "공문 창을 찾지 못해서 멈췄어요.");
                    var sc = new TaskCardScenario(_sel, wins, new AlertGuard(wins, _rules));
                    sc.Progress += e => _ui.BeginInvoke(new Action(() => _panel.Post(new
                    {
                        type = "tkcrd:step", cardId,
                        step = new { index = e.Index, total = e.Total, label = e.Step.Label, state = e.State.ToString().ToLowerInvariant() },
                    })));
                    var r = batch ? sc.RunBatch(card, id, name) : sc.Run(doc, id, name);
                    _ui.BeginInvoke(new Action(() =>
                    {
                        _tkRunning = false;
                        try
                        {
                            // 일괄과제결재: 함께 넣은 공문마다 기록 (다음에 비슷한 공문이 하나만 와도 추천되게)
                            var learn = records != null && records.Count > 0 ? records : (record != null ? new List<TaskCardRecord> { record } : new List<TaskCardRecord>());
                            foreach (var rec in learn.Where(x => x != null && x.Words != null && x.Words.Count > 0).Take(50))
                            {
                                rec.CardId = id; rec.Name = name; _data.AddTaskCard(rec);
                            }
                            _panel.Post(new { type = "tkcrd:history", records = _data.TaskCards });
                        }
                        catch (Exception) { Log.Warn("tkcrd.history_save_failed"); }
                        _panel.Post(new { type = "tkcrd:done", cardId, name, ms = r.ElapsedMs, draft = r.Draft, batch = r.Batch });
                    }));
                }
                catch (StopException ex)
                {
                    _ui.BeginInvoke(new Action(() => { _tkRunning = false; _panel.Post(new { type = "tkcrd:stopped", cardId, message = ex.UserMessage }); }));
                }
                catch (Exception)
                {
                    Log.Error("tkcrd.unexpected");
                    _ui.BeginInvoke(new Action(() => { _tkRunning = false; _panel.Post(new { type = "tkcrd:stopped", cardId, message = "예상하지 못한 오류로 멈췄어요. 과제카드 창을 확인해 주세요." }); }));
                }
            });
        }

        // ── 마무리: 공개 여부 보여 주기 → [문서처리] ────────────────

        private IntPtr CardById(string cardId) =>
            _active != IntPtr.Zero && CardId(_active) == cardId ? _active
            : _tkCard != IntPtr.Zero && CardId(_tkCard) == cardId ? _tkCard : IntPtr.Zero;

        /// <summary>대국민공개여부·공개제한근거·사유를 읽어 UI로 (사람이 확인하고 [문서처리]를 누르게)</summary>
        private void OnFinishRead(JObject m)
        {
            string cardId = (string)m["cardId"];
            if (_demo)
            {
                _panel.Post(new { type = "finish:info", cardId, kind = "비공개", basis = new[] { "6호" }, reason = "감사·입찰계약·인사관리 등 내부검토/의사결정", canProcess = true });
                return;
            }
            IntPtr card = CardById(cardId);
            if (card == IntPtr.Zero) { _panel.Post(new { type = "finish:info", cardId, kind = (string)null, problem = "공문 창을 찾지 못했어요." }); return; }
            var dc = _sel.DocCard;
            RunSta("gh-finish-read", () =>
            {
                var doc = new WxsWindows(_sel).FindDocCards().FirstOrDefault(c => c.TopHwnd == card);
                DisclosureInfo d = null;
                bool can = false;
                if (doc != null)
                {
                    try { d = new DocCardReader(_sel).ReadDisclosure(doc.Page); } catch (Exception) { Log.Warn("finish.read_failed"); }
                    can = dc.HasElement("processDoc") && doc.Page.Exists(dc.Id("processDoc")) && !dc.IsReceiptUrl(doc.Page.Url);
                }
                _ui.BeginInvoke(new Action(() => _panel.Post(new
                {
                    type = "finish:info", cardId,
                    kind = d?.Kind, basis = d?.Basis ?? new List<string>(), reason = d?.Reason ?? "",
                    canProcess = can,
                    problem = doc == null ? "공문 창을 찾지 못했어요." : d == null ? "공개 여부를 읽지 못했어요. 문서관리카드에서 직접 확인해 주세요." : null,
                })));
            });
        }

        /// <summary>
        /// [문서처리]를 누르고(비동기 클릭) 무엇이 뜨는지만 지켜본다. 뜬 창·알림창은 누르지 않는다
        /// (최종 결재 확인 창은 사람이 누름). 결재올림(sanctndoc)은 금지 목록이라 여기서 누를 수 없다.
        /// </summary>
        private void OnFinishProcess(JObject m)
        {
            string cardId = (string)m["cardId"];
            if (_running || _tkRunning || _saveRunning || _finishRunning) return;
            if (_demo)
            {
                _panel.Post(new { type = "finish:result", cardId, state = "done", message = "문서처리를 마쳤어요. (시연)" });
                return;
            }
            IntPtr card = CardById(cardId);
            if (card == IntPtr.Zero) { _panel.Post(new { type = "finish:result", cardId, state = "failed", message = "공문 창이 바뀌었어요. 공문을 다시 열어 주세요." }); return; }
            var dc = _sel.DocCard;
            // 사용자가 패널에서 본 공개 여부 (마지막 [확인] 전에 그대로인지 다시 확인)
            string expectKind = (string)m["kind"];
            var expectBasis = (m["basis"] as JArray ?? new JArray()).Select(x => (string)x).ToList();
            Log.Info("finish.process");
            _finishRunning = true;
            RunSta("gh-finish", () =>
            {
                string state, message;
                try
                {
                    var wins = new WxsWindows(_sel);
                    var doc = wins.FindDocCards().FirstOrDefault(c => c.TopHwnd == card);
                    if (doc == null) throw new StopException(StopCode.WindowClosed, "공문 창을 찾지 못했어요.");
                    if (dc.IsReceiptUrl(doc.Page.Url) || !doc.Page.Exists(dc.Id("processDoc")))
                        throw new StopException(StopCode.PreconditionFailed, "이 공문 창에는 [문서처리] 버튼이 없어요.");
                    var before = new HashSet<IntPtr>(wins.TopWindows());
                    var guard = new AlertGuard(wins, _rules);
                    doc.Page.PostClick(dc.Id("processDoc"));

                    state = null; message = null;
                    string st = null, msg = null;
                    Waiter.Until(() =>
                    {
                        if (!doc.IsAlive) { st = "closed"; msg = "문서처리를 마쳐서 공문 창이 닫혔어요."; return true; }
                        var alert = guard.Current().FirstOrDefault();
                        if (alert != null)
                        {
                            st = "alert";
                            msg = "알림창이 떴어요: " + AlertRules.Normalize(alert.Text) + " — 내용을 확인하고 직접 눌러 주세요.";
                            return true;
                        }
                        var fresh = wins.TopWindows().FirstOrDefault(h => !before.Contains(h));
                        if (fresh != IntPtr.Zero)
                        {
                            st = "window";
                            msg = "문서처리 창이 떴어요. 내용을 확인하고 마지막 [확인]은 직접 눌러 주세요.";
                            return true;
                        }
                        return false;
                    }, 10000, 150);
                    state = st ?? "none";
                    message = msg ?? "[문서처리]를 눌렀는데 화면 변화가 없어요. 문서관리카드를 확인해 주세요.";
                    Log.Info("finish.result_" + state);

                    // 문서처리 창이면 마지막 [확인]까지 (사용자 지시, 사전조건을 모두 확인한 뒤에만)
                    if (state == "window" && _sel.DocProcess != null)
                    {
                        _ui.BeginInvoke(new Action(() => _panel.Post(new { type = "finish:result", cardId, state = "confirming", message = "문서처리 창의 [확인]을 누르는 중이에요…" })));
                        try
                        {
                            bool cardClosed = new DocProcessConfirm(_sel, wins, guard).Run(doc, expectKind, expectBasis);
                            state = "done";
                            message = cardClosed ? "문서처리를 마쳤어요." : "문서처리 [확인]까지 눌렀어요. 공문 창을 확인해 주세요.";
                        }
                        catch (StopException ex)
                        {
                            state = "failed";
                            message = ex.UserMessage + (ex.Detail != null ? " (" + ex.Detail + ")" : "");
                        }
                    }
                }
                catch (StopException ex) { state = "failed"; message = ex.UserMessage; }
                catch (Exception) { Log.Error("finish.unexpected"); state = "failed"; message = "[문서처리]를 누르지 못했어요. 직접 눌러 주세요."; }
                _ui.BeginInvoke(new Action(() => { _finishRunning = false; _panel.Post(new { type = "finish:result", cardId, state, message }); }));
            });
        }

        private async Task DemoTaskCardListAsync(string cardId)
        {
            _panel.Post(new { type = "tkcrd:reading", cardId });
            await Task.Delay(500);
            _tkList = new { type = "tkcrd:list", cardId, title = Demo.DocTitle(), origDept = "", current = "", cards = Demo.TaskCards() };
            _panel.Post(_tkList);
        }

        private async Task DemoTaskCardApplyAsync(string cardId, string name, TaskCardRecord record)
        {
            _tkRunning = true;
            var labels = new[] { "과제카드 창 여는 중", "과제카드 목록 읽는 중", "과제카드 고르는 중", "과제카드 편철" };
            for (int i = 0; i < labels.Length; i++)
            {
                _panel.Post(new { type = "tkcrd:step", cardId, step = new { index = i, total = labels.Length, label = labels[i], state = "running" } });
                await Task.Delay(300);
                _panel.Post(new { type = "tkcrd:step", cardId, step = new { index = i, total = labels.Length, label = labels[i], state = "done" } });
            }
            _tkRunning = false;
            _tkList = null;
            if (record != null) { record.Name = name; _data.AddTaskCard(record); }
            _panel.Post(new { type = "tkcrd:history", records = _data.TaskCards });
            _panel.Post(new { type = "tkcrd:done", cardId, name, ms = 1200 });
        }

        // ── 시연 모드 ───────────────────────────────────────────

        private async Task DemoOpenCardAsync()
        {
            _activeCardId = "DEMO";
            _active = IntPtr.Zero;
            _panel.Post(new { type = "doc:reading", cardId = _activeCardId });
            await Task.Delay(700);
            _activeDoc = Demo.Doc();
            _activeBody = null;
            _panel.Post(new { type = "doc", cardId = _activeCardId, info = _activeDoc });
            _bodyBusy = true;
            _panel.Post(new { type = "doc:body", cardId = _activeCardId, state = "reading" });
            await Task.Delay(900);
            _bodyBusy = false;
            _activeBody = new { type = "doc:body", cardId = _activeCardId, state = "ok", text = Demo.Body(), message = (string)null };
            _panel.Post(_activeBody);
        }

        private async Task DemoAssignAsync(ApprovalLinePlan plan, HistoryRecord record)
        {
            var labels = new List<string> { "결재경로설정 창 여는 중", "결재경로설정 창 확인" };
            for (int i = 0; i < plan.People.Count; i++)
                labels.AddRange(new[] { $"{i + 1}번째 사람 찾는 중", $"{i + 1}번째 사람 선택", $"{i + 1}번째 사람 결재선에 추가" });
            labels.Add("업무역할 지정");
            labels.Add("결재 순서 확인");
            if (!plan.StopBeforeConfirm) labels.Add("결재경로 확정");

            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < labels.Count; i++)
            {
                _panel.Post(new { type = "assign:step", step = new { index = i, total = labels.Count, label = labels[i], state = "running" } });
                await Task.Delay(280);
                _panel.Post(new { type = "assign:step", step = new { index = i, total = labels.Count, label = labels[i], state = "done" } });
            }
            Finished(!plan.StopBeforeConfirm, plan.StopBeforeConfirm, new List<string>(), sw.ElapsedMilliseconds, record);
            await Task.Delay(2500);
            _activeCardId = null;
            _activeDoc = null;
            await DemoOpenCardAsync();
        }

        /// <summary>시연: 목록에서 지정 (공문 여는 중 → 결재경로 지정 흉내)</summary>
        private async Task DemoListAssignAsync(ApprovalLinePlan plan, HistoryRecord record)
        {
            await Task.Delay(600);
            OpenStep("done");
            var labels = new List<string> { "결재경로설정 창 여는 중", "결재경로설정 창 확인" };
            for (int i = 0; i < plan.People.Count; i++)
                labels.AddRange(new[] { $"{i + 1}번째 사람 찾는 중", $"{i + 1}번째 사람 결재선에 추가" });
            labels.Add("결재 순서 확인");
            if (!plan.StopBeforeConfirm) labels.Add("결재경로 확정");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < labels.Count; i++)
            {
                _panel.Post(new { type = "assign:step", step = new { index = i + 1, total = labels.Count + 1, label = labels[i], state = "running" } });
                await Task.Delay(220);
                _panel.Post(new { type = "assign:step", step = new { index = i + 1, total = labels.Count + 1, label = labels[i], state = "done" } });
            }
            Finished(!plan.StopBeforeConfirm, plan.StopBeforeConfirm, new List<string>(), sw.ElapsedMilliseconds, record);
        }

        // ── 업무분장표 불러오기 ─────────────────────────────────

        /// <summary>
        /// 학습 범위: 설정에서 고른 종류(학교 또는 교육청 부서)의 업무분장표 파일만 읽는다.
        /// 읽은 내용은 UI 미리보기로만 보내고, 사용자가 [저장]해야 암호화 저장소에 들어간다.
        /// </summary>
        private void ImportRoster()
        {
            var kind = _data.Settings.Kind;
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = kind == RosterKind.Office ? "부서 업무분장표 불러오기" : "학교 업무분장표 불러오기",
                Filter = "업무분장표 (*.xlsx;*.hwp;*.hwpx;*.pdf;*.csv)|*.xlsx;*.hwp;*.hwpx;*.pdf;*.csv|한글 (*.hwp;*.hwpx)|*.hwp;*.hwpx|엑셀 (*.xlsx)|*.xlsx|PDF (*.pdf)|*.pdf|CSV (*.csv)|*.csv",
                CheckFileExists = true,
                Multiselect = false,
            };
            if (dlg.ShowDialog(_panel) != true) return;
            string path = dlg.FileName;
            Task.Run(() =>
            {
                ImportResult r;
                try { r = RosterImporter.Import(path, kind); }
                catch (Exception) { Log.Warn("app.import_failed"); r = new ImportResult { Problem = "파일을 읽지 못했어요. 표 모양을 확인해 주세요." }; }
                Log.Info("app.import", r.Rows.Count, r.Problem == null);
                _ui.BeginInvoke(new Action(() => _panel.Post(new
                {
                    type = "staff:imported",
                    rows = r.Rows,
                    problem = r.Problem,
                    fileName = Path.GetFileName(path),
                    kind = kind == RosterKind.Office ? "office" : "school",
                })));
            });
        }

        // ── 문서등록대장 불러오기 ───────────────────────────────

        private const long MaxRegisterBytes = 30L * 1024 * 1024;

        /// <summary>
        /// 사용자가 고른 문서등록대장(CSV) 글을 UI로 넘긴다. UI가 제목 낱말·보낸 곳·결재권자만 뽑아
        /// 미리보기를 보여 주고, 사용자가 [배우기]를 눌러야 기록(history:import)으로 저장한다.
        /// 대장 글 자체는 저장하지 않고 로그에도 남기지 않는다.
        /// </summary>
        private void OpenRegister()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "문서등록대장(접수) 불러오기",
                Filter = "문서등록대장 CSV (*.csv)|*.csv|모든 파일 (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false,
                InitialDirectory = DownloadsDir(),
            };
            if (dlg.ShowDialog(_panel) != true) return;
            string path = dlg.FileName;
            Task.Run(() =>
            {
                string text = null, problem = null;
                try
                {
                    var info = new FileInfo(path);
                    if (info.Length > MaxRegisterBytes) problem = "파일이 너무 커요. 1년치씩 나눠서 내려받아 주세요.";
                    else text = DecodeText(File.ReadAllBytes(path));
                }
                catch (Exception) { problem = "파일을 읽지 못했어요. 엑셀에서 열려 있으면 닫고 다시 시도해 주세요."; }
                Log.Info("app.register_read", text?.Length ?? -1);
                _ui.BeginInvoke(new Action(() => _panel.Post(new
                {
                    type = "register:loaded",
                    fileName = Path.GetFileName(path),
                    text,
                    problem,
                })));
            });
        }

        /// <summary>UTF-8(BOM 포함)이면 그대로, 아니면 한국어 코드페이지(CP949, 에듀파인 CSV 기본)로 읽는다.</summary>
        internal static string DecodeText(byte[] bytes)
        {
            try
            {
                return new System.Text.UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿');
            }
            catch (System.Text.DecoderFallbackException)
            {
                return System.Text.Encoding.GetEncoding(949).GetString(bytes);
            }
        }

        // ── 첨부 명단 읽기 (사용자 승인 후) ─────────────────────

        private const int MaxAttachCells = 30000;

        /// <summary>
        /// UI에서 사용자가 승인한 첨부만 읽는다. 자동으로 꺼낼 수 없으면(첨부 칸 점검 전)
        /// 사용자가 저장해 둔 파일을 직접 고르게 한다. 표 글자는 메모리로만 UI에 넘기고 저장하지 않는다.
        /// </summary>
        private void OpenAttachments(JObject m)
        {
            string cardId = (string)m["cardId"];
            var names = (m["names"] as JArray ?? new JArray()).Select(x => (string)x).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            if (cardId == null || cardId != _activeCardId || names.Count == 0) return;
            Log.Info("app.attach_approved", names.Count);

            if (_demo)
            {
                foreach (var n in names)
                    _panel.Post(new { type = "attach:result", cardId, name = n, ok = true, tables = Demo.AttachTables(), problem = (string)null });
                return;
            }

            // 문서관리카드 첨부 칸에서 그 파일만 체크하고 [파일읽기]로 연 뒤, 열린 파일을 읽는다 (2026-12-08 사용자 지시)
            IntPtr hwnd = _active;
            if (_tkRunning || _saveRunning || _finishRunning || hwnd == IntPtr.Zero) { PickAttachments(cardId, names); return; }
            RunSta("gh-attach", () =>
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "GongmunHelper", "attach");
                foreach (var name in names)
                {
                    string problem = null, copy = null;
                    List<List<string[]>> tables = null;
                    try
                    {
                        var wins = new WxsWindows(_sel);
                        var card = wins.FindDocCards().FirstOrDefault(c => c.TopHwnd == hwnd);
                        if (card == null) throw new StopException(StopCode.WindowClosed, "공문 창을 찾지 못했어요.");
                        var since = DateTime.UtcNow;
                        new AttachmentOpener(_sel).CheckAndOpen(card, name);
                        Log.Info("attach.opened");
                        string path = AttachmentOpener.WaitForFile(name, since, 45000, () => !card.IsAlive || cardId != _activeCardId);
                        if (path == null) throw new StopException(StopCode.VerifyTimeout, "첨부를 열었지만 파일을 찾지 못해 내용은 읽지 못했어요.");
                        copy = AttachmentOpener.CopyForRead(path, tempDir);
                        if (copy == null) throw new StopException(StopCode.VerifyTimeout, "첨부를 열었지만 파일을 읽을 수 없었어요.");
                        tables = RosterImporter.ReadTables(copy, out problem);
                        Log.Info("app.attach_read", tables?.Count ?? -1);
                    }
                    catch (StopException ex) { problem = ex.UserMessage; Log.Warn("attach.stop", ex.Code); }
                    catch (Exception) { problem = "첨부를 열지 못했어요."; Log.Error("attach.unexpected"); }
                    finally { if (copy != null) { try { File.Delete(copy); } catch { } } }
                    object payload = tables == null ? null : Trim(tables);
                    string pr = tables == null && problem == null ? "첨부 내용을 읽지 못했어요." : problem;
                    _ui.BeginInvoke(new Action(() =>
                    {
                        if (cardId != _activeCardId) return;
                        // 못 읽으면 저장해 둔 파일을 직접 고를 수 있게 (pick)
                        _panel.Post(new { type = "attach:result", cardId, name, ok = tables != null, tables = payload, problem = pr, pick = tables == null });
                    }));
                }
            });
        }

        /// <summary>저장해 둔 첨부 파일을 직접 고르게 한다 (자동으로 열어 읽지 못했을 때)</summary>
        private void PickAttachments(string cardId, List<string> names)
        {
            if (cardId == null || cardId != _activeCardId || names.Count == 0) return;
            var paths = new List<KeyValuePair<string, string>>();   // (보여 줄 이름, 경로)
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "승인한 첨부 파일 고르기 (저장해 둔 파일)",
                Filter = "명단 파일 (*.xlsx;*.hwp;*.hwpx;*.csv)|*.xlsx;*.hwp;*.hwpx;*.csv|모든 파일 (*.*)|*.*",
                Multiselect = true,
                CheckFileExists = true,
                FileName = names.Count == 1 ? names[0] : "",
                InitialDirectory = DownloadsDir(),
            };
            if (dlg.ShowDialog(_panel) != true)
            {
                _panel.Post(new { type = "attach:result", cardId, name = "", ok = false, problem = "파일을 고르지 않아서 첨부 내용은 보지 않았어요.", cancelled = true });
                return;
            }
            foreach (var p in dlg.FileNames) paths.Add(new KeyValuePair<string, string>(Path.GetFileName(p), p));

            Task.Run(() =>
            {
                foreach (var kv in paths)
                {
                    var tables = RosterImporter.ReadTables(kv.Value, out string problem);
                    object payload = tables == null ? null : Trim(tables);
                    Log.Info("app.attach_read", tables?.Count ?? -1);
                    _ui.BeginInvoke(new Action(() =>
                    {
                        if (cardId != _activeCardId) return;
                        _panel.Post(new { type = "attach:result", cardId, name = kv.Key, ok = tables != null, tables = payload, problem });
                    }));
                }
            });
        }

        /// <summary>너무 큰 표는 잘라서 넘긴다 (칸 3만 개, 칸당 200자).</summary>
        private static List<List<string[]>> Trim(List<List<string[]>> tables)
        {
            int cells = 0;
            var outp = new List<List<string[]>>();
            foreach (var t in tables)
            {
                var rows = new List<string[]>();
                foreach (var r in t)
                {
                    if (cells >= MaxAttachCells) break;
                    var row = r.Take(40).Select(c => c == null ? "" : c.Length > 200 ? c.Substring(0, 200) : c).ToArray();
                    cells += row.Length;
                    rows.Add(row);
                }
                outp.Add(rows);
                if (cells >= MaxAttachCells) break;
            }
            return outp;
        }

        private static string DownloadsDir()
        {
            string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            return Directory.Exists(d) ? d : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        private static JToken LoadDeptDict(string path)
        {
            try { return File.Exists(path) ? JToken.Parse(File.ReadAllText(path)) : null; }
            catch (Exception) { Log.Warn("app.dept_dict_bad"); return null; }
        }

        // ── 도우미 ─────────────────────────────────────────────

        private static string CardId(IntPtr h) => h.ToInt64().ToString("X");

        /// <summary>기안 문서인가 (결재선의 처리방법으로 판단, 낱말은 selectors.json)</summary>
        private bool Drafted(DocInfo d) =>
            DocCardReader.IsDrafted(d.LineMethods, _sel.DocCard.OptionOr("lineMethodDraft", "기안"), _sel.DocCard.OptionOr("lineMethodReceipt", "접수"));

        private static object DocDto(DocInfo d, bool receipt, bool drafted) => new
        {
            receipt,
            draft = drafted,
            title = d.Title ?? "",
            origDept = d.OrigDraftDept ?? "",
            senderInst = d.SenderInstitution ?? "",
            attachments = d.Attachments,
            apprLines = d.ApprLineRows,
            missing = d.Missing,
            readMs = d.ElapsedMs,
        };

        public void Dispose()
        {
            try { _watcher?.Dispose(); } catch { }
            _webTimer?.Stop();
            _openTimer?.Stop();
            _updTimer?.Stop();
            if (_fgHook != IntPtr.Zero) NativeUi.UnhookWinEvent(_fgHook);
            try { _panel?.SetHotkey(false); } catch { }
            _tray?.Dispose();
            if (_panel != null) { _panel.AllowClose = true; _panel.Close(); }
        }
    }
}
