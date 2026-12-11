using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;

namespace GongmunHelper.Data
{
    // UI(ui/src/types.ts)와 이름을 맞춘 모델. JSON 필드 이름을 바꾸면 양쪽을 함께 바꿀 것.

    public sealed class StaffMember
    {
        [JsonProperty("userId")] public string UserId { get; set; } = "";
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("position")] public string Position { get; set; } = "";
        [JsonProperty("dept")] public string Dept { get; set; } = "";
        [JsonProperty("duties")] public string Duties { get; set; } = "";
        [JsonProperty("isHead")] public bool IsHead { get; set; }
        [JsonProperty("headId")] public string HeadId { get; set; } = "";
    }

    /// <summary>배부 기록. 공문 제목 원문·본문은 넣지 않는다 (제목 낱말만).</summary>
    public sealed class HistoryRecord
    {
        [JsonProperty("words")] public List<string> Words { get; set; } = new List<string>();
        [JsonProperty("dept")] public string Dept { get; set; } = "";
        [JsonProperty("handlerId")] public string HandlerId { get; set; } = "";
        [JsonProperty("corrected")] public bool Corrected { get; set; }
        [JsonProperty("at")] public string At { get; set; } = "";
        /// <summary>"register" = 문서등록대장에서 불러온 기록. 없으면 이 프로그램으로 배부한 기록.</summary>
        [JsonProperty("src", NullValueHandling = NullValueHandling.Ignore)] public string Src { get; set; }
    }

    public sealed class AppSettings
    {
        /// <summary>결재경로설정 [확인]까지 자동. 기본은 꺼짐(시범 운영 중 안전).</summary>
        [JsonProperty("autoConfirm")] public bool AutoConfirm { get; set; }
        [JsonProperty("confidentRatio")] public double ConfidentRatio { get; set; } = 1.6;
        [JsonProperty("historyDays")] public int HistoryDays { get; set; } = 365;
        /// <summary>학습할 업무분장표 종류: school(학교) 또는 office(교육청·교육지원청 부서)</summary>
        [JsonProperty("orgKind")] public string OrgKind { get; set; } = "school";
        /// <summary>공문을 열 때 [본문복사]로 본문 읽기. 설정 화면에서 뺐고 늘 꺼짐(2026-12-04 사용자 지시).
        /// 예전 설정 파일에 true가 남아 있어도 Normalized()에서 끈다.</summary>
        [JsonProperty("autoBody")] public bool AutoBody { get; set; }
        /// <summary>새 버전(GitHub Releases)을 자동으로 받아, 쉬고 있을 때 설치. 끄면 확인해서 알려 주기만 한다.</summary>
        [JsonProperty("autoUpdate")] public bool AutoUpdate { get; set; } = true;
        /// <summary>본인 접수할 때: "save" = 💾 PC저장을 마친(또는 건너뛴) 뒤 과제카드, "direct" = 바로 과제카드</summary>
        [JsonProperty("tkSave")] public string TkSave { get; set; } = "direct";   // 기본 바로 편철 (2026-12-10 사용자 지시)
        /// <summary>본인 접수 편철 뒤: 문서관리카드의 공개 여부를 묻지 않고 그대로 [문서처리]·문서처리 창 [확인]까지 (2026-12-05 사용자 지시)</summary>
        [JsonProperty("autoFinish")] public bool AutoFinish { get; set; }
        /// <summary>우리 학교·부서 이름 (여러 학교가 섞인 첨부 명단에서 우리 학교 줄만 고르는 데 씀)</summary>
        [JsonProperty("orgName")] public string OrgName { get; set; } = "";
        /// <summary>사용자 역할: vp(교감)·head(부장)·teacher(교사)·clerk(주무관). 빈칸이면 처음 설정 화면을 띄운다.</summary>
        [JsonProperty("role")] public string Role { get; set; } = "";
        /// <summary>명단에서 '나' (UI의 staffKey). 부장·교사 역할에서 씀.</summary>
        [JsonProperty("me")] public string Me { get; set; } = "";

        /// <summary>officer = 장학사(교사처럼 접수만), lead = 팀장(결재·본인 접수, 배부 안 함). 2026-12-08 사용자 지시</summary>
        public static readonly string[] Roles = { "vp", "head", "teacher", "clerk", "officer", "lead" };

        public RosterKind Kind => OrgKind == "office" ? RosterKind.Office : RosterKind.School;

        public AppSettings Normalized() => new AppSettings
        {
            AutoConfirm = AutoConfirm,
            OrgKind = OrgKind == "office" ? "office" : "school",
            AutoBody = false,
            AutoUpdate = AutoUpdate,
            TkSave = TkSave == "save" ? "save" : "direct",
            AutoFinish = AutoFinish,
            OrgName = (OrgName ?? "").Trim().Length > 40 ? OrgName.Trim().Substring(0, 40) : (OrgName ?? "").Trim(),
            ConfidentRatio = double.IsNaN(ConfidentRatio) || ConfidentRatio < 1.1 || ConfidentRatio > 5 ? 1.6 : ConfidentRatio,
            HistoryDays = HistoryDays < 30 ? 30 : HistoryDays > 1825 ? 1825 : HistoryDays,
            Role = Array.IndexOf(Roles, Role) >= 0 ? Role : "",
            Me = (Me ?? "").Length > 200 ? "" : (Me ?? ""),
        };
    }

    /// <summary>과제카드 편철 기록 (추천 학습용). 제목 원문은 넣지 않는다 (제목 낱말만).</summary>
    public sealed class TaskCardRecord
    {
        [JsonProperty("words")] public List<string> Words { get; set; } = new List<string>();
        [JsonProperty("dept")] public string Dept { get; set; } = "";
        /// <summary>과제카드 ID (tkcrdId)</summary>
        [JsonProperty("cardId")] public string CardId { get; set; } = "";
        /// <summary>'[단위과제명] 과제카드명'</summary>
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("at")] public string At { get; set; } = "";
    }

    /// <summary>과제카드 창에서 마지막으로 읽은 과제카드 목록 (다음 공문부터 창을 열지 않고 바로 추천하려고)</summary>
    public sealed class TaskCardList
    {
        [JsonProperty("at")] public string At { get; set; } = "";
        [JsonProperty("cards")] public List<SavedTaskCard> Cards { get; set; } = new List<SavedTaskCard>();
    }

    /// <summary>공람지정 창에서 마지막으로 읽은 공람그룹 목록 (2026-12-11: 재실행해도 유지, 설정의 [새로 불러오기]를 눌렀을 때만 다시 읽음)</summary>
    public sealed class ViewerGroupList
    {
        [JsonProperty("at")] public string At { get; set; } = "";
        [JsonProperty("groups")] public List<SavedViewerGroup> Groups { get; set; } = new List<SavedViewerGroup>();
    }

    public sealed class SavedViewerGroup
    {
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("tree")] public string Tree { get; set; } = "";
    }

    /// <summary>다음 업무 때 목록을 새로 읽을지 (설정의 [새로 불러오기]). 새로 읽기에 성공하면 끈다.</summary>
    public sealed class ListRefreshFlags
    {
        [JsonProperty("tk")] public bool TaskCards { get; set; }
        [JsonProperty("vg")] public bool ViewerGroups { get; set; }
    }

    public sealed class SavedTaskCard
    {
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("period")] public string Period { get; set; } = "";
    }

    public static class History
    {
        /// <summary>문서등록대장 1년치(학교당 약 6천~7천 건)를 넉넉히 담을 만큼.</summary>
        public const int MaxRecords = 20000;
        public const string RegisterSource = "register";

        /// <summary>보존기간이 지난 기록과 넘치는 기록을 지운다 (오래된 것부터).</summary>
        public static List<HistoryRecord> Prune(IEnumerable<HistoryRecord> list, int days, DateTime nowUtc)
        {
            var limit = nowUtc.AddDays(-days);
            var kept = list.Where(h =>
                !DateTime.TryParse(h.At, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)
                || t.ToUniversalTime() >= limit).ToList();
            if (kept.Count > MaxRecords) kept = kept.Skip(kept.Count - MaxRecords).ToList();
            return kept;
        }
    }
}
