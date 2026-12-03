using System;
using System.Diagnostics;
using System.Threading;

namespace GongmunHelper.Automation.Steps
{
    /// <summary>
    /// 조건 기반 대기. 고정 시간 Sleep 대신 '조건이 참이 될 때까지'(시간초과 있음) 짧게 확인한다.
    /// </summary>
    public static class Waiter
    {
        /// <summary>조건이 참이 되면 true, 시간초과면 false. 조건에서 난 예외는 '아직 아님'으로 본다.</summary>
        public static bool Until(Func<bool> condition, int timeoutMs, int pollMs = 80, Action onTick = null)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                onTick?.Invoke();   // 알림창 감시·중단 감지 (StopException을 던질 수 있음)
                bool ok;
                try { ok = condition(); }
                catch (StopException) { throw; }
                catch { ok = false; }
                if (ok) return true;
                if (sw.ElapsedMilliseconds >= timeoutMs) return false;
                Thread.Sleep(pollMs);
            }
        }
    }
}
