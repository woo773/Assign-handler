using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using GongmunHelper.Automation.Alerts;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Dom;
using GongmunHelper.Automation.Logging;
using GongmunHelper.Automation.Native;
using GongmunHelper.Automation.Steps;
using GongmunHelper.Automation.Windows;

namespace GongmunHelper.Automation.Reading
{
    public sealed class ViewerGroup
    {
        /// <summary>공람지정 창의 그룹 체크박스 ID</summary>
        public string Id;
        /// <summary>그룹 이름 ('(2026)목원초(5학년)')</summary>
        public string Name;
        /// <summary>Cmmn · Cddc · Indvdl (어느 그룹 나무에 있었는지)</summary>
        public string Tree;
    }

    /// <summary>
    /// 공람그룹 목록 읽기 (2026-12-08 사용자 지시): 문서관리카드 [공람지정](btnCnrsAppn)을 비동기로 눌러 공람지정 창을 열고,
    /// 숨은 공람그룹 탭 안의 그룹 이름만 읽은 뒤 [닫기](fncClose)로 닫는다. 체크·이동·[확인]은 하지 않는다.
    /// 사전조건: 공문 창에 다른 대화상자·알림창이 없음. 알림창이 뜨면 누르지 않고 그만둔다(화면 그대로).
    /// 공람지정 창이 이미 열려 있으면 그 창에서 읽기만 하고 닫지 않는다.
    /// 반드시 STA 스레드에서 부를 것.
    /// </summary>
    public sealed class ViewerGroupReader
    {
        private readonly Selectors _sel;
        private readonly WxsWindows _wins;
        private readonly AlertGuard _alerts;

        public ViewerGroupReader(Selectors sel, WxsWindows wins, AlertGuard alerts) { _sel = sel; _wins = wins; _alerts = alerts; }

        /// <summary>읽은 그룹 목록. 읽지 못했으면 null (실패 코드는 로그에만).</summary>
        public List<ViewerGroup> Read(WxsScreen card)
        {
            var ca = _sel.CnrsAppn;
            var dc = _sel.DocCard;
            if (ca == null || !dc.HasElement("viewerAppoint")) return null;
            var sw = Stopwatch.StartNew();

            // 사전조건: 공문 창이 살아 있고 [공람지정]이 있고, 대화상자(인증서·결재경로·문서처리 등)·알림창이 없음
            if (!card.IsAlive || !card.Page.IsComplete || !card.Page.Exists(dc.Id("viewerAppoint")))
                return Fail("vgroup.no_button");
            if (_alerts.Current().Count > 0) return Fail("vgroup.busy");

            // 사용자가 공람지정 창을 이미 열어 두었으면 그 창에서 이름만 읽고 닫지 않는다 (2026-12-11)
            WxsScreen dlg = _wins.FindDialog(ca);
            bool adopted = dlg != null;
            if (adopted)
            {
                if (!Waiter.Until(() => dlg.IsAlive && dlg.Page.IsComplete && dlg.Page.Exists(ca.Id("groupTreeCmmn")), 5000, 150))
                    return Fail("vgroup.open_not_ready");
                Log.Info("vgroup.adopt");
            }
            else
            {
                if (AnyDialog()) return Fail("vgroup.busy");
                card.Page.PostClick(dc.Id("viewerAppoint"));
            }

            bool opened = Waiter.Until(() => (dlg = _wins.FindDialog(ca)) != null && dlg.Page.IsComplete
                                             && dlg.Page.Exists(ca.Id("groupTreeCmmn")),
                                       _sel.Timeouts.OpenDialogMs, 100);
            if (!opened)
            {
                // 늦게 뜰 수 있다: 조금 더 기다렸다가 떠 있으면 닫아 준다 (읽지는 않음)
                if (Waiter.Until(() => (dlg = _wins.FindDialog(ca)) != null, 4000, 150)) Close(dlg, ca);
                return Fail("vgroup.not_opened");
            }
            Log.Info("vgroup.dialog_found", (int)sw.ElapsedMilliseconds);

            // 그룹 나무가 다 채워질 때까지 (개수가 두 번 연속 같으면)
            string script = BuildScript(ca);
            string last = null;
            string result = null;
            int same = 0;
            Waiter.Until(() =>
            {
                if (_alerts.Current().Count > 0) return true;
                string key = dlg.Page.PostEval(script);
                string v = null;
                Waiter.Until(() => (v = dlg.Page.EvalResult(key)) != null || !dlg.IsAlive, 2000, 50);
                if (v == null || v.StartsWith("!ERR", StringComparison.Ordinal)) return !dlg.IsAlive;
                same = v == last ? same + 1 : 0;
                last = v;
                result = v;
                return same >= 1 && v.Length > 0;
            }, 5000, 150);

            if (_alerts.Current().Count > 0) return Fail("vgroup.alert");   // 누르지 않고 그대로 둔다
            var groups = Parse(result);
            if (adopted) { Log.Info("vgroup.read", groups.Count, false, (int)sw.ElapsedMilliseconds); return groups.Count > 0 ? groups : null; }
            bool closed = Close(dlg, ca);
            Log.Info("vgroup.read", groups.Count, closed, (int)sw.ElapsedMilliseconds);
            return closed ? groups : (groups.Count > 0 ? groups : null);
        }

        private bool Close(WxsScreen dlg, Screen ca)
        {
            if (dlg == null || !dlg.IsAlive) return true;
            try { dlg.Page.PostCall(ca.Script("close")); } catch (Exception) { Log.Warn("vgroup.close_post_failed"); }
            bool closed = Waiter.Until(() => !dlg.IsAlive, _sel.Timeouts.CloseDialogMs, 100);
            if (!closed) Log.Warn("vgroup.close_failed");
            return closed;
        }

        /// <summary>WXSClient의 다른 웹 대화상자가 떠 있는가 (인증서·결재경로설정·문서처리·과제카드·공람지정 등)</summary>
        private bool AnyDialog()
        {
            string cls = _sel.CnrsAppn?.WindowClass;
            return !string.IsNullOrEmpty(cls) && _wins.TopWindows().Any(h => Win32.ClassOf(h) == cls);
        }

        /// <summary>그룹 나무들에서 체크박스 ID와 이름(같은 ID 끝 Chk→Font)을 '나무\tID\t이름' 줄로.</summary>
        private static string BuildScript(Screen ca)
        {
            var trees = new[] { "Cmmn", "Cddc", "Indvdl" }
                .Where(t => ca.HasElement("groupTree" + t))
                .Select(t => "[" + IePage.Js(t) + "," + IePage.Js(ca.Id("groupTree" + t)) + "]");
            string chk = ca.OptionOr("checkSuffix", "Chk");
            string font = ca.OptionOr("labelSuffix", "Font");
            return
                "var trees=[" + string.Join(",", trees) + "],out=[];" +
                "for(var t=0;t<trees.length;t++){var root=document.getElementById(trees[t][1]);if(!root)continue;" +
                "var q=root.getElementsByTagName('input');" +
                "for(var i=0;i<q.length;i++){var c=q[i];if(c.type!=='checkbox'||c.name!==" + IePage.Js(ca.Name("groupCheck")) + ")continue;" +
                "var id=String(c.id||'');var sfx=" + IePage.Js(chk) + ";if(id.length<=sfx.length||id.substring(id.length-sfx.length)!==sfx)continue;" +
                "var f=document.getElementById(id.substring(0,id.length-sfx.length)+" + IePage.Js(font) + ");" +
                "var n=f?String(f.innerText||f.textContent||''):'';n=n.replace(/[\\t\\r\\n]+/g,' ').replace(/^\\s+|\\s+$/g,'');" +
                "if(n)out.push(trees[t][0]+'\\t'+id+'\\t'+n);}}" +
                "return out.join('\\n');";
        }

        private static List<ViewerGroup> Parse(string v)
        {
            var list = new List<ViewerGroup>();
            if (string.IsNullOrEmpty(v)) return list;
            var seen = new HashSet<string>();
            foreach (var line in v.Split('\n'))
            {
                var p = line.Split('\t');
                if (p.Length < 3 || !seen.Add(p[1])) continue;
                list.Add(new ViewerGroup { Tree = p[0], Id = p[1], Name = p[2] });
            }
            return list;
        }

        private static List<ViewerGroup> Fail(string code)
        {
            Log.Warn(code);
            return null;
        }
    }
}
