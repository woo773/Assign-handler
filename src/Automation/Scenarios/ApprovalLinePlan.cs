using System;
using System.Collections.Generic;
using System.Linq;

namespace GongmunHelper.Automation.Scenarios
{
    public enum LineRole
    {
        /// <summary>업무관리자 (부장 등)</summary>
        Manager,
        /// <summary>업무담당자 (마지막 1명)</summary>
        Handler,
    }

    public sealed class LinePerson
    {
        /// <summary>
        /// 에듀파인 사용자ID (검색·선택의 기준). 비어 있으면 이름으로 찾고, 이름이 같은 사람이 한 명뿐일 때
        /// 그 사람의 ID를 여기에 채운다. 이름이 같은 사람이 여럿이면 멈추고 ID를 넣어 달라고 한다.
        /// </summary>
        public string UserId;
        /// <summary>이름 (사용자ID가 없을 때 이름 검색에 씀). 비우면 ExpectedTitle의 괄호 앞을 쓴다.</summary>
        public string SearchName;
        /// <summary>라디오 title로 이중 확인할 값 '이름(직위)'. 비우면 이중 확인을 건너뛴다.</summary>
        public string ExpectedTitle;
        public LineRole Role;
        /// <summary>명단에서 이 사람을 가리키는 열쇠 (UI의 staffKey). 자동화는 쓰지 않고 결과를 명단에 되돌릴 때 씀.</summary>
        public string StaffKey;
        /// <summary>이번 지정에서 이름 검색으로 사용자ID를 알아냈는지</summary>
        public bool ResolvedByName;

        /// <summary>이름: SearchName, 없으면 ExpectedTitle에서 이름 부분 (괄호 앞)</summary>
        public string Name
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(SearchName)) return SearchName.Trim();
                if (string.IsNullOrEmpty(ExpectedTitle)) return null;
                int p = ExpectedTitle.IndexOf('(');
                return (p > 0 ? ExpectedTitle.Substring(0, p) : ExpectedTitle).Trim();
            }
        }

        public bool HasUserId => !string.IsNullOrWhiteSpace(UserId);
    }

    /// <summary>결재선 지정 계획: 위에서부터 순서대로 (부장 → 담당자).</summary>
    public sealed class ApprovalLinePlan
    {
        public List<LinePerson> People = new List<LinePerson>();

        /// <summary>참이면 결재경로설정 [확인] 직전에 멈추고 사람이 확인하게 한다 (초기 시험용).</summary>
        public bool StopBeforeConfirm = true;

        private static readonly char[] BadIdChars = { '\'', '"', '<', '>', '\\', ' ' };

        /// <summary>계획 자체가 올바른지. 틀리면 이유(쉬운 말), 맞으면 null.</summary>
        public string Validate()
        {
            if (People == null || People.Count == 0) return "지정할 사람이 없어요.";
            if (People.Any(p => !p.HasUserId && string.IsNullOrWhiteSpace(p.Name)))
                return "사용자ID도 이름도 없는 사람이 있어요.";
            // 같은 사람 두 번: ID가 있으면 ID로, 없으면 이름으로 비교
            var keys = People.Select(p => p.HasUserId ? "id:" + p.UserId.Trim().ToLowerInvariant() : "nm:" + p.Name).ToList();
            if (keys.Distinct().Count() != People.Count) return "같은 사람이 두 번 들어 있어요.";
            var named = People.Where(p => !p.HasUserId).Select(p => p.Name).ToList();
            if (People.Where(p => p.HasUserId).Any(p => named.Contains(p.Name)))
                return "이름이 같은 사람이 결재선에 함께 있어요. 두 사람 모두 사용자ID를 넣어 주세요.";
            if (People.Count(p => p.Role == LineRole.Handler) != 1) return "업무담당자는 정확히 1명이어야 해요.";
            if (People.Last().Role != LineRole.Handler) return "업무담당자는 맨 마지막이어야 해요.";
            if (People.Any(p => p.HasUserId && p.UserId.IndexOfAny(BadIdChars) >= 0))
                return "사용자ID에 쓸 수 없는 글자가 있어요.";
            if (People.Any(p => !p.HasUserId && p.Name.IndexOfAny(new[] { '\'', '"', '<', '>', '\\' }) >= 0))
                return "이름에 쓸 수 없는 글자가 있어요.";
            return null;
        }

        /// <summary>
        /// 에듀파인 사용자 목록에서 이름이 같은 사람을 고른다. 목록 항목은 (사용자ID, title '이름(직위)').
        /// 한 명이면 그 ID, 없으면 null과 0, 여럿이면 null과 사람 수.
        /// 한 사람이 여러 부서에 겸직해 같은 ID로 여러 번 나오면 한 명으로 센다.
        /// </summary>
        public static string PickByName(IEnumerable<(string id, string title)> users, string name, out int count)
        {
            string want = Compact(name);
            var ids = users
                .Where(u => !string.IsNullOrWhiteSpace(u.id) && Compact(NameOfTitle(u.title)) == want)
                .Select(u => u.id.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            count = ids.Count;
            return ids.Count == 1 ? ids[0] : null;
        }

        /// <summary>
        /// 결재선 표(위에서부터)에서 계획한 사람들의 자리(계획 순서 = 처리 순서, 담당자가 마지막)가 맞는지.
        /// 표는 순번이 큰 사람이 위에 있으므로 담당자가 맨 위(0)이고, 계획의 앞사람일수록 아래(자리 번호가 큼)여야 한다.
        /// </summary>
        public static bool OrderOk(IList<int> pos)
        {
            if (pos == null || pos.Count == 0 || pos.Any(x => x < 0)) return false;
            for (int k = 1; k < pos.Count; k++) if (pos[k] >= pos[k - 1]) return false;
            return pos[pos.Count - 1] == 0;
        }

        /// <summary>'김하늘(교사)' → '김하늘'</summary>
        public static string NameOfTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return "";
            int p = title.IndexOf('(');
            return (p > 0 ? title.Substring(0, p) : title).Trim();
        }

        internal static string Compact(string s) => (s ?? "").Replace(" ", "").Replace(" ", "").Trim();
    }
}
