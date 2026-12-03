using System;
using System.Collections.Generic;
using System.Diagnostics;
using GongmunHelper.Automation.Dom;
using GongmunHelper.Automation.Logging;

namespace GongmunHelper.Automation.Steps
{
    /// <summary>한 단계: 사전조건 → 실행 → 사후 검증.</summary>
    public sealed class Step
    {
        /// <summary>로그용 영문 코드 (예: line.open_dialog)</summary>
        public string Code { get; set; }
        /// <summary>진행 표시용 쉬운 말</summary>
        public string Label { get; set; }
        /// <summary>사전조건. false면 실행하지 않고 멈춘다. null이면 생략.</summary>
        public Func<bool> Pre { get; set; }
        public string PreFailMessage { get; set; }
        /// <summary>사전조건이 참이 될 때까지 기다리는 시간(느린 PC에서 화면이 덜 열린 경우). 0이면 한 번만 본다.</summary>
        public int PreWaitMs { get; set; }
        /// <summary>실행. 페이지 동작은 IePage.Post* 로 비동기 전송.</summary>
        public Action Act { get; set; }
        /// <summary>사후 검증 조건. 참이 될 때까지 TimeoutMs 동안 기다린다.</summary>
        public Func<bool> Verify { get; set; }
        public int TimeoutMs { get; set; } = 5000;
        public string VerifyFailMessage { get; set; }
        /// <summary>알림창 허용 목록의 context</summary>
        public string AlertContext { get; set; }
        /// <summary>건너뛰기 조건(이미 되어 있음 등). 참이면 실행·검증 없이 통과.</summary>
        public Func<bool> SkipIf { get; set; }
        /// <summary>검증을 기다리는 동안, 마지막 실행 뒤 이 시간이 지나도 변화가 없으면 다시 실행할지 본다. 0이면 다시 하지 않는다.</summary>
        public int RetryAfterMs { get; set; }
        /// <summary>다시 실행해도 안전한가 (예: 앞선 클릭이 끝났고 창이 하나도 안 떴다). null이면 다시 하지 않는다.</summary>
        public Func<bool> RetryIf { get; set; }
        public int MaxRetries { get; set; }
    }

    public enum StepState { Running, Done, Skipped, Stopped }

    public sealed class StepEvent
    {
        public int Index;
        public int Total;
        public Step Step;
        public StepState State;
        public long ElapsedMs;
        public StopException Stop;
    }

    public sealed class StepRunner
    {
        private readonly int _pollMs;
        private readonly Action<string> _tick;

        /// <param name="tick">대기 중 매번 호출 (context 전달). 알림창 감시·창 닫힘 감지에서 StopException을 던진다.</param>
        public StepRunner(int pollMs, Action<string> tick)
        {
            _pollMs = pollMs;
            _tick = tick;
        }

        public event Action<StepEvent> Progress;

        /// <summary>단계를 차례로 실행한다. 하나라도 실패하면 StopException으로 즉시 멈춘다.</summary>
        public void Run(IList<Step> steps)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                var s = steps[i];
                var sw = Stopwatch.StartNew();
                Raise(i, steps.Count, s, StepState.Running, 0, null);
                try
                {
                    _tick?.Invoke(s.AlertContext);

                    if (s.SkipIf != null && Safe(s.SkipIf))
                    {
                        Log.Info(s.Code + ".skip");
                        Raise(i, steps.Count, s, StepState.Skipped, sw.ElapsedMilliseconds, null);
                        continue;
                    }

                    if (s.Pre != null)
                    {
                        string pctx = s.AlertContext;
                        bool pre = s.PreWaitMs > 0
                            ? Waiter.Until(() => Safe(s.Pre), s.PreWaitMs, _pollMs, () => _tick?.Invoke(pctx))
                            : Safe(s.Pre);
                        if (!pre)
                            throw new StopException(StopCode.PreconditionFailed,
                                s.PreFailMessage ?? "진행할 수 있는 화면 상태가 아니어서 멈췄어요.");
                    }

                    Act(s);

                    if (s.Verify != null)
                    {
                        string ctx = s.AlertContext;
                        var last = Stopwatch.StartNew();
                        int retries = 0;
                        bool ok = Waiter.Until(s.Verify, s.TimeoutMs, _pollMs, () =>
                        {
                            _tick?.Invoke(ctx);
                            if (s.RetryAfterMs <= 0 || s.RetryIf == null || retries >= s.MaxRetries) return;
                            if (last.ElapsedMilliseconds < s.RetryAfterMs) return;
                            if (Safe(s.Verify) || !Safe(s.RetryIf)) return;
                            retries++;
                            Log.Info(s.Code + ".retry", retries);
                            Act(s);
                            last.Restart();
                        });
                        if (!ok)
                            throw new StopException(StopCode.VerifyTimeout,
                                s.VerifyFailMessage ?? "기대한 화면 변화가 없어서 멈췄어요.");
                    }

                    Log.Info(s.Code + ".ok", (int)sw.ElapsedMilliseconds);
                    Raise(i, steps.Count, s, StepState.Done, sw.ElapsedMilliseconds, null);
                }
                catch (StopException ex)
                {
                    ex.StepCode = s.Code;
                    Log.Warn(s.Code + ".stop", ex.Code, (int)sw.ElapsedMilliseconds);
                    Raise(i, steps.Count, s, StepState.Stopped, sw.ElapsedMilliseconds, ex);
                    throw;
                }
                catch (Exception ex)
                {
                    var stop = new StopException(StopCode.Unexpected, "예상하지 못한 오류로 멈췄어요.", null, ex) { StepCode = s.Code };
                    Log.Error(s.Code + ".unexpected");
                    Raise(i, steps.Count, s, StepState.Stopped, sw.ElapsedMilliseconds, stop);
                    throw stop;
                }
            }
        }

        private static void Act(Step s)
        {
            try { s.Act?.Invoke(); }
            catch (ForbiddenActionException ex)
            {
                throw new StopException(StopCode.Forbidden, "허용되지 않은 동작이라 멈췄어요.", null, ex);
            }
            catch (PageScriptException ex)
            {
                throw new StopException(StopCode.ScriptError, "공문 창에 명령을 보내지 못해 멈췄어요.", null, ex);
            }
        }

        private static bool Safe(Func<bool> f)
        {
            try { return f(); }
            catch (StopException) { throw; }
            catch { return false; }
        }

        private void Raise(int i, int n, Step s, StepState st, long ms, StopException stop) =>
            Progress?.Invoke(new StepEvent { Index = i, Total = n, Step = s, State = st, ElapsedMs = ms, Stop = stop });
    }
}
