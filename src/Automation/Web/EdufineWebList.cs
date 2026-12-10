using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Automation;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Native;
using GongmunHelper.Automation.Steps;

namespace GongmunHelper.Automation.Web
{
    /// <summary>접수대기 목록 한 줄. 메모리에서만 쓰고 저장·로그하지 않는다.</summary>
    public sealed class WebRow
    {
        public string Title;
        public string DocNo;
        public string Dept;
        public string Drafter;
        public string Received;
        /// <summary>문서종류 (결재대기: 수신·기안 등)</summary>
        public string Kind;
        /// <summary>줄 맨 앞 선택 체크박스가 체크되어 있는가 (체크박스를 못 찾으면 false)</summary>
        public bool Checked;
        /// <summary>배부할 공문이 아니라 결재할 문서 (결재대기의 내부결재 등, onlyKind가 아닌 줄)</summary>
        public bool Approval;
        /// <summary>줄을 가리키는 열쇠 (문서번호 + 제목)</summary>
        public string Key => (DocNo ?? "") + "|" + (Title ?? "");
    }

    public sealed class WebListResult
    {
        /// <summary>에듀파인 크롬 창 (없으면 Zero)</summary>
        public IntPtr Window;
        /// <summary>그 창이 [접수대기] 목록을 보여 주고 있는가</summary>
        public bool OnPage;
        public List<WebRow> Rows = new List<WebRow>();
    }

    /// <summary>
    /// 크롬 K-에듀파인 목록(주무관: 접수대기, 교감: 결재대기)을 UI 자동화(UIA)로 읽고, 고른 줄의 제목 링크만 누른다.
    /// 창 활성화·키보드 흉내 없음. 제목 링크와 목록 [조회](refreshId), 줄 맨 앞 선택 체크박스(패널에서 체크했을 때만,
    /// 2026-12-08 사용자 지시) 말고는 아무것도 누르지 않는다 (일괄접수·일괄결재 등 금지).
    /// UIA는 MTA 스레드(작업 스레드 풀)에서 부를 것.
    /// </summary>
    public sealed class EdufineWebList
    {
        private static readonly Guid IID_IAccessible = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
        private readonly WebListRules _r;
        /// <summary>[조회] 누르기와 '새로 고쳐 열기'가 겹치지 않게 (목록이 두 번 다시 그려지는 사이 제목을 누르지 않도록)</summary>
        private static readonly object SearchLock = new object();
        private readonly HashSet<IntPtr> _woken = new HashSet<IntPtr>();

        public EdufineWebList(Selectors sel) { _r = sel.WebList; }

        public bool Enabled => _r != null && _r.IsUsable;

        /// <summary>이 목록 화면을 쓸 수 있는가 (receipt / sanctn)</summary>
        public WebListPage Page(string key) => _r?.Page(key);

        /// <summary>에듀파인 크롬 창들. 앞에 있는 창을 먼저.</summary>
        public List<IntPtr> Windows()
        {
            var list = new List<IntPtr>();
            if (!Enabled) return list;
            var pids = new HashSet<uint>();
            foreach (var name in _r.BrowserProcesses)
                foreach (var p in Process.GetProcessesByName(name)) { pids.Add((uint)p.Id); p.Dispose(); }
            if (pids.Count == 0) return list;
            foreach (var h in Win32.TopLevelWindows())
            {
                if (!Win32.IsWindowVisible(h) || !pids.Contains(Win32.ProcessIdOf(h))) continue;
                if (Win32.ClassOf(h) != _r.WindowClass) continue;
                if (!string.IsNullOrEmpty(_r.WindowTitleContains) &&
                    Win32.TextOf(h).IndexOf(_r.WindowTitleContains, StringComparison.Ordinal) < 0) continue;
                list.Add(h);
            }
            var fg = Win32.GetForegroundWindow();
            return list.OrderBy(h => h == fg ? 0 : 1).ToList();
        }

        public bool IsEdufineWindow(IntPtr h) => h != IntPtr.Zero && Windows().Contains(h);

        /// <summary>이 창 하나만 보고 에듀파인 크롬 창인지 (창 전체를 훑지 않아 가볍다)</summary>
        public bool LooksLikeEdufine(IntPtr h)
        {
            if (!Enabled || h == IntPtr.Zero || !Win32.IsWindowVisible(h)) return false;
            if (Win32.ClassOf(h) != _r.WindowClass) return false;
            if (!string.IsNullOrEmpty(_r.WindowTitleContains) &&
                Win32.TextOf(h).IndexOf(_r.WindowTitleContains, StringComparison.Ordinal) < 0) return false;
            try
            {
                using (var p = Process.GetProcessById((int)Win32.ProcessIdOf(h)))
                    return _r.BrowserProcesses.Any(n => string.Equals(n, p.ProcessName, StringComparison.OrdinalIgnoreCase));
            }
            catch { return false; }
        }

        /// <summary>목록 읽기. 창을 주면 그 창만, 아니면 그 목록 화면을 보여 주는 첫 창.</summary>
        public WebListResult Read(string pageKey, IntPtr only = default(IntPtr))
        {
            var res = new WebListResult();
            var page = Page(pageKey);
            if (page == null) return res;
            foreach (var h in only != IntPtr.Zero ? new List<IntPtr> { only } : Windows())
            {
                if (res.Window == IntPtr.Zero) res.Window = h;
                var table = FindTable(h, page);
                if (table == null) continue;
                res.Window = h;
                res.OnPage = true;
                res.Rows = ReadRows(table, page).Select(x => x.Row).ToList();
                break;
            }
            return res;
        }

        /// <summary>
        /// 고른 줄의 제목 링크를 누른다 (비동기 Invoke). 사전조건: 지금 목록에 문서번호·제목이 같은 줄이 꼭 하나 있다.
        /// 공문 창이 실제로 열렸는지는 부르는 쪽이 창 감시로 확인한다.
        /// </summary>
        public void Open(string pageKey, IntPtr window, WebRow want)
        {
            var page = Page(pageKey);
            if (page == null) throw new StopException(StopCode.ConfigError, "목록 설정이 없어요.");
            var table = FindTable(window, page);
            if (table == null)
                throw new StopException(StopCode.PreconditionFailed, "크롬에서 공문 목록을 찾지 못했어요. 목록 화면을 다시 열어 주세요.");
            var same = ReadRows(table, page).Where(x => x.Row.Key == want.Key).ToList();
            if (same.Count == 0)
                throw new StopException(StopCode.NotFound, "목록에서 이 공문을 찾지 못했어요. 목록을 새로 읽어 주세요.");
            if (same.Count > 1)
                throw new StopException(StopCode.Ambiguous, "목록에 같은 공문이 둘 이상 있어요. 공문을 직접 열어 주세요.");
            var link = same[0].TitleLink;
            if (link == null || !(link.GetCurrentPropertyValue(AutomationElement.IsInvokePatternAvailableProperty) is bool ok) || !ok)
                throw new StopException(StopCode.NotFound, "공문 제목 링크를 찾지 못했어요. 공문을 직접 열어 주세요.");
            ((InvokePattern)link.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        }

        /// <summary>
        /// 목록 화면의 [조회](refreshId)를 눌러 목록을 새로 불러온 뒤 그 줄을 연다.
        /// 한 건을 접수하고 나면 크롬 목록이 옛 상태로 남아 다음 공문 제목이 열리지 않는다 → 열기 전에 늘 새로 고친다.
        /// 새로 불러온 목록에 그 공문이 없으면(이미 누가 접수함 등) 열지 않고 멈춘다.
        /// </summary>
        public void RefreshAndOpen(string pageKey, IntPtr window, WebRow want)
        {
            var page = Page(pageKey);
            if (page == null) throw new StopException(StopCode.ConfigError, "목록 설정이 없어요.");
            lock (SearchLock)
            {
                if (!string.IsNullOrEmpty(page.RefreshId) || !string.IsNullOrEmpty(page.RefreshLinkName)) Refresh(window, page, want);
                Open(pageKey, window, want);
            }
        }

        /// <summary>
        /// 패널에서 체크한 대로 크롬 목록 줄 맨 앞 선택 체크박스를 맞춘다 (Toggle만, 다른 것은 누르지 않음).
        /// 문서번호·제목이 같은 줄이 꼭 하나이고 상태가 다를 때만 누른다. 맞춘 뒤의 목록(체크 상태 포함)을 돌려준다.
        /// </summary>
        public List<WebRow> SetChecked(string pageKey, IntPtr window, IDictionary<string, bool> want)
        {
            var page = Page(pageKey);
            if (page == null || want == null || want.Count == 0) return null;
            var table = FindTable(window, page);
            if (table == null) return null;
            var rows = ReadRows(table, page);
            foreach (var kv in want)
            {
                var same = rows.Where(x => x.Row.Key == kv.Key).ToList();
                if (same.Count != 1 || same[0].Check == null || same[0].Row.Checked == kv.Value) continue;
                try
                {
                    if (same[0].Check.TryGetCurrentPattern(TogglePattern.Pattern, out var p))
                    {
                        ((TogglePattern)p).Toggle();
                        same[0].Row.Checked = kv.Value;
                    }
                }
                catch (ElementNotAvailableException) { }
                catch (InvalidOperationException) { }
            }
            // 화면이 바뀐 체크를 반영했는지 다시 읽어 돌려준다
            var t = FindTable(window, page);
            return t == null ? rows.Select(x => x.Row).ToList() : ReadRows(t, page).Select(x => x.Row).ToList();
        }

        /// <summary>
        /// 공문 창을 닫고 목록으로 돌아왔을 때 목록 화면의 [조회]만 한 번 누른다 (2026-12-10 사용자 지시: 처리한 공문이 남아 보이던 문제).
        /// 새 표가 그려질 때까지(옛 표와 다른 요소) 기다린다. 목록이 안 보이거나 [조회]를 못 찾으면 누르지 않고 false.
        /// </summary>
        public bool ClickRefresh(string pageKey, IntPtr window)
        {
            var page = Page(pageKey);
            if (page == null || window == IntPtr.Zero) return false;
            lock (SearchLock) return ClickRefreshLocked(page, window);
        }

        private bool ClickRefreshLocked(WebListPage page, IntPtr window)
        {
            var table = FindTable(window, page);
            if (table == null) return false;
            int[] oldId = null;
            try { oldId = table.GetRuntimeId(); } catch { }
            var btn = FindRefreshButton(table, page);
            if (btn == null) return false;
            ((InvokePattern)btn.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            return Waiter.Until(() =>
            {
                var t = FindTable(window, page);
                if (t == null) return false;
                int[] id = null;
                try { id = t.GetRuntimeId(); } catch { return false; }
                return oldId == null || id == null || !id.SequenceEqual(oldId);
            }, page.RefreshTimeoutMs, 200);
        }

        private static AutomationElement FindRefreshButton(AutomationElement table, WebListPage page)
        {
            AutomationElement doc = null;
            try
            {
                var walker = TreeWalker.ControlViewWalker;
                for (var p = walker.GetParent(table); p != null; p = walker.GetParent(p))
                    if (p.Current.ControlType == ControlType.Document) { doc = p; break; }
            }
            catch { }
            AutomationElement btn = null;
            if (doc != null && !string.IsNullOrEmpty(page.RefreshId))
                btn = doc.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, page.RefreshId));
            if (btn == null && doc != null && !string.IsNullOrEmpty(page.RefreshLinkName))
            {
                // ID 없는 [조회] 링크: 이름이 정확히 같은 링크가 하나뿐일 때만
                var links = doc.FindAll(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                    new PropertyCondition(AutomationElement.NameProperty, page.RefreshLinkName)));
                if (links.Count == 1) btn = links[0];
            }
            if (btn == null || !(btn.GetCurrentPropertyValue(AutomationElement.IsInvokePatternAvailableProperty) is bool ok) || !ok)
                return null;
            return btn;
        }

        private void Refresh(IntPtr window, WebListPage page, WebRow want)
        {
            var table = FindTable(window, page);
            if (table == null) return;   // 목록이 안 보이면 Open이 알맞게 멈춘다
            int[] oldId = null;
            try { oldId = table.GetRuntimeId(); } catch { }
            var btn = FindRefreshButton(table, page);
            if (btn == null) return;   // [조회]를 못 찾으면 예전처럼 그대로 연다
            ((InvokePattern)btn.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            // 새 표가 그려지고(옛 표와 다른 요소) 그 공문 줄이 보일 때까지 기다린다
            bool fresh = Waiter.Until(() =>
            {
                var t = FindTable(window, page);
                if (t == null) return false;
                int[] id = null;
                try { id = t.GetRuntimeId(); } catch { return false; }
                if (oldId != null && id != null && id.SequenceEqual(oldId)) return false;
                return ReadRows(t, page).Any(x => x.Row.Key == want.Key);
            }, page.RefreshTimeoutMs, 200);
            if (!fresh)
            {
                // 표가 그대로 다시 쓰였거나 그 공문이 빠졌을 수 있다 → 지금 표로 판단
                var t = FindTable(window, page);
                if (t != null && !ReadRows(t, page).Any(x => x.Row.Key == want.Key))
                    throw new StopException(StopCode.NotFound, "목록을 새로 불러오니 이 공문이 없어요. 이미 접수됐는지 확인해 주세요.");
            }
        }

        // ── 안쪽 ───────────────────────────────────────────────

        private sealed class Found
        {
            public WebRow Row;
            public AutomationElement TitleLink;
            /// <summary>줄 맨 앞(제목 열보다 앞) 선택 체크박스</summary>
            public AutomationElement Check;
        }

        /// <summary>크롬이 웹 화면 접근성 트리를 켜게 한다 (창마다 한 번, MSAA 질의만 함). 이번에 처음 깨웠으면 true.</summary>
        private bool Wake(IntPtr h)
        {
            lock (_woken)
            {
                if (_woken.Contains(h)) return false;
                _woken.RemoveWhere(x => !Win32.IsWindow(x));
                _woken.Add(h);
            }
            try { var iid = IID_IAccessible; Win32.AccessibleObjectFromWindow(h, Win32.OBJID_CLIENT, ref iid, out _); } catch { }
            return true;
        }

        private AutomationElement FindTable(IntPtr h, WebListPage page)
        {
            if (!Win32.IsWindow(h)) return null;
            // 처음 깨운 창만 트리가 만들어질 때까지 기다린다. 이미 깨운 창에 웹 문서가 없으면(보조 창 등) 바로 넘어간다
            int timeout = Wake(h) ? _r.ReadTimeoutMs : 0;
            AutomationElement win;
            try { win = AutomationElement.FromHandle(h); } catch { return null; }
            var docCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document);
            AutomationElement table = null;
            // 접근성 트리는 크롬이 비동기로 만든다 → 웹 문서가 하나라도 보일 때까지만 기다린다
            Waiter.Until(() =>
            {
                var docs = win.FindAll(TreeScope.Descendants, docCond);
                if (docs.Count == 0) return false;
                foreach (AutomationElement d in docs)
                {
                    if (!UrlOf(d).Contains(page.PageUrlContains)) continue;
                    table = d.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, _r.TableId));
                    if (table != null) return true;
                }
                return true;   // 문서는 있는데 이 목록 화면이 아님
            }, timeout, 150);
            return table;
        }

        private static string UrlOf(AutomationElement doc)
        {
            try
            {
                if (doc.TryGetCurrentPattern(ValuePattern.Pattern, out var p)) return ((ValuePattern)p).Current.Value ?? "";
            }
            catch { }
            return "";
        }

        private List<Found> ReadRows(AutomationElement table, WebListPage page)
        {
            var walker = TreeWalker.ControlViewWalker;
            var rows = Children(walker, table);
            var list = new List<Found>();

            // 머리글 줄 찾기 (결재대기는 맨 앞에 빈 줄이 있다). '제목 오름차순정렬'처럼 뒤에 말이 붙으므로 앞부분으로 맞춘다
            List<string> head = null;
            Dictionary<string, int> col = null;
            int start = -1;
            for (int r = 0; r < rows.Count && r < 3 && start < 0; r++)
            {
                var names = Children(walker, rows[r]).Select(c => (Name(c) ?? "").Trim()).ToList();
                var map = MapColumns(names, page.Columns);
                if (map.ContainsKey("title") && map.ContainsKey("docNo")) { head = names; col = map; start = r + 1; }
            }
            if (start < 0) return list;
            if (!string.IsNullOrEmpty(page.OnlyKind) && !col.ContainsKey("kind")) return list;

            for (int r = start; r < rows.Count; r++)
            {
                var cells = Children(walker, rows[r]);
                if (cells.Count != head.Count) continue;   // '조회된 결과가 없습니다' 같은 줄
                string Cell(string key) => col.TryGetValue(key, out int i) ? (Name(cells[i]) ?? "").Trim() : "";
                var row = new WebRow
                {
                    Title = Cell("title"), DocNo = Cell("docNo"), Dept = Cell("dept"),
                    Drafter = Cell("drafter"), Received = Cell("received"), Kind = Cell("kind"),
                };
                if (row.Title.Length == 0) continue;
                if (!string.IsNullOrEmpty(page.OnlyKind) && row.Kind != page.OnlyKind)
                {
                    if (!page.OtherKindsAsApproval || row.Kind.Length == 0) continue;
                    row.Approval = true;
                }
                AutomationElement link = null;
                try { link = cells[col["title"]].FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink)); }
                catch { }
                // 선택 체크박스: 제목 열보다 앞 칸에서 처음 나오는 체크박스
                AutomationElement check = null;
                var checkCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox);
                for (int c = 0; c < col["title"] && check == null; c++)
                {
                    try { check = cells[c].FindFirst(TreeScope.Descendants, checkCond); } catch { }
                }
                if (check != null)
                {
                    try
                    {
                        if (check.TryGetCurrentPattern(TogglePattern.Pattern, out var tp))
                            row.Checked = ((TogglePattern)tp).Current.ToggleState == ToggleState.On;
                    }
                    catch { }
                }
                list.Add(new Found { Row = row, TitleLink = link, Check = check });
            }
            return list;
        }

        /// <summary>머리글 글자 → 열 번호. 같은 글자이거나 '글자 + 공백'으로 시작하면 그 열.</summary>
        public static Dictionary<string, int> MapColumns(IList<string> head, IDictionary<string, string> columns)
        {
            var col = new Dictionary<string, int>();
            foreach (var kv in columns)
            {
                for (int i = 0; i < head.Count; i++)
                {
                    var t = head[i] ?? "";
                    if (t == kv.Value || t.StartsWith(kv.Value + " ", StringComparison.Ordinal)) { col[kv.Key] = i; break; }
                }
            }
            return col;
        }

        private static List<AutomationElement> Children(TreeWalker w, AutomationElement e)
        {
            var list = new List<AutomationElement>();
            try
            {
                for (var c = w.GetFirstChild(e); c != null; c = w.GetNextSibling(c)) list.Add(c);
            }
            catch (ElementNotAvailableException) { }
            return list;
        }

        private static string Name(AutomationElement e)
        {
            try { return e.Current.Name; } catch { return null; }
        }
    }
}
