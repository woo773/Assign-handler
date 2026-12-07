using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using GongmunHelper.Automation.Alerts;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Dom;
using GongmunHelper.Automation.Logging;
using GongmunHelper.Automation.Steps;
using GongmunHelper.Automation.Windows;
using Newtonsoft.Json.Linq;

namespace GongmunHelper.Automation.Scenarios
{
    /// <summary>과제카드선택 창의 단위과제카드 한 줄</summary>
    public sealed class TaskCardItem
    {
        /// <summary>데이터셋 줄 번호 (창을 다시 열면 바뀔 수 있어 고를 때는 Id로 다시 찾는다)</summary>
        public int Row;
        public string Id = "";
        /// <summary>'[단위과제명] 과제카드명'</summary>
        public string Name = "";
        /// <summary>보존기간 (5년 등)</summary>
        public string Period = "";
        public bool Checked;
    }

    /// <summary>과제카드 창(넥사크로)에 보내는 스크립트. 이름은 모두 selectors.json의 taskCard.nexacro에서 온다.</summary>
    public static class TaskCardScript
    {
        private const string CbAttr = "data-gh-cb";

        /// <summary>폼 객체를 f에 담는 앞부분</summary>
        private static string Form(Screen s) =>
            "var f=nexacro.getApplication(),p=" + IePage.Js(s.Nx("form")) + ".split('.');" +
            "for(var i=0;i<p.length;i++){f=f[p[i]];if(!f)return '!NOFORM';}" +
            "var ds=f[" + IePage.Js(s.Nx("dataset")) + "];if(!ds)return '!NODS';";

        /// <summary>모든 줄을 JSON으로: {n, rows:[[줄, id, 이름, 보존기간, chk]]}</summary>
        public static string ReadAll(Screen s) =>
            Form(s) +
            "var o=[];for(var r=0;r<ds.rowcount;r++){o.push([r,String(ds.getColumn(r," + Col(s, "colId") + ")||'')," +
            "String(ds.getColumn(r," + Col(s, "colName") + ")||'')," +
            "String(" + (Has(s, "colPeriod") ? "ds.getColumn(r," + Col(s, "colPeriod") + ")||''" : "''") + ")," +
            "String(ds.getColumn(r," + Col(s, "colCheck") + "))=='1'?1:0]);}" +
            "return JSON.stringify({n:ds.rowcount,rows:o});";

        /// <summary>
        /// 줄 고르기: 사람이 줄을 누를 때와 같은 함수(selectFn)를 부른다. 그 전에 서버 응답 처리 함수(callbackFn)에
        /// 기록만 하는 덮개를 한 번 씌워, 관리과제카드·활동계획 읽기가 끝났는지 알 수 있게 한다.
        /// </summary>
        public static string Select(Screen s, int row, string id) =>
            Form(s) +
            "var r=" + row + ";if(r<0||r>=ds.rowcount||String(ds.getColumn(r," + Col(s, "colId") + "))!==" + IePage.Js(id) + ")return '!MISMATCH';" +
            "var de=document.documentElement,cb=" + IePage.Js(s.Nx("callbackFn")) + ";" +
            "if(!f.__ghcb&&typeof f[cb]=='function'){var o=f[cb];f.__ghcb=1;" +
            "f[cb]=function(sv,c){try{de.setAttribute('" + CbAttr + "',(de.getAttribute('" + CbAttr + "')||'')+sv+':'+c+';');}catch(e){}return o.apply(this,arguments);};}" +
            "de.setAttribute('" + CbAttr + "','');" +
            "ds.set_rowposition(r);f[" + IePage.Js(s.Nx("selectFn")) + "](r);return 'ok';";

        /// <summary>고른 상태: {chk:[줄], pop:팝업구분, cb:'서비스:코드;…'}</summary>
        public static string State(Screen s) =>
            Form(s) +
            "var c=[];for(var r=0;r<ds.rowcount;r++){if(String(ds.getColumn(r," + Col(s, "colCheck") + "))=='1')c.push(r);}" +
            "return JSON.stringify({chk:c,pop:String(" + (Has(s, "popupFlag") ? "f[" + Col(s, "popupFlag") + "]" : "''") + "||'')," +
            "cb:document.documentElement.getAttribute('" + CbAttr + "')||''});";

        /// <summary>[확인] 처리기를 부른다 (창이 닫히며 문서관리카드에 반영됨)</summary>
        public static string Confirm(Screen s)
        {
            string btn = Has(s, "confirmButton")
                ? "var b=f,q=" + IePage.Js(s.Nx("confirmButton")) + ".split('.');for(var j=0;j<q.length&&b;j++)b=b[q[j]];"
                : "var b=null;";
            return "(function(){" + Form(s) + btn + "f[" + IePage.Js(s.Nx("confirmFn")) + "].call(f,b||null,null);})();";
        }

        /// <summary>관리과제카드·활동계획을 다 읽었는가. 서버가 오류를 돌려줬으면 error.</summary>
        public static bool LoadsDone(Screen s, string cb, string popup, out string error)
        {
            error = null;
            var got = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in (cb ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int k = part.LastIndexOf(':');
                if (k <= 0) continue;
                got[part.Substring(0, k)] = part.Substring(k + 1);
            }
            foreach (var kv in got)
                if (kv.Value != "0") { error = kv.Key; return false; }
            if (popup == "Y") return true;   // 이 경우 화면이 서버를 부르지 않는다
            string waits = Has(s, "waitServices") ? s.Nx("waitServices") : "";
            return waits.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).All(w => got.ContainsKey(w.Trim()));
        }

        public static List<TaskCardItem> ParseRows(string json)
        {
            var list = new List<TaskCardItem>();
            if (string.IsNullOrEmpty(json) || json[0] != '{') return list;
            var o = JObject.Parse(json);
            foreach (var r in (o["rows"] as JArray) ?? new JArray())
            {
                var a = r as JArray;
                if (a == null || a.Count < 5) continue;
                list.Add(new TaskCardItem
                {
                    Row = (int)a[0],
                    Id = ((string)a[1] ?? "").Trim(),
                    Name = Clean((string)a[2]),
                    Period = ((string)a[3] ?? "").Trim(),
                    Checked = (int)a[4] == 1,
                });
            }
            return list;
        }

        /// <summary>'[단위과제명] 과제카드명' → 과제카드명 (문서관리카드 표시를 확인할 때 씀)</summary>
        public static string CoreName(string name)
        {
            string n = Clean(name);
            if (n.StartsWith("[", StringComparison.Ordinal))
            {
                int k = n.IndexOf(']');
                if (k > 0 && k < n.Length - 1) n = n.Substring(k + 1);
            }
            return n.Trim();
        }

        public static string Compact(string s) =>
            new string((s ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());

        private static string Clean(string s) => string.Join(" ", (s ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
        private static bool Has(Screen s, string key) => s.Nexacro.TryGetValue(key, out var v) && Screen.IsJsName(v);
        private static string Col(Screen s, string key) => IePage.Js(s.Nx(key));
    }

    public sealed class TaskCardResult
    {
        public bool Applied;
        public string ShownText = "";
        public long ElapsedMs;
        /// <summary>기안 문서관리카드였음 (편철·문서처리 같은 마무리 없음)</summary>
        public bool Draft;
        /// <summary>결재대기 [일괄과제결재] 창에서 연 과제카드 창이었음 (그 창의 [결재]는 사람이 누른다)</summary>
        public bool Batch;
    }

    /// <summary>
    /// 과제카드 편철: 문서관리카드 돋보기 → 과제카드 창 → 단위과제카드 줄 고르기(사람이 누를 때와 같은 함수)
    /// → 관리과제카드·활동계획 읽기 끝 → [확인] → 문서관리카드 과제카드 칸에 들어갔는지 확인.
    /// 관리과제카드(선택 사항)는 고르지 않는다. [결재올림]은 누르지 않는다.
    /// </summary>
    public sealed class TaskCardScenario
    {
        private readonly Selectors _sel;
        private readonly WxsWindows _wins;
        private readonly AlertGuard _alerts;
        private readonly Screen _dc;
        private readonly Screen _tc;

        public event Action<StepEvent> Progress;

        public TaskCardScenario(Selectors sel, WxsWindows wins, AlertGuard alerts)
        {
            _sel = sel;
            _wins = wins;
            _alerts = alerts;
            _dc = sel.DocCard;
            _tc = sel.TaskCard ?? throw new StopException(StopCode.PreconditionFailed, "과제카드 창 설정이 없어서 편철할 수 없어요.");
        }

        /// <summary>이 공문 창의 과제카드 창 (주인 창이 공문 창인 것). 없으면 null.</summary>
        public static WxsScreen FindDialog(Selectors sel, WxsWindows wins, IntPtr docCard)
        {
            var tc = sel.TaskCard;
            if (tc == null) return null;
            foreach (var top in wins.TopWindows())
            {
                if (!string.IsNullOrEmpty(tc.WindowClass) && Native.Win32.ClassOf(top) != tc.WindowClass) continue;
                var owner = Native.Win32.GetWindow(top, Native.Win32.GW_OWNER);
                if (docCard != IntPtr.Zero && owner != IntPtr.Zero && owner != docCard) continue;
                var page = wins.FindPage(top, tc);
                if (page != null) return new WxsScreen(top, page);
            }
            return null;
        }

        /// <summary>
        /// 과제카드 창의 목록을 읽는다 (조건 대기). 창이 막 열려 목록을 서버에서 받는 중이면 기다린다.
        /// 읽지 못하면 null.
        /// </summary>
        public static List<TaskCardItem> ReadCards(Selectors sel, WxsScreen dlg, int timeoutMs, int pollMs)
        {
            var tc = sel.TaskCard;
            if (tc == null || dlg == null) return null;
            List<TaskCardItem> rows = null;
            string key = null;
            IePage frame = null;
            Waiter.Until(() =>
            {
                if (!dlg.IsAlive) return true;
                if (frame == null) { frame = dlg.Page.FirstFrame(); if (frame == null || !frame.IsComplete) { frame = null; return false; } }
                if (key == null) { key = frame.PostEval(TaskCardScript.ReadAll(tc)); return false; }
                string v = frame.EvalResult(key);
                if (v == null) return false;
                key = null;   // 다음 번에 다시 읽기 (아직 0줄이면 서버 응답을 기다림)
                if (v.StartsWith("!", StringComparison.Ordinal)) return false;
                var list = TaskCardScript.ParseRows(v);
                if (list.Count == 0) return false;
                rows = list;
                return true;
            }, timeoutMs, Math.Max(pollMs, 100));
            return rows;
        }

        /// <summary>
        /// 과제카드 창의 주인 창(문서관리카드가 아닌 창, 예: 결재대기 [일괄과제결재])에 보이는 글자를 줄 단위로 읽는다.
        /// 고른 공문 제목을 찾는 데만 쓰고 저장·로그하지 않는다. 읽기 전용(COM innerText), 같은 출처 iframe까지.
        /// </summary>
        public static List<string> ReadOwnerLines(Selectors sel, WxsWindows wins, IntPtr top)
        {
            var lines = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (top == IntPtr.Zero || !Native.Win32.IsWindow(top)) return lines;
            Action<object, int> walk = null;
            walk = (docObj, depth) =>
            {
                dynamic doc = docObj;
                string text = null;
                try { text = (string)doc.body.innerText; } catch { }
                foreach (var raw in (text ?? "").Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string l = string.Join(" ", raw.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
                    if (l.Length < 2 || l.Length > 300 || !seen.Add(l)) continue;
                    lines.Add(l);
                    if (lines.Count >= 800) return;
                }
                if (depth >= 3) return;
                foreach (var tag in new[] { "IFRAME", "FRAME" })
                    foreach (var f in IePage.Tags(doc, tag))
                    {
                        object sub = null;
                        try { sub = f.contentWindow.document; } catch { }   // 다른 출처면 건너뜀
                        if (sub != null && !(sub is DBNull)) walk(sub, depth + 1);
                    }
            };
            foreach (var srv in wins.IeServers(top))
            {
                var page = IePage.FromServer(srv, sel);
                if (page != null) walk(page.Document, 0);
            }
            return lines;
        }

        public TaskCardResult Run(WxsScreen docCard, string cardId, string cardName) => RunCore(docCard, IntPtr.Zero, cardId, cardName);

        /// <summary>
        /// 결재대기 [일괄과제결재] 창에서 사람이 연 과제카드 창: 그 카드 줄을 고르고 [확인]까지 (창이 닫히면 끝).
        /// 일괄과제결재 창의 [결재] 등 다른 버튼은 누르지 않는다.
        /// </summary>
        public TaskCardResult RunBatch(IntPtr owner, string cardId, string cardName) => RunCore(null, owner, cardId, cardName);

        private TaskCardResult RunCore(WxsScreen docCard, IntPtr batchOwner, string cardId, string cardName)
        {
            if (string.IsNullOrWhiteSpace(cardId) || string.IsNullOrWhiteSpace(cardName))
                throw new StopException(StopCode.PreconditionFailed, "고른 과제카드가 없어요.");

            var sw = Stopwatch.StartNew();
            var t = _sel.Timeouts;
            bool batch = docCard == null;
            if (batch && (batchOwner == IntPtr.Zero || !Native.Win32.IsWindow(batchOwner)))
                throw new StopException(StopCode.WindowClosed, "일괄과제결재 창을 찾지 못해서 멈췄어요.");
            IntPtr ownerHwnd = batch ? batchOwner : docCard.TopHwnd;
            WxsScreen dlg = null;
            IePage frame = null;
            bool dialogExpected = false;
            string before = null;
            string core = TaskCardScript.Compact(TaskCardScript.CoreName(cardName));
            TaskCardItem target = null;
            string evalKey = null;
            string openToken = null;
            // 기안 창은 고른 카드가 다른 표(taskCardInfoDraft)에 들어가고, 편철이 아니라 과제카드를 넣기만 한다
            bool draft = !batch && _dc.IsDraftUrl(docCard.Page.Url);
            string infoId = batch ? null : _dc.TaskCardInfoId(docCard.Page.Url);

            Action<string> tick = ctx =>
            {
                _alerts.Check(ctx);
                if (batch ? !Native.Win32.IsWindow(ownerHwnd) : !docCard.IsAlive)
                    throw new StopException(StopCode.WindowClosed, batch ? "일괄과제결재 창이 닫혀서 멈췄어요." : "공문 창이 닫혀서 멈췄어요.");
                if (dialogExpected && (dlg == null || !dlg.IsAlive))
                    throw new StopException(StopCode.WindowClosed, "과제카드 창이 닫혀서 멈췄어요.");
            };

            // 같은 스크립트를 한 번 보내고 결과가 올 때까지 기다리는 도우미 (Verify 안에서 반복 호출)
            Func<string, string> poll = script =>
            {
                if (evalKey == null) { evalKey = frame.PostEval(script); return null; }
                string v = frame.EvalResult(evalKey);
                if (v != null) evalKey = null;
                return v;
            };

            var steps = new List<Step>
            {
                new Step
                {
                    Code = "tkcrd.open_dialog",
                    Label = "과제카드 창 여는 중",
                    // 일괄과제결재: 사람이 연 과제카드 창이 이미 있어야 한다 (이 프로그램이 그 창의 돋보기를 누르지 않음)
                    Pre = () => !batch && _dc.MatchesTaskCardUrl(docCard.Page.Url) && docCard.Page.Exists(_dc.Id("chooseTaskCard")),
                    PreFailMessage = batch
                        ? "과제카드 창이 닫혔어요. 일괄과제결재 창에서 과제카드 돋보기를 다시 눌러 주세요."
                        : "문서관리카드에서 과제카드 돋보기를 찾지 못했어요.",
                    SkipIf = () => (dlg = FindDialog(_sel, _wins, ownerHwnd)) != null,
                    Act = () =>
                    {
                        if (before == null) before = docCard.Page.Text(infoId);
                        openToken = docCard.Page.PostClick(_dc.Id("chooseTaskCard"));
                    },
                    Verify = () => (dlg = FindDialog(_sel, _wins, docCard.TopHwnd)) != null && dlg.Page.IsComplete,
                    // 저장해 둔 목록으로 추천한 뒤 누르면 여기서 처음 창을 연다. 느린 PC에서는 몇 초 뒤에 뜨므로
                    // 클릭 스크립트가 끝났고 창이 하나도 없을 때만, 6초 간격으로 다시 누른다 (창이 두 개 뜨지 않게)
                    RetryAfterMs = 6000,
                    MaxRetries = 3,
                    RetryIf = () => openToken != null && docCard.Page.PostResult(openToken) != null && FindDialog(_sel, _wins, docCard.TopHwnd) == null,
                    TimeoutMs = Math.Max(t.OpenDialogMs, t.OpenLineDialogMs / 2),
                    VerifyFailMessage = "과제카드 창이 열리지 않았어요.",
                    AlertContext = "taskCardOpen",
                },
                new Step
                {
                    Code = "tkcrd.read",
                    Label = "과제카드 목록 읽는 중",
                    Act = () =>
                    {
                        dialogExpected = true;
                        if (before == null && !batch) before = docCard.Page.Text(infoId);
                    },
                    Verify = () =>
                    {
                        if (frame == null) { frame = dlg.Page.FirstFrame(); if (frame == null || !frame.IsComplete) { frame = null; return false; } }
                        string v = poll(TaskCardScript.ReadAll(_tc));
                        if (v == null || v.StartsWith("!", StringComparison.Ordinal)) return false;
                        var rows = TaskCardScript.ParseRows(v);
                        if (rows.Count == 0) return false;
                        var same = rows.Where(r => string.Equals(r.Id, cardId.Trim(), StringComparison.Ordinal)).ToList();
                        if (same.Count != 1)
                            throw new StopException(StopCode.NotFound, "과제카드 목록에서 고른 카드를 찾지 못했어요. 과제카드 창에서 직접 골라 주세요.");
                        if (TaskCardScript.Compact(same[0].Name) != TaskCardScript.Compact(cardName))
                            throw new StopException(StopCode.Ambiguous, "과제카드 이름이 추천할 때와 달라서 멈췄어요. 과제카드 창에서 직접 골라 주세요.");
                        target = same[0];
                        return true;
                    },
                    TimeoutMs = Math.Max(t.OpenDialogMs * 2, 20000),   // 느린 PC: 창 안 목록이 늦게 채워진다
                    VerifyFailMessage = "과제카드 목록을 읽지 못했어요.",
                    AlertContext = "taskCardRead",
                },
                new Step
                {
                    Code = "tkcrd.select",
                    Label = "과제카드 고르는 중",
                    Act = () =>
                    {
                        evalKey = null;
                        string v = null;
                        string key = frame.PostEval(TaskCardScript.Select(_tc, target.Row, target.Id));
                        bool sent = Waiter.Until(() => (v = frame.EvalResult(key)) != null, t.AddMs, t.PollMs, () => tick("taskCardSelect"));
                        if (!sent || v != "ok")
                            throw new StopException(StopCode.ScriptError, "과제카드 창에서 줄을 고르지 못했어요. 직접 골라 주세요.");
                    },
                    Verify = () =>
                    {
                        string v = poll(TaskCardScript.State(_tc));
                        if (v == null || v.StartsWith("!", StringComparison.Ordinal)) return false;
                        var o = JObject.Parse(v);
                        var chk = (o["chk"] as JArray ?? new JArray()).Select(x => (int)x).ToList();
                        if (chk.Count != 1 || chk[0] != target.Row) return false;
                        bool done = TaskCardScript.LoadsDone(_tc, (string)o["cb"], (string)o["pop"], out string err);
                        if (err != null)
                            throw new StopException(StopCode.ScriptError, "과제카드 정보를 불러오다 오류가 나서 멈췄어요. 과제카드 창을 확인해 주세요.");
                        return done;
                    },
                    TimeoutMs = t.SearchMs,
                    VerifyFailMessage = "과제카드를 고른 뒤 정보를 다 불러오지 못했어요. 과제카드 창을 확인해 주세요.",
                    AlertContext = "taskCardSelect",
                },
                new Step
                {
                    Code = "tkcrd.confirm",
                    Label = draft || batch ? "과제카드 넣기" : "과제카드 편철",
                    Act = () =>
                    {
                        dialogExpected = false;
                        frame.Post(TaskCardScript.Confirm(_tc));
                    },
                    Verify = () =>
                    {
                        if (dlg.IsAlive) return false;
                        // 일괄과제결재 창은 화면 구조를 모르므로, 알림 없이 과제카드 창이 닫힌 것까지만 본다
                        if (batch) return true;
                        string now = docCard.Page.Text(infoId) ?? "";
                        return core.Length > 0 && TaskCardScript.Compact(now).Contains(core);
                    },
                    TimeoutMs = t.CloseDialogMs,
                    VerifyFailMessage = "과제카드가 문서관리카드에 들어갔는지 확인하지 못했어요. 과제카드 칸을 직접 확인해 주세요.",
                    AlertContext = "taskCardConfirm",
                },
            };

            var runner = new StepRunner(t.PollMs, tick);
            runner.Progress += e => Progress?.Invoke(e);
            runner.Run(steps);

            Log.Info("tkcrd.applied", (int)sw.ElapsedMilliseconds);
            return new TaskCardResult
            {
                Applied = true,
                ShownText = batch ? "" : docCard.Page.Text(infoId) ?? "",
                ElapsedMs = sw.ElapsedMilliseconds,
                Draft = draft,
                Batch = batch,
            };
        }
    }
}
