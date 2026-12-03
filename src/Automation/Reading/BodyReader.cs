using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using GongmunHelper.Automation.Alerts;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Logging;
using GongmunHelper.Automation.Steps;
using GongmunHelper.Automation.Windows;

namespace GongmunHelper.Automation.Reading
{
    public sealed class BodyResult
    {
        public bool Ok;
        /// <summary>본문 글자. 메모리에서만 쓰고 저장·로그하지 않는다.</summary>
        public string Text;
        /// <summary>실패 사유 코드 (로그용 영문)</summary>
        public string FailCode;
        /// <summary>실패 시 사용자에게 보여 줄 쉬운 말</summary>
        public string UserMessage;
        public long ElapsedMs;
        public bool ClipboardRestored;
    }

    /// <summary>
    /// 설계서 5.2: 문서관리카드 [본문복사](copyBody)로 본문 글자를 받는다.
    /// 1) 지금 클립보드 내용을 보관 → 2) copyBody 비동기 클릭 → 3) 클립보드가 바뀔 때까지 조건 대기
    /// 4) "본문이 복사되었습니다." 알림은 허용 목록(context=copyBody)으로만 닫음 → 5) 원래 클립보드 복원.
    /// 반드시 STA 스레드에서 부를 것 (클립보드·COM).
    /// </summary>
    public sealed class BodyReader
    {
        private readonly Selectors _sel;
        private readonly WxsWindows _wins;
        private readonly AlertRules _rules;

        public BodyReader(Selectors sel, WxsWindows wins, AlertRules rules)
        {
            _sel = sel;
            _wins = wins;
            _rules = rules;
        }

        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

        public BodyResult Read(WxsScreen card, int timeoutMs = 5000)
        {
            var sw = Stopwatch.StartNew();
            var dc = _sel.DocCard;
            var r = new BodyResult();
            string btn = dc.Id("copyBody");

            // 사전조건: 버튼이 있고, 본문 편집기 칸이 다 읽혔는지 (조건 대기)
            if (!card.IsAlive || !card.Page.Exists(btn))
                return Fail(r, sw, "body.no_button", "본문복사 버튼을 찾지 못했어요.");
            string editor = dc.Id("editor");
            Waiter.Until(() =>
            {
                var f = card.Page.Frame(editor);
                return f == null || f.IsComplete;
            }, 3000, 80);

            ClipboardSnapshot saved = ClipboardSnapshot.Take();
            if (saved == null) return Fail(r, sw, "body.clipboard_busy", "클립보드를 쓸 수 없어서 본문을 읽지 못했어요.");

            var guard = new AlertGuard(_wins, _rules);
            uint seq0 = GetClipboardSequenceNumber();
            try
            {
                card.Page.PostClick(btn);
                string text = null;
                bool changed = Waiter.Until(() =>
                {
                    if (!card.IsAlive) throw new StopException(StopCode.WindowClosed, "공문 창이 닫혔어요.");
                    if (GetClipboardSequenceNumber() == seq0) return false;
                    text = ClipboardText();
                    return !string.IsNullOrWhiteSpace(text);
                }, timeoutMs, 80, () => guard.Check("copyBody"));

                // 복사 뒤에 뜨는 알림을 잠깐 기다려 닫는다 (없으면 그냥 지나감)
                if (changed)
                    Waiter.Until(() => guard.AutoHandled.Count > 0, 1500, 60, () => guard.Check("copyBody"));

                if (!changed) return Fail(r, sw, "body.timeout", "본문을 받지 못했어요. 제목·첨부만 보고 추천해요.");
                r.Ok = true;
                r.Text = text;
            }
            catch (StopException ex)
            {
                // 허용 목록에 없는 알림 등: 화면은 그대로 두고 본문 없이 진행
                Fail(r, sw, "body.stop_" + ex.Code, ex.Code == StopCode.WindowClosed
                    ? "공문 창이 닫혔어요."
                    : "본문복사 중 예상하지 못한 알림이 떠서 멈췄어요. 알림창을 확인해 주세요.");
            }
            catch (Exception)
            {
                Fail(r, sw, "body.error", "본문을 읽지 못했어요. 제목·첨부만 보고 추천해요.");
            }
            finally
            {
                r.ClipboardRestored = saved.Restore();
                if (!r.ClipboardRestored) Log.Warn("body.clipboard_restore_failed");
            }
            r.ElapsedMs = sw.ElapsedMilliseconds;
            Log.Info(r.Ok ? "body.ok" : "body.fail", (int)r.ElapsedMs, r.Text?.Length ?? 0);
            return r;
        }

        private static BodyResult Fail(BodyResult r, Stopwatch sw, string code, string msg)
        {
            r.Ok = false;
            r.Text = null;
            r.FailCode = code;
            r.UserMessage = msg;
            r.ElapsedMs = sw.ElapsedMilliseconds;
            Log.Warn(code);
            return r;
        }

        private static string ClipboardText()
        {
            for (int i = 0; i < 5; i++)
            {
                try { return Clipboard.ContainsText() ? Clipboard.GetText(TextDataFormat.UnicodeText) : null; }
                catch (ExternalException) { Thread.Sleep(40); }   // 다른 프로그램이 잠깐 잡고 있음
            }
            return null;
        }
    }

    /// <summary>클립보드 내용 보관·복원. 읽을 수 있는 형식은 모두 보관한다.</summary>
    internal sealed class ClipboardSnapshot
    {
        private DataObject _data;
        private bool _empty;

        public static ClipboardSnapshot Take()
        {
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    var src = Clipboard.GetDataObject();
                    var snap = new ClipboardSnapshot();
                    var formats = src?.GetFormats(false) ?? new string[0];
                    if (formats.Length == 0) { snap._empty = true; return snap; }
                    snap._data = new DataObject();
                    foreach (var f in formats)
                    {
                        try
                        {
                            object v = src.GetData(f, false);
                            if (v != null) snap._data.SetData(f, false, v);
                        }
                        catch { /* 읽을 수 없는 형식은 건너뜀 */ }
                    }
                    return snap;
                }
                catch (ExternalException) { Thread.Sleep(40); }
            }
            return null;
        }

        public bool Restore()
        {
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    if (_empty) Clipboard.Clear();
                    else Clipboard.SetDataObject(_data, true);
                    return true;
                }
                catch (ExternalException) { Thread.Sleep(40); }
            }
            return false;
        }
    }
}
