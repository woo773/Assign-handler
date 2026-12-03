using System;
using GongmunHelper.Automation.Alerts;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Logging;
using GongmunHelper.Automation.Steps;
using GongmunHelper.Automation.Windows;

namespace GongmunHelper.Automation.Scenarios
{
    /// <summary>
    /// 주무관: 접수대기 공문에서 결재경로를 [확인]까지 마친 뒤 [접수](rcept) → 뜨는 처리 창(처리구분 '접수')의 [확인]
    /// (2026-12-03 사용자 지시).
    /// 사전조건: 접수대기 문서관리카드(receiptUrlContains)이고 [접수] 버튼이 있음. 처리 창은 '접수' 하나만 골라져 있고 의견이 비었을 때만.
    /// 검증: 공문 창이 닫히거나 접수 전 화면이 아니게 됨. 허용 목록에 없는 알림창은 누르지 않고 멈춘다.
    /// [담당확인요청](reqcnfm)은 여전히 금지.
    /// </summary>
    public sealed class ReceiptPress
    {
        private readonly Selectors _sel;
        private readonly WxsWindows _wins;
        private readonly AlertGuard _alerts;

        public event Action<StepEvent> Progress;

        public ReceiptPress(Selectors sel, WxsWindows wins, AlertGuard alerts) { _sel = sel; _wins = wins; _alerts = alerts; }

        public void Run(WxsScreen card)
        {
            var dc = _sel.DocCard;
            var confirm = new DocProcessConfirm(_sel, _wins, _alerts);
            Func<bool> received = () =>
            {
                if (!card.IsAlive) return true;
                string url = card.Page.Url;
                return url.Length > 0 && !dc.IsReceiptUrl(url);
            };
            bool needConfirm = false;
            var steps = new[]
            {
                new Step
                {
                    Code = "receipt.press",
                    Label = "[접수] 누르는 중",
                    Pre = () => card.IsAlive && dc.IsReceiptUrl(card.Page.Url) && dc.HasElement("receipt") && card.Page.Exists(dc.Id("receipt")),
                    PreFailMessage = "접수대기 공문 창의 [접수] 버튼을 찾지 못했어요. [접수]는 직접 눌러 주세요.",
                    Act = () => card.Page.PostClick(dc.Id("receipt")),
                    // 처리 창(처리구분 '접수')이 뜨거나, 창 없이 바로 접수됨
                    Verify = () => (needConfirm = confirm.IsOpenFor("accept")) || received(),
                    TimeoutMs = 15000,
                    VerifyFailMessage = "[접수]를 눌렀는데 접수 창이 뜨지 않았어요. 공문 창을 확인해 주세요.",
                    AlertContext = "receipt",
                },
                new Step
                {
                    Code = "receipt.confirm",
                    Label = "접수 창 [확인]",
                    SkipIf = () => !needConfirm,
                    Act = () => confirm.RunAccept(card),
                    Verify = received,
                    TimeoutMs = 15000,
                    VerifyFailMessage = "접수 창 [확인]을 눌렀는데 접수가 끝났는지 확인하지 못했어요. 공문 창을 확인해 주세요.",
                    AlertContext = "receipt",
                },
            };
            var runner = new StepRunner(_sel.Timeouts.PollMs, ctx => _alerts.Check(ctx));
            runner.Progress += e => Progress?.Invoke(e);
            runner.Run(steps);
            Log.Info("receipt.done");
        }
    }
}
