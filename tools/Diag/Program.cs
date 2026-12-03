using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using GongmunHelper.Automation.Alerts;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Diagnostics;
using GongmunHelper.Automation.Logging;
using GongmunHelper.Automation.Reading;
using GongmunHelper.Automation.Scenarios;
using GongmunHelper.Automation.Steps;
using GongmunHelper.Automation.Windows;
using Newtonsoft.Json;

namespace GongmunHelper.Diag
{
    /// <summary>
    /// 개발·시험용 콘솔.
    ///   gh-diag check              자가 진단 (읽기 전용) — 열린 화면에서 selectors.json 요소 존재 확인
    ///   gh-diag read [--show]      문서관리카드 정보 읽기 (기본은 글자 수만, --show면 내용 표시)
    ///   gh-diag watch [--show]     문서관리카드 열림/닫힘 감지 시험 (Ctrl+C로 끝)
    ///   gh-diag alerts [--show]    지금 떠 있는 알림창 확인 (읽기만)
    ///   gh-diag line --plan 파일 [--apply]
    ///                              결재선 지정 시험. 기본은 [확인] 직전에서 멈춤. 시험용 공문에서만!
    /// </summary>
    internal static class Program
    {
        private static bool _show;
        private static string[] _args = new string[0];

        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            _show = args.Contains("--show");
            _args = args;
            Log.Echo = args.Contains("--verbose") ? (Action<string>)(l => Console.WriteLine("  · " + l)) : null;

            string cmd = args.FirstOrDefault(a => !a.StartsWith("--")) ?? "help";
            try
            {
                var sel = Selectors.Load(DataFile("selectors.json"));
                var rules = AlertRules.Load(DataFile("alerts.json"));
                switch (cmd)
                {
                    case "check": return Check(sel);
                    case "read": return Read(sel);
                    case "watch": return Watch(sel);
                    case "alerts": return Alerts(sel, rules);
                    case "line": return Line(sel, rules, args);
                    case "tables": return Tables(args);
                    case "tkcrd": return TaskCards(sel);
                    case "disclosure":
                    {
                        // 대국민공개여부 읽기 (읽기 전용)
                        var c = new WxsWindows(sel).FindDocCards().FirstOrDefault();
                        if (c == null) { Console.WriteLine("열린 문서관리카드가 없어요."); return 1; }
                        var d = new DocCardReader(sel).ReadDisclosure(c.Page);
                        Console.WriteLine(d == null ? "공개 여부를 읽지 못했어요." : $"대국민공개: {d.Kind} {string.Join(",", d.Basis)} / 사유 {d.Reason.Length}자");
                        return d == null ? 1 : 0;
                    }
                    default: Help(); return 0;
                }
            }
            catch (ConfigException ex)
            {
                Console.WriteLine("설정 파일 오류: " + ex.Message);
                return 2;
            }
        }

        private static void Help()
        {
            Console.WriteLine("공문 배부 도우미 — 진단 도구");
            Console.WriteLine("  check            자가 진단(읽기 전용)");
            Console.WriteLine("  read [--show]    문서관리카드 정보 읽기");
            Console.WriteLine("  watch [--show]   공문 창 감지 시험");
            Console.WriteLine("  alerts [--show]  알림창 확인(읽기만)");
            Console.WriteLine("  line --plan 파일 [--apply]   결재선 지정 시험 (시험용 공문에서만)");
            Console.WriteLine("  공통: --verbose  로그 코드를 화면에도 표시");
        }

        // ── check ──────────────────────────────────────────────
        private static int Check(Selectors sel)
        {
            Console.WriteLine($"자가 진단 (selectors {sel.Version}) — 읽기만 해요.");
            int missing = 0;
            foreach (var s in new SelfCheck(sel).Run())
            {
                Console.WriteLine();
                if (!s.Open)
                {
                    Console.WriteLine($"[{s.ScreenKey}] 열려 있지 않아서 건너뛰었어요.");
                    continue;
                }
                Console.WriteLine($"[{s.ScreenKey}] {s.FoundCount}/{s.Elements.Count}개 찾음");
                foreach (var e in s.Elements)
                {
                    if (!e.Found) missing++;
                    Console.WriteLine($"  {(e.Found ? (e.Visible ? "✓" : "◌") : "✗")} {e.Key,-20} #{e.Id}");
                }
            }
            Console.WriteLine();
            Console.WriteLine("✓ 있음  ◌ 있지만 숨김  ✗ 없음");
            return missing == 0 ? 0 : 1;
        }

        // ── read ───────────────────────────────────────────────
        private static int Read(Selectors sel)
        {
            var cards = new WxsWindows(sel).FindDocCards();
            if (cards.Count == 0)
            {
                Console.WriteLine("열린 문서관리카드가 없어요. 에듀파인에서 공문을 연 뒤 다시 실행해 주세요.");
                return 1;
            }
            Console.WriteLine($"문서관리카드 {cards.Count}개");
            foreach (var c in cards) PrintDoc(new DocCardReader(sel).Read(c.Page));
            return 0;
        }

        private static void PrintDoc(DocInfo d)
        {
            Console.WriteLine($"  읽은 시간   {d.ElapsedMs} ms");
            Console.WriteLine($"  제목        {M(d.Title)}");
            Console.WriteLine($"  원기안부서  {M(d.OrigDraftDept)}");
            Console.WriteLine($"  발신기관    {M(d.SenderInstitution)}");
            Console.WriteLine($"  발신명의    {M(d.SenderName)}");
            Console.WriteLine($"  원기안자    {M(d.OrigDrafter)}");
            Console.WriteLine($"  시행일      {M(d.EnforceDate)}");
            Console.WriteLine($"  원문서번호  {M(d.OrigDocRegNo)}");
            Console.WriteLine($"  첨부        {d.Attachments.Count}개");
            foreach (var a in d.Attachments) Console.WriteLine($"              - {M(a)}");
            Console.WriteLine($"  결재선      {d.ApprLineRows.Count}줄");
            foreach (var r in d.ApprLineRows) Console.WriteLine($"              | {M(r)}");
            if (d.Missing.Count > 0) Console.WriteLine($"  못 읽음     {string.Join(", ", d.Missing)}");
        }

        /// <summary>--show가 없으면 글자 수만 보여 줌</summary>
        private static string M(string s)
        {
            if (s == null) return "(없음)";
            return _show ? s : $"[{s.Length}자]";
        }

        // ── tkcrd ──────────────────────────────────────────────
        /// <summary>열려 있는 과제카드 창의 목록 읽기 (읽기 전용 — 줄을 고르거나 [확인]을 누르지 않음)</summary>
        private static int TaskCards(Selectors sel)
        {
            if (sel.TaskCard == null) { Console.WriteLine("selectors.json에 과제카드 창 설정이 없어요."); return 2; }
            var wins = new WxsWindows(sel);
            var dlg = TaskCardScenario.FindDialog(sel, wins, IntPtr.Zero);
            if (dlg == null && _args.Contains("--open"))
            {
                // 첫 번째 문서관리카드의 과제카드 돋보기를 눌러 창을 연다 (앱의 [추천받기]와 같은 동작)
                var first = wins.FindDocCards().FirstOrDefault();
                if (first == null) { Console.WriteLine("열린 문서관리카드가 없어요."); return 1; }
                first.Page.PostClick(sel.DocCard.Id("chooseTaskCard"));
                Waiter.Until(() => (dlg = TaskCardScenario.FindDialog(sel, wins, first.TopHwnd)) != null && dlg.Page.IsComplete, 8000, 100);
                Console.WriteLine(dlg != null ? "돋보기를 눌러 과제카드 창을 열었어요." : "과제카드 창이 열리지 않았어요.");
            }
            if (dlg == null) { Console.WriteLine("열린 과제카드 창이 없어요. 문서관리카드에서 과제카드 돋보기를 누른 뒤 다시 실행해 주세요."); return 1; }
            var card = wins.FindDocCards().FirstOrDefault(c => TaskCardScenario.FindDialog(sel, wins, c.TopHwnd)?.TopHwnd == dlg.TopHwnd);
            Console.WriteLine($"과제카드 창 찾음 (주인 창이 문서관리카드: {(card != null ? "예" : "아니요")})");
            if (card != null) Console.WriteLine($"  지금 과제카드 칸: {M(card.Page.Text(sel.DocCard.Id("taskCardInfo")))}");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var rows = TaskCardScenario.ReadCards(sel, dlg, 8000, sel.Timeouts.PollMs);
            if (rows == null) { Console.WriteLine("목록을 읽지 못했어요."); return 1; }
            Console.WriteLine($"단위과제카드 {rows.Count}개 ({sw.ElapsedMilliseconds} ms), 고른 줄: {rows.Count(r => r.Checked)}개");
            foreach (var r in rows.Take(_show ? rows.Count : 5)) Console.WriteLine($"  {r.Row,3} {M(r.Name)} {r.Period}");

            // gh-diag tkcrd --row N : 그 줄의 카드로 실제 편철 (시험용 공문에서만!)
            int at = Array.IndexOf(_args, "--row");
            if (at < 0 || at + 1 >= _args.Length) return 0;
            if (card == null) { Console.WriteLine("주인 문서관리카드를 찾지 못해 편철하지 않았어요."); return 1; }
            var pick = rows.FirstOrDefault(r => r.Row.ToString() == _args[at + 1]);
            if (pick == null) { Console.WriteLine("그 줄이 없어요."); return 1; }
            Console.WriteLine($"편철 시험: {pick.Row}번 줄 {M(pick.Name)}");
            var sc = new TaskCardScenario(sel, wins, new AlertGuard(wins, AlertRules.Load(DataFile("alerts.json"))));
            sc.Progress += e => Console.WriteLine($"  [{e.State}] {e.Step.Label} ({e.ElapsedMs} ms)");
            try
            {
                var res = sc.Run(card, pick.Id, pick.Name);
                Console.WriteLine($"편철했어요 ({res.ElapsedMs} ms). 과제카드 칸: {M(res.ShownText)}");
                return 0;
            }
            catch (StopException ex)
            {
                Console.WriteLine($"멈춤: {ex.UserMessage} ({ex.StepCode})");
                return 1;
            }
        }

        // ── watch ──────────────────────────────────────────────
        private static int Watch(Selectors sel)
        {
            Console.WriteLine("공문 창 감지 중이에요. 에듀파인에서 공문을 열어 보세요. (끝내려면 Ctrl+C)");
            var done = new ManualResetEvent(false);
            Console.CancelKeyPress += (s, e) => { e.Cancel = true; done.Set(); };
            using (var w = new WindowWatcher(sel))
            {
                w.DocCardOpened += (card, ms) =>
                {
                    Console.WriteLine();
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 문서관리카드 감지 (창 표시 후 준비까지 {ms} ms)");
                    PrintDoc(new DocCardReader(sel).Read(card.Page));
                };
                w.DocCardClosed += h => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] 문서관리카드 닫힘");
                w.Start();
                done.WaitOne();
            }
            return 0;
        }

        // ── alerts ─────────────────────────────────────────────
        private static int Alerts(Selectors sel, AlertRules rules)
        {
            var g = new AlertGuard(new WxsWindows(sel), rules);
            var list = g.Current();
            if (list.Count == 0) { Console.WriteLine("떠 있는 알림창이 없어요."); return 0; }
            foreach (var a in list)
            {
                var d = rules.Decide(a.Text, null);
                Console.WriteLine($"- 제목: {a.Title}");
                Console.WriteLine($"  문구: {M(AlertRules.Normalize(a.Text))}");
                Console.WriteLine($"  버튼: {string.Join(" / ", a.Buttons.Select(b => b.Value))}");
                Console.WriteLine($"  판정: {(d.AutoPress ? "허용 목록(자동 처리 가능)" : d.NeverAutoHit ? "항상 사람이 누름" : "허용 목록에 없음 → 멈춤")}");
            }
            return 0;
        }

        // ── line ───────────────────────────────────────────────
        private static int Line(Selectors sel, AlertRules rules, string[] args)
        {
            int pi = Array.IndexOf(args, "--plan");
            if (pi < 0 || pi + 1 >= args.Length)
            {
                Console.WriteLine("사용법: gh-diag line --plan 계획.plan.json [--apply]");
                Console.WriteLine("계획 예시는 tools/Diag/sample.plan.json.txt 를 참고하세요.");
                return 2;
            }
            var plan = JsonConvert.DeserializeObject<ApprovalLinePlan>(File.ReadAllText(args[pi + 1]));
            plan.StopBeforeConfirm = !args.Contains("--apply");
            string invalid = plan.Validate();
            if (invalid != null) { Console.WriteLine("계획 오류: " + invalid); return 2; }

            var wins = new WxsWindows(sel);
            var cards = wins.FindDocCards();
            if (cards.Count != 1)
            {
                Console.WriteLine(cards.Count == 0
                    ? "열린 문서관리카드가 없어요."
                    : "문서관리카드가 여러 개 열려 있어요. 시험할 공문 하나만 열어 주세요.");
                return 1;
            }

            Console.WriteLine("이 시험은 열린 공문의 결재경로설정 화면을 실제로 바꿔요.");
            Console.WriteLine(plan.StopBeforeConfirm
                ? "[확인] 직전에서 멈추니, 결과를 보고 직접 [확인] 또는 [닫기]를 눌러 주세요."
                : "--apply: 결재경로설정 [확인]까지 눌러요. ([결재올림]은 누르지 않아요)");
            Console.Write("시험해도 되는 공문이 맞으면 '시험' 이라고 입력해 주세요: ");
            if ((Console.ReadLine() ?? "").Trim() != "시험") { Console.WriteLine("취소했어요."); return 1; }

            var guard = new AlertGuard(wins, rules);
            var sc = new ApprovalLineScenario(sel, wins, guard);
            sc.Progress += e =>
            {
                string mark = e.State == StepState.Running ? "…" : e.State == StepState.Done ? "✓" : e.State == StepState.Skipped ? "－" : "✗";
                if (e.State != StepState.Running)
                    Console.WriteLine($"  {mark} [{e.Index + 1}/{e.Total}] {e.Step.Label} ({e.ElapsedMs} ms)");
            };
            try
            {
                var r = sc.Run(cards[0], plan);
                Console.WriteLine();
                Console.WriteLine(r.Applied
                    ? $"결재선을 지정했어요. ({r.ElapsedMs} ms)"
                    : $"[확인] 직전까지 마쳤어요. 결재경로설정 창을 확인해 주세요. ({r.ElapsedMs} ms)");
                foreach (var a in r.AutoHandledAlerts) Console.WriteLine($"  자동 처리한 알림: {M(a)}");
                return 0;
            }
            catch (StopException ex)
            {
                Console.WriteLine();
                Console.WriteLine($"멈췄어요: {ex.UserMessage}");
                Console.WriteLine($"  단계 {ex.StepCode} · 사유 {ex.Code}");
                if (ex.Detail != null) Console.WriteLine($"  알림 문구: {M(ex.Detail)}");
                if (ex.InnerException != null) Console.WriteLine($"  내부 오류: {ex.InnerException.GetType().Name}");
                Console.WriteLine("화면은 그대로 두었어요.");
                return 3;
            }
        }

        // ── tables ─────────────────────────────────────────────
        /// <summary>
        /// 파일(.hwp·.hwpx·.xlsx·.csv) 안 표를 읽어 크기만 보여 준다 (--show면 글자도).
        /// 업무분장표로 읽으면 몇 명을 찾는지도 센다. 개인정보가 화면에 나오지 않게 기본은 숫자만.
        /// </summary>
        private static int Tables(string[] args)
        {
            var files = args.Where(a => !a.StartsWith("--") && a != "tables").ToList();
            if (files.Count == 0) { Console.WriteLine("사용법: gh-diag tables 파일 [파일...] [--show]"); return 2; }
            int bad = 0;
            foreach (var f in files)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var tables = GongmunHelper.Data.RosterImporter.ReadTables(f, out string problem);
                Console.WriteLine($"[{Path.GetExtension(f)}] {(_show ? Path.GetFileName(f) : "파일 #" + (files.IndexOf(f) + 1))}");
                if (tables == null) { Console.WriteLine("  못 읽음: " + problem); bad++; continue; }
                if (args.Contains("--hwpinfo") && f.EndsWith(".hwp", StringComparison.OrdinalIgnoreCase))
                {
                    try { Console.WriteLine("  구조: " + GongmunHelper.Data.HwpReader.Inspect(f)); }
                    catch (Exception ex) { Console.WriteLine("  구조 읽기 실패: " + ex.GetType().Name); }
                }
                int cells = tables.Sum(t => t.Sum(r => r.Count(c => !string.IsNullOrWhiteSpace(c))));
                // 깨진 글자 비율: 한글·영문·숫자·흔한 기호·한자가 아닌 글자 (읽기 오류 점검용)
                long chars = 0, odd = 0;
                foreach (var t in tables) foreach (var r in t) foreach (var c in r)
                    foreach (char ch in c ?? "")
                    {
                        chars++;
                        bool ok = (ch >= 0xAC00 && ch <= 0xD7A3) || (ch >= 0x20 && ch <= 0x7E) || ch == '\n'
                                  || (ch >= 0x3130 && ch <= 0x318F) || (ch >= 0x2000 && ch <= 0x33FF) || (ch >= 0xFF00 && ch <= 0xFFEF)
                                  || (ch >= 0x00A0 && ch <= 0x00FF) || (ch >= 0x4E00 && ch <= 0x9FFF);
                        if (!ok) odd++;
                    }
                Console.WriteLine($"  표 {tables.Count}개, 글자 있는 칸 {cells}개, 글자 {chars}개 중 낯선 글자 {odd}개, {sw.ElapsedMilliseconds} ms");
                foreach (var t in tables.Take(8))
                {
                    int cols = t.Count == 0 ? 0 : t.Max(r => r.Length);
                    Console.WriteLine($"   - {t.Count}줄 × {cols}칸" + (_show && t.Count > 0 ? "  | " + string.Join(" | ", t[0].Select(c => (c ?? "").Replace("\n", " "))) : ""));
                }
                var roster = GongmunHelper.Data.RosterImporter.FromTables(tables, GongmunHelper.Data.RosterKind.School);
                Console.WriteLine($"  업무분장표로 읽으면: {roster.Rows.Count}명" + (roster.Problem != null ? " (" + roster.Problem + ")" : ""));
            }
            return bad == 0 ? 0 : 1;
        }

        // ── 데이터 파일 찾기: 실행 폴더\data → 상위 폴더들\data ──────
        private static string DataFile(string name)
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null)
            {
                string p = Path.Combine(dir.FullName, "data", name);
                if (File.Exists(p)) return p;
                dir = dir.Parent;
            }
            throw new ConfigException("data_file_missing", name);
        }
    }
}
