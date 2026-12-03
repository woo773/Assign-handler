using System;
using System.Collections.Generic;
using System.Linq;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Logging;
using GongmunHelper.Automation.Native;
using GongmunHelper.Automation.Steps;
using GongmunHelper.Automation.Windows;

namespace GongmunHelper.Automation.Alerts
{
    /// <summary>
    /// WXSClient의 알림창(#32770, '웹 페이지 메시지' 등)을 감시한다.
    /// 허용 목록 문구만 자동으로 버튼을 누르고(BM_CLICK, 창 활성화 없음), 그 외에는 멈춘다.
    /// </summary>
    public sealed class AlertGuard
    {
        private const string DialogClass = "#32770";
        private readonly WxsWindows _wins;
        private readonly AlertRules _rules;

        /// <summary>자동 처리한 알림 기록(완료 화면 표시용, 로그에는 남기지 않음).</summary>
        public List<string> AutoHandled { get; } = new List<string>();

        public AlertGuard(WxsWindows wins, AlertRules rules)
        {
            _wins = wins;
            _rules = rules;
        }

        public sealed class AlertInfo
        {
            public IntPtr Hwnd;
            public string Title;
            public string Text;
            public List<KeyValuePair<IntPtr, string>> Buttons = new List<KeyValuePair<IntPtr, string>>();
        }

        /// <summary>지금 떠 있는 알림창들.</summary>
        public List<AlertInfo> Current()
        {
            var list = new List<AlertInfo>();
            foreach (var top in _wins.TopWindows())
            {
                if (Win32.ClassOf(top) != DialogClass) continue;
                var info = new AlertInfo { Hwnd = top, Title = Win32.TextOf(top) };
                var texts = new List<string>();
                bool hostsPage = false;
                foreach (var c in Win32.ChildWindows(top))
                {
                    string cls = Win32.ClassOf(c);
                    // 문서관리카드도 #32770 창이다. IE 화면을 품은 창은 알림창이 아니다.
                    if (cls == _wins.IeServerClass) { hostsPage = true; break; }
                    if (cls == "Static" && Win32.IsWindowVisible(c))
                    {
                        string t = Win32.TextOf(c);
                        if (!string.IsNullOrWhiteSpace(t)) texts.Add(t);
                    }
                    else if (cls == "Button" && Win32.IsWindowVisible(c))
                    {
                        info.Buttons.Add(new KeyValuePair<IntPtr, string>(c, Win32.TextOf(c)));
                    }
                }
                // 알림창은 버튼이 있는 작은 대화상자다 (문서관리카드처럼 IE 화면을 품은 창, 버튼 없는 창은 빼기)
                if (hostsPage || info.Buttons.Count == 0) continue;
                info.Text = string.Join("\n", texts);
                list.Add(info);
            }
            return list;
        }

        /// <summary>
        /// 대기 중 주기적으로 부른다. 알림창이 없으면 아무 일도 하지 않는다.
        /// 허용된 알림이면 버튼을 누르고 true(처리함), 아니면 StopException.
        /// </summary>
        public bool Check(string context)
        {
            var alerts = Current();
            if (alerts.Count == 0) return false;

            foreach (var a in alerts)
            {
                var d = _rules.Decide(a.Text, context);
                if (!d.AutoPress)
                {
                    Log.Warn(d.NeverAutoHit ? "alert.never_auto" : "alert.not_allowed");
                    throw new StopException(
                        d.NeverAutoHit ? StopCode.AlertNeverAuto : StopCode.AlertNotAllowed,
                        d.NeverAutoHit
                            ? "결재 확인 창이 떠서 멈췄어요. 이 창은 직접 눌러 주세요."
                            : "예상하지 못한 알림창이 떠서 멈췄어요. 내용을 확인하고 직접 처리해 주세요.",
                        AlertRules.Normalize(a.Text));
                }

                var btn = a.Buttons.FirstOrDefault(b => Clean(b.Value) == Clean(d.Button));
                if (btn.Key == IntPtr.Zero)
                {
                    Log.Warn("alert.button_missing");
                    throw new StopException(StopCode.AlertNotAllowed,
                        "알림창의 버튼을 찾지 못해 멈췄어요. 직접 눌러 주세요.", AlertRules.Normalize(a.Text));
                }

                // 직전 확인: 같은 창이 아직 그대로인지
                if (!Win32.IsWindow(a.Hwnd) || Win32.ClassOf(a.Hwnd) != DialogClass)
                    continue;
                Win32.PostMessage(btn.Key, Win32.BM_CLICK, IntPtr.Zero, IntPtr.Zero);

                // 직후 검증: 창이 닫혔는지 (조건 대기)
                bool closed = Waiter.Until(() => !Win32.IsWindow(a.Hwnd) || !Win32.IsWindowVisible(a.Hwnd), 3000, 50);
                if (!closed)
                {
                    Log.Warn("alert.press_unverified");
                    throw new StopException(StopCode.AlertNotAllowed,
                        "알림창을 닫지 못해 멈췄어요. 직접 눌러 주세요.", AlertRules.Normalize(a.Text));
                }
                Log.Info("alert.auto_pressed");
                AutoHandled.Add(AlertRules.Normalize(a.Text));
            }
            return true;
        }

        private static string Clean(string s) => (s ?? "").Replace("&", "").Replace(" ", "").Trim();
    }
}
