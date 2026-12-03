using System;

namespace GongmunHelper.Automation.Steps
{
    public enum StopCode
    {
        PreconditionFailed,
        VerifyTimeout,
        ScriptError,
        WindowClosed,
        UserChanged,
        AlertNotAllowed,
        AlertNeverAuto,
        Forbidden,
        NotFound,
        Ambiguous,
        OrderMismatch,
        ConfigError,
        Unexpected,
    }

    /// <summary>
    /// 자동화를 '그 자리에서' 멈출 때 던진다. 화면은 건드리지 않고 그대로 둔다.
    /// UserMessage: 사용자에게 보여 줄 쉬운 말. Detail: 화면 표시용 상세(알림 문구 등) — 로그에 쓰지 않는다.
    /// </summary>
    public sealed class StopException : Exception
    {
        public StopCode Code { get; }
        public string UserMessage { get; }
        public string Detail { get; }
        public string StepCode { get; internal set; }
        /// <summary>결재선 계획에서 몇 번째 사람 때문에 멈췄는지 (0부터, 사람과 상관없으면 -1). 화면 안내용.</summary>
        public int PersonIndex { get; set; } = -1;

        public StopException(StopCode code, string userMessage, string detail = null, Exception inner = null)
            : base(code.ToString(), inner)
        {
            Code = code;
            UserMessage = userMessage;
            Detail = detail;
        }
    }
}
