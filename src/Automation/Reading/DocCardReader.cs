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
        /// <summary>읽지 못한 항목의 키 (selectors.json의 elements 키)</summary>
        public List<string> Missing = new List<string>();
        public long ElapsedMs;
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

            // 첨부: 줄 단위 글자 (`확인 필요`: HSFileBox가 ActiveX인지, 파일명 외 크기 표기가 섞이는지)
            string att = page.Text(_s.Id("attachments"));
            if (att == null) info.Missing.Add("attachments");
            else
                info.Attachments = att.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();

            info.ApprLineRows = ApprLineRows(page);
            info.ElapsedMs = sw.ElapsedMilliseconds;
            return info;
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
