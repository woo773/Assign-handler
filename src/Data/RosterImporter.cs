using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json;

namespace GongmunHelper.Data
{
    /// <summary>업무분장표 종류. 프로그램은 이 두 가지 표로만 담당자를 학습한다.</summary>
    public enum RosterKind
    {
        /// <summary>학교 업무분장표 (부서 · 직위 · 성명 · 담당업무)</summary>
        School,
        /// <summary>교육청·교육지원청 부서 업무분장표 (팀명 · 직급 · 성명 · 업무내용)</summary>
        Office,
    }

    /// <summary>업무분장표에서 읽은 한 사람</summary>
    public sealed class ImportedStaff
    {
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("position")] public string Position { get; set; } = "";
        [JsonProperty("dept")] public string Dept { get; set; } = "";
        [JsonProperty("duties")] public string Duties { get; set; } = "";
        [JsonProperty("isHead")] public bool IsHead { get; set; }
        [JsonProperty("userId")] public string UserId { get; set; } = "";
    }

    public sealed class ImportResult
    {
        public List<ImportedStaff> Rows = new List<ImportedStaff>();
        /// <summary>표를 찾지 못했을 때 등의 쉬운 말 안내 (성공이면 null)</summary>
        public string Problem;
    }

    /// <summary>
    /// 업무분장표 파일(.xlsx · .hwpx · .hwp · .pdf · .csv)을 읽어 명단으로 바꾼다.
    /// 표의 제목 줄(성명·업무 등)을 찾아 열을 맞추고, 합친 칸(부서 등)은 아래 줄에도 채운다.
    /// 파일 내용은 화면에 미리보기로만 넘기고, 사용자가 [저장]해야 암호화 저장소에 들어간다.
    /// </summary>
    public static class RosterImporter
    {
        public const int MaxRows = 3000;

        public static readonly string[] Extensions = { ".xlsx", ".hwpx", ".hwp", ".pdf", ".csv" };

        public static ImportResult Import(string path, RosterKind kind)
        {
            var tables = ReadTables(path, out string problem);
            if (tables == null) return Fail(problem);
            return FromTables(tables, kind);
        }

        /// <summary>
        /// 파일 안의 표들을 글자로 읽는다 (.xlsx · .hwpx · .hwp · .pdf · .csv). 엑셀·한글 프로그램을 띄우지 않고
        /// 압축·XML만 읽으므로 매크로가 실행되지 않는다. 실패하면 null과 쉬운 말 사유.
        /// 업무분장표 불러오기와 첨부 명단 읽기가 함께 쓴다.
        /// </summary>
        public static List<List<string[]>> ReadTables(string path, out string problem)
        {
            problem = null;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            try
            {
                switch (ext)
                {
                    case ".xlsx": return XlsxTables(path);
                    case ".hwpx": return HwpxTables(path);
                    case ".csv": return new List<List<string[]>> { CsvRows(File.ReadAllBytes(path)) };
                    case ".hwp":
                        try { return HwpReader.Tables(path); }
                        catch (HwpReader.HwpException ex) { problem = ex.UserMessage; return null; }
                    case ".pdf":
                        try { return PdfTableReader.Tables(path); }
                        catch (PdfTableReader.PdfException ex) { problem = ex.UserMessage; return null; }
                    case ".xls": problem = "예전 엑셀(.xls) 파일은 바로 읽을 수 없어요. 엑셀에서 .xlsx로 저장한 뒤 다시 골라 주세요."; return null;
                    default: problem = "엑셀(.xlsx), 한글(.hwp·.hwpx), PDF, CSV 파일만 읽을 수 있어요."; return null;
                }
            }
            catch (InvalidDataException) { problem = "파일이 손상되었거나 암호가 걸려 있어 읽지 못했어요."; }
            catch (IOException) { problem = "파일을 열 수 없어요. 다른 프로그램에서 열려 있다면 닫고 다시 시도해 주세요."; }
            catch (System.Xml.XmlException) { problem = "파일 안의 내용을 읽지 못했어요."; }
            catch (UnauthorizedAccessException) { problem = "파일을 열 권한이 없어요."; }
            return null;
        }

        private static ImportResult Fail(string msg) => new ImportResult { Problem = msg };

        // ── 표 → 명단 ───────────────────────────────────────────

        private static readonly Regex NameHeader = new Regex(@"^(성\s*명|이\s*름|교사명|담당자|직원명)$");
        private static readonly Regex DutyHeader = new Regex(@"(업무|담당)");
        private static readonly Regex PositionHeader = new Regex(@"(직\s*위|직\s*급|직급명|직\s*명|직책)");
        private static readonly Regex DeptHeader = new Regex(@"^(부\s*서(명)?|업무\s*부서|소\s*속|부|팀|팀\s*명|담당\s*부서|업무\s*분야|분\s*야)$");
        private static readonly Regex ClassHeader = new Regex(@"(학년|학\s*급|담임|반)");
        private static readonly Regex IdHeader = new Regex(@"(사용자\s*ID|아이디|^ID$)", RegexOptions.IgnoreCase);
        private static readonly Regex KoreanName = new Regex(@"^[가-힣]{2,5}$");

        public static ImportResult FromTables(List<List<string[]>> tables, RosterKind kind)
        {
            var result = new ImportResult();
            // 한 표에 같은 제목이 좌우로 반복되면(부서·업무·담당자 | 부서·업무·담당자) 묶음마다 따로 읽는다.
            // 좌우 묶음의 제목 줄 높이가 달라 서로 다른 줄에 있을 수 있으므로 앞 8줄에서 묶음마다 찾는다.
            var tableGroups = new List<List<(Cols cols, int hi)>>();
            foreach (var table in tables)
            {
                var groups = new List<(Cols cols, int hi)>();
                for (int i = 0; i < Math.Min(table.Count, 8); i++)
                    foreach (var g in MatchHeaders(table[i]))
                        if (!groups.Any(x => x.cols.Name == g.Name)) groups.Add((g, i));
                tableGroups.Add(groups);
            }
            bool sawHeader = tableGroups.Any(g => g.Count > 0);
            // 제목 줄이 있는 업무분장표라면, 제목 없이 따로 떨어진 작은 표(다음 쪽의 이어지는 부분 등)는 내용으로 열을 짐작한다
            if (sawHeader)
                for (int t = 0; t < tables.Count; t++)
                    if (tableGroups[t].Count == 0) tableGroups[t] = GuessColumns(tables[t]).Select(c => (c, -1)).ToList();

            for (int t = 0; t < tables.Count; t++)
            {
                var table = tables[t];
                foreach (var (cols, hi) in tableGroups[t])
                {
                    string lastDept = "";
                    for (int i = hi + 1; i < table.Count && result.Rows.Count < MaxRows; i++)
                    {
                        var r = table[i];
                        string dept = OneLine(At(r, cols.Dept));          // '방과후⏎·돌봄' → '방과후·돌봄'
                        if (dept.Length > 0) lastDept = dept;
                        // 표 중간(다음 쪽 첫 줄 등)에 제목 줄이 반복. 옆 묶음 칸은 보지 않는다
                        if (NameHeader.IsMatch(Clean(At(r, cols.Name)).Replace("\n", "").Replace(" ", ""))) continue;
                        var names = Names(At(r, cols.Name));
                        if (names.Count == 0) continue;                      // 빈 줄·구분 줄·결원 칸
                        string position = OneLine(At(r, cols.Position));
                        var dutyParts = new List<string>();
                        string cls = Clean(At(r, cols.Class));
                        if (cls.Length > 0 && cls != "-") dutyParts.Add(cls.Contains("담임") ? cls : cls + " 담임");
                        foreach (int d in cols.Duties) dutyParts.Add(Clean(At(r, d)));
                        string duties = NormalizeDuties(string.Join(", ", dutyParts.Where(x => x.Length > 0)));
                        string userId = names.Count == 1 ? Clean(At(r, cols.Id)).Replace(" ", "") : "";

                        bool head = IsHead(position, duties, kind);
                        foreach (string name in names)
                            result.Rows.Add(new ImportedStaff
                            {
                                Name = name,
                                Position = HeadPosition(position, head),
                                Dept = dept.Length > 0 ? dept : lastDept,
                                Duties = duties,
                                IsHead = head,
                                UserId = userId,
                            });
                    }
                }
            }

            // 같은 사람이 여러 표에 나오면 업무를 합친다
            result.Rows = result.Rows
                .GroupBy(x => x.Name + "|" + x.Dept)
                .Select(g =>
                {
                    var f = g.First();
                    f.Duties = NormalizeDuties(string.Join(", ", g.Select(x => x.Duties)));
                    f.IsHead = g.Any(x => x.IsHead);
                    f.Position = HeadPosition(f.Position, f.IsHead);
                    if (string.IsNullOrEmpty(f.UserId)) f.UserId = g.Select(x => x.UserId).FirstOrDefault(x => x.Length > 0) ?? "";
                    return f;
                }).ToList();

            if (result.Rows.Count == 0)
                result.Problem = sawHeader
                    ? "표는 찾았지만 사람 이름을 읽지 못했어요. 성명 칸에 이름이 들어 있는지 확인해 주세요."
                    : "업무분장표를 찾지 못했어요. 표의 첫 줄에 '성명'과 '담당업무' 같은 제목이 있어야 해요.";
            return result;
        }

        private sealed class Cols
        {
            public int Name = -1, Position = -1, Dept = -1, Class = -1, Id = -1;
            public List<int> Duties = new List<int>();
        }

        /// <summary>
        /// 제목 줄이면 열 묶음들을 돌려준다(아니면 빈 목록). 성명·부서·직위·ID 제목이 다시 나오면
        /// 오른쪽에 붙은 다음 묶음으로 본다. 합친 칸이 옆 칸에 채워져 같은 제목이 이어지면 한 열로 본다.
        /// </summary>
        private static List<Cols> MatchHeaders(string[] row)
        {
            var groups = new List<Cols>();
            var c = new Cols();
            string prev = null;
            for (int j = 0; j < row.Length; j++)
            {
                string h = Clean(row[j]).Replace("\n", "").Replace(" ", "");   // '업 무 내 용'처럼 띄어 쓴 제목
                bool same = h.Length > 0 && h == prev;
                prev = h;
                if (h.Length == 0 || h.Length > 12 || same) continue;
                bool name = NameHeader.IsMatch(h);
                bool id = !name && IdHeader.IsMatch(h);
                bool dept = !name && !id && DeptHeader.IsMatch(h);
                bool pos = !name && !id && !dept && PositionHeader.IsMatch(h);
                if ((name && c.Name >= 0) || (id && c.Id >= 0) || (dept && c.Dept >= 0) || (pos && c.Position >= 0))
                {
                    if (c.Name >= 0 && c.Duties.Count > 0) groups.Add(c);
                    c = new Cols();
                }
                if (name) c.Name = j;
                else if (id) c.Id = j;
                else if (dept) c.Dept = j;
                else if (pos) c.Position = j;
                else if (DutyHeader.IsMatch(h) && !h.Contains("부서")) c.Duties.Add(j);
                else if (c.Class < 0 && ClassHeader.IsMatch(h)) c.Class = j;
            }
            if (c.Name >= 0 && c.Duties.Count > 0) groups.Add(c);
            return groups;
        }

        /// <summary>
        /// 제목 줄이 없는 표에서 열을 짐작한다. 대부분 칸이 사람 이름인 열을 성명 열로,
        /// 그 바로 옆에서 글이 가장 긴 열을 업무 열로, 그 묶음의 맨 왼쪽 짧은 글 열을 부서 열로 본다.
        /// </summary>
        private static List<Cols> GuessColumns(List<string[]> table)
        {
            var groups = new List<Cols>();
            if (table.Count == 0) return groups;
            int n = Math.Min(60, table.Max(r => r.Length));
            double AvgLen(int j)
            {
                var cells = table.Select(r => Clean(At(r, j))).Where(s => s.Length > 0).ToList();
                return cells.Count == 0 ? 0 : cells.Average(s => s.Length);
            }
            bool IsNameCol(int j)
            {
                var cells = table.Select(r => At(r, j)).Where(s => Clean(s).Length > 0).ToList();
                // 부서·계 이름('방과후·돌봄', '행정기획')도 짧은 한글이라 이름처럼 보이므로 흔한 성씨로 시작하는지도 본다
                return cells.Count >= 1 && cells.Count(s =>
                {
                    var ns = Names(s);
                    return ns.Count > 0 && ns.All(x => Surnames.IndexOf(x[0]) >= 0);
                }) * 10 >= cells.Count * 6;
            }
            var nameCols = Enumerable.Range(0, n).Where(IsNameCol).ToList();
            int segStart = 0;
            foreach (int nc in nameCols)
            {
                var c = new Cols { Name = nc };
                int duty = new[] { nc - 1, nc + 1 }
                    .Where(j => j >= 0 && j < n && !nameCols.Contains(j))
                    .OrderByDescending(AvgLen).Where(j => AvgLen(j) > 4).DefaultIfEmpty(-1).First();
                if (duty < 0) { segStart = nc + 1; continue; }
                c.Duties.Add(duty);
                if (segStart < nc && segStart != duty && !nameCols.Contains(segStart) && AvgLen(segStart) > 0 && AvgLen(segStart) <= 15)
                    c.Dept = segStart;
                groups.Add(c);
                segStart = Math.Max(nc, duty) + 1;
            }
            return groups;
        }

        /// <summary>흔한 성씨 (제목 없는 표에서 성명 열을 짐작할 때만 씀)</summary>
        private const string Surnames = "김이박최정강조윤장임한오서신권황안송류유전홍고문양손배백허남심노하곽성차주우구민진나지엄채원천방공현함변염여추도소석선설마길연위표명기반왕금옥육인맹제모탁국어은편용예봉경사부라형";

        /// <summary>이름 칸에 사람 대신 들어가는 말 (두세 글자 한글이라 이름처럼 보임)</summary>
        private static readonly HashSet<string> NotNames = new HashSet<string>
        {
            "교장", "교감", "교무", "연구", "행정", "전담", "담임", "학년", "공통", "미정", "결원", "전체", "해당", "각자", "전원",
            "부장", "교사", "실장", "주무관", "실무사", "기간제", "강사", "학년부", "교무실", "행정실", "구성원", "사서", "영양사",
            "성명", "이름", "담당자", "담당", "교사명", "직원명",
        };

        /// <summary>이름 앞에 붙여 쓴 직종 ('교무실무사김수진', '사서 백희경')</summary>
        private static readonly Regex RolePrefix = new Regex(
            @"^(교무행정지원사|행정지원사|교무실무사|전산실무사|과학실무사|특수실무사|늘봄실무사|돌봄전담사|사서교사|보건교사|영양교사|상담교사|사서|영양사|조리사|주무관|행정실장|교장|교감|교사|부장)\s*");

        /// <summary>
        /// 이름 칸의 사람 이름들. 한 칸에 여러 명이 줄바꿈·쉼표로 들어 있으면 모두 돌려준다.
        /// '김 하 늘'처럼 띄어 쓴 한 사람 이름, 직종을 앞에 붙인 이름, 괄호 덧붙임('김순정(대체)')도 읽는다.
        /// </summary>
        private static List<string> Names(string cell)
        {
            string c = Regex.Replace(Clean(cell), @"\([^)]*\)", "").Trim();
            string whole = c.Replace(" ", "").Replace("\n", "");
            string bare = RolePrefix.Replace(whole, "");                           // '사서⏎백희경' → '백희경'
            if (bare != whole && KoreanName.IsMatch(bare) && !NotNames.Contains(bare)) return new List<string> { bare };
            if (KoreanName.IsMatch(whole)) return NotNames.Contains(whole) ? new List<string>() : new List<string> { whole };
            var parts = Regex.Split(c, @"[\n,，、/·ㆍ]+")
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .ToList();
            // 한 줄 안에서 '사서 백희경'처럼 직종과 이름을 띄어 쓴 경우
            if (parts.Count == 1) parts = parts[0].Split(' ').Where(p => p.Length > 0).ToList();
            var names = new List<string>();
            foreach (var raw in parts)
            {
                string p = raw.Replace(" ", "");
                if (NotNames.Contains(p)) { if (RolePrefix.Replace(p, "").Length == 0) continue; return new List<string>(); }   // 직종만 적힌 줄은 건너뜀
                string stripped = RolePrefix.Replace(p, "");
                if (stripped.Length == 0) continue;                                 // '특수실무사'처럼 직종만
                p = stripped;
                if (!KoreanName.IsMatch(p) || NotNames.Contains(p)) return new List<string>();   // 이름이 아닌 글이 섞임
                names.Add(p);
            }
            return names.Distinct().ToList();
        }

        /// <summary>
        /// 부장인데 직위를 '교사'로 적었으면 '부장교사'로 (에듀파인 직위 표기와 같게, 화면에도 부장교사로 보이게. 2026-12-08 사용자 지시)
        /// </summary>
        public static string HeadPosition(string position, bool isHead) =>
            isHead && (position ?? "").Trim() == "교사" ? "부장교사" : position;

        private static bool IsHead(string position, string duties, RosterKind kind)
        {
            string first = duties.Split(',').FirstOrDefault()?.Trim() ?? "";
            if (Regex.IsMatch(position, "부장") || Regex.IsMatch(first, @"부장$")) return true;
            if (kind == RosterKind.Office && Regex.IsMatch(position + " " + first, "(팀장|과장|담당관|단장)")) return true;
            return false;
        }

        private static string NormalizeDuties(string s)
        {
            var parts = Regex.Split(s ?? "", @"\s*(?:,|，|、|;|\r?\n|\s-\s|^-\s|○|◦|∘|•|▪)\s*")
                .Select(p => p.Trim().TrimStart('-', ' ').Trim())
                .Where(p => p.Length > 0)
                .Distinct();
            return string.Join(", ", parts);
        }

        /// <summary>칸 안 여러 줄을 한 줄로 붙인다 (좁은 칸에서 꺾인 부서·직위 이름)</summary>
        private static string OneLine(string s) => Regex.Replace(Clean(s), @"\s*\n\s*", "");

        private static string At(string[] r, int i) => i >= 0 && i < r.Length ? r[i] ?? "" : "";

        private static string Clean(string s) =>
            Regex.Replace((s ?? "").Replace(' ', ' ').Replace("\r", ""), @"[ \t]+", " ").Trim();

        // ── .xlsx ───────────────────────────────────────────────

        public static List<List<string[]>> XlsxTables(string path)
        {
            using (var zip = ZipFile.OpenRead(path)) return XlsxTables(zip);
        }

        public static List<List<string[]>> XlsxTables(ZipArchive zip)
        {
            var shared = new List<string>();
            var ss = zip.GetEntry("xl/sharedStrings.xml");
            if (ss != null)
            {
                var doc = Load(ss);
                foreach (var si in doc.Root.Elements().Where(e => e.Name.LocalName == "si"))
                    shared.Add(string.Concat(si.Descendants().Where(e => e.Name.LocalName == "t").Select(t => t.Value)));
            }

            var tables = new List<List<string[]>>();
            foreach (var entry in zip.Entries
                         .Where(e => Regex.IsMatch(e.FullName, @"^xl/worksheets/sheet\d+\.xml$"))
                         .OrderBy(e => int.Parse(Regex.Match(e.FullName, @"\d+").Value)))
            {
                var doc = Load(entry);
                var grid = new SortedDictionary<int, SortedDictionary<int, string>>();
                foreach (var c in doc.Descendants().Where(e => e.Name.LocalName == "c"))
                {
                    var (row, col) = CellRef((string)c.Attribute("r"));
                    if (row < 0) continue;
                    string t = (string)c.Attribute("t");
                    string v = c.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
                    string text;
                    if (t == "s") text = int.TryParse(v, out int k) && k >= 0 && k < shared.Count ? shared[k] : "";
                    else if (t == "inlineStr") text = string.Concat(c.Descendants().Where(e => e.Name.LocalName == "t").Select(x => x.Value));
                    else text = v ?? "";
                    Put(grid, row, col, text);
                    if (grid.Count > MaxRows * 2) break;
                }
                // 합친 칸: 왼쪽 위 값을 영역 전체에 채움
                foreach (var m in doc.Descendants().Where(e => e.Name.LocalName == "mergeCell"))
                {
                    var refs = ((string)m.Attribute("ref") ?? "").Split(':');
                    if (refs.Length != 2) continue;
                    var (r1, c1) = CellRef(refs[0]);
                    var (r2, c2) = CellRef(refs[1]);
                    if (r1 < 0 || r2 < r1 || c2 < c1 || (r2 - r1) > 500 || (c2 - c1) > 50) continue;
                    string val = Get(grid, r1, c1);
                    for (int r = r1; r <= r2; r++)
                        for (int cc = c1; cc <= c2; cc++)
                            if (r != r1 || cc != c1) Put(grid, r, cc, val);
                }
                tables.Add(ToRows(grid));
            }
            return tables;
        }

        private static (int row, int col) CellRef(string r)
        {
            var m = Regex.Match(r ?? "", @"^([A-Z]+)(\d+)$");
            if (!m.Success) return (-1, -1);
            int col = 0;
            foreach (char ch in m.Groups[1].Value) col = col * 26 + (ch - 'A' + 1);
            return (int.Parse(m.Groups[2].Value) - 1, col - 1);
        }

        // ── .hwpx ───────────────────────────────────────────────

        public static List<List<string[]>> HwpxTables(string path)
        {
            using (var zip = ZipFile.OpenRead(path)) return HwpxTables(zip);
        }

        public static List<List<string[]>> HwpxTables(ZipArchive zip)
        {
            var tables = new List<List<string[]>>();
            foreach (var entry in zip.Entries
                         .Where(e => Regex.IsMatch(e.FullName, @"^Contents/section\d+\.xml$", RegexOptions.IgnoreCase))
                         .OrderBy(e => int.Parse(Regex.Match(e.FullName, @"\d+").Value)))
            {
                var doc = Load(entry);
                foreach (var tbl in doc.Descendants().Where(e => e.Name.LocalName == "tbl"))
                {
                    var grid = new SortedDictionary<int, SortedDictionary<int, string>>();
                    int rowIdx = 0;
                    foreach (var tr in tbl.Elements().Where(e => e.Name.LocalName == "tr"))
                    {
                        int colIdx = 0;
                        foreach (var tc in tr.Elements().Where(e => e.Name.LocalName == "tc"))
                        {
                            var addr = tc.Elements().FirstOrDefault(e => e.Name.LocalName == "cellAddr");
                            var span = tc.Elements().FirstOrDefault(e => e.Name.LocalName == "cellSpan");
                            int r = (int?)addr?.Attribute("rowAddr") ?? rowIdx;
                            int c = (int?)addr?.Attribute("colAddr") ?? colIdx;
                            int rs = Math.Max(1, Math.Min(500, (int?)span?.Attribute("rowSpan") ?? 1));
                            int cs = Math.Max(1, Math.Min(50, (int?)span?.Attribute("colSpan") ?? 1));
                            string text = CellText(tc, tbl);
                            for (int dr = 0; dr < rs; dr++)
                                for (int dc = 0; dc < cs; dc++)
                                    Put(grid, r + dr, c + dc, text);
                            colIdx = c + cs;
                        }
                        rowIdx++;
                    }
                    tables.Add(ToRows(grid));
                }
            }
            return tables;
        }

        /// <summary>칸 안 글자. 문단은 줄바꿈으로, 칸 안에 들어 있는 다른 표의 글자는 뺀다.</summary>
        private static string CellText(XElement tc, XElement ownTable)
        {
            var paras = new List<string>();
            foreach (var p in tc.Descendants().Where(e => e.Name.LocalName == "p"))
            {
                if (NearestTable(p) != ownTable) continue;
                string s = string.Concat(p.Descendants()
                    .Where(e => e.Name.LocalName == "t" && NearestTable(e) == ownTable)
                    .Select(e => e.Value));
                if (s.Trim().Length > 0) paras.Add(s.Trim());
            }
            return string.Join("\n", paras);
        }

        private static XElement NearestTable(XElement e)
        {
            for (var a = e.Parent; a != null; a = a.Parent)
                if (a.Name.LocalName == "tbl") return a;
            return null;
        }

        // ── .csv ────────────────────────────────────────────────

        public static List<string[]> CsvRows(byte[] bytes)
        {
            string text = new UTF8Encoding(false, false).GetString(bytes);
            if (text.Contains('�'))
            {
                try { text = Encoding.GetEncoding(949).GetString(bytes); } catch { /* 그대로 */ }
            }
            text = text.TrimStart('﻿');
            var rows = new List<string[]>();
            var cur = new List<string>();
            var sb = new StringBuilder();
            bool q = false;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (q)
                {
                    if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                    else if (ch == '"') q = false;
                    else sb.Append(ch);
                }
                else if (ch == '"') q = true;
                else if (ch == ',' || ch == '\t') { cur.Add(sb.ToString()); sb.Clear(); }
                else if (ch == '\n')
                {
                    cur.Add(sb.ToString().TrimEnd('\r')); sb.Clear();
                    rows.Add(cur.ToArray()); cur.Clear();
                    if (rows.Count > MaxRows * 2) break;
                }
                else sb.Append(ch);
            }
            if (sb.Length > 0 || cur.Count > 0) { cur.Add(sb.ToString()); rows.Add(cur.ToArray()); }
            return rows;
        }

        // ── 공통 ────────────────────────────────────────────────

        private static XDocument Load(ZipArchiveEntry e)
        {
            if (e.Length > 50L * 1024 * 1024) throw new InvalidDataException("too_large");
            using (var s = e.Open()) return XDocument.Load(s);
        }

        private static void Put(SortedDictionary<int, SortedDictionary<int, string>> g, int r, int c, string v)
        {
            if (!g.TryGetValue(r, out var row)) g[r] = row = new SortedDictionary<int, string>();
            row[c] = v ?? "";
        }

        private static string Get(SortedDictionary<int, SortedDictionary<int, string>> g, int r, int c) =>
            g.TryGetValue(r, out var row) && row.TryGetValue(c, out var v) ? v : "";

        private static List<string[]> ToRows(SortedDictionary<int, SortedDictionary<int, string>> g)
        {
            var rows = new List<string[]>();
            foreach (var row in g.Values)
            {
                int n = row.Count == 0 ? 0 : row.Keys.Max() + 1;
                if (n > 60) n = 60;
                var arr = new string[n];
                foreach (var kv in row) if (kv.Key < n) arr[kv.Key] = kv.Value;
                rows.Add(arr);
            }
            return rows;
        }
    }
}
