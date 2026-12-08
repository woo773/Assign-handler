using System;
using GongmunHelper.Automation.Alerts;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Logging;
using GongmunHelper.Automation.Steps;
using GongmunHelper.Automation.Windows;

namespace GongmunHelper.Automation.Scenarios
{
    /// <summary>
    /// 교감·부장: 결재대기 공문에서 결재경로(부장 → 담당자)를 [확인]까지 마친 뒤
    /// [문서처리](processdoc) → 문서처리 창(처리구분 '결재' 하나, 의견 빈칸)의 [확인] → 확인 알림 (2026-12-03 사용자 지시).
    /// 내 줄이 '업무관리자'면 처리구분이 '문서처리' 하나만 나오는 창이 뜬다 → 그때도 [확인] (2026-12-08 사용자 지시).
    /// [결재올림](sanctndoc)은 누르지 않는다. 허용 목록에 없는 알림창은 누르지 않고 멈춘다.
    /// </summary>
    public sealed class SanctnFinish
    {
        public const string AlertContext = "sanctnProcess";
        private readonly Selectors _sel;
        private readonly WxsWindows _wins;
        private readonly AlertGuard _alerts;

        public event Action<StepEvent> Progress;

        public SanctnFinish(Selectors sel, WxsWindows wins, AlertGuard alerts) { _sel = sel; _wins = wins; _alerts = alerts; }

        /// <summary>이 공문 창에서 쓸 수 있는가 (결재대기 카드이고 [문서처리]가 있음, 문서처리 창 설정이 있음)</summary>
        public static bool Applicable(Selectors sel, WxsScreen card)
        {
            var dc = sel.DocCard;
            var dp = sel.DocProcess;
            return dp != null && dp.Elements.ContainsKey("approve") && card.IsAlive && !dc.IsReceiptUrl(card.Page.Url)
                   && dc.HasElement("processDoc") && card.Page.Exists(dc.Id("processDoc"));
        }

        public void Run(WxsScreen card)
        {
            var dc = _sel.DocCard;
            var confirm = new DocProcessConfirm(_sel, _wins, _alerts);
            bool needConfirm = false;
            var steps = new[]
            {
                new Step
                {
                    Code = "sanctn.process",
                    Label = "[문서처리] 누르는 중",
                    Pre = () => Applicable(_sel, card),
                    PreFailMessage = "공문 창의 [문서처리] 버튼을 찾지 못했어요. 직접 처리해 주세요.",
                    Act = () => card.Page.PostClick(dc.Id("processDoc")),
                    // 문서처리 창(처리구분 '결재', 내 줄이 업무관리자면 하나뿐인 '문서처리')이 뜨거나, 창 없이 처리되어 공문 창이 닫힘
                    Verify = () => (needConfirm = confirm.IsOpenForApprove()) || !card.IsAlive,
                    TimeoutMs = 15000,
                    VerifyFailMessage = "[문서처리]를 눌렀는데 문서처리 창이 뜨지 않았어요. 공문 창을 확인해 주세요.",
                    AlertContext = AlertContext,
                },
                new Step
                {
                    Code = "sanctn.confirm",
                    Label = "문서처리 창 [확인]",
                    SkipIf = () => !needConfirm,
                    Act = () => confirm.RunApprove(card),
                    Verify = () => !card.IsAlive,
                    TimeoutMs = 15000,
                    VerifyFailMessage = "문서처리 창 [확인]을 눌렀는데 공문 창이 닫히지 않았어요. 화면을 확인해 주세요.",
                    AlertContext = AlertContext,
                },
            };
            var runner = new StepRunner(_sel.Timeouts.PollMs, ctx => _alerts.Check(ctx));
            runner.Progress += e => Progress?.Invoke(e);
            runner.Run(steps);
            Log.Info("sanctn.done");
        }
    }
}
