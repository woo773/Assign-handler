using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace GongmunHelper.Automation.Config
{
    /// <summary>data/alerts.json 모델. 허용 목록과 '항상 멈춤' 목록.</summary>
    public sealed class AlertRules
    {
        [JsonProperty("version")] public string Version { get; set; }
        [JsonProperty("allow")] public List<AllowedAlert> Allow { get; set; } = new List<AllowedAlert>();
        [JsonProperty("neverAuto")] public List<string> NeverAuto { get; set; } = new List<string>();

        public static AlertRules Load(string path) => Parse(File.ReadAllText(path));

        public static AlertRules Parse(string json)
        {
            var r = JsonConvert.DeserializeObject<AlertRules>(json) ?? new AlertRules();
            if (r.Allow == null) r.Allow = new List<AllowedAlert>();
            if (r.NeverAuto == null) r.NeverAuto = new List<string>();
            return r;
        }

        /// <summary>
        /// 알림 문구를 판정한다. neverAuto가 최우선, 그다음 허용 목록 '정확히 일치'(앞뒤 공백·줄바꿈 정리 후).
        /// context가 지정된 허용 항목은 같은 context에서만 허용된다.
        /// </summary>
        public AlertDecision Decide(string text, string context)
        {
            string norm = Normalize(text);
            // neverAuto보다 앞서는 허용: 정한 단계(context)에서, 문구가 정확히 같을 때만 (문서처리 창 [확인] 뒤의 결재 확인)
            var over = Allow.FirstOrDefault(a => a.OverridesNeverAuto && !string.IsNullOrEmpty(a.Context) &&
                string.Equals(a.Context, context, StringComparison.Ordinal) && Normalize(a.Text) == norm);
            if (over != null) return AlertDecision.Press(over.Button);
            if (NeverAuto.Any(w => !string.IsNullOrEmpty(w) && norm.IndexOf(w, StringComparison.Ordinal) >= 0))
                return AlertDecision.Stop(true);

            var hit = Allow.FirstOrDefault(a =>
                Normalize(a.Text) == norm &&
                (string.IsNullOrEmpty(a.Context) || string.Equals(a.Context, context, StringComparison.Ordinal)));
            return hit != null ? AlertDecision.Press(hit.Button) : AlertDecision.Stop(false);
        }

        public static string Normalize(string s)
        {
            if (s == null) return "";
            var parts = s.Split(new[] { ' ', '\t', '\r', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return string.Join(" ", parts);
        }
    }

    public sealed class AllowedAlert
    {
        [JsonProperty("text")] public string Text { get; set; }
        [JsonProperty("button")] public string Button { get; set; } = "확인";
        [JsonProperty("context")] public string Context { get; set; }
        /// <summary>neverAuto 낱말이 들어 있어도 이 단계(context 필수)에서는 누른다. 사용자가 정한 경우에만 쓴다.</summary>
        [JsonProperty("overridesNeverAuto")] public bool OverridesNeverAuto { get; set; }
    }

    public sealed class AlertDecision
    {
        public bool AutoPress { get; private set; }
        public string Button { get; private set; }
        /// <summary>결재 확인 등 절대 자동 처리 금지 문구에 걸렸는지</summary>
        public bool NeverAutoHit { get; private set; }

        public static AlertDecision Press(string button) => new AlertDecision { AutoPress = true, Button = button ?? "확인" };
        public static AlertDecision Stop(bool neverAuto) => new AlertDecision { AutoPress = false, NeverAutoHit = neverAuto };
    }
}
