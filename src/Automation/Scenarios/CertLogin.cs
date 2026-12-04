using System;
using System.Diagnostics;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Dom;
using GongmunHelper.Automation.Logging;
using GongmunHelper.Automation.Steps;
using GongmunHelper.Automation.Windows;

namespace GongmunHelper.Automation.Scenarios
{
    public enum CertLoginOutcome
    {
        /// <summary>암호를 넣고 [확인] → 창이 닫힘</summary>
        Done,
        /// <summary>사전조건이 맞지 않아 손대지 않음 (화면 그대로)</summary>
        Skipped,
        /// <summary>[확인]을 눌렀는데 창이 닫히지 않음 (암호가 틀렸을 수 있음) → 다시 시도하지 않는다</summary>
        Rejected,
    }

    public sealed class CertLoginResult
    {
        public CertLoginOutcome Outcome;
        public string Code;
        public string UserMessage;
        public long ElapsedMs;
    }

    /// <summary>
    /// 공문을 열 때 뜨는 인증서 로그인 창(KSign 웹 화면)에 설정의 인증서 암호를 넣고 [확인]을 누른다 (2026-12-04 사용자 지시).
    ///  사전조건: 창 주소·종류가 맞음, 인증서가 정확히 하나 있고 그것이 골라져 있음, 보이는 암호칸이 하나, 칸이 비어 있음
    ///  실행: 암호칸에 커서(focus) → 값은 COM으로 직접 넣는다(스크립트 글자에 암호가 들어가지 않게) → [확인] 비동기 클릭
    ///  사후 검증: 창이 닫힘. 닫히지 않으면 Rejected (다시 누르지 않음 — 틀린 암호를 거듭 넣어 인증서가 잠기지 않게)
    /// 암호는 로그·예외 메시지에 넣지 않는다.
    /// </summary>
    public sealed class CertLogin
    {
        private readonly Selectors _sel;
        private readonly Screen _s;

        public CertLogin(Selectors sel)
        {
            _sel = sel;
            _s = sel.CertLogin ?? throw new ConfigException("selectors.screen_missing", "certLogin");
        }

        /// <summary>이 창이 인증서 로그인 창인가 (주소·창 종류)</summary>
        public static bool IsCertWindow(Selectors sel, WxsWindows wins, IntPtr top, out IePage page)
        {
            page = null;
            var s = sel.CertLogin;
            if (s == null || NativeClass(top) != s.WindowClass) return false;
            page = wins.FindPage(top, s);
            return page != null;
        }

        private static string NativeClass(IntPtr h) => Native.Win32.ClassOf(h);

        public CertLoginResult Run(WxsScreen dlg, string password, int readyTimeoutMs, int closeTimeoutMs, int pollMs)
        {
            var sw = Stopwatch.StartNew();
            if (string.IsNullOrEmpty(password)) return Skip(sw, "cert.no_password", "인증서 암호가 설정에 없어요.");

            // 1. 사전조건: 화면이 다 읽히고 암호칸이 보일 때까지 (조건 대기)
            dynamic input = null;
            bool ready = Waiter.Until(() =>
            {
                if (!dlg.IsAlive) return true;
                input = dlg.Page.IsComplete ? VisiblePasswordInput(dlg.Page) : null;
                return input != null;
            }, readyTimeoutMs, pollMs);
            if (!dlg.IsAlive) return Skip(sw, "cert.closed", "인증서 창이 닫혔어요.");
            if (!ready || input == null) return Skip(sw, "cert.no_input", "인증서 암호칸을 찾지 못해서 직접 넣어 주세요.");

            // 인증서 목록은 암호칸보다 늦게 채워진다 (KSign이 인증서를 읽은 뒤). 목록이 채워지고 0.6초 동안 그대로일 때까지 기다린다
            int rows = 0, selected = 0, lastRows = -2, lastSel = -2;
            var stable = Stopwatch.StartNew();
            Waiter.Until(() =>
            {
                if (!dlg.IsAlive) return true;
                CountRows(dlg.Page, out rows, out selected);
                if (rows != lastRows || selected != lastSel) { lastRows = rows; lastSel = selected; stable.Restart(); return false; }
                return rows > 0 && selected > 0 && stable.ElapsedMilliseconds >= 600
                    || rows > 0 && stable.ElapsedMilliseconds >= 2500;   // 골라진 줄 없이 2.5초 그대로면 판단
            }, readyTimeoutMs, pollMs);
            if (!dlg.IsAlive) return Skip(sw, "cert.closed", "인증서 창이 닫혔어요.");
            Log.Info("cert.rows", rows, selected, (int)sw.ElapsedMilliseconds);
            if (rows != 1 || selected != 1)
                return Skip(sw, "cert.rows", rows > 1
                    ? "인증서가 여러 개라 자동으로 넣지 않았어요. 인증서를 골라 암호를 직접 넣어 주세요."
                    : "골라진 인증서가 없어서 자동으로 넣지 않았어요.");
            if (ValueLength(input) != 0) return Skip(sw, "cert.not_empty", "암호칸에 이미 글자가 있어서 손대지 않았어요.");

            // 2. 실행: 커서 넣기 → 값 넣기 → 확인
            try
            {
                input.focus();
                input.value = password;
            }
            catch (Exception) { return Skip(sw, "cert.set_failed", "암호칸에 글자를 넣지 못했어요. 직접 넣어 주세요."); }
            if (ValueLength(input) != password.Length)
            {
                TryClear(input);
                return Skip(sw, "cert.set_mismatch", "암호칸에 글자가 제대로 들어가지 않았어요. 직접 넣어 주세요.");
            }
            string pwName = IePage.Js(_s.Name("password"));
            // 입력 이벤트만 알린다 (스크립트에 암호 글자는 없다)
            dlg.Page.Post("var es=document.getElementsByName(" + pwName + ");for(var i=0;i<es.length;i++){var e=es[i];if(e.offsetWidth>0){" +
                          "if(e.fireEvent){try{e.fireEvent('onkeyup');}catch(x){}try{e.fireEvent('onchange');}catch(x){}}" +
                          "else{var ev=document.createEvent('HTMLEvents');ev.initEvent('input',true,false);e.dispatchEvent(ev);}break;}}");
            string clickToken = dlg.Page.Post(
                "var d=document.getElementById(" + IePage.Js(_s.Id("dialog")) + ");var bs=d.getElementsByTagName('BUTTON'),n=0,b=null;" +
                "for(var i=0;i<bs.length;i++){var x=bs[i];if(x.offsetWidth>0&&(' '+x.className+' ').indexOf(' '+" + IePage.Js(_s.Option("confirmClass")) + "+' ')>=0){n++;b=x;}}" +
                "if(n!==1)throw 'confirm_not_unique';b.click();");

            // 3. 사후 검증: 창이 닫힘
            bool clickFailed = false;
            bool closed = Waiter.Until(() =>
            {
                if (!dlg.IsAlive) return true;
                if (dlg.Page.PostResult(clickToken) == false) { clickFailed = true; return true; }
                return false;
            }, closeTimeoutMs, pollMs);
            if (clickFailed)
            {
                TryClear(input);
                return Skip(sw, "cert.no_confirm", "인증서 창의 [확인]을 찾지 못했어요. 직접 눌러 주세요.");
            }
            if (!closed)
            {
                Log.Warn("cert.rejected", (int)sw.ElapsedMilliseconds);
                return new CertLoginResult
                {
                    Outcome = CertLoginOutcome.Rejected, Code = "cert.rejected", ElapsedMs = sw.ElapsedMilliseconds,
                    UserMessage = "인증서 암호를 넣었는데 창이 닫히지 않았어요. 암호가 틀렸을 수 있어서 자동 입력을 멈췄어요. 설정에서 암호를 다시 저장해 주세요.",
                };
            }
            Log.Info("cert.done", (int)sw.ElapsedMilliseconds);
            return new CertLoginResult { Outcome = CertLoginOutcome.Done, Code = "cert.done", ElapsedMs = sw.ElapsedMilliseconds };
        }

        private dynamic VisiblePasswordInput(IePage page)
        {
            dynamic found = null;
            int n = 0;
            try
            {
                dynamic col = page.Document.getElementsByName(_s.Name("password"));
                int len = (int)col.length;
                for (int i = 0; i < len; i++)
                {
                    dynamic e = col.item(i);
                    if ((int)e.offsetWidth > 0 && (int)e.offsetHeight > 0) { found = e; n++; }
                }
            }
            catch (Exception) { return null; }
            return n == 1 ? found : null;
        }

        private void CountRows(IePage page, out int rows, out int selected)
        {
            rows = 0; selected = 0;
            try
            {
                dynamic list = page.El(_s.Id("certList"));
                if (list == null) return;
                string cls = _s.Option("selectedRowClass");
                foreach (var tr in IePage.Tags(list, "TR"))
                {
                    if (IePage.Tags(tr, "TD").Count == 0) continue;
                    rows++;
                    string c = (string)tr.className ?? "";
                    if ((" " + c + " ").IndexOf(" " + cls + " ", StringComparison.Ordinal) >= 0) selected++;
                }
            }
            catch (Exception) { rows = -1; }
        }

        private static int ValueLength(dynamic input)
        {
            try { return ((string)input.value ?? "").Length; } catch { return -1; }
        }

        private static void TryClear(dynamic input)
        {
            try { input.value = ""; } catch { }
        }

        private static CertLoginResult Skip(Stopwatch sw, string code, string msg)
        {
            Log.Info(code);
            return new CertLoginResult { Outcome = CertLoginOutcome.Skipped, Code = code, UserMessage = msg, ElapsedMs = sw.ElapsedMilliseconds };
        }
    }
}
