using System;
using System.Collections.Generic;
using System.Linq;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Dom;

namespace GongmunHelper.Automation.Reading
{
    /// <summary>문서관리카드에서 읽은 정보. 메모리에서만 쓰고 저장·로그하지 않는다.</summary>
    public sealed class DocInfo
    {
        public string Title;
        public string OrigDraftDept;
        public string SenderInstitution;
        public string SenderName;
        public string OrigDrafter;
        public string EnforceDate;
        public string OrigDocRegNo;
        public List<string> Attachments = new List<string>();
        /// <summary>현재 결재선 표의 줄별 글자</summary>
        public List<string> ApprLineRows = new List<string>();
        /// <summary>현재 결재선 표의 줄별 처리방법 (기안·검토·결재·접수·업무관리자 등). 머리글을 못 읽으면 빈 목록</summary>
        public List<string> LineMethods = new List<string>();
        /// <summary>읽지 못한 항목의 키 (selectors.json의 elements 키)</summary>
        public List<string> Missing = new List<string>();
        public long ElapsedMs;
    }

    /// <summary>결재선 표에서 지금 처리할 차례인 줄 (처리상태 '진행')</summary>
    public sealed class CurrentStep
    {
        /// <summary>처리방법 (업무관리자·업무담당자·결재 등)</summary>
        public string Method;
        /// <summary>처리자 '이름(가린ID)'</summary>
        public string Person;
        /// <summary>처리자 이름 (괄호 앞)</summary>
        public string Name
        {
            get
            {
                string p = Person ?? "";
                int i = p.IndexOf('(');
                return (i > 0 ? p.Substring(0, i) : p).Trim();
            }
        }
    }

    /// <summary>대국민공개여부 (화면에 보이는 값)</summary>
    public sealed class DisclosureInfo
    {
        /// <summary>공개 / 부분공개 / 비공개</summary>
        public string Kind;
        /// <summary>공개제한근거 ('6호' 등)</summary>
        public List<string> Basis = new List<string>();
        public string Reason = "";
    }

    public sealed class DocCardReader
    {
        private readonly Screen _s;

        public DocCardReader(Selectors sel) { _s = sel.DocCard; }

        public DocInfo Read(IePage page)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var info = new DocInfo
            {
                Title = Get(page, "title", info0: null),
            };
            info.OrigDraftDept = Get(page, "origDraftDept", info);
            info.SenderInstitution = Get(page, "senderInstitution", info);
            info.SenderName = Get(page, "senderName", info);
            info.OrigDrafter = Get(page, "origDrafter", info);
            info.EnforceDate = Get(page, "enforceDate", info);
            info.OrigDocRegNo = Get(page, "origDocRegNo", info);
            if (info.Title == null) info.Missing.Add("title");

            // 첨부: 첨부 칸 안의 파일 이름 링크(A.filename)만. 칸 전체 글자는 용량·공개여부·숨은 번호가 섞여
            // 'xlsx2'처럼 이름 뒤에 숫자가 붙고 개수도 틀린다.
            dynamic box = page.El(_s.Id("attachments"));
            if (box == null) info.Missing.Add("attachments");
            else info.Attachments = AttachmentNames(box);

            info.ApprLineRows = ApprLineRows(page);
            info.LineMethods = LineMethods(ApprLineCells(page));
            info.ElapsedMs = sw.ElapsedMilliseconds;
            return info;
        }

        private static readonly System.Text.RegularExpressions.Regex ExtWithDigits = new System.Text.RegularExpressions.Regex(
            @"^(.*\.(?:xlsx|xlsm|xls|hwpx|hwp|hwt|pdf|csv|docx|doc|pptx|ppt|odt|ods|txt|zip|jpg|jpeg|png|gif))\d+$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        private static readonly System.Text.RegularExpressions.Regex HasExt = new System.Text.RegularExpressions.Regex(
            @"\.[A-Za-z][A-Za-z0-9]{1,4}$");

        /// <summary>파일 이름 끝 확장자 뒤에 붙은 숫자를 뗀다 ('명단.xlsx2' → '명단.xlsx', 'a.hwpx5' → 'a.hwpx').</summary>
        public static string CleanAttachmentName(string name)
        {
            string n = (name ?? "").Trim();
            var m = ExtWithDigits.Match(n);
            return m.Success ? m.Groups[1].Value : n;
        }

        /// <summary>첨부 칸의 파일 이름들. 이름 링크(class = options.attachmentNameClass)가 없으면 줄 글자 중 파일 이름 모양인 것만.</summary>
        private List<string> AttachmentNames(dynamic box)
        {
            string cls = _s.Options.TryGetValue("attachmentNameClass", out var c) && !string.IsNullOrEmpty(c) ? c : null;
            var names = new List<string>();
            if (cls != null)
            {
                foreach (var a in IePage.Tags(box, "A"))
                {
                    string k = IePage.Prop(a, "className") ?? "";
                    if (!k.Split(' ').Contains(cls)) continue;
                    string t = CleanAttachmentName(IePage.TextOf(a));
                    if (t.Length > 0) names.Add(t);
                }
                if (names.Count > 0) return names;
            }
            string all = IePage.TextOf(box) ?? "";
            return all.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(CleanAttachmentName)
                .Where(x => x.Length > 0 && HasExt.IsMatch(x))
                .ToList();
        }

        /// <summary>현재 결재선 표(apprLines)의 줄 글자. 표가 아니면 전체 글자 1줄.</summary>
        public List<string> ApprLineRows(IePage page)
        {
            var rows = new List<string>();
            dynamic el = page.El(_s.Id("apprLines"));
            if (el == null) return rows;
            var trs = IePage.Tags(el, "TR");
            if (trs.Count == 0)
            {
                string t = IePage.TextOf(el);
                if (!string.IsNullOrWhiteSpace(t)) rows.Add(Squash(t));
                return rows;
            }
            foreach (var tr in trs)
            {
                string t = IePage.TextOf(tr);
                if (!string.IsNullOrWhiteSpace(t)) rows.Add(Squash(t));
            }
            return rows;
        }

        /// <summary>
        /// 현재 결재선 표의 줄마다 칸 글자. 머리글 줄(apprLinesHeader)은 몸통(TBODY apprLines) 밖에 있어 따로 읽어 맨 앞에 둔다.
        /// </summary>
        public List<List<string>> ApprLineCells(IePage page)
        {
            var rows = new List<List<string>>();
            if (_s.HasElement("apprLinesHeader"))
            {
                dynamic head = page.El(_s.Id("apprLinesHeader"));
                if (head != null)
                {
                    var h = RowCells(head);
                    if (h.Count > 0) rows.Add(h);
                }
            }
            dynamic el = page.El(_s.Id("apprLines"));
            if (el == null) return rows;
            foreach (var tr in IePage.Tags(el, "TR"))
            {
                var cells = RowCells(tr);
                if (cells.Count > 0) rows.Add(cells);
            }
            return rows;
        }

        /// <summary>한 줄의 칸(TH·TD) 글자, 화면 순서대로</summary>
        private static List<string> RowCells(dynamic tr)
        {
            var cells = new List<string>();
            try
            {
                foreach (dynamic c in tr.cells) cells.Add(Squash(IePage.TextOf(c) ?? ""));
            }
            catch
            {
                cells.Clear();
                foreach (var c in IePage.Tags(tr, "TH")) cells.Add(Squash(IePage.TextOf(c) ?? ""));
                foreach (var c in IePage.Tags(tr, "TD")) cells.Add(Squash(IePage.TextOf(c) ?? ""));
            }
            return cells;
        }

        /// <summary>결재선 표의 줄마다 처리방법 칸 글자 (머리글 '처리방법'을 못 찾으면 빈 목록)</summary>
        public static List<string> LineMethods(IList<List<string>> rows)
        {
            var list = new List<string>();
            if (rows == null) return list;
            for (int r = 0; r < rows.Count; r++)
            {
                int method = rows[r].FindIndex(x => x == "처리방법");
                if (method < 0) continue;
                foreach (var c in rows.Skip(r + 1))
                    if (c.Count > method && !string.IsNullOrWhiteSpace(c[method])) list.Add(c[method].Trim());
                break;
            }
            return list;
        }

        /// <summary>
        /// 기안 문서(우리 기관에서 기안해 결재를 받는 문서)인가: 결재선에 '기안' 줄이 있고 '접수' 줄이 없다.
        /// 받은 공문(수신)은 첫 줄이 '접수'다. 결재선을 못 읽었으면 false (평소처럼 추천).
        /// </summary>
        public static bool IsDrafted(IList<string> methods, string draftWord, string receiptWord) =>
            methods != null && methods.Count > 0 && methods.Contains(draftWord) && !methods.Contains(receiptWord);

        /// <summary>
        /// 결재선 표에서 지금 처리할 차례인 줄(처리상태 '진행')의 처리방법과 처리자. 머리글을 못 찾거나
        /// '진행' 줄이 꼭 하나가 아니면 null.
        /// </summary>
        public static CurrentStep FindCurrentStep(IList<List<string>> rows)
        {
            if (rows == null) return null;
            int hi = -1, method = -1, who = -1, state = -1;
            for (int r = 0; r < rows.Count && hi < 0; r++)
            {
                method = rows[r].FindIndex(x => x == "처리방법");
                who = rows[r].FindIndex(x => x == "처리자");
                state = rows[r].FindIndex(x => x == "처리상태");
                if (method >= 0 && who >= 0 && state >= 0) hi = r;
            }
            if (hi >= 0)
            {
                int need = Math.Max(method, Math.Max(who, state));
                var now = rows.Skip(hi + 1).Where(c => c.Count > need && c[state] == "진행").ToList();
                return now.Count == 1 ? new CurrentStep { Method = now[0][method], Person = now[0][who] } : null;
            }
            // 머리글을 못 읽었을 때: '진행' 칸이 있는 줄이 꼭 하나이면, 그 줄의 업무역할 칸과 '이름(가린ID)' 칸
            var live = rows.Where(c => c.Contains("진행")).ToList();
            if (live.Count != 1) return null;
            string m = live[0].FirstOrDefault(x => x == "업무관리자" || x == "업무담당자");
            string p = live[0].FirstOrDefault(x => PersonCell.IsMatch(x));
            return m == null || p == null ? null : new CurrentStep { Method = m, Person = p };
        }

        /// <summary>처리자 칸 '임경진(jin2****)'</summary>
        private static readonly System.Text.RegularExpressions.Regex PersonCell =
            new System.Text.RegularExpressions.Regex(@"^[^()\s]+\s*\([^()]*\*+[^()]*\)$");

        /// <summary>
        /// 대국민공개여부·공개제한근거(호)·공개제한사유. 문서관리카드에는 보기용(…View)과 고치기용 두 벌이 있어
        /// 화면에 보이는 쪽을 읽는다. 읽지 못하면 null.
        /// </summary>
        public DisclosureInfo ReadDisclosure(IePage page)
        {
            if (!_s.HasTemplate("disclosure") || !_s.HasTemplate("limitBasis")) return null;
            bool edit = _s.HasElement("disclosureRowEdit") && _s.HasTemplate("disclosureEdit")
                        && Width(page.El(_s.Id("disclosureRowEdit"))) > 0
                        && !(_s.HasElement("disclosureRow") && Width(page.El(_s.Id("disclosureRow"))) > 0);
            string sfx = edit ? "Edit" : "";
            var d = new DisclosureInfo();
            for (int n = 1; n <= 5; n++)
            {
                dynamic r = page.El(_s.TemplateN("disclosure" + sfx, n));
                if (r == null) break;
                if (IePage.IsChecked(r))
                {
                    string v = IePage.Attr(r, "value") ?? IePage.Prop(r, "value") ?? "";
                    d.Kind = _s.OptionOr(v, v);
                }
            }
            if (d.Kind == null) return null;
            for (int n = 1; n <= 9; n++)
            {
                dynamic c = page.El(_s.TemplateN("limitBasis" + sfx, n));
                if (c == null) break;
                if (IePage.IsChecked(c)) d.Basis.Add(n + "호");
            }
            string rowKey = "limitReasonRow" + sfx;
            if (_s.HasElement(rowKey))
            {
                dynamic row = page.El(_s.Id(rowKey));
                string t = row == null ? null : IePage.TextOf(row);
                if (!string.IsNullOrWhiteSpace(t))
                {
                    t = Squash(t);
                    if (t.StartsWith("*")) t = t.Substring(1).Trim();
                    if (t.StartsWith("공개제한사유")) t = t.Substring("공개제한사유".Length).Trim();
                    // 입력칸에 따로 적은 사유
                    foreach (var inp in IePage.Tags(row, "INPUT"))
                    {
                        string v = IePage.TextOf(inp);
                        if (!string.IsNullOrWhiteSpace(v)) t = (t + " " + Squash(v)).Trim();
                    }
                    d.Reason = t;
                }
            }
            return d;
        }

        private static int Width(dynamic el)
        {
            try { return el == null ? 0 : (int)el.offsetWidth; } catch { return 0; }
        }

        private string Get(IePage page, string key, DocInfo info0)
        {
            string t = page.Text(_s.Id(key));
            if (t == null) { info0?.Missing.Add(key); return null; }
            return Squash(t);
        }

        private static string Squash(string s) =>
            string.Join(" ", s.Split(new[] { ' ', '\t', '\r', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries));
    }
}
