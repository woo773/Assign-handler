using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using GongmunHelper.Automation.Alerts;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Dom;
using GongmunHelper.Automation.Logging;
using GongmunHelper.Automation.Reading;
using GongmunHelper.Automation.Steps;
using GongmunHelper.Automation.Windows;

namespace GongmunHelper.Automation.Scenarios
{
    public sealed class ApprovalLineResult
    {
        /// <summary>결재경로설정 [확인]까지 마쳐 문서관리카드에 반영됨</summary>
        public bool Applied;
        /// <summary>[확인] 직전에서 계획대로 멈춤 (사람이 확인할 차례)</summary>
        public bool StoppedBeforeConfirm;
        public List<string> AutoHandledAlerts = new List<string>();
        public long ElapsedMs;
    }

    /// <summary>
    /// 설계서 6.2 결재선 지정 시나리오.
    /// 문서관리카드 → 결재경로설정 열기 → (사람마다) ID 검색·선택·추가 → 업무역할 → 순서 확인 → [확인] → 반영 확인.
    /// [결재올림]은 이 시나리오 어디에서도 누르지 않는다.
    /// </summary>
    public sealed class ApprovalLineScenario
    {
        private readonly Selectors _sel;
        private readonly WxsWindows _wins;
        private readonly AlertGuard _alerts;
        private readonly Screen _dc;
        private readonly Screen _rc;

        public event Action<StepEvent> Progress;

        public ApprovalLineScenario(Selectors sel, WxsWindows wins, AlertGuard alerts)
        {
            _sel = sel;
            _wins = wins;
            _alerts = alerts;
            _dc = sel.DocCard;
            _rc = sel.ReportCours;
        }

        public ApprovalLineResult Run(WxsScreen docCard, ApprovalLinePlan plan)
        {
            string invalid = plan.Validate();
            if (invalid != null) throw new StopException(StopCode.PreconditionFailed, invalid);

            var sw = Stopwatch.StartNew();
            var t = _sel.Timeouts;
            WxsScreen dlg = null;
            bool dialogExpected = false;
            var reader = new DocCardReader(_sel);
            List<string> linesBefore = null;

            // 대기 중 매번: 알림창 감시 + 창 닫힘 감지
            Action<string> tick = ctx =>
            {
                _alerts.Check(ctx);
                if (!docCard.IsAlive)
                    throw new StopException(StopCode.WindowClosed, "공문 창이 닫혀서 멈췄어요.");
                if (dialogExpected && (dlg == null || !dlg.IsAlive))
                    throw new StopException(StopCode.WindowClosed, "결재경로설정 창이 닫혀서 멈췄어요.");
            };

            var steps = new List<Step>();

            // 1. 결재경로설정 열기 (모달 → 비동기 클릭)
            // 느린 PC: 문서관리카드가 덜 열린 채 누르면 클릭이 먹히지 않는다 → 다 열릴 때까지 기다렸다가 누르고,
            // 그래도 창이 안 뜨면 '앞선 클릭 스크립트가 끝났고(모달 안에 갇혀 있지 않음) 창이 하나도 없을 때만' 다시 누른다.
            string clickToken = null;
            steps.Add(new Step
            {
                Code = "line.open_dialog",
                Label = "결재경로설정 창 여는 중",
                Pre = () => _dc.MatchesUrl(docCard.Page.Url) && docCard.Page.IsComplete
                            && docCard.Page.Exists(_dc.Id("apprProperty")),
                PreWaitMs = t.CardReadyMs,
                PreFailMessage = "문서관리카드에서 결재경로 버튼을 찾지 못했어요. 공문이 다 열린 뒤 다시 눌러 주세요.",
                SkipIf = () => (dlg = _wins.FindDialog(_rc)) != null,
                Act = () =>
                {
                    if (linesBefore == null) linesBefore = reader.ApprLineRows(docCard.Page);
                    clickToken = docCard.Page.PostClick(_dc.Id("apprProperty"));
                },
                Verify = () => (dlg = _wins.FindDialog(_rc)) != null && dlg.Page.IsComplete
                               && dlg.Page.Exists(_rc.Id("acceptLine")),
                TimeoutMs = t.OpenLineDialogMs,
                RetryAfterMs = t.LineClickRetryMs,
                MaxRetries = t.LineClickMaxRetries,
                RetryIf = () => clickToken != null && docCard.Page.PostResult(clickToken) != null
                                && _wins.FindDialog(_rc) == null
                                && docCard.Page.IsComplete && docCard.Page.Exists(_dc.Id("apprProperty")),
                VerifyFailMessage = "결재경로설정 창이 열리지 않았어요. 공문 창이 다 열렸는지 확인하고 다시 눌러 주세요.",
                AlertContext = "openDialog",
            });
            steps.Add(new Step
            {
                Code = "line.dialog_ready",
                Label = "결재경로설정 창 확인",
                Act = () =>
                {
                    if (linesBefore == null) linesBefore = reader.ApprLineRows(docCard.Page);
                    dialogExpected = true;
                },
                Verify = () => dlg.Page.Exists(_rc.Id("searchKind")) && dlg.Page.Exists(_rc.Id("userId"))
                               && dlg.Page.Exists(_rc.Id("userListFrame"))
                               && (plan.People.All(pp => pp.HasUserId) || dlg.Page.Exists(_rc.Id("userName"))),
                TimeoutMs = Math.Max(t.OpenDialogMs, t.OpenLineDialogMs / 2),
                VerifyFailMessage = "결재경로설정 창의 검색칸을 찾지 못했어요.",
            });

            // 2~4. 사람마다 검색 → 선택 → 추가
            // [추가]한 사람은 지금 처리자(교감 등, 순번 1) 바로 위 순번 2 자리에 들어간다 (2026-12-08 화면 확인:
            // 부장 → 담당자 차례로 넣으면 담당자 2, 부장 3이 됨). 그래서 마지막 사람(담당자)부터 거꾸로 넣어
            // 순번 2 = 부장(업무관리자), 순번 3 = 담당자(업무담당자)가 되게 한다. i는 계획 안 번호 그대로.
            int searching = -1;
            for (int i = plan.People.Count - 1; i >= 0; i--)
            {
                var p = plan.People[i];
                int who = i;
                // 사용자ID는 이름 검색으로 이번에 알아낼 수 있으므로 쓸 때마다 읽는다
                Func<string> uid = () => (p.UserId ?? "").Trim();
                Func<string> chargeId = () => _rc.Template("chargeSelect", uid());
                Func<bool> alreadyInLine = () => uid().Length > 0 && dlg.Page.Exists(chargeId());
                var tokens = new List<string>();
                // 결과 라디오에 id가 없는 화면: 사용자ID → 결과 표의 줄 번호
                var rowOfUid = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                string rowsKey = null;

                if (p.HasUserId)
                {
                    steps.Add(new Step
                    {
                        Code = "line.search",
                        Label = $"{i + 1}번째 사람 찾는 중",
                        SkipIf = alreadyInLine,
                        Act = () =>
                        {
                            searching = who;
                            tokens.Clear();
                            tokens.Add(dlg.Page.PostSelectByText(_rc.Id("searchKind"), _rc.Option("searchKindById")));
                            tokens.Add(dlg.Page.PostSetValue(_rc.Id("userId"), uid()));
                            tokens.Add(dlg.Page.PostCall(_rc.Script("search")));
                        },
                        Verify = () =>
                        {
                            FailIfScriptError(dlg.Page, tokens);
                            dynamic r = UserRadio(dlg, uid());
                            if (r != null) return true;
                            // 결과 라디오에 id가 없는 화면(교육지원청 등): 줄의 클릭 명령에서 사용자ID를 찾는다
                            var radios = FreshUsers(dlg);
                            if (radios == null || radios.Count == 0 || !radios.All(u => string.IsNullOrEmpty(u.id))) return false;
                            if (rowsKey == null) { rowsKey = dlg.Page.PostEval(RowUsersScript()); return false; }
                            string v = dlg.Page.EvalResult(rowsKey);
                            if (v == null) return false;
                            rowsKey = null;
                            if (v.StartsWith("!", StringComparison.Ordinal)) return false;
                            ParseRowUsers(v, rowOfUid);
                            return rowOfUid.ContainsKey(uid());
                        },
                        TimeoutMs = t.SearchMs,
                        VerifyFailMessage = "사용자ID로 사람을 찾지 못했어요. 담당자 탭에서 ID를 확인해 주세요.",
                        AlertContext = "search",
                    });
                }
                else
                {
                    // 사용자ID를 모르면 이름으로 찾는다. 이름이 같은 사람이 한 명뿐이면 그 사람의 ID로 이어 가고,
                    // 여럿이면(동명이인) 누구인지 알 수 없으니 멈추고 ID를 넣어 달라고 한다.
                    steps.Add(new Step
                    {
                        Code = "line.search_name",
                        Label = $"{i + 1}번째 사람 이름으로 찾는 중",
                        Act = () =>
                        {
                            searching = who;
                            MarkResultsStale(dlg);
                            tokens.Clear();
                            tokens.Add(dlg.Page.PostSelectByText(_rc.Id("searchKind"), _rc.Option("searchKindByName")));
                            tokens.Add(dlg.Page.PostSetValue(_rc.Id("userName"), p.Name));
                            tokens.Add(dlg.Page.PostCall(_rc.Script("search")));
                        },
                        Verify = () =>
                        {
                            FailIfScriptError(dlg.Page, tokens);
                            var users = FreshUsers(dlg);
                            if (users == null || users.Count == 0) return false;     // 새 검색 결과를 기다림
                            // 교육지원청 등: 결과 라디오에 id(사용자ID)가 없고, 줄의 클릭 명령(onclickName)에만 사용자ID가 있다
                            if (users.All(u => string.IsNullOrEmpty(u.id)))
                            {
                                if (rowsKey == null) { rowsKey = dlg.Page.PostEval(RowUsersScript()); return false; }
                                string v = dlg.Page.EvalResult(rowsKey);
                                if (v == null) return false;
                                rowsKey = null;
                                if (v.StartsWith("!", StringComparison.Ordinal)) return false;
                                users = ParseRowUsers(v, rowOfUid);
                                if (users.Count == 0) return false;
                            }
                            string id = ApprovalLinePlan.PickByName(users, p.Name, out int count);
                            if (count > 1)
                                throw new StopException(StopCode.Ambiguous,
                                    $"{who + 1}번째 사람과 이름이 같은 사람이 에듀파인에 {count}명 있어요. 누구인지 알 수 있게 담당자 탭에서 이 사람의 에듀파인 사용자ID를 넣어 주세요.")
                                    { PersonIndex = who };
                            if (id == null)
                                throw new StopException(StopCode.NotFound,
                                    $"{who + 1}번째 사람을 에듀파인에서 이름으로 찾지 못했어요. 담당자 탭에서 이름을 확인하거나 에듀파인 사용자ID를 넣어 주세요.")
                                    { PersonIndex = who };
                            if (plan.People.Any(o => o != p && string.Equals((o.UserId ?? "").Trim(), id, StringComparison.OrdinalIgnoreCase)))
                                throw new StopException(StopCode.Ambiguous,
                                    $"{who + 1}번째 사람이 결재선의 다른 사람과 같은 에듀파인 사용자로 찾아졌어요. 담당자 탭에서 사용자ID를 확인해 주세요.")
                                    { PersonIndex = who };
                            p.UserId = id;
                            p.ResolvedByName = true;
                            return true;
                        },
                        TimeoutMs = t.SearchMs,
                        VerifyFailMessage = $"{i + 1}번째 사람을 에듀파인에서 이름으로 찾지 못했어요. 담당자 탭에서 이름을 확인하거나 에듀파인 사용자ID를 넣어 주세요.",
                        AlertContext = "search",
                    });
                }

                steps.Add(new Step
                {
                    Code = "line.select",
                    Label = $"{i + 1}번째 사람 선택",
                    SkipIf = alreadyInLine,
                    Pre = () =>
                    {
                        if (rowOfUid.ContainsKey(uid())) return RowRadio(dlg, rowOfUid[uid()]) != null;
                        dynamic r = UserRadio(dlg, uid());
                        if (r == null) return false;
                        // 이름으로 찾은 사람은 이미 이름이 정확히 같은 한 명만 골랐다. 직위 표기는 업무분장표와
                        // 에듀파인이 자주 달라('부장'↔'교사') 이중 확인은 ID로 찾은 사람에게만 한다.
                        if (!p.ResolvedByName && !string.IsNullOrEmpty(p.ExpectedTitle))
                        {
                            string title = IePage.Attr(r, "title") ?? IePage.Prop(r, "title");
                            if (!SameTitle(title, p.ExpectedTitle))
                                throw new StopException(StopCode.Ambiguous,
                                    "찾은 사람의 이름·직위가 업무분장표와 달라서 멈췄어요.", null);
                        }
                        return true;
                    },
                    PreFailMessage = "검색 결과에서 사람을 찾지 못했어요.",
                    Act = () =>
                    {
                        tokens.Clear();
                        if (rowOfUid.TryGetValue(uid(), out int row))
                        {
                            // 화면과 같은 줄 클릭(onItemClick) — 그 줄의 명령에 이 사용자ID가 있는지 먼저 확인
                            tokens.Add(dlg.Page.Post(
                                "var r=document.getElementById(" + IePage.Js(_rc.Id("userListFrame")) + ").contentWindow.document.getElementById(" + IePage.Js(_rc.Id("userListTable")) + ").rows[" + row + "];" +
                                "if(String(r.onclickName||'').indexOf(\"onItemClick('\"+" + IePage.Js(uid()) + "+\"'\")!==0)throw 'mismatch';r.onclick();"));
                            return;
                        }
                        var frame = dlg.Page.Frame(_rc.Id("userListFrame"));
                        tokens.Add(frame.PostClick(uid()));
                    },
                    Verify = () =>
                    {
                        FailIfScriptError(dlg.Page, tokens);
                        return rowOfUid.TryGetValue(uid(), out int row)
                            ? IePage.IsChecked(RowRadio(dlg, row))
                            : IePage.IsChecked(UserRadio(dlg, uid()));
                    },
                    TimeoutMs = t.AddMs,
                    VerifyFailMessage = "검색 결과에서 사람을 선택하지 못했어요.",
                    AlertContext = "select",
                });

                steps.Add(new Step
                {
                    Code = "line.add",
                    Label = $"{i + 1}번째 사람 결재선에 추가",
                    SkipIf = alreadyInLine,
                    Act = () =>
                    {
                        tokens.Clear();
                        tokens.Add(dlg.Page.PostCall(_rc.Script("add")));
                    },
                    Verify = () =>
                    {
                        FailIfScriptError(dlg.Page, tokens);
                        return ChargeIdsInLine(dlg).Contains(chargeId(), StringComparer.OrdinalIgnoreCase);
                    },
                    TimeoutMs = t.AddMs,
                    VerifyFailMessage = "결재선에 사람이 추가되지 않았어요.",
                    AlertContext = "add",
                });
            }

            // 5·7. 업무역할: 계획한 사람은 계획대로, 그 밖의 업무담당자는 업무관리자로
            string manager = _rc.Option("chargeManager"), handler = _rc.Option("chargeHandler");
            Func<Dictionary<string, string>> wantedRoles = () =>
            {
                var want = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var cid in ChargeIdsInLine(dlg))
                {
                    var planned = plan.People.FirstOrDefault(pp =>
                        string.Equals(_rc.Template("chargeSelect", pp.UserId.Trim()), cid, StringComparison.OrdinalIgnoreCase));
                    if (planned != null)
                        want[cid] = planned.Role == LineRole.Handler ? handler : manager;
                    else if (Trim(dlg.Page.Text(cid)) == handler)
                        want[cid] = manager;
                }
                return want;
            };
            var roleTokens = new List<string>();
            Dictionary<string, string> roleTargets = null;
            steps.Add(new Step
            {
                Code = "line.roles",
                Label = "업무역할 지정",
                Act = () =>
                {
                    roleTargets = wantedRoles();
                    roleTokens.Clear();
                    foreach (var kv in roleTargets)
                        if (Trim(dlg.Page.Text(kv.Key)) != kv.Value)
                            roleTokens.Add(dlg.Page.PostSelectByText(kv.Key, kv.Value));
                },
                Verify = () =>
                {
                    FailIfScriptError(dlg.Page, roleTokens);
                    return roleTargets.All(kv => Trim(dlg.Page.Text(kv.Key)) == kv.Value);
                },
                TimeoutMs = t.AddMs,
                VerifyFailMessage = "업무역할을 지정하지 못했어요.",
                AlertContext = "roles",
            });

            // 6. 순서 확인 (부장 → 담당자, 담당자가 맨 마지막 순번)
            // 결재선 표는 순번이 큰 사람이 위에 있다 (맨 위 = 마지막 처리자). 그래서 표 위에서부터 읽으면
            // 담당자가 맨 위(0), 그 아래가 부장 — 계획 순서(부장 → 담당자)와 거꾸로여야 한다.
            // `확인 필요`: fncUp/fncDown 사용 전 '줄 선택' 방식 점검 전이라, 지금은 순서가 다르면 멈춘다.
            steps.Add(new Step
            {
                Code = "line.order",
                Label = "결재 순서 확인",
                Pre = () =>
                {
                    var ids = ChargeIdsInLine(dlg);
                    var pos = plan.People.Select(pp =>
                        ids.FindIndex(x => string.Equals(x, _rc.Template("chargeSelect", pp.UserId.Trim()), StringComparison.OrdinalIgnoreCase))).ToList();
                    if (!ApprovalLinePlan.OrderOk(pos)) return false;
                    var handlers = ids.Where(x => Trim(dlg.Page.Text(x)) == handler).ToList();
                    return handlers.Count == 1;
                },
                PreFailMessage = "결재 순서나 업무담당자가 기대와 달라서 멈췄어요. 결재경로설정 창에서 순서를 확인해 주세요.",
            });

            // 8. [확인] → 창 닫힘 + 문서관리카드 반영
            if (!plan.StopBeforeConfirm)
            {
                // 느린 PC: 역할을 바꾼 직후 바로 누르면 [확인]이 먹히지 않을 때가 있다 (화면이 역할 변경을 처리하는 중).
                // 창이 다 읽혔고, [확인]이 보이고, 결재선·역할이 0.4초 동안 그대로일 때 누른다.
                string lastSnap = null;
                var quiet = Stopwatch.StartNew();
                Func<bool> settled = () =>
                {
                    if (!dlg.Page.IsComplete || !IePage.IsVisible(dlg.Page.El(_rc.Id("verify")))) { lastSnap = null; return false; }
                    var ids = ChargeIdsInLine(dlg);
                    string snap = string.Join("|", ids.Select(x => x + "=" + Trim(dlg.Page.Text(x))));
                    if (roleTargets != null && !roleTargets.All(kv => Trim(dlg.Page.Text(kv.Key)) == kv.Value)) { lastSnap = null; return false; }
                    if (snap != lastSnap) { lastSnap = snap; quiet.Restart(); return false; }
                    return quiet.ElapsedMilliseconds >= 400;
                };
                string confirmToken = null;
                bool closedSeen = false;
                steps.Add(new Step
                {
                    Code = "line.confirm",
                    Label = "결재경로 확정",
                    Pre = settled,
                    PreWaitMs = Math.Max(t.LineSettleMs, 1000),
                    PreFailMessage = "결재경로설정 창이 준비되지 않아 [확인]을 누르지 않았어요. 결재선을 확인하고 [확인]을 직접 눌러 주세요.",
                    Act = () =>
                    {
                        dialogExpected = false;
                        if (confirmToken != null && !dlg.IsAlive) return;   // 다시 누르기 직전에 창이 닫힘 → 누르지 않음
                        confirmToken = dlg.Page.PostClick(_rc.Id("verify"));
                    },
                    Verify = () =>
                    {
                        if (dlg.IsAlive) return false;
                        if (!closedSeen) { closedSeen = true; Log.Info("line.confirm_closed"); }
                        var now = reader.ApprLineRows(docCard.Page);
                        if (linesBefore != null && now.SequenceEqual(linesBefore)) return false;
                        string all = string.Join(" ", now);
                        return plan.People.All(pp => pp.Name == null || all.IndexOf(pp.Name, StringComparison.Ordinal) >= 0);
                    },
                    TimeoutMs = Math.Max(t.LineConfirmMs, t.CloseDialogMs),
                    // 클릭 스크립트가 끝났는데(=[확인] 처리가 돌고 있지 않음) 창이 그대로일 때만 다시 누른다.
                    // 처리 중이면 스크립트가 끝나지 않으므로 겹쳐 누르지 않는다.
                    RetryAfterMs = t.LineConfirmRetryMs,
                    MaxRetries = t.LineConfirmMaxRetries,
                    RetryIf = () => confirmToken != null && dlg.IsAlive && dlg.Page.PostResult(confirmToken) != null
                                    && dlg.Page.IsComplete && IePage.IsVisible(dlg.Page.El(_rc.Id("verify"))),
                    VerifyFailMessage = "결재경로설정 [확인]이 끝나지 않았어요. 창이 열려 있으면 [확인]을 직접 눌러 주시고, 닫혔으면 문서관리카드의 결재선을 확인해 주세요.",
                    AlertContext = "confirm",
                });
            }

            var runner = new StepRunner(t.PollMs, tick);
            runner.Progress += e => Progress?.Invoke(e);
            try { runner.Run(steps); }
            catch (StopException ex) when (ex.PersonIndex < 0 && searching >= 0
                                           && (ex.StepCode == "line.search" || ex.StepCode == "line.search_name"))
            {
                ex.PersonIndex = searching;   // 화면에서 '누구' 때문에 멈췄는지 알려 주려고
                throw;
            }

            Log.Info(plan.StopBeforeConfirm ? "line.ready_for_confirm" : "line.applied", (int)sw.ElapsedMilliseconds);
            return new ApprovalLineResult
            {
                Applied = !plan.StopBeforeConfirm,
                StoppedBeforeConfirm = plan.StopBeforeConfirm,
                AutoHandledAlerts = _alerts.AutoHandled.ToList(),
                ElapsedMs = sw.ElapsedMilliseconds,
            };
        }

        // ── 결재경로설정 창 읽기 도우미 ───────────────────────────

        /// <summary>검색 결과 iframe에서 id = 사용자ID 이고 name = partSelRadio 인 라디오.</summary>
        private dynamic UserRadio(WxsScreen dlg, string uid)
        {
            var frame = dlg.Page.Frame(_rc.Id("userListFrame"));
            if (frame == null) return null;
            dynamic r = frame.El(uid);
            if (r == null) return null;
            string name = IePage.Attr(r, "name") ?? IePage.Prop(r, "name");
            return string.Equals(name, _rc.Name("userRadio"), StringComparison.OrdinalIgnoreCase) ? r : null;
        }

        private const char Sep = '\u0001';

        /// <summary>
        /// 결과 표의 줄마다 '줄번호 SEP 사용자ID SEP 라디오 title SEP 성명 칸' (읽기 전용). 사용자ID는 줄의 클릭 명령
        /// onclickName = "onItemClick('ID', …)"에서 꺼낸다 (화면 스크립트가 만든 속성이라 스크립트 안에서만 보인다).
        /// </summary>
        private string RowUsersScript() =>
            "var t=document.getElementById(" + IePage.Js(_rc.Id("userListFrame")) + ").contentWindow.document.getElementById(" + IePage.Js(_rc.Id("userListTable")) + ");" +
            "if(!t)return '!NOTABLE';var o=[];" +
            "for(var i=0;i<t.rows.length;i++){var r=t.rows[i];var q=r.getElementsByTagName('INPUT');var rad=null;" +
            "for(var j=0;j<q.length;j++){if(q[j].name==" + IePage.Js(_rc.Name("userRadio")) + "){rad=q[j];break;}}" +
            "if(!rad)continue;var m=/^onItemClick\\('([^']*)'/.exec(String(r.onclickName||''));if(!m)continue;" +
            "var c=r.cells.length?r.cells[r.cells.length-1].innerText:'';" +
            "o.push(i+'\\u0001'+m[1]+'\\u0001'+(rad.title||'')+'\\u0001'+c);}" +
            "return o.join('\\n');";

        /// <summary>RowUsersScript 결과 → (사용자ID, 이름 후보) 목록과 사용자ID → 줄 번호</summary>
        public static List<(string id, string title)> ParseRowUsers(string v, Dictionary<string, int> rowOfUid)
        {
            var list = new List<(string id, string title)>();
            foreach (var line in (v ?? "").Split('\n'))
            {
                var f = line.Split(Sep);
                if (f.Length < 4 || !int.TryParse(f[0], out int row) || string.IsNullOrWhiteSpace(f[1])) continue;
                string id = f[1].Trim();
                rowOfUid[id] = row;
                list.Add((id, f[2]));
                list.Add((id, f[3].Trim()));
            }
            return list;
        }

        /// <summary>결과 표 n번째 줄의 사용자 라디오</summary>
        private dynamic RowRadio(WxsScreen dlg, int row)
        {
            var frame = dlg.Page.Frame(_rc.Id("userListFrame"));
            dynamic table = frame?.El(_rc.Id("userListTable"));
            if (table == null) return null;
            try
            {
                dynamic tr = table.rows.item(row);
                foreach (var e in IePage.Tags(tr, "INPUT"))
                    if (string.Equals((string)(IePage.Attr(e, "name") ?? IePage.Prop(e, "name")), _rc.Name("userRadio"), StringComparison.OrdinalIgnoreCase))
                        return e;
            }
            catch { }
            return null;
        }

        /// <summary>검색 결과 iframe의 사용자 라디오(name = partSelRadio)들.</summary>
        private List<dynamic> UserRadios(IePage frame)
        {
            var list = new List<dynamic>();
            foreach (var el in IePage.Tags(frame.Document, "INPUT"))
            {
                string name = IePage.Attr(el, "name") ?? IePage.Prop(el, "name");
                if (string.Equals(name, _rc.Name("userRadio"), StringComparison.OrdinalIgnoreCase)) list.Add(el);
            }
            return list;
        }

        private const string StaleAttr = "data-gh-stale";

        /// <summary>
        /// 이름 검색을 보내기 전에, 지금 보이는 검색 결과(처음 열 때 나오는 우리 부서 목록이나 앞 사람 검색 결과)에
        /// 표시를 해 둔다. 표시 없는 결과가 나와야 새 검색 결과로 본다 — 일부만 보고 '한 명뿐'이라고 착각하지 않게.
        /// </summary>
        private void MarkResultsStale(WxsScreen dlg)
        {
            var frame = dlg.Page.Frame(_rc.Id("userListFrame"));
            if (frame == null) return;
            foreach (var r in UserRadios(frame))
            {
                try { r.setAttribute(StaleAttr, "1"); } catch { }
            }
        }

        /// <summary>
        /// 새 검색 결과의 (사용자ID, title) 목록. 아직 예전 결과이거나 결과 창을 읽는 중이면 null.
        /// </summary>
        private List<(string id, string title)> FreshUsers(WxsScreen dlg)
        {
            var frame = dlg.Page.Frame(_rc.Id("userListFrame"));
            if (frame == null || !frame.IsComplete) return null;
            var radios = UserRadios(frame);
            if (radios.Count == 0) return new List<(string, string)>();
            if (radios.Any(r => IePage.Attr(r, StaleAttr) != null)) return null;
            // 이름은 라디오 title('이름(직위)')에 있거나, 없으면 같은 줄 성명 칸('오은영 (mins****)')에 있다 → 둘 다 후보로
            var list = new List<(string id, string title)>();
            foreach (var r in radios)
            {
                string id = (string)(IePage.Prop(r, "id") ?? "");
                list.Add((id, (string)(IePage.Attr(r, "title") ?? IePage.Prop(r, "title") ?? "")));
                dynamic tr = r;
                try
                {
                    for (int k = 0; k < 8 && tr != null && !string.Equals((string)tr.tagName, "TR", StringComparison.OrdinalIgnoreCase); k++) tr = tr.parentElement;
                    if (tr != null)
                        foreach (var td in IePage.Tags(tr, "TD"))
                        {
                            string t = IePage.TextOf(td);
                            if (!string.IsNullOrWhiteSpace(t)) list.Add((id, t.Trim()));
                        }
                }
                catch { }
            }
            return list;
        }

        /// <summary>접수 결재선 표 안 업무역할 선택칸(name=charge)들의 id, 위에서부터 순서대로.</summary>
        private List<string> ChargeIdsInLine(WxsScreen dlg)
        {
            var ids = new List<string>();
            dynamic table = dlg.Page.El(_rc.Id("acceptLine"));
            foreach (var s in IePage.Tags(table, "SELECT"))
            {
                string name = IePage.Attr(s, "name") ?? IePage.Prop(s, "name");
                string id = IePage.Prop(s, "id");
                if (string.Equals(name, _rc.Name("chargeSelect"), StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(id))
                    ids.Add(id);
            }
            return ids;
        }

        private static void FailIfScriptError(IePage page, List<string> tokens)
        {
            foreach (var tk in tokens)
                if (page.PostResult(tk) == false)
                    throw new StopException(StopCode.ScriptError, "공문 창에서 명령이 실행되지 않아 멈췄어요.");
        }

        /// <summary>'이름(직위)' 비교. 직위 '교사'와 '부장교사'는 같게 본다 (명단과 에듀파인 표기가 학교마다 다름)</summary>
        private static bool SameTitle(string a, string b) =>
            string.Equals(TitleKey(a), TitleKey(b), StringComparison.Ordinal);

        private static string TitleKey(string s) => Compact(s).Replace("(부장교사)", "(교사)");

        private static string Compact(string s) => (s ?? "").Replace(" ", "").Replace(" ", "").Trim();
        private static string Trim(string s) => (s ?? "").Trim();
    }
}
