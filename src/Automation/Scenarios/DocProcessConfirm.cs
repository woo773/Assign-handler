using System;
using System.Collections.Generic;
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
    /// <summary>
    /// 문서처리 창의 마지막 [확인] (사용자 지시로 자동화, 2026-12-03).
    /// 사전조건: 문서처리 창(제목·주소 일치) · 처리구분이 '문서처리' 하나만 골라짐 · 의견 칸 비어 있음 ·
    /// 문서관리카드의 대국민공개여부가 사용자가 패널에서 본 값과 같음.
    /// 실행 뒤: 창이 닫히는지 확인. 허용 목록에 없는 알림창이 뜨면 누르지 않고 멈춘다.
    /// </summary>
    public sealed class DocProcessConfirm
    {
        private readonly Selectors _sel;
        private readonly WxsWindows _wins;
        private readonly AlertGuard _alerts;

        public DocProcessConfirm(Selectors sel, WxsWindows wins, AlertGuard alerts)
        {
            _sel = sel; _wins = wins; _alerts = alerts;
        }

        /// <summary>문서처리(본인 접수 공문 마무리). 성공하면 문서관리카드가 닫혔는지. 멈추면 StopException.</summary>
        public bool Run(WxsScreen docCard, string expectKind, IList<string> expectBasis) =>
            Press(docCard, "processDoc", "문서처리", "docProcess", () =>
            {
                // 대국민공개여부가 패널에서 본 그대로인지
                var d = new DocCardReader(_sel).ReadDisclosure(docCard.Page);
                if (d == null || expectKind == null || d.Kind != expectKind
                    || !d.Basis.OrderBy(x => x).SequenceEqual((expectBasis ?? new List<string>()).OrderBy(x => x)))
                    throw new StopException(StopCode.PreconditionFailed, "공개 여부가 패널에서 본 것과 달라서 [확인]을 누르지 않았어요. 다시 확인해 주세요.");
            });

        /// <summary>주무관 [접수] 뒤 뜨는 같은 창(처리구분 '접수')의 [확인].</summary>
        public bool RunAccept(WxsScreen docCard) => Press(docCard, "accept", "접수", "receipt", null);

        /// <summary>
        /// 교감·부장 결재대기 공문: 결재경로 지정 뒤 [문서처리] → 처리구분 '결재' 창의 [확인].
        /// 내 줄이 '업무관리자'면 같은 창에 처리구분이 '문서처리' 하나만 나온다 (2026-12-08 화면 확인·사용자 지시) →
        /// 그 경우도 [확인]. 다만 '문서처리'는 선택지가 그것 하나뿐일 때만 (결재·반송 등과 섞여 있으면 누르지 않음).
        /// </summary>
        public bool RunApprove(WxsScreen docCard) => Press(docCard, ApproveKinds, "결재", SanctnFinish.AlertContext, null);

        /// <summary>교감·부장 [문서처리] 뒤 [확인]해도 되는 처리구분: '결재', 또는 하나뿐인 '문서처리'</summary>
        private static readonly KindRule[] ApproveKinds = { new KindRule("approve", false), new KindRule("processDoc", true) };

        private sealed class KindRule
        {
            public readonly string Key;
            /// <summary>처리구분 선택지가 이것 하나뿐일 때만</summary>
            public readonly bool SoleOnly;
            public KindRule(string key, bool soleOnly) { Key = key; SoleOnly = soleOnly; }
        }

        /// <summary>창이 이미 떠 있거나 곧 뜨는가 (처리구분 kindKey가 골라진 채)</summary>
        public bool IsOpenFor(string kindKey) => IsOpenFor(new[] { new KindRule(kindKey, false) });

        /// <summary>교감·부장 결재: '결재' 또는 (선택지 하나뿐인) '문서처리'가 골라진 채 창이 떠 있는가</summary>
        public bool IsOpenForApprove() => IsOpenFor(ApproveKinds);

        private bool IsOpenFor(KindRule[] kinds)
        {
            var dp = _sel.DocProcess;
            if (dp == null) return false;
            var dlg = _wins.FindDialog(dp);
            return dlg != null && dlg.Page.Exists(dp.Id("submit")) && CheckedKind(dlg, dp, kinds) != null;
        }

        /// <summary>골라진 처리구분이 허용된 것이면 그 규칙, 아니면 null</summary>
        private static KindRule CheckedKind(WxsScreen dlg, Config.Screen dp, KindRule[] kinds)
        {
            int count = -1;
            foreach (var k in kinds)
            {
                if (!dp.Elements.ContainsKey(k.Key) || !IePage.IsChecked(dlg.Page.El(dp.Id(k.Key)))) continue;
                if (k.SoleOnly)
                {
                    if (count < 0) count = VisibleKindCount(dlg, dp);
                    if (count != 1) continue;
                }
                return k;
            }
            return null;
        }

        /// <summary>
        /// 보이는 처리구분 선택지 수. 창에는 결재·반송·문서처리 등 라디오가 모두 들어 있고, 쓸 수 없는 것은
        /// 감싼 SPAN이 display:none이다 (2026-12-08 화면 점검: 라디오 12개 중 '문서처리'를 감싼 SPAN만 보임).
        /// 라디오 자체는 꾸밈 때문에 늘 크기가 0이라 크기로는 알 수 없다 → 조상 중 display:none이 없는 것만 센다.
        /// </summary>
        private static int VisibleKindCount(WxsScreen dlg, Config.Screen dp)
        {
            try
            {
                dynamic q = dlg.Page.Document.getElementsByName(dp.Name("processKind"));
                int n = (int)q.length, visible = 0;
                for (int i = 0; i < n; i++)
                {
                    bool hidden = false;
                    dynamic e = q.item(i);
                    for (int d = 0; d < 30 && e != null && !hidden; d++)
                    {
                        string tag = null;
                        try { tag = (string)e.tagName; } catch { }
                        if (tag == null || tag == "BODY" || tag == "HTML") break;
                        try { hidden = (string)e.currentStyle.display == "none"; } catch { }
                        e = e.parentNode;
                    }
                    if (!hidden) visible++;
                }
                return visible;
            }
            catch { return -1; }
        }

        /// <summary>창 안 스크립트용: 보이는 처리구분 라디오 수 (위 VisibleKindCount와 같은 기준). 변수 q가 라디오 목록.</summary>
        private const string JsVisibleKinds =
            "var vis=0;for(var j=0;j<q.length;j++){var e=q[j],h=false;" +
            "while(e&&e.tagName&&e.tagName!=='BODY'&&e.tagName!=='HTML'){if(e.currentStyle&&e.currentStyle.display==='none'){h=true;break;}e=e.parentNode;}" +
            "if(!h)vis++;}";

        private bool Press(WxsScreen docCard, string kindKey, string kindLabel, string alertContext, Action extraCheck) =>
            Press(docCard, new[] { new KindRule(kindKey, false) }, kindLabel, alertContext, extraCheck);

        private bool Press(WxsScreen docCard, KindRule[] kinds, string kindLabel, string alertContext, Action extraCheck)
        {
            var dp = _sel.DocProcess ?? throw new StopException(StopCode.PreconditionFailed, "문서처리 창 설정이 없어서 [확인]은 직접 눌러 주세요.");
            if (!dp.Elements.ContainsKey(kinds[0].Key))
                throw new StopException(StopCode.PreconditionFailed, $"'{kindLabel}' 처리구분 설정이 없어서 [확인]은 직접 눌러 주세요.");
            WxsScreen dlg = null;
            KindRule kind = null;
            var t0 = System.Diagnostics.Stopwatch.StartNew();
            // 창이 '다 읽힐 때'(첨부 칸·외부 스크립트, 약 5초)까지 기다리지 않는다. [확인] 버튼이 있고 처리구분이 골라졌으면 바로
            // (누를 때 [확인] 함수가 준비됐는지는 아래에서 스크립트로 확인하고, 아직이면 잠깐 뒤 다시 누른다).
            Waiter.Until(() =>
            {
                dlg = _wins.FindDialog(dp);
                if (dlg == null) return false;
                return dlg.Page.Exists(dp.Id("submit")) && (kind = CheckedKind(dlg, dp, kinds)) != null;
            }, _sel.Timeouts.OpenDialogMs, 50, () => _alerts.Check(alertContext));
            if (kind == null) kind = kinds[0];
            string kindKey = kind.Key;
            if (dlg == null) throw new StopException(StopCode.PreconditionFailed, "처리 창을 찾지 못했어요. [확인]은 직접 눌러 주세요.");
            Log.Info(alertContext + ".dialog_found", (int)t0.ElapsedMilliseconds);

            extraCheck?.Invoke();

            // 사전조건 확인과 클릭을 창 안에서 한 번에 (창이 읽히는 중에는 밖에서 요소를 하나씩 읽으면 몇 초씩 걸린다).
            //   처리구분: 정한 것 하나만 · 의견 칸 비어 있음 · [확인] 함수 준비됨 → 그때만 [확인]
            // 조건이 맞지 않으면 누르지 않고 이유를 돌려준다. 누르면 확인 알림이 떠서 스크립트는 알림이 닫힌 뒤 'ok'로 끝난다.
            string readyFn = dp.Scripts != null && dp.Scripts.TryGetValue("readyFn", out var rf) && Screen.IsJsName(rf) ? rf : null;
            string script =
                "var q=document.getElementsByName(" + IePage.Js(dp.Name("processKind")) + "),c=[];" +
                "for(var i=0;i<q.length;i++){if(q[i].checked)c.push(q[i].id);}" +
                "if(c.length!==1||c[0]!==" + IePage.Js(dp.Id(kindKey)) + ")return 'kind';" +
                (kind.SoleOnly ? JsVisibleKinds + "if(vis!==1)return 'kind';" : "") +
                (dp.Elements.ContainsKey("opinion")
                    ? "var op=document.getElementById(" + IePage.Js(dp.Id("opinion")) + ");if(op&&String(op.value).replace(/\\s/g,'')!=='')return 'opinion';"
                    : "") +
                (readyFn != null ? "if(typeof " + readyFn + "!='function')return 'notready';" : "") +
                "var b=document.getElementById(" + IePage.Js(dp.Id("submit")) + ");if(!b)return 'nobutton';" +
                "b.click();return 'ok';";
            Log.Info(alertContext + ".checked", (int)t0.ElapsedMilliseconds);
            string key = dlg.Page.PostEval(script);
            string why = null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Waiter.Until(() =>
            {
                if (!dlg.IsAlive || _alerts.Current().Count > 0) return true;   // 눌림 (알림창은 아래에서 처리)
                string v = dlg.Page.EvalResult(key);
                if (v == null) return false;
                if (v == "ok") return true;
                if (v == "notready") { key = dlg.Page.PostEval(script); return false; }   // 준비 전 → 잠깐 뒤 다시
                why = v;
                return true;
            }, 8000, 100);
            if (why == "kind")
                throw new StopException(StopCode.PreconditionFailed, $"처리구분이 '{kindLabel}'가 아니어서 [확인]을 누르지 않았어요. 직접 확인해 주세요.");
            if (why == "opinion")
                throw new StopException(StopCode.PreconditionFailed, "의견이 적혀 있어서 [확인]은 직접 눌러 주세요.");
            if (why != null)
                throw new StopException(StopCode.PreconditionFailed, "처리 창의 [확인]을 누르지 못했어요. 직접 눌러 주세요.");
            Log.Info(alertContext + ".confirm_sent", (int)sw.ElapsedMilliseconds);

            // 창이 닫힐 때까지. 허용 목록에 없는 알림창은 누르지 않고 멈춘다.
            bool closed = Waiter.Until(() => !dlg.IsAlive, 15000, _sel.Timeouts.PollMs, () => _alerts.Check(alertContext));
            if (!closed) throw new StopException(StopCode.VerifyTimeout, "[확인]을 눌렀는데 처리 창이 닫히지 않았어요. 화면을 확인해 주세요.");
            // 문서관리카드가 닫히는지 본다 (닫히지 않아도 실패는 아님). 완료 알림("정상적으로 처리되었습니다…")이
            // 느린 PC에서는 늦게 뜨므로 넉넉히 기다리며 허용 목록 알림은 눌러 준다.
            bool cardClosed = Waiter.Until(() => !docCard.IsAlive, 20000, 150, () => _alerts.Check(alertContext));
            Log.Info(alertContext + ".confirmed", cardClosed);
            return cardClosed;
        }
    }
}
