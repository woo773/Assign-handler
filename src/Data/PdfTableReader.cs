using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;

namespace GongmunHelper.Data
{
    /// <summary>
    /// PDF 안의 표를 읽는다. PDF에는 '표'가 따로 없고 선과 글자 위치만 있으므로,
    /// 가로선·세로선으로 칸 격자를 다시 만들고(선이 없는 곳은 합친 칸), 글자를 칸에 나눠 담는다.
    /// 결과는 .hwpx 읽기와 같은 모양(표 → 줄 → 칸 글자, 합친 칸은 채움)이다.
    /// 한글·워드에서 PDF로 저장한 문서를 대상으로 하며, 스캔한 PDF(그림)는 읽지 못한다.
    /// 글꼴·압축 해석은 PdfPig(순수 .NET)가 맡고, 스크립트·첨부 파일은 실행하지 않는다.
    /// </summary>
    public static class PdfTableReader
    {
        public sealed class PdfException : Exception
        {
            public string UserMessage { get; }
            public PdfException(string userMessage) : base(userMessage) { UserMessage = userMessage; }
        }

        /// <summary>글자 한 개 (PDF 좌표: 아래가 0, 위로 갈수록 커짐)</summary>
        public struct Glyph
        {
            public string Text;
            public double Left, Right, Bottom, Top, Base, Size;
        }

        /// <summary>가로 또는 세로 선분</summary>
        public struct Seg
        {
            public double X1, Y1, X2, Y2;
            public bool IsH => Math.Abs(Y2 - Y1) < Math.Abs(X2 - X1);
            public static Seg H(double y, double x1, double x2) => new Seg { X1 = Math.Min(x1, x2), X2 = Math.Max(x1, x2), Y1 = y, Y2 = y };
            public static Seg V(double x, double y1, double y2) => new Seg { X1 = x, X2 = x, Y1 = Math.Min(y1, y2), Y2 = Math.Max(y1, y2) };
        }

        /// <summary>한 쪽에서 찾은 표: 세로 경계(왼쪽→오른쪽), 위 끝, 줄들</summary>
        public sealed class PageTable
        {
            public double[] Xs;
            public double Top;
            public List<string[]> Rows;
        }

        private const int MaxPages = 200;
        private const double Tol = 2.0;

        public static List<List<string[]>> Tables(string path)
        {
            var tables = new List<List<string[]>>();
            PageTable prev = null;
            int glyphCount = 0;
            try
            {
                var options = new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true, ClipPaths = false };
                using (var doc = PdfDocument.Open(path, options))
                {
                    int n = Math.Min(doc.NumberOfPages, MaxPages);
                    for (int p = 1; p <= n; p++)
                    {
                        var page = doc.GetPage(p);
                        var glyphs = Glyphs(page);
                        glyphCount += glyphs.Count(g => !string.IsNullOrWhiteSpace(g.Text));
                        var found = PageTables(Segments(page), glyphs);
                        for (int i = 0; i < found.Count; i++)
                        {
                            var t = found[i];
                            // 앞쪽 마지막 표와 칸 경계가 같으면 다음 쪽으로 이어진 같은 표
                            if (i == 0 && prev != null && SameColumns(prev.Xs, t.Xs)) { prev.Rows.AddRange(t.Rows); continue; }
                            tables.Add(t.Rows);
                            prev = t;
                        }
                        if (found.Count == 0) prev = null;
                    }
                }
            }
            catch (FileLoadException)
            {
                // PDF 파일이 아니라 PDF 읽기 부품(DLL)을 못 불러온 경우 (설치 파일이 빠졌거나 버전이 어긋남)
                throw new PdfException("PDF 읽기 부품을 불러오지 못했어요. 프로그램을 다시 설치해 주세요.");
            }
            catch (PdfDocumentEncryptedException)
            {
                throw new PdfException("암호가 걸린 PDF라 읽지 못했어요. 암호를 푼 파일이나 원본 한글·엑셀 파일로 불러와 주세요.");
            }
            catch (Exception ex) when (!(ex is IOException) && !(ex is UnauthorizedAccessException) && !(ex is PdfException) && !(ex is OutOfMemoryException))
            {
                throw new PdfException("PDF 파일을 읽지 못했어요. 파일이 손상되었을 수 있어요. 원본 한글·엑셀 파일로 불러와 주세요.");
            }

            if (glyphCount == 0)
                throw new PdfException("PDF에서 글자를 찾지 못했어요. 스캔한 PDF는 읽을 수 없어요. 원본 한글·엑셀 파일로 불러와 주세요.");
            if (tables.Count == 0)
                throw new PdfException("PDF에서 표를 찾지 못했어요. 칸 테두리 선이 있는 표만 읽을 수 있어요. 원본 한글·엑셀 파일로 불러와 주세요.");
            return tables;
        }

        private static bool SameColumns(double[] a, double[] b) =>
            a.Length == b.Length && a.Zip(b, (x, y) => Math.Abs(x - y)).All(d => d <= 3);

        // ── PdfPig → 글자·선분 ─────────────────────────────────────

        private static List<Glyph> Glyphs(UglyToad.PdfPig.Content.Page page)
        {
            var list = new List<Glyph>(page.Letters.Count);
            foreach (var l in page.Letters)
            {
                if (string.IsNullOrEmpty(l.Value)) continue;
                var r = l.BoundingBox;
                double size = l.PointSize > 0.5 ? l.PointSize : Math.Max(r.Height, 1);
                double left = Math.Min(r.Left, r.Right), right = Math.Max(r.Left, r.Right);
                if (right - left < 0.01) { left = l.StartBaseLine.X; right = Math.Max(l.EndBaseLine.X, left + l.Width); }
                list.Add(new Glyph
                {
                    Text = l.Value,
                    Left = left,
                    Right = right,
                    Bottom = Math.Min(r.Bottom, r.Top),
                    Top = Math.Max(r.Bottom, r.Top),
                    Base = l.StartBaseLine.Y,
                    Size = size,
                });
            }
            return list;
        }

        private static List<Seg> Segments(UglyToad.PdfPig.Content.Page page)
        {
            var segs = new List<Seg>();
            foreach (var path in page.Paths)
            {
                if (path.IsClipping || (!path.IsStroked && !path.IsFilled)) continue;
                foreach (var sub in path)
                {
                    // 칠한 가는 사각형도 선으로 본다 (테두리를 면으로 그리는 프로그램)
                    var box = sub.GetBoundingRectangle();
                    if (path.IsFilled && !path.IsStroked)
                    {
                        if (box.HasValue)
                        {
                            var b = box.Value;
                            if (b.Width <= 2.5 && b.Height > 3) segs.Add(Seg.V((b.Left + b.Right) / 2, b.Bottom, b.Top));
                            else if (b.Height <= 2.5 && b.Width > 3) segs.Add(Seg.H((b.Bottom + b.Top) / 2, b.Left, b.Right));
                        }
                        continue;
                    }
                    PdfPoint start = default, cur = default;
                    foreach (var cmd in sub.Commands)
                    {
                        switch (cmd)
                        {
                            case PdfSubpath.Move m: start = cur = m.Location; break;
                            case PdfSubpath.Line ln: AddLine(segs, ln.From, ln.To); cur = ln.To; break;
                            case PdfSubpath.Close _: AddLine(segs, cur, start); cur = start; break;
                            case PdfSubpath.CubicBezierCurve c: cur = c.EndPoint; break;
                            case PdfSubpath.QuadraticBezierCurve q: cur = q.EndPoint; break;
                        }
                    }
                }
            }
            return segs;
        }

        private static void AddLine(List<Seg> segs, PdfPoint a, PdfPoint b)
        {
            double dx = Math.Abs(a.X - b.X), dy = Math.Abs(a.Y - b.Y);
            if (dx < 0.8 && dy >= 2) segs.Add(Seg.V((a.X + b.X) / 2, a.Y, b.Y));
            else if (dy < 0.8 && dx >= 2) segs.Add(Seg.H((a.Y + b.Y) / 2, a.X, b.X));
        }

        // ── 선분 → 표 ─────────────────────────────────────────────

        /// <summary>한 쪽의 선분과 글자로 표들을 만든다 (위쪽 표부터).</summary>
        public static List<PageTable> PageTables(List<Seg> segs, List<Glyph> glyphs)
        {
            var hs = MergeLines(segs.Where(s => s.IsH).ToList(), horizontal: true);
            var vs = MergeLines(segs.Where(s => !s.IsH).ToList(), horizontal: false);
            if (hs.Count < 2 || vs.Count < 1) return new List<PageTable>();

            // 서로 닿는 선끼리 묶으면 표 하나
            int nh = hs.Count, nv = vs.Count;
            var parent = Enumerable.Range(0, nh + nv).ToArray();
            int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
            for (int i = 0; i < nh; i++)
                for (int j = 0; j < nv; j++)
                    if (vs[j].X1 >= hs[i].X1 - Tol && vs[j].X1 <= hs[i].X2 + Tol &&
                        hs[i].Y1 >= vs[j].Y1 - Tol && hs[i].Y1 <= vs[j].Y2 + Tol)
                        parent[Find(i)] = Find(nh + j);

            var used = new bool[glyphs.Count];
            // 띄어쓰기를 공백 글자로 넣은 PDF인지 (한글에서 저장한 PDF는 그렇다)
            int spaces = glyphs.Count(g => string.IsNullOrWhiteSpace(g.Text));
            bool spaceGlyphs = spaces >= 3 && spaces * 40 >= glyphs.Count;
            var result = new List<PageTable>();
            foreach (var comp in Enumerable.Range(0, nh + nv).GroupBy(Find))
            {
                var ch = comp.Where(i => i < nh).Select(i => hs[i]).ToList();
                var cv = comp.Where(i => i >= nh).Select(i => vs[i - nh]).ToList();
                if (ch.Count < 2 || cv.Count < 1) continue;
                var t = BuildTable(ch, cv, glyphs, used, spaceGlyphs);
                if (t != null) result.Add(t);
            }
            return result.OrderByDescending(t => t.Top).ToList();
        }

        private static List<Seg> MergeLines(List<Seg> segs, bool horizontal)
        {
            double Pos(Seg s) => horizontal ? s.Y1 : s.X1;
            double A(Seg s) => horizontal ? s.X1 : s.Y1;
            double B(Seg s) => horizontal ? s.X2 : s.Y2;
            var outList = new List<Seg>();
            foreach (var band in Cluster(segs.OrderBy(Pos).ToList(), Pos, 1.0))
            {
                double pos = band.Average(Pos);
                double a = 0, b = 0; bool open = false;
                foreach (var s in band.OrderBy(A))
                {
                    if (open && A(s) <= b + 1.5) { b = Math.Max(b, B(s)); continue; }
                    if (open) outList.Add(horizontal ? Seg.H(pos, a, b) : Seg.V(pos, a, b));
                    a = A(s); b = B(s); open = true;
                }
                if (open) outList.Add(horizontal ? Seg.H(pos, a, b) : Seg.V(pos, a, b));
            }
            return outList;
        }

        /// <summary>정렬된 목록을 값 차이가 tol 이하인 무리로 나눈다.</summary>
        private static List<List<T>> Cluster<T>(List<T> sorted, Func<T, double> key, double tol)
        {
            var groups = new List<List<T>>();
            foreach (var x in sorted)
            {
                if (groups.Count > 0 && key(x) - key(groups[groups.Count - 1][groups[groups.Count - 1].Count - 1]) <= tol)
                    groups[groups.Count - 1].Add(x);
                else groups.Add(new List<T> { x });
            }
            return groups;
        }

        private static double[] Positions(IEnumerable<double> values) =>
            Cluster(values.OrderBy(v => v).ToList(), v => v, Tol).Select(g => g.Average()).ToArray();

        private static PageTable BuildTable(List<Seg> hs, List<Seg> vs, List<Glyph> glyphs, bool[] used, bool spaceGlyphs)
        {
            // 바깥 왼쪽·오른쪽 테두리가 없는 표(공문서에 흔함)도 가로선 끝을 경계로 삼는다
            var xs = Positions(vs.Select(v => v.X1).Concat(new[] { hs.Min(h => h.X1), hs.Max(h => h.X2) }));
            var ys = Positions(hs.Select(h => h.Y1).Concat(new[] { vs.Min(v => v.Y1), vs.Max(v => v.Y2) })).Reverse().ToArray();
            int nc = xs.Length - 1, nr = ys.Length - 1;
            if (nc < 1 || nr < 1 || nc > 60 || nr > RosterImporter.MaxRows) return null;

            bool HasV(double x, double yTop, double yBot)
            {
                double mid = (yTop + yBot) / 2;
                return vs.Any(v => Math.Abs(v.X1 - x) <= Tol && v.Y1 <= mid && v.Y2 >= mid);
            }
            bool HasH(double y, double xL, double xR)
            {
                double mid = (xL + xR) / 2;
                return hs.Any(h => Math.Abs(h.Y1 - y) <= Tol && h.X1 <= mid && h.X2 >= mid);
            }

            // 선이 없는 경계는 합친 칸
            var parent = Enumerable.Range(0, nr * nc).ToArray();
            int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
            for (int r = 0; r < nr; r++)
                for (int c = 0; c < nc; c++)
                {
                    if (c + 1 < nc && !HasV(xs[c + 1], ys[r], ys[r + 1])) parent[Find(r * nc + c)] = Find(r * nc + c + 1);
                    if (r + 1 < nr && !HasH(ys[r + 1], xs[c], xs[c + 1])) parent[Find(r * nc + c)] = Find((r + 1) * nc + c);
                }

            // 글자를 칸에 담는다 (글자 가운데가 들어 있는 칸)
            var byCell = new Dictionary<int, List<Glyph>>();
            for (int i = 0; i < glyphs.Count; i++)
            {
                if (used[i]) continue;
                var g = glyphs[i];
                double cx = (g.Left + g.Right) / 2, cy = (g.Bottom + g.Top) / 2;
                if (cx < xs[0] || cx > xs[nc] || cy > ys[0] || cy < ys[nr]) continue;
                int c = Index(xs, cx, ascending: true), r = Index(ys, cy, ascending: false);
                if (c < 0 || r < 0) continue;
                used[i] = true;
                int root = Find(r * nc + c);
                if (!byCell.TryGetValue(root, out var lst)) byCell[root] = lst = new List<Glyph>();
                lst.Add(g);
            }

            // 합친 칸의 가로 범위 (줄바꿈 판단용)
            var spanL = new Dictionary<int, double>();
            var spanR = new Dictionary<int, double>();
            for (int r = 0; r < nr; r++)
                for (int c = 0; c < nc; c++)
                {
                    int root = Find(r * nc + c);
                    spanL[root] = spanL.TryGetValue(root, out var l) ? Math.Min(l, xs[c]) : xs[c];
                    spanR[root] = spanR.TryGetValue(root, out var rr) ? Math.Max(rr, xs[c + 1]) : xs[c + 1];
                }
            var text = byCell.ToDictionary(kv => kv.Key, kv => CellText(kv.Value, spanL[kv.Key], spanR[kv.Key], spaceGlyphs));

            var rows = new List<string[]>(nr);
            for (int r = 0; r < nr; r++)
            {
                var row = new string[nc];
                for (int c = 0; c < nc; c++) row[c] = text.TryGetValue(Find(r * nc + c), out var s) ? s : "";
                rows.Add(row);
            }
            // 위아래로 붙은 빈 줄(선만 겹친 곳)은 뺀다
            rows = rows.Where(rw => rw.Any(s => s.Length > 0)).ToList();
            if (rows.Count == 0) return null;
            return new PageTable { Xs = xs, Top = ys[0], Rows = rows };
        }

        private static int Index(double[] edges, double v, bool ascending)
        {
            for (int i = 0; i + 1 < edges.Length; i++)
            {
                double a = edges[i], b = edges[i + 1];
                if (ascending ? (v >= a && v <= b) : (v <= a && v >= b)) return i;
            }
            return -1;
        }

        // ── 칸 안 글자 ────────────────────────────────────────────

        private static readonly Regex ParagraphStart = new Regex(@"^([∘○◦•·▪■□◆◇※☞▶►\-–*]|[①-⑳]|\d+[.)]|[가-하][.)]|\(\d+\))");

        /// <summary>
        /// 칸 안 글자를 줄 단위로 모아 글로 만든다. 칸 너비를 채운 줄은 자동 줄바꿈으로 보고 이어 붙이고,
        /// 덜 찬 줄이나 글머리표로 시작하는 줄은 새 문단(줄바꿈)으로 둔다.
        /// spaceGlyphs: 이 PDF가 띄어쓰기를 공백 글자로 넣었는지. 그렇다면(한글에서 저장한 PDF) 글자 사이 간격은
        /// 무시하고 공백 글자만 띄어쓰기로 본다 — 양쪽 정렬로 벌어진 글자 사이를 띄어쓰기로 착각하지 않게.
        /// </summary>
        public static string CellText(List<Glyph> glyphs, double cellLeft, double cellRight, bool spaceGlyphs)
        {
            var lines = new List<List<Glyph>>();
            foreach (var g in glyphs.OrderByDescending(g => g.Base).ThenBy(g => g.Left))
            {
                var last = lines.Count > 0 ? lines[lines.Count - 1] : null;
                if (last != null && Math.Abs(last[0].Base - g.Base) <= Math.Max(1.0, 0.4 * Math.Max(last[0].Size, g.Size))) last.Add(g);
                else lines.Add(new List<Glyph> { g });
            }

            double cellWidth = cellRight - cellLeft;
            var sb = new StringBuilder();
            Line prev = null;
            foreach (var g in lines)
            {
                var line = LineText(g, spaceGlyphs);
                if (line.Text.Length == 0) continue;
                if (prev != null)
                {
                    double size = Math.Max(line.Size, prev.Size);
                    bool narrow = cellWidth < 3.2 * size;                                  // 글자 단위로 꺾인 좁은 칸
                    bool full = prev.Right >= cellRight - 6 - 1.6 * prev.Size;             // 칸 너비를 다 채운 줄
                    if (ParagraphStart.IsMatch(line.Text)) sb.Append('\n');
                    else if (narrow || (prev.Text.Length == 1 && line.Text.Length == 1)) { }  // 세로로 쓴 글자: 그대로 이음
                    else if (!full) sb.Append('\n');
                    // 자동 줄바꿈: 공백 글자를 쓰는 PDF는 줄 끝·줄 앞 공백이 있을 때만 띄운다 (낱말 중간에서 꺾인 줄은 붙임)
                    else if (!spaceGlyphs || prev.TrailingSpace || line.LeadingSpace) sb.Append(' ');
                }
                sb.Append(line.Text);
                prev = line;
            }
            return Regex.Replace(sb.ToString(), @"[ \t]+", " ").Trim();
        }

        private sealed class Line
        {
            public string Text;
            public double Right, Size;
            public bool LeadingSpace, TrailingSpace;
        }

        private static Line LineText(List<Glyph> glyphs, bool spaceGlyphs)
        {
            var sb = new StringBuilder();
            var line = new Line { Right = double.MinValue };
            double prevRight = double.NaN, prevLeft = double.NaN;
            bool pendingSpace = false, sawSpace = false;
            foreach (var g in glyphs.OrderBy(g => g.Left))
            {
                if (string.IsNullOrWhiteSpace(g.Text))
                {
                    if (sb.Length == 0) line.LeadingSpace = true;
                    pendingSpace = sb.Length > 0; sawSpace = true;
                    continue;
                }
                if (sb.Length > 0)
                {
                    // 같은 자리에 두 번 찍은 글자(굵게 흉내)는 한 번만
                    if (Math.Abs(g.Left - prevLeft) < 0.3 * g.Size && sb[sb.Length - 1].ToString() == g.Text) continue;
                    double gap = g.Left - prevRight;
                    double limit = (spaceGlyphs ? 1.2 : 0.3) * Math.Max(g.Size, 1);   // 공백 글자 없이 크게 벌어진 곳은 띄움
                    if (pendingSpace || gap > limit) sb.Append(' ');
                }
                sb.Append(g.Text);
                prevRight = g.Right; prevLeft = g.Left;
                line.Right = Math.Max(line.Right, g.Right);
                line.Size = Math.Max(line.Size, g.Size);
                pendingSpace = false;
            }
            line.TrailingSpace = pendingSpace || (sawSpace && sb.Length == 0);
            line.Text = sb.ToString().Trim();
            return line;
        }
    }
}
