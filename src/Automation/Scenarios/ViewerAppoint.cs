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

namespace GongmunHelper.Automation.Scenarios
{
    /// <summary>공람으로 넣을 그룹·사람 (패널에서 체크한 것)</summary>
    public sealed class ViewerPlan
    {
        /// <summary>공람지정 창의 그룹 체크박스 ID와 이름 (이름이 화면과 같을 때만 체크)</summary>
        public List<KeyValuePair<string, string>> Groups = new List<KeyValuePair<string, string>>();
        /// <summary>사람: 사용자ID(있으면 ID로 찾음)와 이름(ID가 없으면 이름으로, 한 사람만 나올 때만)</summary>
        public List<KeyValuePair<string, string>> People = new List<KeyValuePair<string, string>>();
        public bool IsEmpty => Groups.Count == 0 && People.Count == 0;
    }

    public sealed class ViewerResult
    {
        /// <summary>공람자 표에 새로 들어간 사람 수</summary>
        public int Added;
        /// <summary>찾지 못해 빠진 사람 이름</summary>
        public List<string> NotFound = new List<string>();
        public long ElapsedMs;
    }

    /// <summary>
    /// 공람 지정 (2026-12-11 사용자 지시): 문서관리카드 [공람지정](btnCnrsAppn) → 공람지정 창에서
    /// ① [공람그룹] 탭: 고른 그룹 체크(하위 사람을 불러와 체크됨) → [▶] ② [조직도] 탭: 사람마다 검색 → 그 사람 userChk 체크 → [▶]
    /// ③ 오른쪽 공람자 표에 다 들어갔는지 확인 → [확인](fncVerify).
    /// 결재대기 공문(sanckyul)은 [확인]이 문서관리카드에 넘기기만 하고 [문서처리] 때 저장된다 → [문서처리]·[접수] 전에 부른다.
    /// 이미 표에 있는 사람은 그대로 두고 빼지 않는다(회수 없음). 허용 목록에 없는 알림창이 뜨면 누르지 않고 멈춘다.
    /// 반드시 STA 스레드에서 부를 것.
    /// </summary>
    public sealed class ViewerAppoint
    {
        public const string AlertContext = "cnrsAppn";
        /// <summary>진행 표시에 쓰는 단계 수 (열기·그룹·사람·확인)</summary>
        public const int StepCount = 4;

        private readonly Selectors _sel;
        private readonly WxsWindows _wins;
        private readonly AlertGuard _alerts;
        private WxsScreen _dlg;
        private Screen _ca;
        /// <summary>창이 열렸는지 확인하려고 보낸 시험 스크립트 열쇠 (돌아와야 '열림'으로 본다)</summary>
        private string _pingKey;
        private int _pingAt;

        public event Action<StepEvent> Progress;

        public ViewerAppoint(Selectors sel, WxsWindows wins, AlertGuard alerts) { _sel = sel; _wins = wins; _alerts = alerts; }

        /// <summary>이 공문 창에서 공람을 지정할 수 있는가 (설정과 [공람지정] 버튼)</summary>
        public static bool Applicable(Selectors sel, WxsScreen card)
        {
            var ca = sel.CnrsAppn;
            return ca != null && ca.HasElement("groupTab") && ca.HasElement("orgTab") && ca.Scripts.ContainsKey("verify")
                && ca.Scripts.ContainsKey("move") && ca.Scripts.ContainsKey("search")
                && sel.DocCard.HasElement("viewerAppoint") && card != null && card.IsAlive && card.Page.Exists(sel.DocCard.Id("viewerAppoint"));
        }

        public ViewerResult Run(WxsScreen card, ViewerPlan plan)
        {
            var ca = _sel.CnrsAppn;
            _ca = ca;
            var dc = _sel.DocCard;
            var res = new ViewerResult();
            var sw = Stopwatch.StartNew();
            string cur = ca.OptionOr("currentTabClass", "Lcurrent");
            string rowName = ca.Name("viewerRow");
            List<string> before = null;
            bool clicked = false;

            var steps = new[]
            {
                new Step
                {
                    Code = "viewer.open",
                    Label = "공람지정 창 여는 중",
                    Pre = () => card.IsAlive && Applicable(_sel, card) && !OtherDialogOpen(ca),
                    PreFailMessage = "공람지정 창을 열 수 없어요. 다른 창이 떠 있는지 확인하고 공람은 직접 지정해 주세요.",
                    Act = () =>
                    {
                        // 사용자가 이미 열어 둔 공람지정 창이 있으면 그 창을 쓴다
                        _dlg = _wins.FindDialog(ca);
                        if (_dlg == null) { card.Page.PostClick(dc.Id("viewerAppoint")); clicked = true; }
                    },
                    // 공람지정 창은 먼저 같은 주소의 넘김 화면을 띄운 뒤 진짜 화면으로 바뀐다 → 매번 새로 찾고,
                    // 화면 요소가 다 있고 시험 스크립트가 실제로 돌아올 때만 '열림'으로 본다 (2026-12-11 '응답 없음' 멈춤)
                    Verify = () =>
                    {
                        var d = _wins.FindDialog(ca);
                        if (d == null) return false;
                        if (!(d.Page.IsComplete && d.Page.Exists(ca.Id("groupTreeCmmn")) && d.Page.Exists(ca.Id("targetTable"))
                              && d.Page.Exists(ca.Id("moveButton")))) { _pingKey = null; return false; }
                        // 시험 스크립트가 2초 안에 안 돌아오면 (넘김 화면에 보냈을 수 있다) 새로 찾은 화면에 다시 보낸다
                        if (_pingKey != null && Environment.TickCount - _pingAt > 2000) _pingKey = null;
                        if (_pingKey == null)
                        {
                            _dlg = d;
                            _pingAt = Environment.TickCount;
                            _pingKey = _dlg.Page.PostEval("return (typeof fncVerify=='function')?'1':'0';");
                            return false;
                        }
                        string v = _dlg.Page.EvalResult(_pingKey);
                        if (v == null) return false;
                        _pingKey = null;
                        return v == "1";
                    },
                    TimeoutMs = Math.Max(_sel.Timeouts.OpenDialogMs, 15000),
                    VerifyFailMessage = "공람지정 창이 열리지 않았어요. 공람은 직접 지정해 주세요.",
                    AlertContext = AlertContext,
                },
                new Step
                {
                    Code = "viewer.groups",
                    Label = "공람그룹 넣는 중",
                    SkipIf = () => plan.Groups.Count == 0,
                    Act = () => { before = Rows(rowName); AddGroups(ca, plan, cur, rowName, before); },
                    Verify = () => true,
                    TimeoutMs = 1000,
                    AlertContext = AlertContext,
                },
                new Step
                {
                    Code = "viewer.people",
                    Label = "공람할 선생님 넣는 중",
                    SkipIf = () => plan.People.Count == 0,
                    Act = () => AddPeople(ca, plan, cur, rowName, res),
                    Verify = () => true,
                    TimeoutMs = 1000,
                    AlertContext = AlertContext,
                },
                new Step
                {
                    Code = "viewer.confirm",
                    Label = "공람지정 [확인]",
                    Pre = () => _dlg != null && _dlg.IsAlive,
                    PreFailMessage = "공람지정 창이 닫혀서 멈췄어요. 공람은 직접 지정해 주세요.",
                    Act = () =>
                    {
                        var now = Rows(rowName);
                        if (before == null) before = new List<string>();
                        res.Added = now.Count(k => !before.Contains(k));
                        if (now.Count == 0)
                        {
                            // 넣을 사람이 하나도 없으면(모두 못 찾음) [확인] 대신 닫는다
                            _dlg.Page.PostCall(ca.Script("close"));
                            return;
                        }
                        _dlg.Page.PostCall(ca.Script("verify"));
                    },
                    // 결재대기는 문서관리카드로 넘기고 바로 닫힘, 그 밖에는 확인 창·완료 안내(허용 목록) 뒤 닫힘
                    Verify = () => !_dlg.IsAlive,
                    TimeoutMs = 30000,
                    VerifyFailMessage = "공람지정 [확인]을 눌렀는데 창이 닫히지 않았어요. 공람지정 창을 확인해 주세요.",
                    AlertContext = AlertContext,
                },
            };

            var runner = new StepRunner(_sel.Timeouts.PollMs, ctx => _alerts.Check(ctx));
            runner.Progress += e => Progress?.Invoke(e);
            // 그룹이 없으면 사람 단계 앞에서 표를 읽어 둔다
            steps[2].Pre = () => { if (before == null) before = Rows(rowName); return _dlg != null && _dlg.IsAlive; };
            steps[2].PreFailMessage = "공람지정 창이 닫혀서 멈췄어요. 공람은 직접 지정해 주세요.";
            runner.Run(steps);
            res.ElapsedMs = sw.ElapsedMilliseconds;
            Log.Info("viewer.done", res.Added, res.NotFound.Count, clicked, (int)res.ElapsedMs);
            return res;
        }

        // ── 그룹 ────────────────────────────────────────────────

        private void AddGroups(Screen ca, ViewerPlan plan, string cur, string rowName, List<string> before)
        {
            SwitchTab(ca, "groupTab", cur);
            string chk = ca.OptionOr("checkSuffix", "Chk");
            string font = ca.OptionOr("labelSuffix", "Font");
            string div = ca.OptionOr("divSuffix", "Div");
            string groupName = ca.Name("groupCheck");
            int idField = int.Parse(ca.OptionOr("groupUserIdField", "12"));
            int lvlField = int.Parse(ca.OptionOr("groupLevelField", "3"));

            foreach (var g in plan.Groups)
            {
                if (string.IsNullOrEmpty(g.Key) || !g.Key.EndsWith(chk, StringComparison.Ordinal))
                    throw new StopException(StopCode.NotFound, "공람그룹을 찾지 못했어요. 설정에서 [목록 새로 불러오기]를 눌러 주세요.");
                string bas = g.Key.Substring(0, g.Key.Length - chk.Length);
                // 이름 확인 → 체크(누르면 에듀파인이 그 그룹 사람을 불러와 함께 체크한다)
                string v = Eval(
                    "var c=document.getElementById(" + IePage.Js(g.Key) + ");if(!c||c.name!==" + IePage.Js(groupName) + ")return 'nochk';" +
                    "var f=document.getElementById(" + IePage.Js(bas + font) + ");var n=f?String(f.innerText||f.textContent||''):'';" +
                    "n=n.replace(/[\\t\\r\\n]+/g,' ').replace(/^\\s+|\\s+$/g,'');if(n!==" + IePage.Js(Clean(g.Value)) + ")return 'name';" +
                    "if(!c.checked)c.click();return c.checked?'ok':'off';", 20000);
                if (v == "nochk") throw new StopException(StopCode.NotFound, "공람그룹 「" + g.Value + "」을 공람지정 창에서 찾지 못했어요. 설정에서 [목록 새로 불러오기]를 누르고, 이번 공람은 직접 지정해 주세요.");
                if (v == "name") throw new StopException(StopCode.Ambiguous, "공람그룹 「" + g.Value + "」의 이름이 공람지정 창과 달라서 멈췄어요. 설정에서 [목록 새로 불러오기]를 눌러 주세요.");
                if (v != "ok") throw new StopException(StopCode.VerifyTimeout, "공람그룹 「" + g.Value + "」을 체크하지 못했어요. 공람지정 창을 확인해 주세요.");

                // 하위 사람이 다 불러와지고 체크될 때까지
                string probe =
                    // 그룹 안 사람 체크박스가 그룹 체크박스와 ID가 같을 때가 있다(교육지원청 공람그룹, 2026-12-30) → ID가 아니라 요소 자체로 그룹 칸을 뺀다
                    "var g=document.getElementById(" + IePage.Js(g.Key) + ");" +
                    "var d=document.getElementById(" + IePage.Js(bas + div) + ");if(!d)return '0|0';var q=d.getElementsByTagName('input'),n=0,on=0;" +
                    "for(var i=0;i<q.length;i++){var e=q[i];if(e.type!=='checkbox'||e===g)continue;n++;if(e.checked)on++;}return n+'|'+on;";
                string got = null;
                bool loaded = Waiter.Until(() =>
                {
                    _alerts.Check(AlertContext);
                    got = Eval(probe, 5000);
                    var p = got.Split('|');
                    return p.Length == 2 && int.Parse(p[0]) > 0 && p[0] == p[1];
                }, 15000, 200);
                if (!loaded)
                    throw new StopException(StopCode.VerifyTimeout, "공람그룹 「" + g.Value + "」의 사람을 불러오지 못했어요. 공람지정 창을 확인해 주세요.");
            }

            // [▶] 오른쪽 표로
            _dlg.Page.PostCall(ca.Script("move"));
            // 체크된 그룹 사람(그룹 줄 빼고, 우리 기관 사람)이 표에 다 들어갔는지
            string want =
                "var top=(typeof topId!=='undefined')?String(topId):null;var q=document.getElementsByName(" + IePage.Js(groupName) + "),ids={},n=0;" +
                "for(var i=0;i<q.length;i++){var c=q[i];if(!c.checked)continue;var a=String(c.value||'').split('|');" +
                "if(a[" + lvlField + "]=='1')continue;if(top!==null&&a.length>24&&a[24]!==top)continue;var id=a[" + idField + "];if(id&&!ids[id]){ids[id]=1;n++;}}" +
                "var r=document.getElementsByName(" + IePage.Js(rowName) + "),have={};for(var j=0;j<r.length;j++){have[String(r[j].value||'').split('|')[0]]=1;}" +
                "var miss=0;for(var k in ids){if(!have[k])miss++;}return n+'|'+miss;";
            string last = null;
            bool moved = Waiter.Until(() =>
            {
                _alerts.Check(AlertContext);
                last = Eval(want, 5000);
                var p = last.Split('|');
                return p.Length == 2 && int.Parse(p[0]) > 0 && p[1] == "0";
            }, 15000, 200);
            if (!moved)
                throw new StopException(StopCode.VerifyTimeout, "공람그룹 사람을 오른쪽 공람자 목록에 넣지 못했어요. 공람지정 창을 확인해 주세요.");
            Log.Info("viewer.groups_added", plan.Groups.Count, Rows(rowName).Count - before.Count);
        }

        // ── 사람 ────────────────────────────────────────────────

        private void AddPeople(Screen ca, ViewerPlan plan, string cur, string rowName, ViewerResult res)
        {
            SwitchTab(ca, "orgTab", cur);
            string userName = ca.Name("userCheck");
            int idField = int.Parse(ca.OptionOr("userIdField", "7"));
            int nameField = int.Parse(ca.OptionOr("userNameField", "0"));

            foreach (var person in plan.People)
            {
                string id = (person.Key ?? "").Trim();
                string name = Clean(person.Value);
                if (id.Length > 0 && Rows(rowName).Any(k => string.Equals(k, id, StringComparison.OrdinalIgnoreCase))) continue;   // 이미 있음
                bool byId = id.Length > 0;
                if (!byId && name.Length == 0) { res.NotFound.Add(person.Value ?? ""); continue; }

                // 조직도 검색 (에듀파인 검색은 동기 호출이라 이 스크립트가 끝나면 나무가 그려져 있다. 못 찾으면 '조회된 내용이 없습니다.')
                string field = byId ? ca.OptionOr("searchById", "userId") : ca.OptionOr("searchByName", "userNm");
                string found = Eval(
                    "var f=document.forms[" + IePage.Js(ca.Name("searchForm")) + "];if(!f)return '!form';" +
                    "var s=f.elements[" + IePage.Js(ca.Name("searchField")) + "],v=f.elements[" + IePage.Js(ca.Name("searchValue")) + "],o=f.elements[" + IePage.Js(ca.Name("orgName")) + "];" +
                    "if(!s||!v)return '!form';var k=-1;for(var i=0;i<s.options.length;i++){if(s.options[i].value===" + IePage.Js(field) + "){k=i;break;}}if(k<0)return '!form';" +
                    "s.selectedIndex=k;v.value=" + IePage.Js(byId ? id : name) + ";if(o)o.value='';" +
                    _sel.CnrsAppn.Script("search") +
                    "var q=document.getElementsByName(" + IePage.Js(userName) + "),hit=[],ids={};" +
                    "for(var j=0;j<q.length;j++){var a=String(q[j].value||'').split('|');" +
                    (byId
                        ? "if(String(a[" + idField + "]||'').toLowerCase()===" + IePage.Js(id.ToLowerInvariant()) + ")hit.push(j);"
                        : "if(String(a[" + nameField + "]||'').replace(/^\\s+|\\s+$/g,'')===" + IePage.Js(name) + "){hit.push(j);ids[a[" + idField + "]]=1;}") +
                    "}" +
                    "var n=0;for(var x in ids)n++;" +
                    (byId ? "" : "if(n>1)return '!many';") +
                    "if(hit.length==0)return '';" +
                    // 다른 사람 체크는 풀고 이 사람만 체크
                    "for(var j=0;j<q.length;j++){var keep=false;for(var h=0;h<hit.length;h++)if(hit[h]===j)keep=true;if(q[j].checked&&!keep)q[j].checked=false;}" +
                    "var c=q[hit[0]];if(!c.checked)c.click();if(!c.checked)c.checked=true;" +
                    "return String(String(c.value||'').split('|')[" + idField + "]||'');", 30000);
                if (found == "!form")
                    throw new StopException(StopCode.NotFound, "공람지정 창의 사람 찾기 칸을 찾지 못했어요. 공람할 선생님은 직접 넣어 주세요.");
                if (found == "!many" || found.Length == 0)
                {
                    res.NotFound.Add(person.Value ?? "");
                    Log.Info("viewer.person_skip", found == "!many" ? "many" : "none");
                    continue;
                }
                if (Rows(rowName).Any(k => string.Equals(k, found, StringComparison.OrdinalIgnoreCase))) { UncheckUsers(userName); continue; }

                _dlg.Page.PostCall(ca.Script("move"));
                string fid = found;
                bool added = Waiter.Until(() =>
                {
                    _alerts.Check(AlertContext);
                    return Rows(rowName).Any(k => string.Equals(k, fid, StringComparison.OrdinalIgnoreCase));
                }, 10000, 150);
                if (!added)
                    throw new StopException(StopCode.VerifyTimeout, "공람할 선생님을 오른쪽 공람자 목록에 넣지 못했어요. 공람지정 창을 확인해 주세요.");
                UncheckUsers(userName);
            }
        }

        private void UncheckUsers(string userName) =>
            Eval("var q=document.getElementsByName(" + IePage.Js(userName) + ");for(var i=0;i<q.length;i++)if(q[i].checked)q[i].checked=false;return '1';", 5000);

        // ── 도움 ────────────────────────────────────────────────

        /// <summary>탭 머리 링크를 눌러 탭을 바꾸고, 그 탭이 Lcurrent가 됐는지 확인</summary>
        private void SwitchTab(Screen ca, string key, string cur)
        {
            string id = ca.Id(key);
            string isCur = "var t=document.getElementById(" + IePage.Js(id) + ");return t&&(' '+t.className+' ').indexOf(' '+" + IePage.Js(cur) + "+' ')>=0?'1':'0';";
            if (Eval(isCur, 5000) == "1") return;
            Eval("var t=document.getElementById(" + IePage.Js(id) + ");if(!t)return '0';var a=t.getElementsByTagName('a');if(a.length)a[0].click();else t.click();return '1';", 5000);
            bool ok = Waiter.Until(() => Eval(isCur, 5000) == "1", 5000, 100);
            if (!ok) throw new StopException(StopCode.VerifyTimeout, "공람지정 창의 탭을 바꾸지 못했어요. 공람은 직접 지정해 주세요.");
        }

        /// <summary>오른쪽 공람자 표의 줄 열쇠(사용자ID 또는 D@부서) 목록</summary>
        private List<string> Rows(string rowName)
        {
            string v = Eval("var r=document.getElementsByName(" + IePage.Js(rowName) + "),o=[];for(var i=0;i<r.length;i++)o.push(String(r[i].value||'').split('|')[0]);return o.join('\\n');", 5000);
            return v.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        /// <summary>공람지정 창에서 값을 돌려주는 스크립트를 실행하고 결과를 기다린다 (알림창은 허용 목록대로 처리)</summary>
        private string Eval(string body, int timeoutMs)
        {
            if (_dlg == null || !_dlg.IsAlive) throw new StopException(StopCode.WindowClosed, "공람지정 창이 닫혀서 멈췄어요. 공람은 직접 지정해 주세요.");
            string v = null;
            bool done = false;
            // 모든 스크립트는 여러 번 돌아도 결과가 같게 만들어 두었다 → 답이 없으면 창을 새로 찾아 한 번 더 보낸다
            for (int attempt = 0; attempt < 2 && v == null; attempt++)
            {
                if (attempt > 0)
                {
                    var fresh = _ca == null ? null : _wins.FindDialog(_ca);
                    if (fresh == null) break;
                    _dlg = fresh;
                    Log.Info("viewer.eval_retry");
                }
                string key = _dlg.Page.PostEval(body);
                var page = _dlg.Page;
                done = Waiter.Until(() =>
                {
                    _alerts.Check(AlertContext);
                    return (v = page.EvalResult(key)) != null || !_dlg.IsAlive;
                }, Math.Max(timeoutMs, 8000), 60);
                if (!_dlg.IsAlive) break;
            }
            if (v == null)
                throw new StopException(done ? StopCode.WindowClosed : StopCode.VerifyTimeout,
                    done ? "공람지정 창이 닫혀서 멈췄어요. 공람은 직접 지정해 주세요." : "공람지정 창이 응답하지 않아 멈췄어요. 공람지정 창을 확인해 주세요.");
            if (v.StartsWith("!ERR", StringComparison.Ordinal))
                throw new StopException(StopCode.ScriptError, "공람지정 창에서 오류가 나서 멈췄어요. 공람은 직접 지정해 주세요.");
            return v;
        }

        /// <summary>공람지정 창 말고 다른 웹 대화상자(결재경로설정·문서처리·과제카드 등)가 떠 있는가</summary>
        private bool OtherDialogOpen(Screen ca)
        {
            var mine = _wins.FindDialog(ca);
            foreach (var key in new[] { "reportCours", "docProcess", "taskCard" })
            {
                Screen s;
                if (!_sel.Screens.TryGetValue(key, out s) || string.IsNullOrEmpty(s.UrlContains)) continue;
                var d = _wins.FindDialog(s);
                if (d != null && (mine == null || d.TopHwnd != mine.TopHwnd)) return true;
            }
            return false;
        }

        private static string Clean(string s) =>
            string.Join(" ", (s ?? "").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
    }
}
