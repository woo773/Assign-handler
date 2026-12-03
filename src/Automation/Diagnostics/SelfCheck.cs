using System.Collections.Generic;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Windows;

namespace GongmunHelper.Automation.Diagnostics
{
    /// <summary>
    /// 자가 진단 (읽기 전용): 열려 있는 화면에서 selectors.json의 요소가 실제로 있는지 확인한다.
    /// 클릭·입력·스크립트 실행을 하지 않는다. 결과에는 요소 키·ID만 담고 화면 글자는 담지 않는다.
    /// </summary>
    public sealed class SelfCheck
    {
        private readonly Selectors _sel;
        private readonly WxsWindows _wins;

        public SelfCheck(Selectors sel)
        {
            _sel = sel;
            _wins = new WxsWindows(sel);
        }

        public sealed class ElementResult
        {
            public string Key;
            public string Id;
            public bool Found;
            public bool Visible;
        }

        public sealed class ScreenResult
        {
            public string ScreenKey;
            public bool Open;
            public List<ElementResult> Elements = new List<ElementResult>();
            public int FoundCount;
        }

        public List<ScreenResult> Run()
        {
            var results = new List<ScreenResult>();

            var dc = _sel.DocCard;
            var cards = _wins.FindDocCards();
            results.Add(CheckScreen(dc, cards.Count > 0 ? cards[0] : null));

            var rc = _sel.ReportCours;
            results.Add(CheckScreen(rc, _wins.FindDialog(rc)));
            return results;
        }

        private ScreenResult CheckScreen(Screen screen, WxsScreen open)
        {
            var r = new ScreenResult { ScreenKey = screen.Key, Open = open != null };
            if (open == null) return r;
            foreach (var kv in screen.Elements)
            {
                dynamic el = open.Page.El(kv.Value);
                // iframe 안쪽 요소일 수 있는 것: 사용자 목록 표
                bool notFound = el == null;
                string fid = null;
                if (notFound && kv.Key == "userListTable" && screen.Elements.TryGetValue("userListFrame", out fid))
                {
                    var f = open.Page.Frame(fid);
                    if (f != null) el = f.El(kv.Value);
                }
                var er = new ElementResult
                {
                    Key = kv.Key,
                    Id = kv.Value,
                    Found = el != null,
                    Visible = el != null && Dom.IePage.IsVisible(el),
                };
                if (er.Found) r.FoundCount++;
                r.Elements.Add(er);
            }
            return r;
        }
    }
}
