using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Dom;
using GongmunHelper.Automation.Steps;
using GongmunHelper.Automation.Windows;

namespace GongmunHelper.Automation.Reading
{
    /// <summary>
    /// 사용자가 패널에서 [열어서 확인]을 누른 첨부 하나를 문서관리카드에서 연다 (2026-12-08 사용자 지시).
    /// 첨부 칸에서 그 파일 줄만 체크하고 [파일읽기](scripts.fileRead)를 눌러 에듀파인이 파일을 열게 한 뒤,
    /// 열린 파일을 찾아 읽기 전용 임시 복사본으로 읽는다. 에듀파인 서버에 직접 접속하지 않고, 키보드를 흉내 내지 않는다.
    /// 에듀파인이 연 원본 파일은 건드리지 않고, 우리가 만든 복사본은 읽은 뒤 바로 지운다.
    /// </summary>
    public sealed class AttachmentOpener
    {
        private const string MarkAttr = "data-gh-attach";
        private readonly Screen _dc;

        public AttachmentOpener(Selectors sel) { _dc = sel.DocCard; }

        /// <summary>
        /// 첨부 칸에서 이 이름의 줄만 체크하고 [파일읽기]를 누른다. 끝나면 사람이 본 것과 같은 파일이 열리기 시작한다.
        /// 사전조건: 이름이 정확히 같은 첨부가 꼭 하나.
        /// </summary>
        public void CheckAndOpen(WxsScreen card, string name)
        {
            var page = card.Page;
            dynamic box = page.El(_dc.Id("attachments"));
            if (box == null) throw new StopException(StopCode.NotFound, "첨부 칸을 찾지 못했어요.");
            string cls = _dc.OptionOr("attachmentNameClass", "filename");
            var hits = new List<dynamic>();
            foreach (var a in IePage.Tags(box, "A"))
            {
                string k = IePage.Prop(a, "className") ?? "";
                if (!k.Split(' ').Contains(cls)) continue;
                if (DocCardReader.CleanAttachmentName(IePage.TextOf(a)) == name) hits.Add(a);
            }
            if (hits.Count == 0) throw new StopException(StopCode.NotFound, "첨부 칸에서 이 파일을 찾지 못했어요.");
            if (hits.Count > 1) throw new StopException(StopCode.Ambiguous, "이름이 같은 첨부가 여러 개라서 열지 않았어요.");

            // 그 파일의 줄에 표시 → 첨부 칸의 줄 체크박스 중 표시한 줄만 체크 (전체 선택 칸은 그대로)
            dynamic tr = hits[0];
            for (int i = 0; i < 8 && tr != null && !string.Equals((string)tr.tagName, "TR", StringComparison.OrdinalIgnoreCase); i++) tr = tr.parentElement;
            if (tr == null) throw new StopException(StopCode.NotFound, "첨부 줄을 찾지 못했어요.");
            try { tr.setAttribute(MarkAttr, "1"); } catch { throw new StopException(StopCode.ScriptError, "첨부 줄에 표시하지 못했어요."); }

            string boxId = IePage.Js(_dc.Id("attachments"));
            string token = page.Post(
                "var b=document.getElementById(" + boxId + ");if(!b)throw 'nobox';" +
                "var q=b.getElementsByTagName('INPUT');var n=0;" +
                "for(var i=0;i<q.length;i++){var c=q[i];if(c.type!='checkbox'||/(^|\\s)checkall(\\s|$)/.test(c.className))continue;" +
                "var r=c;while(r&&r.tagName!='TR')r=r.parentNode;var on=!!(r&&r.getAttribute('" + MarkAttr + "'));if(on)n++;" +
                "if(c.checked!==on)c.click();}" +
                "var m=b.getElementsByTagName('TR');for(var j=0;j<m.length;j++)m[j].removeAttribute('" + MarkAttr + "');" +
                "if(n!==1)throw 'count';");
            if (!Waiter.Until(() => page.PostResult(token) != null, 5000, 100) || page.PostResult(token) == false)
                throw new StopException(StopCode.ScriptError, "첨부를 체크하지 못했어요.");
            // [파일읽기] (창을 열 수 있으니 비동기)
            string open = page.PostCall(_dc.Script("fileRead"));
            if (Waiter.Until(() => page.PostResult(open) != null, 3000, 100) && page.PostResult(open) == false)
                throw new StopException(StopCode.ScriptError, "[파일읽기]가 실행되지 않았어요.");
        }

        /// <summary>
        /// 에듀파인이 첨부를 열면서 내려받은 파일을 찾는다: 사용자 폴더 아래에서 since 뒤에 생기거나 바뀐,
        /// 이름이 같은(내려받기 번호·공백 차이는 봐줌) 파일. 다 써질 때까지(크기가 그대로일 때까지) 기다린다.
        /// </summary>
        public static string WaitForFile(string name, DateTime sinceUtc, int timeoutMs, Func<bool> cancel)
        {
            string ext = Path.GetExtension(name);
            var roots = new List<string>();
            void Add(string d) { try { if (!string.IsNullOrEmpty(d) && Directory.Exists(d) && !roots.Any(r => d.StartsWith(r, StringComparison.OrdinalIgnoreCase))) roots.Add(d.TrimEnd('\\') + "\\"); } catch { } }
            Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            Add(Path.GetTempPath());

            var seen = new List<string>();
            var watchers = new List<FileSystemWatcher>();
            try
            {
                foreach (var r in roots)
                {
                    try
                    {
                        var w = new FileSystemWatcher(r, "*" + ext) { IncludeSubdirectories = true, InternalBufferSize = 64 * 1024 };
                        FileSystemEventHandler on = (s, e) => { if (SameFile(Path.GetFileName(e.FullPath), name)) lock (seen) seen.Add(e.FullPath); };
                        w.Created += on; w.Changed += on;
                        w.Renamed += (s, e) => { if (SameFile(Path.GetFileName(e.FullPath), name)) lock (seen) seen.Add(e.FullPath); };
                        w.EnableRaisingEvents = true;
                        watchers.Add(w);
                    }
                    catch { }
                }
                string found = null;
                long lastSize = -1;
                var stable = System.Diagnostics.Stopwatch.StartNew();
                Waiter.Until(() =>
                {
                    if (cancel != null && cancel()) return true;
                    string p;
                    lock (seen) p = seen.LastOrDefault(File.Exists);
                    if (p == null) return false;
                    long size;
                    try { var fi = new FileInfo(p); if (fi.LastWriteTimeUtc < sinceUtc.AddSeconds(-2) && fi.CreationTimeUtc < sinceUtc.AddSeconds(-2)) return false; size = fi.Length; }
                    catch { return false; }
                    if (p != found || size != lastSize || size == 0) { found = p; lastSize = size; stable.Restart(); return false; }
                    return stable.ElapsedMilliseconds >= 800;
                }, timeoutMs, 200);
                return found != null && lastSize > 0 && File.Exists(found) ? found : null;
            }
            finally
            {
                foreach (var w in watchers) { try { w.EnableRaisingEvents = false; w.Dispose(); } catch { } }
            }
        }

        /// <summary>
        /// 열려 있는(엑셀·한글이 잠근) 파일도 읽을 수 있게 공유 모드로 임시 복사본을 만든다. 실패하면 null.
        /// 부르는 쪽이 읽은 뒤 지운다.
        /// </summary>
        public static string CopyForRead(string path, string tempDir)
        {
            try
            {
                Directory.CreateDirectory(tempDir);
                string dst = Path.Combine(tempDir, Guid.NewGuid().ToString("N") + Path.GetExtension(path));
                using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var o = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    src.CopyTo(o);
                return dst;
            }
            catch { return null; }
        }

        /// <summary>'[서식 17] 명단.xlsx' ↔ '[서식 17] 명단 (1).xlsx', '[서식_17]_명단.xlsx' 처럼 공백·밑줄·내려받기 번호만 다르면 같은 파일</summary>
        public static bool SameFile(string fileName, string want)
        {
            if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(want)) return false;
            if (!string.Equals(Path.GetExtension(fileName), Path.GetExtension(want), StringComparison.OrdinalIgnoreCase)) return false;
            string a = Norm(Path.GetFileNameWithoutExtension(fileName)), b = Norm(Path.GetFileNameWithoutExtension(want));
            if (b.Length == 0) return false;
            if (a == b) return true;
            // 끝에 붙는 (1)·[1]·_1 같은 번호
            string stripped = System.Text.RegularExpressions.Regex.Replace(a, @"[\(\[]?\d{1,3}[\)\]]?$", "");
            return stripped == b;
        }

        private static string Norm(string s) =>
            new string((s ?? "").Where(ch => !char.IsWhiteSpace(ch) && ch != '_' && ch != ' ').ToArray()).ToLowerInvariant();
    }
}
