using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using GongmunHelper.Data;
using Xunit;

namespace GongmunHelper.Automation.Tests
{
    public class ImporterTests
    {
        private static ZipArchive Zip(params (string name, string xml)[] files)
        {
            var ms = new MemoryStream();
            using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
                foreach (var (name, xml) in files)
                    using (var w = new StreamWriter(z.CreateEntry(name).Open(), new UTF8Encoding(false)))
                        w.Write(xml);
            ms.Position = 0;
            return new ZipArchive(ms, ZipArchiveMode.Read);
        }

        [Fact]
        public void 학교_업무분장표_xlsx_합친칸_부서를_채운다()
        {
            const string ss = @"<sst xmlns=""http://schemas.openxmlformats.org/spreadsheetml/2006/main"">
<si><t>2026학년도 업무분장표</t></si><si><t>부서</t></si><si><t>직위</t></si><si><t>성명</t></si><si><t>담당업무</t></si>
<si><t>교무부</t></si><si><t>부장</t></si><si><t>김 하 늘</t></si><si><t>교무기획부장, 교육과정</t></si>
<si><t>교사</t></si><si><t>이바다</t></si><si><r><t>학적</t></r><r><t>, 정보공시</t></r></si></sst>";
            const string sheet = @"<worksheet xmlns=""http://schemas.openxmlformats.org/spreadsheetml/2006/main""><sheetData>
<row r=""1""><c r=""A1"" t=""s""><v>0</v></c></row>
<row r=""2""><c r=""A2"" t=""s""><v>1</v></c><c r=""B2"" t=""s""><v>2</v></c><c r=""C2"" t=""s""><v>3</v></c><c r=""D2"" t=""s""><v>4</v></c></row>
<row r=""3""><c r=""A3"" t=""s""><v>5</v></c><c r=""B3"" t=""s""><v>6</v></c><c r=""C3"" t=""s""><v>7</v></c><c r=""D3"" t=""s""><v>8</v></c></row>
<row r=""4""><c r=""B4"" t=""s""><v>9</v></c><c r=""C4"" t=""s""><v>10</v></c><c r=""D4"" t=""s""><v>11</v></c></row>
</sheetData><mergeCells count=""1""><mergeCell ref=""A3:A4""/></mergeCells></worksheet>";
            using (var z = Zip(("xl/sharedStrings.xml", ss), ("xl/worksheets/sheet1.xml", sheet)))
            {
                var r = RosterImporter.FromTables(RosterImporter.XlsxTables(z), RosterKind.School);
                Assert.Null(r.Problem);
                Assert.Equal(2, r.Rows.Count);
                Assert.Equal("김하늘", r.Rows[0].Name);
                Assert.True(r.Rows[0].IsHead);
                Assert.Equal("교무부", r.Rows[1].Dept);
                Assert.Equal("학적, 정보공시", r.Rows[1].Duties);
                Assert.False(r.Rows[1].IsHead);
                Assert.Equal("", r.Rows[1].UserId);
            }
        }

        [Fact]
        public void 부서_업무분장표_hwpx_팀장은_결재자()
        {
            string Tc(int r, int c, string t, int rs = 1) =>
                $@"<hp:tc><hp:subList><hp:p><hp:run><hp:t>{t}</hp:t></hp:run></hp:p></hp:subList><hp:cellAddr colAddr=""{c}"" rowAddr=""{r}""/><hp:cellSpan colSpan=""1"" rowSpan=""{rs}""/></hp:tc>";
            string xml = $@"<hs:sec xmlns:hs=""http://www.hancom.co.kr/hwpml/2011/section"" xmlns:hp=""http://www.hancom.co.kr/hwpml/2011/paragraph""><hp:p><hp:run><hp:tbl>
<hp:tr>{Tc(0, 0, "팀명")}{Tc(0, 1, "직급")}{Tc(0, 2, "성명")}{Tc(0, 3, "업무내용")}</hp:tr>
<hp:tr>{Tc(1, 0, "초등교육팀", 2)}{Tc(1, 1, "장학관")}{Tc(1, 2, "최구름")}{Tc(1, 3, "팀장")}</hp:tr>
<hp:tr>{Tc(2, 1, "장학사")}{Tc(2, 2, "정들판")}{Tc(2, 3, "돌봄교실·방과후 운영")}</hp:tr>
</hp:tbl></hp:run></hp:p></hs:sec>";
            using (var z = Zip(("Contents/section0.xml", xml)))
            {
                var r = RosterImporter.FromTables(RosterImporter.HwpxTables(z), RosterKind.Office);
                Assert.Null(r.Problem);
                Assert.Equal(new[] { "최구름", "정들판" }, r.Rows.Select(x => x.Name));
                Assert.True(r.Rows[0].IsHead);
                Assert.Equal("초등교육팀", r.Rows[1].Dept);           // 합친 칸 아래 줄
                Assert.Equal("돌봄교실·방과후 운영", r.Rows[1].Duties); // 가운뎃점은 나누지 않음
            }
        }

        [Fact]
        public void csv_와_제목없는_표()
        {
            var bytes = new UTF8Encoding(true).GetBytes("성명,직위,담당업무,사용자ID\r\n홍길동,교사,\"안전교육, 교통안전\",hong01\r\n");
            var r = RosterImporter.FromTables(new List<List<string[]>> { RosterImporter.CsvRows(bytes) }, RosterKind.School);
            Assert.Equal("hong01", r.Rows.Single().UserId);
            Assert.Equal("안전교육, 교통안전", r.Rows.Single().Duties);

            var none = RosterImporter.FromTables(new List<List<string[]>> { new List<string[]> { new[] { "a", "b" } } }, RosterKind.School);
            Assert.Empty(none.Rows);
            Assert.NotNull(none.Problem);
        }

        [Fact]
        public void 부장교사는_부장으로_불러옴()
        {
            var bytes = new UTF8Encoding(true).GetBytes("성명,직위,담당업무\r\n김교무,부장교사,교무 총괄\r\n이연구,교사,\"연구부장, 교육과정\"\r\n박담임,교사,학적\r\n");
            var r = RosterImporter.FromTables(new List<List<string[]>> { RosterImporter.CsvRows(bytes) }, RosterKind.School);
            Assert.Equal(3, r.Rows.Count);
            Assert.True(r.Rows[0].IsHead);
            Assert.Equal("부장교사", r.Rows[0].Position);
            Assert.True(r.Rows[1].IsHead);                 // 업무 첫머리가 'OO부장'
            Assert.Equal("부장교사", r.Rows[1].Position);
            Assert.False(r.Rows[2].IsHead);
            Assert.Equal("교사", r.Rows[2].Position);
            Assert.Equal("교감", RosterImporter.HeadPosition("교감", true));
        }

        [Fact]
        public void 지원하지_않는_형식은_안내()
        {
            Assert.Contains(".xlsx", RosterImporter.Import("x.xls", RosterKind.School).Problem);
            Assert.Contains("한글", RosterImporter.Import("x.docx", RosterKind.School).Problem);
        }
    }
}
