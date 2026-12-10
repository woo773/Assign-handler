using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace GongmunHelper.Automation.Config
{
    /// <summary>data/selectors.json 모델. 코드에서 요소 ID를 직접 쓰지 않고 이 객체를 통해서만 얻는다.</summary>
    public sealed class Selectors
    {
        [JsonProperty("version")] public string Version { get; set; }
        [JsonProperty("process")] public string Process { get; set; }
        [JsonProperty("ieServerClass")] public string IeServerClass { get; set; }
        [JsonProperty("forbidden")] public ForbiddenRules Forbidden { get; set; } = new ForbiddenRules();
        [JsonProperty("screens")] public Dictionary<string, Screen> Screens { get; set; } = new Dictionary<string, Screen>();
        [JsonProperty("timeouts")] public Timeouts Timeouts { get; set; } = new Timeouts();
        /// <summary>크롬 접수대기 목록. 없으면 null (목록에서 배부 기능을 끈다).</summary>
        [JsonProperty("webList")] public WebListRules WebList { get; set; }

        public Screen DocCard => Get("docCard");
        public Screen ReportCours => Get("reportCours");

        /// <summary>문서처리 창. 설정이 없으면 null ([확인] 자동을 끈다).</summary>
        public Screen DocProcess =>
            Screens.TryGetValue("docProcess", out var s) && !string.IsNullOrEmpty(s.UrlContains)
            && s.Elements.ContainsKey("submit") && s.Elements.ContainsKey("processDoc") && s.Names.ContainsKey("processKind") ? s : null;

        /// <summary>과제카드선택 창. 설정이 없거나 모자라면 null (과제카드 편철 기능을 끈다).</summary>
        public Screen TaskCard =>
            Screens.TryGetValue("taskCard", out var s) && s.IsTaskCardUsable ? s : null;

        /// <summary>인증서 로그인 창 (공문을 열 때 암호를 묻는 창). 설정이 모자라면 null (암호 자동 입력을 끈다).</summary>
        public Screen CertLogin =>
            Screens.TryGetValue("certLogin", out var s) && !string.IsNullOrEmpty(s.UrlContains) && !string.IsNullOrEmpty(s.WindowClass)
            && s.HasElement("dialog") && s.HasElement("certList") && s.Names.ContainsKey("password")
            && s.Options.ContainsKey("selectedRowClass") && s.Options.ContainsKey("confirmClass") ? s : null;

        /// <summary>공람지정 창. 설정이 모자라면 null (공람그룹 목록 읽기를 끈다).</summary>
        public Screen CnrsAppn =>
            Screens.TryGetValue("cnrsAppn", out var s) && !string.IsNullOrEmpty(s.UrlContains) && !string.IsNullOrEmpty(s.WindowClass)
            && s.HasElement("groupTreeCmmn") && s.Names.ContainsKey("groupCheck") && s.Scripts.ContainsKey("close") ? s : null;

        public Screen Get(string key)
        {
            if (!Screens.TryGetValue(key, out var s))
                throw new ConfigException("selectors.screen_missing", key);
            s.Key = key;
            return s;
        }

        public static Selectors Load(string path)
        {
            var s = JsonConvert.DeserializeObject<Selectors>(File.ReadAllText(path));
            s.Validate();
            return s;
        }

        public static Selectors Parse(string json)
        {
            var s = JsonConvert.DeserializeObject<Selectors>(json);
            s.Validate();
            return s;
        }

        private void Validate()
        {
            if (string.IsNullOrWhiteSpace(Process)) throw new ConfigException("selectors.process_missing", null);
            if (string.IsNullOrWhiteSpace(IeServerClass)) throw new ConfigException("selectors.ieclass_missing", null);
            foreach (var kv in Screens)
            {
                kv.Value.Key = kv.Key;
                if (kv.Value.Elements == null) kv.Value.Elements = new Dictionary<string, string>();
                if (kv.Value.Nexacro == null) kv.Value.Nexacro = new Dictionary<string, string>();
            }
            Get("docCard");
            Get("reportCours");
        }

        /// <summary>금지 요소인지 (결재올림 등).</summary>
        public bool IsForbiddenElement(string elementId) =>
            elementId != null && Forbidden.ElementIds.Any(f => string.Equals(f, elementId, StringComparison.OrdinalIgnoreCase));

        /// <summary>금지 스크립트가 섞여 있는지.</summary>
        public bool IsForbiddenScript(string script) =>
            script != null && Forbidden.ScriptPatterns.Any(p => script.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0)
            || script != null && Forbidden.ElementIds.Any(p => script.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    public sealed class ForbiddenRules
    {
        [JsonProperty("elementIds")] public List<string> ElementIds { get; set; } = new List<string>();
        [JsonProperty("scriptPatterns")] public List<string> ScriptPatterns { get; set; } = new List<string>();
    }

    public sealed class Screen
    {
        [JsonIgnore] public string Key { get; internal set; }
        [JsonProperty("urlContains")] public string UrlContains { get; set; }
        /// <summary>같은 화면의 다른 주소 (문서관리카드: 접수대기 공문). 없으면 빈칸.</summary>
        [JsonProperty("receiptUrlContains")] public string ReceiptUrlContains { get; set; }
        /// <summary>문서관리카드 기안(내가 쓰는 공문). 과제카드 추천·편철에만 쓰고, 배부·결재선 지정 대상은 아니다 (MatchesUrl에 넣지 않음).</summary>
        [JsonProperty("draftUrlContains")] public string DraftUrlContains { get; set; }
        /// <summary>문서관리카드 조회(기안한문서·접수한문서에서 연 공문). 인증서 암호 자동 입력에만 쓴다 (MatchesUrl에 넣지 않음).</summary>
        [JsonProperty("inquireUrlContains")] public string InquireUrlContains { get; set; }
        [JsonProperty("windowTitle")] public string WindowTitle { get; set; }
        [JsonProperty("windowClass")] public string WindowClass { get; set; }
        [JsonProperty("elements")] public Dictionary<string, string> Elements { get; set; } = new Dictionary<string, string>();
        [JsonProperty("templates")] public Dictionary<string, string> Templates { get; set; } = new Dictionary<string, string>();
        [JsonProperty("names")] public Dictionary<string, string> Names { get; set; } = new Dictionary<string, string>();
        [JsonProperty("options")] public Dictionary<string, string> Options { get; set; } = new Dictionary<string, string>();
        [JsonProperty("scripts")] public Dictionary<string, string> Scripts { get; set; } = new Dictionary<string, string>();
        /// <summary>넥사크로 화면의 폼 경로·데이터셋·열·함수 이름 (과제카드 창)</summary>
        [JsonProperty("nexacro")] public Dictionary<string, string> Nexacro { get; set; } = new Dictionary<string, string>();

        public string Nx(string key) => Pick(Nexacro, key, "nexacro");

        internal static readonly string[] TaskCardKeys =
            { "form", "dataset", "colId", "colName", "colCheck", "selectFn", "callbackFn", "confirmFn" };

        [JsonIgnore]
        public bool IsTaskCardUsable =>
            !string.IsNullOrEmpty(UrlContains) && Nexacro != null &&
            TaskCardKeys.All(k => Nexacro.TryGetValue(k, out var v) && IsJsName(v));

        /// <summary>스크립트에 끼워 넣는 이름은 영문·숫자·밑줄·점만 (따옴표·괄호가 섞이면 쓰지 않는다)</summary>
        public static bool IsJsName(string s) =>
            !string.IsNullOrEmpty(s) && s.All(c => c == '_' || c == '.' || c == ',' || (c < 128 && char.IsLetterOrDigit(c)));

        /// <summary>이 화면의 주소인가 (urlContains 또는 receiptUrlContains).</summary>
        public bool MatchesUrl(string url) => Has(url, UrlContains) || Has(url, ReceiptUrlContains);

        /// <summary>접수대기(접수 전) 문서관리카드 주소인가.</summary>
        public bool IsReceiptUrl(string url) => Has(url, ReceiptUrlContains);

        /// <summary>기안 문서관리카드 주소인가.</summary>
        public bool IsDraftUrl(string url) => Has(url, DraftUrlContains);

        /// <summary>문서관리카드 조회 주소인가 (기안한문서·접수한문서).</summary>
        public bool IsInquireUrl(string url) => Has(url, InquireUrlContains);

        /// <summary>과제카드를 편철할 수 있는 문서관리카드 주소인가 (결재대기·접수대기·기안).</summary>
        public bool MatchesTaskCardUrl(string url) => MatchesUrl(url) || IsDraftUrl(url);

        /// <summary>문서관리카드에서 과제카드가 보이는 칸: 기안은 taskCardInfoDraft, 그 밖은 taskCardInfo.</summary>
        public string TaskCardInfoId(string url) =>
            IsDraftUrl(url) && Elements.ContainsKey("taskCardInfoDraft") ? Id("taskCardInfoDraft") : Id("taskCardInfo");

        private static bool Has(string url, string part) =>
            !string.IsNullOrEmpty(part) && url != null && url.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        public string Id(string key) => Pick(Elements, key, "element");
        public string Name(string key) => Pick(Names, key, "name");
        public string Option(string key) => Pick(Options, key, "option");
        public string Script(string key) => Pick(Scripts, key, "script");

        public string Template(string key, string userId)
        {
            var t = Pick(Templates, key, "template");
            return t.Replace("{userId}", userId);
        }

        /// <summary>번호 틀 ('othbcAtview{n}' → 'othbcAtview6')</summary>
        public string TemplateN(string key, int n) => Pick(Templates, key, "template").Replace("{n}", n.ToString());

        public bool HasElement(string key) => Elements.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v);
        public bool HasTemplate(string key) => Templates != null && Templates.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v);
        public string OptionOr(string key, string fallback) => Options != null && Options.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v) ? v : fallback;

        private string Pick(Dictionary<string, string> map, string key, string kind)
        {
            if (map == null || !map.TryGetValue(key, out var v) || string.IsNullOrEmpty(v))
                throw new ConfigException("selectors." + kind + "_missing", Key + "." + key);
            return v;
        }
    }

    /// <summary>크롬 K-에듀파인 목록 읽기 규칙 (주무관: 접수대기, 교감: 결재대기).</summary>
    public sealed class WebListRules
    {
        [JsonProperty("browserProcesses")] public List<string> BrowserProcesses { get; set; } = new List<string>();
        [JsonProperty("windowClass")] public string WindowClass { get; set; }
        [JsonProperty("windowTitleContains")] public string WindowTitleContains { get; set; }
        [JsonProperty("tableId")] public string TableId { get; set; }
        /// <summary>목록 화면들 (receipt = 접수대기, sanctn = 결재대기)</summary>
        [JsonProperty("pages")] public Dictionary<string, WebListPage> Pages { get; set; } = new Dictionary<string, WebListPage>();
        [JsonProperty("openTimeoutMs")] public int OpenTimeoutMs { get; set; } = 60000;
        [JsonProperty("readTimeoutMs")] public int ReadTimeoutMs { get; set; } = 4000;

        public bool IsUsable =>
            BrowserProcesses.Count > 0 && !string.IsNullOrEmpty(WindowClass) && !string.IsNullOrEmpty(TableId);

        /// <summary>쓸 수 있는 목록 화면 (없거나 설정이 모자라면 null)</summary>
        public WebListPage Page(string key) =>
            IsUsable && key != null && Pages.TryGetValue(key, out var p) && p.IsUsable ? p : null;
    }

    public sealed class WebListPage
    {
        [JsonProperty("pageUrlContains")] public string PageUrlContains { get; set; }
        /// <summary>제목을 누르면 접수대기 문서관리카드(접수 전)가 열리는가</summary>
        [JsonProperty("receiptCard")] public bool ReceiptCard { get; set; }
        /// <summary>문서종류(kind 열)가 이 값인 줄만 (빈칸이면 모두)</summary>
        [JsonProperty("onlyKind")] public string OnlyKind { get; set; }
        /// <summary>
        /// onlyKind가 아닌 줄(내부결재 등)도 버리지 않고 '결재할 문서'(WebRow.Approval)로 넘긴다 (2026-12-10 사용자 지시:
        /// 배부·결재 탭에서 내부결재도 처리). 배부·일괄 배부에는 쓰지 않고 [열기]·차례로 처리만.
        /// </summary>
        [JsonProperty("otherKindsAsApproval")] public bool OtherKindsAsApproval { get; set; }
        /// <summary>열 키 → 머리글 글자 (머리글은 '제목 오름차순정렬'처럼 뒤에 말이 붙을 수 있어 앞부분으로 맞춘다)</summary>
        [JsonProperty("columns")] public Dictionary<string, string> Columns { get; set; } = new Dictionary<string, string>();
        /// <summary>목록을 새로 불러오는 [조회] 버튼의 UIA AutomationId (없으면 새로 고치지 않음)</summary>
        [JsonProperty("refreshId")] public string RefreshId { get; set; }
        /// <summary>[조회]에 ID가 없는 화면: 이 이름의 링크가 꼭 하나일 때 그것을 누른다 (결재대기)</summary>
        [JsonProperty("refreshLinkName")] public string RefreshLinkName { get; set; }
        [JsonProperty("refreshTimeoutMs")] public int RefreshTimeoutMs { get; set; } = 8000;

        public bool IsUsable =>
            !string.IsNullOrEmpty(PageUrlContains) && Columns.ContainsKey("title") && Columns.ContainsKey("docNo")
            && (string.IsNullOrEmpty(OnlyKind) || Columns.ContainsKey("kind"));
    }

    public sealed class Timeouts
    {
        [JsonProperty("openDialogMs")] public int OpenDialogMs { get; set; } = 8000;
        [JsonProperty("searchMs")] public int SearchMs { get; set; } = 6000;
        [JsonProperty("addMs")] public int AddMs { get; set; } = 4000;
        [JsonProperty("closeDialogMs")] public int CloseDialogMs { get; set; } = 8000;
        [JsonProperty("pollMs")] public int PollMs { get; set; } = 80;
        /// <summary>느린 PC: 문서관리카드가 다 열리고 [결재경로] 버튼이 생길 때까지 기다리는 시간</summary>
        [JsonProperty("cardReadyMs")] public int CardReadyMs { get; set; } = 60000;
        /// <summary>느린 PC: [결재경로]를 누른 뒤 결재경로설정 창이 뜨고 다 열릴 때까지 기다리는 전체 시간</summary>
        [JsonProperty("openLineDialogMs")] public int OpenLineDialogMs { get; set; } = 60000;
        /// <summary>[결재경로]를 눌렀는데 창이 안 뜨면 이만큼 지난 뒤 다시 누른다 (앞선 클릭이 끝났고 창이 하나도 없을 때만)</summary>
        [JsonProperty("lineClickRetryMs")] public int LineClickRetryMs { get; set; } = 6000;
        [JsonProperty("lineClickMaxRetries")] public int LineClickMaxRetries { get; set; } = 6;
        /// <summary>느린 PC: 결재경로설정 [확인]을 누르기 전, 창이 조용해질 때까지(역할·버튼이 그대로) 기다리는 최대 시간</summary>
        [JsonProperty("lineSettleMs")] public int LineSettleMs { get; set; } = 15000;
        /// <summary>결재경로설정 [확인] 뒤 창이 닫히고 문서관리카드에 반영될 때까지의 전체 시간</summary>
        [JsonProperty("lineConfirmMs")] public int LineConfirmMs { get; set; } = 60000;
        /// <summary>[확인] 클릭 스크립트가 끝났는데 창이 그대로면 이만큼 지난 뒤 다시 누른다</summary>
        [JsonProperty("lineConfirmRetryMs")] public int LineConfirmRetryMs { get; set; } = 4000;
        [JsonProperty("lineConfirmMaxRetries")] public int LineConfirmMaxRetries { get; set; } = 4;
    }

    public sealed class ConfigException : Exception
    {
        public string Code { get; }
        public string Detail { get; }
        public ConfigException(string code, string detail) : base(code + (detail == null ? "" : " (" + detail + ")"))
        {
            Code = code;
            Detail = detail;
        }
    }
}
