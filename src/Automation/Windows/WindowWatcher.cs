using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Dom;
using GongmunHelper.Automation.Logging;
using GongmunHelper.Automation.Native;
using GongmunHelper.Automation.Steps;

namespace GongmunHelper.Automation.Windows
{
    /// <summary>
    /// 문서관리카드 창이 뜨고 닫히는 것을 폴링 없이 감지한다 (SetWinEventHook, 프로세스 밖 훅).
    /// 훅 스레드는 메시지만 돌리고, 판별(COM 접근)은 별도 STA 작업 스레드에서 한다.
    /// </summary>
    public sealed class WindowWatcher : IDisposable
    {
        private readonly Selectors _sel;
        private readonly WxsWindows _wins;
        private readonly BlockingCollection<KeyValuePair<uint, IntPtr>> _queue = new BlockingCollection<KeyValuePair<uint, IntPtr>>();
        private readonly Dictionary<uint, bool> _pidIsWxs = new Dictionary<uint, bool>();
        private readonly HashSet<IntPtr> _cards = new HashSet<IntPtr>();
        private Thread _hookThread, _workThread;
        private uint _hookThreadId;
        private Win32.WinEventDelegate _proc;   // GC 방지용 참조
        private volatile bool _stopping;

        /// <summary>새 문서관리카드가 준비됨 (문서 로딩 완료). 작업 스레드(STA)에서 호출된다.</summary>
        public event Action<WxsScreen, long> DocCardOpened;
        /// <summary>문서관리카드 창이 닫힘.</summary>
        public event Action<IntPtr> DocCardClosed;
        /// <summary>문서관리카드 창이 움직이거나 크기가 바뀜 (패널 따라붙기용).</summary>
        public event Action<IntPtr> DocCardMoved;
        /// <summary>과제카드선택 창이 뜸 (창 핸들, 주인 창 핸들). 작업 스레드에서 호출된다.</summary>
        public event Action<IntPtr, IntPtr> TaskCardOpened;
        /// <summary>과제카드선택 창이 닫힘.</summary>
        public event Action<IntPtr> TaskCardClosed;

        private readonly HashSet<IntPtr> _taskDialogs = new HashSet<IntPtr>();
        /// <summary>지금 살펴보는 중인 새 창 (같은 창을 두 번 살펴보지 않게)</summary>
        private readonly HashSet<IntPtr> _inspecting = new HashSet<IntPtr>();

        /// <summary>인증서 로그인 창이 뜸 (창 핸들, 주인 창 핸들). 작업 스레드에서 호출된다. 한 창에 한 번만.</summary>
        public event Action<IntPtr, IntPtr> CertDialogOpened;
        private readonly HashSet<IntPtr> _certDialogs = new HashSet<IntPtr>();

        public WindowWatcher(Selectors sel)
        {
            _sel = sel;
            _wins = new WxsWindows(sel);
        }

        public void Start()
        {
            _workThread = new Thread(WorkLoop) { IsBackground = true, Name = "gh-watch-work" };
            _workThread.SetApartmentState(ApartmentState.STA);
            _workThread.Start();

            _hookThread = new Thread(HookLoop) { IsBackground = true, Name = "gh-watch-hook" };
            _hookThread.SetApartmentState(ApartmentState.STA);
            _hookThread.Start();

            _queue.Add(new KeyValuePair<uint, IntPtr>(0, IntPtr.Zero)); // 0 = 처음 훑기
        }

        private void HookLoop()
        {
            _hookThreadId = Win32.GetCurrentThreadId();
            _proc = OnWinEvent;
            IntPtr h1 = Win32.SetWinEventHook(Win32.EVENT_OBJECT_DESTROY, Win32.EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, 0, 0,
                Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);
            IntPtr h2 = Win32.SetWinEventHook(Win32.EVENT_OBJECT_LOCATIONCHANGE, Win32.EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _proc, 0, 0,
                Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);
            if (h1 == IntPtr.Zero) Log.Error("watch.hook_failed");
            Log.Info("watch.started");
            while (Win32.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                Win32.TranslateMessage(ref msg);
                Win32.DispatchMessage(ref msg);
            }
            if (h1 != IntPtr.Zero) Win32.UnhookWinEvent(h1);
            if (h2 != IntPtr.Zero) Win32.UnhookWinEvent(h2);
        }

        private void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (idObject != Win32.OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
            if (ev == Win32.EVENT_OBJECT_DESTROY)
            {
                lock (_cards) { if (!_cards.Contains(hwnd) && !_taskDialogs.Contains(hwnd)) return; }
                _queue.Add(new KeyValuePair<uint, IntPtr>(ev, hwnd));
                return;
            }
            if (ev == Win32.EVENT_OBJECT_LOCATIONCHANGE)
            {
                bool known;
                lock (_cards) known = _cards.Contains(hwnd);
                if (known) DocCardMoved?.Invoke(hwnd);
                return;
            }
            if (ev != Win32.EVENT_OBJECT_SHOW) return;
            if (Win32.GetAncestor(hwnd, Win32.GA_ROOT) != hwnd) return;   // 최상위 창만
            if (!IsWxsPid(Win32.ProcessIdOf(hwnd))) return;
            _queue.Add(new KeyValuePair<uint, IntPtr>(ev, hwnd));
        }

        /// <summary>WXSClient의 창인가 (공문 창과 그 창이 띄운 과제카드·문서처리 창 등)</summary>
        public bool IsWxsWindow(IntPtr h) => h != IntPtr.Zero && IsWxsPid(Win32.ProcessIdOf(h));

        private bool IsWxsPid(uint pid)
        {
            lock (_pidIsWxs)
            {
                if (_pidIsWxs.TryGetValue(pid, out bool b)) return b;
                try
                {
                    using (var p = Process.GetProcessById((int)pid))
                        b = string.Equals(p.ProcessName, _sel.Process, StringComparison.OrdinalIgnoreCase);
                }
                catch { b = false; }
                if (_pidIsWxs.Count > 500) _pidIsWxs.Clear();
                _pidIsWxs[pid] = b;
                return b;
            }
        }

        private void WorkLoop()
        {
            foreach (var item in _queue.GetConsumingEnumerable())
            {
                if (_stopping) break;
                try
                {
                    if (item.Key == 0)
                    {
                        foreach (var c in _wins.FindDocCards()) Announce(c, 0);
                        // 프로그램을 켤 때 이미 열려 있던 과제카드 창
                        var tc = _sel.TaskCard;
                        if (tc != null)
                            foreach (var top in _wins.TopWindows())
                                if (Win32.ClassOf(top) == tc.WindowClass) Inspect(top);
                    }
                    else if (item.Key == Win32.EVENT_OBJECT_DESTROY)
                    {
                        bool removed, dlgRemoved;
                        lock (_cards) { removed = _cards.Remove(item.Value); dlgRemoved = _taskDialogs.Remove(item.Value); }
                        if (removed) { Log.Info("watch.card_closed"); DocCardClosed?.Invoke(item.Value); }
                        if (dlgRemoved) { Log.Info("watch.taskcard_closed"); TaskCardClosed?.Invoke(item.Value); }
                    }
                    else
                    {
                        // 새 창마다 따로 살펴본다: 느린 PC에서 한 창(공문이 덜 열림)을 기다리는 동안
                        // 다른 창(과제카드·인증서 등) 알림이 줄 서서 늦어지지 않게
                        IntPtr top = item.Value;
                        lock (_inspecting) { if (!_inspecting.Add(top)) continue; }
                        var th = new Thread(() =>
                        {
                            try { Inspect(top); }
                            catch (Exception) { Log.Warn("watch.inspect_error"); }
                            finally { lock (_inspecting) _inspecting.Remove(top); }
                        }) { IsBackground = true, Name = "gh-watch-inspect" };
                        th.SetApartmentState(ApartmentState.STA);
                        th.Start();
                    }
                }
                catch (Exception) { Log.Warn("watch.inspect_error"); }
            }
        }

        private void Inspect(IntPtr top)
        {
            lock (_cards) { if (_cards.Contains(top) || _taskDialogs.Contains(top) || _certDialogs.Contains(top)) return; }
            var sw = Stopwatch.StartNew();
            WxsScreen found = null;
            var tc = _sel.TaskCard;
            bool maybeTask = tc != null && Win32.ClassOf(top) == tc.WindowClass;

            // 인증서 로그인 창: 주소가 잡히면 바로 알린다 (다 읽히기를 기다리는 것은 받는 쪽에서)
            var cl = _sel.CertLogin;
            if (cl != null && Win32.ClassOf(top) == cl.WindowClass)
            {
                bool isCert = false;
                Waiter.Until(() =>
                {
                    if (!Win32.IsWindow(top)) return true;
                    if (_wins.FindPage(top, cl) != null) { isCert = true; return true; }
                    return !MayBecomeCard(top) && sw.ElapsedMilliseconds > 1500;
                }, 6000, 60);
                if (isCert)
                {
                    lock (_cards) { if (!_certDialogs.Add(top)) return; if (_certDialogs.Count > 200) _certDialogs.Clear(); }
                    Log.Info("watch.cert_opened", (int)sw.ElapsedMilliseconds);
                    CertDialogOpened?.Invoke(top, Win32.GetWindow(top, Win32.GW_OWNER));
                    return;
                }
            }
            bool taskFound = false;
            bool seenCard = false;
            const int quickMs = 6000;
            int slowMs = Math.Max(quickMs, _sel.Timeouts.CardReadyMs);
            // 새 창은 IE 화면이 만들어지고 문서가 다 읽힐 때까지 시간이 걸리므로 조건 대기.
            // 느린 PC: 문서관리카드 주소는 떴는데 아직 읽는 중이면 slowMs까지 참는다.
            // 문서관리카드가 아닌 창(알림·결재경로설정 등)은 예전처럼 quickMs 안에 포기한다.
            Waiter.Until(() =>
            {
                if (!Win32.IsWindow(top)) return true;
                if (maybeTask)
                {
                    var tp = _wins.FindPage(top, tc);
                    if (tp != null && tp.IsComplete) { taskFound = true; return true; }
                }
                var page = _wins.FindPage(top, _sel.DocCard);
                if (page != null)
                {
                    seenCard = true;
                    if (page.IsComplete && page.Exists(_sel.DocCard.Id("title")))
                    {
                        found = new WxsScreen(top, page);
                        return true;
                    }
                    return false;
                }
                // 공문 주소가 아직 안 보이는 창: 읽는 중이면 15초까지만 더 본다 (영영 다 읽히지 않는 창에 매달리지 않게)
                if (!seenCard && sw.ElapsedMilliseconds >= quickMs && (!MayBecomeCard(top) || sw.ElapsedMilliseconds >= 15000)) return true;
                return false;
            }, slowMs, 60);
            if (found == null && seenCard) Log.Warn("watch.card_not_ready", (int)sw.ElapsedMilliseconds);
            if (taskFound)
            {
                lock (_cards) { if (!_taskDialogs.Add(top)) return; }
                Log.Info("watch.taskcard_opened", (int)sw.ElapsedMilliseconds);
                TaskCardOpened?.Invoke(top, Win32.GetWindow(top, Win32.GW_OWNER));
                return;
            }
            if (found != null) Announce(found, sw.ElapsedMilliseconds);
        }

        /// <summary>아직 문서관리카드가 될 수 있는 창인가: IE 화면이 있고, 그중 하나라도 주소가 비었거나 읽는 중.
        /// 다 읽힌 다른 화면만 있거나 IE 화면이 없으면 문서관리카드가 아니다.</summary>
        private bool MayBecomeCard(IntPtr top)
        {
            var servers = _wins.IeServers(top);
            if (servers.Count == 0) return false;
            foreach (var srv in servers)
            {
                var p = IePage.FromServer(srv, _sel);
                if (p == null) return true;
                string url = p.Url;
                if (url.Length == 0 || url.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || !p.IsComplete) return true;
            }
            return false;
        }

        private void Announce(WxsScreen card, long ms)
        {
            lock (_cards) { if (!_cards.Add(card.TopHwnd)) return; }
            Log.Info("watch.card_opened", (int)ms);
            DocCardOpened?.Invoke(card, ms);
        }

        public void Dispose()
        {
            _stopping = true;
            if (_hookThreadId != 0) Win32.PostThreadMessage(_hookThreadId, Win32.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _queue.CompleteAdding();
        }
    }
}
