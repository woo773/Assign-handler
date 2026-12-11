using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Native;

namespace GongmunHelper.Automation.Dom
{
    /// <summary>
    /// WXSClient 안의 IE 화면(IHTMLDocument2) 하나. COM은 late-binding(dynamic)으로 다룬다.
    /// 페이지의 동작(클릭·값 변경·함수 호출)은 모두 setTimeout으로 '비동기 전송'한다:
    /// 모달 창이나 alert()이 뜨면 동기 COM 호출이 멈추기 때문이다.
    /// </summary>
    public sealed class IePage
    {
        private static readonly uint WmHtmlGetObject = Win32.RegisterWindowMessage("WM_HTML_GETOBJECT");
        private static Guid IidHtmlDocument2 = new Guid("332C4425-26CB-11D0-B483-00C04FD90119");
        private const string ResultAttr = "data-gh-last";

        private readonly Selectors _sel;
        private int _token;

        public IntPtr ServerHwnd { get; }
        public dynamic Document { get; }

        private IePage(IntPtr server, object doc, Selectors sel)
        {
            ServerHwnd = server;
            Document = doc;
            _sel = sel;
        }

        /// <summary>Internet Explorer_Server 창에서 문서를 얻는다. 실패하면 null.</summary>
        public static IePage FromServer(IntPtr ieServer, Selectors sel)
        {
            if (!Win32.IsWindow(ieServer)) return null;
            Win32.SendMessageTimeout(ieServer, WmHtmlGetObject, IntPtr.Zero, IntPtr.Zero,
                Win32.SMTO_ABORTIFHUNG, 1000, out IntPtr res);
            if (res == IntPtr.Zero) return null;
            try
            {
                if (Win32.ObjectFromLresult(res, ref IidHtmlDocument2, IntPtr.Zero, out object doc) != 0 || doc == null)
                    return null;
                return new IePage(ieServer, doc, sel);
            }
            catch (COMException) { return null; }
        }

        /// <summary>같은 창 안의 iframe 문서를 감싼다 (같은 출처일 때만).</summary>
        public IePage Frame(string frameId)
        {
            try
            {
                dynamic f = Document.getElementById(frameId);
                if (f == null) return null;
                object d = f.contentWindow.document;
                return d == null ? null : new IePage(ServerHwnd, d, _sel);
            }
            catch (Exception ex) when (ex is COMException || ex is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>첫 번째 iframe 문서 (id 없는 iframe — 과제카드 창의 넥사크로 화면).</summary>
        public IePage FirstFrame()
        {
            try
            {
                dynamic frames = Document.getElementsByTagName("IFRAME");
                if (frames == null || (int)frames.length == 0) return null;
                object d = frames.item(0).contentWindow.document;
                return d == null ? null : new IePage(ServerHwnd, d, _sel);
            }
            catch (Exception ex) when (ex is COMException || ex is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        public string Url
        {
            get
            {
                try { return (string)Document.URL ?? ""; } catch { return ""; }
            }
        }

        public bool IsComplete
        {
            get
            {
                try { return string.Equals((string)Document.readyState, "complete", StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
            }
        }

        public bool UrlContains(string part) =>
            !string.IsNullOrEmpty(part) && Url.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        // ── 읽기 (동기, 부작용 없음) ──────────────────────────────

        /// <summary>
        /// id로 요소 찾기. IE11 표준 모드(documentMode 11) 문서는 못 찾으면 null이 아니라 DBNull을 돌려주므로
        /// 둘 다 '없음'으로 본다 (예전에는 DBNull을 '있음'으로 잘못 봐서 결재경로설정 창에서 단계를 건너뛰었음).
        /// </summary>
        public dynamic El(string id)
        {
            try
            {
                object e = Document.getElementById(id);
                return e == null || e is DBNull ? null : e;
            }
            catch { return null; }
        }

        public bool Exists(string id) => El(id) != null;

        /// <summary>
        /// 지금 커서가 글을 쓰는 칸(입력칸·글상자·선택칸·편집기 iframe/ActiveX·편집 가능 영역)에 있는가.
        /// 읽지 못하면 true (모르면 '쓰는 중'으로 보아 Enter를 가로채지 않는다).
        /// </summary>
        public bool ActiveElementEditable()
        {
            try
            {
                object o = Document.activeElement;
                if (o == null || o is DBNull) return false;
                dynamic e = o;
                string tag = ((string)e.tagName ?? "").ToUpperInvariant();
                if (tag == "TEXTAREA" || tag == "SELECT" || tag == "IFRAME" || tag == "FRAME" || tag == "OBJECT" || tag == "EMBED") return true;
                if (tag == "INPUT")
                {
                    string type = (Prop(e, "type") ?? "text").ToLowerInvariant();
                    return !(type == "button" || type == "submit" || type == "reset" || type == "checkbox" || type == "radio" || type == "image" || type == "hidden");
                }
                try { if ((bool)e.isContentEditable) return true; } catch { }
                return false;
            }
            catch { return true; }
        }

        /// <summary>요소의 보이는 글자. 입력칸이면 value.</summary>
        public string Text(string id) => TextOf(El(id));

        public static string TextOf(dynamic el)
        {
            if (el == null) return null;
            try
            {
                string tag = ((string)el.tagName ?? "").ToUpperInvariant();
                if (tag == "INPUT" || tag == "TEXTAREA") return (string)el.value ?? "";
                if (tag == "SELECT")
                {
                    int i = (int)el.selectedIndex;
                    return i < 0 ? "" : (string)el.options.item(i).text ?? "";
                }
                return (string)el.innerText ?? "";
            }
            catch { return null; }
        }

        public static string Attr(dynamic el, string name)
        {
            if (el == null) return null;
            try
            {
                object v = el.getAttribute(name);
                return v == null || v is DBNull ? null : v.ToString();
            }
            catch { return null; }
        }

        public static string Prop(dynamic el, string name)
        {
            if (el == null) return null;
            try
            {
                object v = el.GetType().InvokeMember(name, System.Reflection.BindingFlags.GetProperty, null, (object)el, null);
                return v == null || v is DBNull ? null : v.ToString();
            }
            catch { return null; }
        }

        public static bool IsChecked(dynamic el)
        {
            try { return el != null && (bool)el.@checked; } catch { return false; }
        }

        public static bool IsVisible(dynamic el)
        {
            try
            {
                if (el == null) return false;
                dynamic cs = el.currentStyle;
                return (string)cs.display != "none" && (string)cs.visibility != "hidden";
            }
            catch { return false; }
        }

        /// <summary>컨테이너 안의 태그 목록 (문서 순서).</summary>
        public static List<dynamic> Tags(dynamic container, string tag)
        {
            var list = new List<dynamic>();
            if (container == null) return list;
            try
            {
                dynamic col = container.getElementsByTagName(tag);
                int n = (int)col.length;
                for (int i = 0; i < n; i++) list.Add(col.item(i));
            }
            catch { }
            return list;
        }

        // ── 비동기 전송 (페이지 동작) ─────────────────────────────

        /// <summary>
        /// 스크립트를 setTimeout(…, 0)으로 보낸다. 실행 결과는 documentElement의 data-gh-last 속성 끝에
        /// "토큰:ok;" 또는 "토큰:err;"로 덧붙는다(최근 2000자 유지). 반환값은 토큰.
        /// 금지 요소·함수가 들어 있으면 보내지 않고 예외를 던진다.
        /// </summary>
        public string Post(string script)
        {
            if (_sel.IsForbiddenScript(script))
                throw new ForbiddenActionException();

            string token = "t" + (++_token) + "_" + Environment.TickCount;
            string wrapped =
                "(function(){var r='" + token + ":ok;';try{" + script + "}catch(e){r='" + token + ":err;';}" +
                "try{var d=document.documentElement,o=d.getAttribute('" + ResultAttr + "')||'';o=o+r;" +
                "if(o.length>2000)o=o.substring(o.length-2000);d.setAttribute('" + ResultAttr + "',o);}catch(e2){}})();";
            try
            {
                dynamic win = Document.parentWindow;
                win.setTimeout(wrapped, 0);
            }
            catch (Exception ex) when (ex is COMException || ex is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                throw new PageScriptException("post_failed", ex);
            }
            return token;
        }

        /// <summary>보낸 스크립트의 결과. 아직 실행 전이면 null, 성공 true, 스크립트 오류 false.</summary>
        public bool? PostResult(string token)
        {
            string v;
            try { v = Attr(Document.documentElement, ResultAttr); } catch { return null; }
            if (v == null) return null;
            if (v.IndexOf(token + ":err;", StringComparison.Ordinal) >= 0) return false;
            if (v.IndexOf(token + ":ok;", StringComparison.Ordinal) >= 0) return true;
            return null;
        }

        /// <summary>
        /// 값을 돌려주는 스크립트(함수 본문, return 문자열)를 비동기로 보낸다. 결과는 EvalResult(열쇠)로 읽는다.
        /// 스크립트 오류는 "!ERR …" 문자열로 돌아온다. 읽기 전용 스크립트에만 쓴다.
        /// </summary>
        public string PostEval(string functionBody)
        {
            string key = "data-gh-v" + (++_token) + "-" + Environment.TickCount.ToString("x");
            // 빈 글자는 COM을 거치면 null로 읽혀 '아직 안 끝남'과 구별이 안 된다 → 앞에 '=' 한 글자를 붙여 보낸다 (2026-12-11 공람 멈춤)
            Post("var v;try{v=(function(){" + functionBody + "})();}catch(e){v='!ERR '+(e&&e.message);}" +
                 "document.documentElement.setAttribute('" + key + "','='+(v==null?'':String(v)));");
            return key;
        }

        /// <summary>PostEval 결과. 아직 실행 전이면 null. 읽으면 속성을 지운다.</summary>
        public string EvalResult(string key)
        {
            dynamic de;
            try { de = Document.documentElement; } catch { return null; }
            string v = Attr(de, key);
            if (v == null) return null;
            try { de.removeAttribute(key); } catch { }
            return v.Length > 0 && v[0] == '=' ? v.Substring(1) : v;
        }

        /// <summary>요소 클릭을 비동기로 보낸다 (모달을 여는 버튼에도 안전).</summary>
        public string PostClick(string id)
        {
            if (_sel.IsForbiddenElement(id)) throw new ForbiddenActionException();
            return Post("document.getElementById(" + Js(id) + ").click();");
        }

        /// <summary>페이지 함수 호출. 스크립트는 selectors.json의 scripts 값만 쓴다.</summary>
        public string PostCall(string scriptFromSelectors) => Post(scriptFromSelectors);

        /// <summary>입력칸 값 설정 + change 이벤트 (비동기).</summary>
        public string PostSetValue(string id, string value) =>
            Post("var e=document.getElementById(" + Js(id) + ");e.value=" + Js(value) + ";" + FireChange);

        /// <summary>선택칸을 '보이는 글자'로 고르고 change 이벤트 (비동기). 해당 선택지가 없으면 스크립트 오류로 끝난다.</summary>
        public string PostSelectByText(string id, string optionText) =>
            Post("var e=document.getElementById(" + Js(id) + ");var t=" + Js(optionText) + ",k=-1;" +
                 "for(var i=0;i<e.options.length;i++){var s=e.options[i].text.replace(/^\\s+|\\s+$/g,'');if(s===t){k=i;break;}}" +
                 "if(k<0)throw 'no_option';e.selectedIndex=k;" + FireChange);

        private const string FireChange =
            "if(e.fireEvent){e.fireEvent('onchange');}else{var ev=document.createEvent('HTMLEvents');ev.initEvent('change',true,false);e.dispatchEvent(ev);}";

        /// <summary>JS 문자열 리터럴로 안전하게 감싼다.</summary>
        public static string Js(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('\'');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\'': sb.Append("\\'"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '<': sb.Append("\\x3C"); break;
                    default:
                        if (c < 0x20 || c == (char)0x2028 || c == (char)0x2029) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('\'');
            return sb.ToString();
        }
    }

    public sealed class ForbiddenActionException : Exception
    {
        public ForbiddenActionException() : base("forbidden_action") { }
    }

    public sealed class PageScriptException : Exception
    {
        public string Code { get; }
        public PageScriptException(string code, Exception inner) : base(code, inner) { Code = code; }
    }
}
