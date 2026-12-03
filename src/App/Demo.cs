using System;
using System.Collections.Generic;
using GongmunHelper.Data;

namespace GongmunHelper.App
{
    /// <summary>시연 모드(--demo)용 가짜 자료. 실제 사람·공문이 아니다.</summary>
    internal static class Demo
    {
        public static List<StaffMember> Staff() => new List<StaffMember>
        {
            P("demo-head1", "김하늘", "교사", "생활교육부", "생활교육 총괄, 학생자치", true, ""),
            P("demo-t1", "이바다", "교사", "생활교육부", "학교폭력, 생활지도, 성교육, 학생인권", false, "demo-head1"),
            P("demo-t2", "박숲", "교사", "생활교육부", "안전교육, 재난대피훈련, 교통안전", false, "demo-head1"),
            P("demo-head2", "최구름", "교사", "교육과정부", "교육과정 총괄, 학업성적", true, ""),
            P("demo-t3", "정들판", "교사", "교육과정부", "방과후학교, 늘봄, 돌봄교실", false, "demo-head2"),
            P("demo-t4", "한별", "교사", "교육과정부", "정보, 디지털, 개인정보, 정보공시", false, "demo-head2"),
            P("demo-g51", "윤가람", "교사", "5학년", "5-1 담임, 5학년 부장", false, ""),
            P("demo-g52", "서나래", "교사", "5학년", "5-2 담임", false, ""),
            P("demo-g31", "조아라", "교사", "3학년", "3-1 담임", false, ""),
            P("demo-vp", "강바람", "교감", "", "", false, ""),
            P("demo-ad1", "문햇살", "행정실장", "행정실", "행정실 업무총괄, 계약관리, 시설관리, 학교운영위원회", true, ""),
            P("demo-ad2", "남이슬", "주무관", "행정실", "급여, 사회보험, 학교회계지출, 물품관리", false, "demo-ad1"),
        };

        public static string DocTitle() => "2026학년도 2학기 학교폭력 예방교육 실시 결과 제출 안내";

        /// <summary>시연용 과제카드 목록 (학교 단위과제카드 모양을 흉내 낸 것)</summary>
        public static object[] TaskCards()
        {
            string[][] c =
            {
                new[] { "D01", "[학교폭력예방및대책] 학교폭력예방교육", "5년" },
                new[] { "D02", "[학교폭력예방및대책] 학교폭력대책심의", "10년" },
                new[] { "D03", "[학생보호및안전교육지원] 학생안전교육", "5년" },
                new[] { "D04", "[교육과정편성운영지원] 교육과정편성운영", "10년" },
                new[] { "D05", "[방과후학교운영지원] 방과후학교운영", "5년" },
                new[] { "D06", "[인성교육운영및지원] 인성교육", "5년" },
                new[] { "D07", "[정보화교육지원] 정보화교육", "5년" },
                new[] { "D08", "[부서일반사무지원] 부서일반사무지원", "3년" },
            };
            var list = new List<object>();
            foreach (var x in c) list.Add(new { id = x[0], name = x[1], period = x[2] });
            return list.ToArray();
        }

        public static object Doc() => new
        {
            title = DocTitle(),
            origDept = "민주시민교육과",
            senderInst = "서울특별시교육청",
            attachments = new[] { "1. 학교폭력 예방교육 결과 보고 양식.hwpx", "2. 운영 안내.pdf", "3. 컨설팅 지원단 선정 명단.xlsx", "4. 운영 결과 양식.hwp" },
            apprLines = new string[0],
            missing = new string[0],
            readMs = 42,
        };

        /// <summary>시연용 목록 (실제 공문 아님). 교감 = 결재대기(문서번호는 우리 접수번호, 기안(발송)부서 = 기관 부서)</summary>
        public static object[] ListRows(bool vp) => vp
            ? new object[]
            {
                Row("서울북부초-101", "2026학년도 2학기 학교폭력 예방교육 실시 결과 제출 안내", "서울특별시교육청 민주시민교육과"),
                Row("서울북부초-102", "2027학년도 교육과정 편성 운영 계획 제출 안내", "서울특별시북부교육지원청 초등교육지원과"),
                Row("서울북부초-103", "2026 겨울방학 안전 공통 가정통신문 일괄 발송 안내", "서울특별시교육청 초등교육과"),
                Row("서울북부초-104", "늘봄학교 프로그램 강사 인력풀 안내", "서울특별시북부교육지원청 학생맞춤협력과"),
            }
            : new object[]
            {
                Row("민주시민교육과-1001", "2026학년도 2학기 학교폭력 예방교육 실시 결과 제출 안내", "서울특별시교육청"),
                Row("교육행정과-2002", "2027년 교육공무직원 처우개선수당 지급 계획 알림", "서울특별시교육청"),
                Row("시설과-3003", "동절기 학교시설 안전점검 실시 안내", "서울특별시북부교육지원청"),
                Row("서울가상초등학교-404", "2026 학년 교류 수업 협조 요청", "서울가상초등학교"),
                Row("가상문화재단-55", "어린이 겨울 연극 공연 홍보", "가상문화재단"),
            };

        private static object Row(string docNo, string title, string dept) => new
        {
            key = docNo + "|" + title, title, docNo, dept, drafter = "", received = "", kind = "수신",
        };

        /// <summary>시연용 본문 (실제 공문 아님)</summary>
        public static string Body() => string.Join(Environment.NewLine,
            "1. 관련: 학생생활교육 기본계획",
            "2. 2학기 학교폭력 예방교육을 5학년 학생을 대상으로 아래와 같이 실시하고 결과를 제출하여 주시기 바랍니다.",
            "  가. 대상: 5학년 전체 학급",
            "  나. 운영 협조 교원: 한별 교사(정보 보안 교육 연계)",
            "붙임  1. 결과 보고 양식 1부.  끝.");

        /// <summary>시연용 첨부 명단 표 (실제 명단 아님). 다른 학교의 동명이인·미선정 줄이 섞여 있다.</summary>
        public static List<List<string[]>> AttachTables() => new List<List<string[]>>
        {
            new List<string[]>
            {
                new[] { "2026 학교폭력 예방 컨설팅 지원단 선정 명단" },
                new[] { "연번", "학교명", "성명", "직위", "선정여부" },
                new[] { "1", "서울북부초등학교", "이바다", "교사", "선정" },
                new[] { "2", "서울북부초등학교", "박숲", "교사", "미선정" },
                new[] { "3", "서울남부초등학교", "한별", "교사", "선정" },
            },
        };

        private static StaffMember P(string id, string name, string pos, string dept, string duties, bool head, string headId) =>
            new StaffMember { UserId = id, Name = name, Position = pos, Dept = dept, Duties = duties, IsHead = head, HeadId = headId };
    }
}
