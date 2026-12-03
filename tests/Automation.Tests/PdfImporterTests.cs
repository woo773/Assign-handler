using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GongmunHelper.Data;
using Xunit;
using static GongmunHelper.Data.PdfTableReader;

namespace GongmunHelper.Automation.Tests
{
    /// <summary>PDF 표 읽기(선 → 칸 격자)와, PDF에서 흔한 업무분장표 모양 읽기</summary>
    public class PdfImporterTests
    {
        /// <summary>글자 한 줄을 글자마다 놓는다 (크기 10, 글자 너비 9, 공백은 공백 글자로)</summary>
        private static IEnumerable<Glyph> Text(string s, double x, double baseY, double advance = 10)
        {
            foreach (char ch in s)
            {
                yield return new Glyph { Text = ch.ToString(), Left = x, Right = x + 9, Bottom = baseY - 1, Top = baseY + 8, Base = baseY, Size = 10 };
                x += advance;
            }
        }

        private static List<List<string[]>> Rows(List<PageTable> t) => t.Select(x => x.Rows).ToList();

        [Fact]
        public void 선으로_칸을_만들고_선이_없는_곳은_합친_칸()
        {
            // 열 경계 x = 0, 100, 200, 400 / 줄 경계 y = 300, 280, 250, 220 (위가 큼)
            // 왼쪽·오른쪽 바깥 테두리 없음(공문서 표에 흔함), 첫 열 아래 두 칸은 합침(가운데 가로선 없음)
            var segs = new List<Seg>
            {
                Seg.H(300, 0, 400), Seg.H(280, 0, 400), Seg.H(250, 100, 400), Seg.H(220, 0, 400),
                Seg.V(100, 220, 300), Seg.V(200, 220, 300),
            };
            var glyphs = new List<Glyph>();
            glyphs.AddRange(Text("부서", 10, 287)); glyphs.AddRange(Text("성명", 110, 287)); glyphs.AddRange(Text("담당업무", 210, 287));
            glyphs.AddRange(Text("교무부", 10, 245));
            glyphs.AddRange(Text("김하늘", 110, 262)); glyphs.AddRange(Text("교육과정", 210, 262));
            glyphs.AddRange(Text("이바다", 110, 232)); glyphs.AddRange(Text("학적 정보공시", 210, 232));
            glyphs.AddRange(Text("표 밖 글자", 10, 400));

            var tables = PageTables(segs, glyphs);
            var rows = Assert.Single(tables).Rows;
            Assert.Equal(3, rows.Count);
            Assert.Equal(new[] { "부서", "성명", "담당업무" }, rows[0]);
            Assert.Equal("교무부", rows[1][0]);
            Assert.Equal("교무부", rows[2][0]);               // 합친 칸은 아래 줄에도 채움
            Assert.Equal("학적 정보공시", rows[2][2]);

            var r = RosterImporter.FromTables(Rows(tables), RosterKind.School);
            Assert.Equal(new[] { "김하늘", "이바다" }, r.Rows.Select(x => x.Name));
            Assert.Equal("교무부", r.Rows[1].Dept);
        }

        [Fact]
        public void 칸_안_줄바꿈_자동줄바꿈은_잇고_문단은_나눈다()
        {
            // 칸 너비 0~200. 첫 줄이 칸을 채우고 공백 글자로 끝나면 띄어서 잇고,
            // 낱말 중간에서 꺾이면 붙여 잇고, 짧은 줄 다음이나 글머리표 줄은 새 문단.
            var g = new List<Glyph>();
            g.AddRange(Text("학년교육과정 편성 및 수립 ", 2, 100, 13));    // 오른쪽 끝 근처까지 참
            g.AddRange(Text("학년평가계획", 2, 88));
            g.AddRange(Text("∘독서교육", 2, 76));
            g.AddRange(Text("학습준비물신청을하는일그리고학습", 2, 64, 12));
            g.AddRange(Text("자료관리", 2, 52));
            string s = CellText(g, 0, 200, spaceGlyphs: true);
            Assert.Equal("학년교육과정 편성 및 수립 학년평가계획\n∘독서교육\n학습준비물신청을하는일그리고학습자료관리", s);
        }

        [Fact]
        public void 양쪽_정렬로_벌어진_글자는_띄어쓰기로_보지_않는다()
        {
            // 공백 글자가 있는 PDF: 글자 사이가 넓어도(양쪽 정렬) 붙여 읽는다
            var g = Text("교무지원팀", 0, 50, advance: 16).Concat(Text(" ", 80, 50)).Concat(Text("업무", 96, 50, advance: 16)).ToList();
            Assert.Equal("교무지원팀 업무", CellText(g, 0, 400, spaceGlyphs: true));
            // 공백 글자가 없는 PDF는 간격으로 띄어쓰기를 짐작
            var h = Text("업무", 0, 50).Concat(Text("분장", 30, 50)).ToList();
            Assert.Equal("업무 분장", CellText(h, 0, 400, spaceGlyphs: false));
        }

        [Fact]
        public void 좁은_칸에_세로로_쓴_부서이름은_붙인다()
        {
            var g = new List<Glyph>();
            string dept = "교무기획부";
            for (int i = 0; i < dept.Length; i++) g.AddRange(Text(dept[i].ToString(), 5, 200 - i * 12));
            Assert.Equal("교무기획부", CellText(g, 0, 20, spaceGlyphs: true));
        }

        [Fact]
        public void 좌우로_반복된_제목과_다른_줄의_제목_묶음()
        {
            // 왼쪽 묶음의 제목은 둘째 줄, 오른쪽 묶음의 제목은 첫째 줄 (좌우 줄 높이가 달라 격자가 엇갈림)
            var table = new List<string[]>
            {
                new[] { "", "", "", "", "부서", "계", "업 무 내 용", "담당자" },
                new[] { "부서", "계", "업 무 내 용", "담당자", "행정실", "행정", "급여, 세입", "박은숙" },
                new[] { "교무\n기획부", "교무", "∘일일교육계획 ∘학교행사", "이충희", "행정실", "시설", "시설물 수리", "사서\n백희경" },
                new[] { "교무\n기획부", "학적", "전출입 학적관리", "유미경\n김현숙", "행정실", "시설", "시설물 수리", "교무실무사김수진" },
            };
            var r = RosterImporter.FromTables(new List<List<string[]>> { table }, RosterKind.School);
            Assert.Null(r.Problem);
            var byName = r.Rows.ToDictionary(x => x.Name);
            Assert.Equal(new[] { "김수진", "김현숙", "박은숙", "백희경", "유미경", "이충희" }, byName.Keys.OrderBy(x => x));
            Assert.Equal("교무기획부", byName["이충희"].Dept);                  // 여러 줄 부서 이름은 한 줄로
            Assert.Equal("일일교육계획, 학교행사", byName["이충희"].Duties);    // '∘' 글머리표로 업무를 나눔
            Assert.Equal("전출입 학적관리", byName["김현숙"].Duties);           // 한 칸에 두 사람
            Assert.Equal("행정실", byName["백희경"].Dept);
        }

        [Fact]
        public void 제목_없는_이어진_표는_성명_열을_짐작한다()
        {
            var head = new List<string[]>
            {
                new[] { "부서", "계", "업무 내용", "담당자" },
                new[] { "교무부", "교무", "학교행사 총괄", "이충희" },
            };
            var cont = new List<string[]>
            {
                new[] { "방과후\n·돌봄", "방과후 돌봄총괄", "방과후 위탁업체 선정, 계약, 관리", "배성호" },
                new[] { "방과후\n·돌봄", "돌봄프로그램", "돌봄교실 운영 관리 총괄", "김성민" },
                new[] { "방과후\n·돌봄", "돌봄프로그램", "간식 업무", "결원" },
            };
            var r = RosterImporter.FromTables(new List<List<string[]>> { head, cont }, RosterKind.School);
            Assert.Equal(new[] { "이충희", "배성호", "김성민" }, r.Rows.Select(x => x.Name));
            Assert.Equal("방과후·돌봄", r.Rows[1].Dept);
            Assert.Equal("돌봄교실 운영 관리 총괄", r.Rows[2].Duties);

            // 제목 줄이 있는 표가 하나도 없으면 짐작하지 않는다 (업무분장표가 아닌 문서)
            var only = RosterImporter.FromTables(new List<List<string[]>> { cont }, RosterKind.School);
            Assert.Empty(only.Rows);
        }

        [Fact]
        public void 이름이_아닌_말은_사람으로_읽지_않는다()
        {
            var table = new List<string[]>
            {
                new[] { "부서", "업무", "성명" },
                new[] { "교무부", "기획", "교무" },
                new[] { "학년부", "학년 업무", "학년 구성원 또는" },
                new[] { "교무부", "돌봄", "김순정(대체)" },
            };
            var r = RosterImporter.FromTables(new List<List<string[]>> { table }, RosterKind.School);
            Assert.Equal("김순정", r.Rows.Single().Name);
        }

        [Fact]
        public void 망가진_pdf는_쉬운_말로_안내()
        {
            string dir = Path.Combine(Path.GetTempPath(), "gh-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string p = Path.Combine(dir, "업무분장.pdf");
                File.WriteAllText(p, "이건 PDF가 아니에요");
                var r = RosterImporter.Import(p, RosterKind.School);
                Assert.Empty(r.Rows);
                Assert.Contains("PDF", r.Problem);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void 한글_글꼴로_만든_pdf를_읽는다()
        {
            string font = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts", "malgun.ttf");
            if (!File.Exists(font)) return;   // 맑은 고딕이 없는 PC에서는 건너뜀

            var b = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            var f = b.AddTrueTypeFont(File.ReadAllBytes(font));
            var page = b.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
            double[] xs = { 50, 150, 250, 500 }, ys = { 700, 680, 660, 640 };
            foreach (double y in ys) page.DrawLine(new UglyToad.PdfPig.Core.PdfPoint(xs[0], y), new UglyToad.PdfPig.Core.PdfPoint(xs[3], y));
            foreach (double x in xs) page.DrawLine(new UglyToad.PdfPig.Core.PdfPoint(x, ys[0]), new UglyToad.PdfPig.Core.PdfPoint(x, ys[3]));
            string[,] cells = { { "부서", "성명", "담당업무" }, { "교무부", "김하늘", "교육과정" }, { "연구부", "이바다", "학교평가" } };
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                    page.AddText(cells[r, c], 10, new UglyToad.PdfPig.Core.PdfPoint(xs[c] + 5, ys[r] - 14), f);

            string dir = Path.Combine(Path.GetTempPath(), "gh-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string p = Path.Combine(dir, "업무분장.pdf");
                File.WriteAllBytes(p, b.Build());
                var res = RosterImporter.Import(p, RosterKind.School);
                Assert.Null(res.Problem);
                Assert.Equal(new[] { "김하늘", "이바다" }, res.Rows.Select(x => x.Name));
                Assert.Equal("학교평가", res.Rows[1].Duties);
                Assert.Equal("연구부", res.Rows[1].Dept);
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
