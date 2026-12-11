using System;
using System.IO;
using GongmunHelper.Automation.Config;
using GongmunHelper.Automation.Dom;
using GongmunHelper.Automation.Scenarios;
using GongmunHelper.Automation.Steps;
using Xunit;

namespace GongmunHelper.Automation.Tests
{
    public class SelectorsTests
    {
        private static Selectors Load() =>
            Selectors.Load(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "selectors.json"));

        [Fact]
        public void 실제_selectors_파일을_읽는다()
        {
            var s = Load();
            Assert.Equal("WXSClient", s.Process);
            Assert.Equal("Sj", s.DocCard.Id("title"));
            Assert.Equal("charge{userId}".Replace("{userId}", "abc"), s.ReportCours.Template("chargeSelect", "abc"));
            Assert.Equal("업무담당자", s.ReportCours.Option("chargeHandler"));
        }

        [Fact]
        public void 공람지정_창_설정을_읽는다()
        {
            var s = Load();
            Assert.NotNull(s.CnrsAppn);
            Assert.Equal("recptnGroup", s.CnrsAppn.Name("groupCheck"));
            Assert.Equal("btnCnrsAppn", s.DocCard.Id("viewerAppoint"));
            // 공람지정 창에서 부르는 스크립트 (2026-12-11 지정까지 자동): 금지 목록에 걸리지 않음
            foreach (var k in new[] { "close", "move", "search", "verify" })
                Assert.False(s.IsForbiddenScript(s.CnrsAppn.Script(k)));
            Assert.Equal("PartGroup-tab", s.CnrsAppn.Id("groupTab"));
            Assert.Equal("PartOrgTree-tab", s.CnrsAppn.Id("orgTab"));
            Assert.Equal("selID", s.CnrsAppn.Name("viewerRow"));
            Assert.Equal("userChk", s.CnrsAppn.Name("userCheck"));
            Assert.Equal("docprocess", s.DocProcess.Id("processDoc"));
        }

        [Fact]
        public void 첨부_이름_확장자_뒤_숫자를_뗀다()
        {
            Assert.Equal("대상자 추천 명단.xlsx", GongmunHelper.Automation.Reading.DocCardReader.CleanAttachmentName("대상자 추천 명단.xlsx2"));
            Assert.Equal("운영 계획.hwpx", GongmunHelper.Automation.Reading.DocCardReader.CleanAttachmentName("운영 계획.hwpx5"));
            Assert.Equal("붙임1.hwp", GongmunHelper.Automation.Reading.DocCardReader.CleanAttachmentName(" 붙임1.hwp "));
            Assert.Equal("2027 계획.pdf", GongmunHelper.Automation.Reading.DocCardReader.CleanAttachmentName("2027 계획.pdf"));
            Assert.Equal("filename", Load().DocCard.Option("attachmentNameClass"));
        }

        [Fact]
        public void 인증서창과_PC저장_설정을_읽는다()
        {
            var s = Load();
            Assert.NotNull(s.CertLogin);
            Assert.Equal("certPassword", s.CertLogin.Name("password"));
            Assert.True(s.CertLogin.MatchesUrl("https://klef.sen.go.kr/portal/BmsEpkiInfo.do?x=1"));
            Assert.False(s.CertLogin.MatchesUrl("https://klef.sen.go.kr/bms/cz/cb/prc/retrieveDoccrdSanctn.do"));
            Assert.Equal("fncSavePC();", s.DocCard.Script("savePc"));
            Assert.False(s.IsForbiddenScript(s.DocCard.Script("savePc")));
        }

        [Fact]
        public void 결재올림은_금지된다()
        {
            var s = Load();
            Assert.True(s.IsForbiddenElement("sanctndoc"));
            Assert.True(s.IsForbiddenElement("SANCTNDOC"));
            Assert.True(s.IsForbiddenScript("document.getElementById('sanctndoc').click();"));
            Assert.False(s.IsForbiddenElement("btnApprProperty"));
            Assert.False(s.IsForbiddenScript("fncAdd()"));
        }

        [Fact]
        public void 담당확인요청은_금지되고_접수는_정한_단계에서만_누른다()
        {
            var s = Load();
            // [접수]는 주무관이 결재경로를 [확인]까지 마친 뒤에만 누른다 (2026-12-03 사용자 지시)
            Assert.Equal("rcept", s.DocCard.Id("receipt"));
            Assert.False(s.IsForbiddenElement("rcept"));
            Assert.True(s.IsForbiddenElement("reqcnfm"));
            Assert.True(s.IsForbiddenScript("document.getElementById('reqcnfm').click();"));
            // 앱이 실제로 쓰는 요소·스크립트는 막히지 않아야 한다
            foreach (var scr in s.Screens.Values)
            {
                foreach (var id in scr.Elements.Values)
                {
                    Assert.False(s.IsForbiddenElement(id), id);
                    Assert.False(s.IsForbiddenScript("document.getElementById('" + id + "').click();"), id);
                }
                foreach (var js in scr.Scripts.Values) Assert.False(s.IsForbiddenScript(js), js);
            }
        }

        [Fact]
        public void 문서관리카드는_결재대기와_접수대기_주소를_모두_알아본다()
        {
            var dc = Load().DocCard;
            const string sanctn = "https://klef.sen.go.kr/bms/cz/cb/prc/retrieveDoccrdSanctn.do?x=1";
            const string recptn = "https://klef.sen.go.kr/bms/cz/cb/rpt/retrieveDoccrdRecptn.do?x=1";
            Assert.True(dc.MatchesUrl(sanctn));
            Assert.True(dc.MatchesUrl(recptn));
            Assert.False(dc.IsReceiptUrl(sanctn));
            Assert.True(dc.IsReceiptUrl(recptn));
            Assert.False(dc.MatchesUrl("https://klef.sen.go.kr/bms/cz/cb/wrt/doccrdEditor.do"));
            Assert.False(dc.MatchesUrl(null));
            Assert.False(Load().ReportCours.IsReceiptUrl(recptn));
        }

        [Fact]
        public void 접수대기_목록_설정을_읽는다()
        {
            var w = Load().WebList;
            Assert.NotNull(w);
            Assert.True(w.IsUsable);
            Assert.Equal("tbList", w.TableId);
            Assert.Contains("chrome", w.BrowserProcesses);
            var rc = w.Page("receipt");
            Assert.True(rc.ReceiptCard);
            Assert.Equal("제목", rc.Columns["title"]);
            var sc = w.Page("sanctn");
            Assert.False(sc.ReceiptCard);
            Assert.Equal("수신", sc.OnlyKind);
            Assert.Null(w.Page("없는화면"));
        }

        [Fact]
        public void 목록_머리글은_뒤에_붙은_말을_무시하고_맞춘다()
        {
            var head = new[] { "", "전체선택", "문서종류 오름차순정렬", "문서번호", "제목 오름차순정렬", "기안(발송)부서", "기안(담당)자 오름차순정렬" };
            var col = GongmunHelper.Automation.Web.EdufineWebList.MapColumns(head, Load().WebList.Page("sanctn").Columns);
            Assert.Equal(4, col["title"]);
            Assert.Equal(3, col["docNo"]);
            Assert.Equal(2, col["kind"]);
            Assert.Equal(5, col["dept"]);
            Assert.Equal(6, col["drafter"]);
            Assert.False(col.ContainsKey("received"));
        }

        [Fact]
        public void 없는_키는_설정오류()
        {
            var s = Load();
            var ex = Assert.Throws<ConfigException>(() => s.DocCard.Id("없는키"));
            Assert.Equal("selectors.element_missing", ex.Code);
        }
    }

    public class AlertRulesTests
    {
        private static AlertRules Rules() => AlertRules.Parse(@"{
            ""allow"": [ { ""text"": ""본문이 복사되었습니다."", ""button"": ""확인"", ""context"": ""copyBody"" },
                         { ""text"": ""저장되었습니다."" } ],
            ""neverAuto"": [ ""결재하시겠습니까"" ] }");

        [Fact]
        public void 허용문구는_같은_context에서만_자동처리()
        {
            var r = Rules();
            Assert.True(r.Decide("본문이 복사되었습니다.", "copyBody").AutoPress);
            Assert.False(r.Decide("본문이 복사되었습니다.", "search").AutoPress);
        }

        [Fact]
        public void 공백_줄바꿈은_정리해서_비교()
        {
            Assert.True(Rules().Decide("  저장되었습니다.\r\n", "any").AutoPress);
        }

        [Fact]
        public void 부분일치는_허용하지_않는다()
        {
            Assert.False(Rules().Decide("저장되었습니다. 다시 시도하세요.", "any").AutoPress);
        }

        [Fact]
        public void 결재확인은_항상_멈춤_허용목록보다_우선()
        {
            var r = AlertRules.Parse(@"{ ""allow"": [ { ""text"": ""문서를 결재하시겠습니까?"" } ], ""neverAuto"": [ ""결재하시겠습니까"" ] }");
            var d = r.Decide("문서를 결재하시겠습니까?", null);
            Assert.False(d.AutoPress);
            Assert.True(d.NeverAutoHit);
        }

        [Fact]
        public void 실제_alerts_파일을_읽는다()
        {
            var r = AlertRules.Load(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "alerts.json"));
            Assert.False(r.Decide("문서를 결재하시겠습니까?", null).AutoPress);
            // 문서처리 창 [확인] 단계에서만, 문구가 정확히 같을 때만 누른다
            Assert.True(r.Decide("문서를 결재하시겠습니까 ?", "docProcess").AutoPress);
            Assert.False(r.Decide("문서를 결재하시겠습니까 ?", null).AutoPress);
            Assert.False(r.Decide("문서를 결재하시겠습니까 ?", "confirm").AutoPress);
            Assert.False(r.Decide("문서를 결재하시겠습니까? 결재올림", "docProcess").AutoPress);
            // 대국민공개 '공개' 문서의 결재 확인 (2026-12-11): 문서처리 단계에서만, 줄바꿈은 상관없이 글자가 같을 때만
            const string pub = "주의! 공개 문서는 국민에게 즉시 공개됩니다.\r\n결재 전에 주민번호, 휴대전화번호 등 민감정보가 있는지 한번 더 확인하여 주시기 바랍니다.\r\n\r\n문서를 결재하시겠습니까?";
            Assert.True(r.Decide(pub, "sanctnProcess").AutoPress);
            Assert.True(r.Decide(pub, "docProcess").AutoPress);
            Assert.False(r.Decide(pub, null).AutoPress);
            Assert.False(r.Decide(pub, "confirm").AutoPress);
            Assert.False(r.Decide(pub.Replace("공개 문서는", "비공개 문서는"), "sanctnProcess").AutoPress);
            // 공람지정 창 (2026-12-11): 공람 단계에서만
            Assert.True(r.Decide("공람처리 하시겠습니까?\n(우측 목록에서 제외시킨 사용자는 공람 회수처리 됩니다)", "cnrsAppn").AutoPress);
            Assert.False(r.Decide("공람처리 하시겠습니까?\n(우측 목록에서 제외시킨 사용자는 공람 회수처리 됩니다)", "sanctnProcess").AutoPress);
            Assert.True(r.Decide("공람지정을 완료했습니다.\n - 접수자와 재지정요청자가 아닌 결재경로에 존재하는 사용자는 제외됩니다.\n - 이미 공람/사후보고/보안공유된 사용자는 제외됩니다.", "cnrsAppn").AutoPress);
            Assert.True(r.Decide("조회된 내용이 없습니다.", "cnrsAppn").AutoPress);
            Assert.False(r.Decide("조회된 내용이 없습니다.", null).AutoPress);
            Assert.False(r.Decide("공람지정을 실패하였습니다.", "cnrsAppn").AutoPress);
            Assert.False(r.Decide("선택된 내용이 없습니다.", "cnrsAppn").AutoPress);
            // 주무관 접수 확인은 접수 단계에서만
            Assert.True(r.Decide("문서를 접수하시겠습니까 ?", "receipt").AutoPress);
            Assert.False(r.Decide("문서를 접수하시겠습니까 ?", "docProcess").AutoPress);
            Assert.True(r.Decide("정상적으로 처리되었습니다.", "receipt").AutoPress);
            Assert.True(r.Decide("정상적으로 처리되었습니다.", "docProcess").AutoPress);
            Assert.False(r.Decide("정상적으로 처리되었습니다.", null).AutoPress);
            // 교감 문서처리 완료 안내 (두 줄, 화면 줄바꿈 그대로)
            const string done2 = "정상적으로 처리되었습니다.\r\n결재완료후 결재완료한 문서가 그대로 보이는 경우, 목록 새로고\r\n침을 하시기 바랍니다.";
            Assert.False(r.Decide(done2, "docProcess").AutoPress);   // 화면 줄바꿈이 낱말 가운데면 글자가 달라지므로 멈춤
            const string done = "정상적으로 처리되었습니다.\r\n결재완료후 결재완료한 문서가 그대로 보이는 경우, 목록 새로고침을 하시기 바랍니다.";
            Assert.True(r.Decide(done, "docProcess").AutoPress);
            Assert.True(r.Decide(done, "sanctnProcess").AutoPress);
            Assert.False(r.Decide(done, "receipt").AutoPress);
            Assert.False(r.Decide(done, null).AutoPress);
            // 교감·부장 결재대기 배부: 문서처리 창 [확인] 뒤 결재 확인
            Assert.True(r.Decide("문서를 결재하시겠습니까 ?", "sanctnProcess").AutoPress);
            Assert.True(r.Decide("정상적으로 처리되었습니다.", "sanctnProcess").AutoPress);
            Assert.False(r.Decide("문서를 결재하시겠습니까 ?", "receipt").AutoPress);
        }
    }

    public class PlanTests
    {
        private static LinePerson P(string id, LineRole role) => new LinePerson { UserId = id, Role = role };

        [Fact]
        public void 라디오에_ID가_없는_결과는_줄_명령에서_사용자ID를_읽는다()
        {
            // 줄번호 · 사용자ID · 라디오 title('이름(직위)1') · 성명 칸('이름 (가린ID)')
            string v = "1\u0001demo0001\u0001김하늘(장학사)1\u0001김하늘 (demo****)\n2\u0001demo0002\u0001이바다(장학사)1\u0001이바다 (demo****)";
            var rows = new System.Collections.Generic.Dictionary<string, int>();
            var users = ApprovalLineScenario.ParseRowUsers(v, rows);
            Assert.Equal("demo0002", ApprovalLinePlan.PickByName(users, "이바다", out int n));
            Assert.Equal(1, n);
            Assert.Equal(2, rows["demo0002"]);
            Assert.Empty(ApprovalLineScenario.ParseRowUsers("!NOTABLE", rows).ToArray());
        }

        [Fact]
        public void 부장_담당자_순서는_통과()
        {
            var plan = new ApprovalLinePlan();
            plan.People.Add(P("a1", LineRole.Manager));
            plan.People.Add(P("b2", LineRole.Handler));
            Assert.Null(plan.Validate());
        }

        [Fact]
        public void 결재선_표는_위가_마지막_순번_담당자가_맨_위_부장이_그_아래()
        {
            // 계획 [부장, 담당자]의 표 안 자리 (위에서부터 0)
            Assert.True(ApprovalLinePlan.OrderOk(new[] { 1, 0 }));      // 담당자 순번 3(맨 위), 부장 순번 2
            Assert.False(ApprovalLinePlan.OrderOk(new[] { 0, 1 }));     // 부장이 위 = 부장 3, 담당자 2 (잘못)
            Assert.True(ApprovalLinePlan.OrderOk(new[] { 0 }));         // 담당자만
            Assert.False(ApprovalLinePlan.OrderOk(new[] { 1 }));        // 담당자 위에 다른 사람
            Assert.False(ApprovalLinePlan.OrderOk(new[] { -1, 0 }));    // 결재선에 없음
        }

        [Fact]
        public void 결재선_표에서_진행_줄의_처리방법과_처리자를_읽는다()
        {
            var rows = new System.Collections.Generic.List<System.Collections.Generic.List<string>>
            {
                new System.Collections.Generic.List<string> { "순번", "처리방법", "직위(직급)", "처리자", "처리상태", "처리일시", "의견" },
                new System.Collections.Generic.List<string> { "2", "업무관리자", "교감", "김하늘(demo****)", "진행", "", "" },
                new System.Collections.Generic.List<string> { "1", "접수", "주무관", "이바다(demo****)", "완료", "2026-12-07 08:59", "" },
            };
            var s = GongmunHelper.Automation.Reading.DocCardReader.FindCurrentStep(rows);
            Assert.NotNull(s);
            Assert.Equal("업무관리자", s.Method);
            Assert.Equal("김하늘", s.Name);

            // 머리글이 없어도(몸통만 읽힘) '진행' 줄의 업무역할·처리자를 찾는다
            var body = rows.GetRange(1, rows.Count - 1);
            var b = GongmunHelper.Automation.Reading.DocCardReader.FindCurrentStep(body);
            Assert.NotNull(b);
            Assert.Equal("업무관리자", b.Method);
            Assert.Equal("김하늘", b.Name);

            rows[1][4] = "완료";   // 진행 줄이 없으면 모름
            Assert.Null(GongmunHelper.Automation.Reading.DocCardReader.FindCurrentStep(rows));
        }

        [Fact]
        public void 결재선으로_기안_문서_알아보기()
        {
            var head = new System.Collections.Generic.List<string> { "순번", "처리방법", "직위(직급)", "처리자", "처리상태", "처리일시", "의견" };
            // 받은 공문: 첫 줄이 '접수' → 기안 문서 아님
            var recv = new System.Collections.Generic.List<System.Collections.Generic.List<string>>
            {
                head,
                new System.Collections.Generic.List<string> { "2", "업무담당자", "교감", "김하늘(demo****)", "진행", "", "" },
                new System.Collections.Generic.List<string> { "1", "접수", "주무관", "이바다(demo****)", "완료", "2026-12-09 08:59", "" },
            };
            var m1 = GongmunHelper.Automation.Reading.DocCardReader.LineMethods(recv);
            Assert.Equal(new[] { "업무담당자", "접수" }, m1);
            Assert.False(GongmunHelper.Automation.Reading.DocCardReader.IsDrafted(m1, "기안", "접수"));
            // 기안 문서: '기안' 줄이 있고 '접수' 줄이 없음
            var draft = new System.Collections.Generic.List<System.Collections.Generic.List<string>>
            {
                head,
                new System.Collections.Generic.List<string> { "2", "결재", "교감", "김하늘(demo****)", "진행", "", "" },
                new System.Collections.Generic.List<string> { "1", "기안", "교사", "박구름(demo****)", "완료", "2026-12-09 09:10", "" },
            };
            Assert.True(GongmunHelper.Automation.Reading.DocCardReader.IsDrafted(GongmunHelper.Automation.Reading.DocCardReader.LineMethods(draft), "기안", "접수"));
            // 머리글을 못 읽으면 모름 → 기안 문서로 보지 않는다 (평소처럼 추천)
            Assert.False(GongmunHelper.Automation.Reading.DocCardReader.IsDrafted(GongmunHelper.Automation.Reading.DocCardReader.LineMethods(draft.GetRange(1, 2)), "기안", "접수"));
        }

        [Fact]
        public void 내려받은_첨부_파일_이름_맞추기()
        {
            const string want = "[서식 17] 현원 증감 현황 및 해당자 명단.xlsx";
            Assert.True(GongmunHelper.Automation.Reading.AttachmentOpener.SameFile("[서식 17] 현원 증감 현황 및 해당자 명단.xlsx", want));
            Assert.True(GongmunHelper.Automation.Reading.AttachmentOpener.SameFile("[서식_17]_현원_증감_현황_및_해당자_명단.xlsx", want));
            Assert.True(GongmunHelper.Automation.Reading.AttachmentOpener.SameFile("[서식 17] 현원 증감 현황 및 해당자 명단 (1).xlsx", want));
            Assert.False(GongmunHelper.Automation.Reading.AttachmentOpener.SameFile("[서식 18] 현원증감현황 해당자 인적사항.xlsx", want));
            Assert.False(GongmunHelper.Automation.Reading.AttachmentOpener.SameFile("[서식 17] 현원 증감 현황 및 해당자 명단.hwpx", want));
        }

        [Fact]
        public void 담당자가_마지막이_아니면_오류()
        {
            var plan = new ApprovalLinePlan();
            plan.People.Add(P("b2", LineRole.Handler));
            plan.People.Add(P("a1", LineRole.Manager));
            Assert.NotNull(plan.Validate());
        }

        [Fact]
        public void 담당자_두명_중복_ID_따옴표는_오류()
        {
            var two = new ApprovalLinePlan();
            two.People.Add(P("a", LineRole.Handler));
            two.People.Add(P("b", LineRole.Handler));
            Assert.NotNull(two.Validate());

            var dup = new ApprovalLinePlan();
            dup.People.Add(P("a", LineRole.Manager));
            dup.People.Add(P("A", LineRole.Handler));
            Assert.NotNull(dup.Validate());

            var quote = new ApprovalLinePlan();
            quote.People.Add(P("a'); x('", LineRole.Handler));
            Assert.NotNull(quote.Validate());
        }

        [Fact]
        public void 이름은_괄호_앞()
        {
            Assert.Equal("김부장", new LinePerson { ExpectedTitle = "김부장(교사)" }.Name);
            Assert.Equal("이바다", new LinePerson { SearchName = "이바다", ExpectedTitle = "김부장(교사)" }.Name);
        }

        private static LinePerson N(string name, LineRole role) => new LinePerson { SearchName = name, Role = role };

        [Fact]
        public void 사용자ID가_없으면_이름으로_지정할_수_있다()
        {
            var plan = new ApprovalLinePlan();
            plan.People.Add(P("head1", LineRole.Manager));
            plan.People.Add(N("이바다", LineRole.Handler));
            Assert.Null(plan.Validate());

            var none = new ApprovalLinePlan();
            none.People.Add(new LinePerson { Role = LineRole.Handler });
            Assert.NotNull(none.Validate());                      // ID도 이름도 없음

            var same = new ApprovalLinePlan();
            same.People.Add(N("이바다", LineRole.Manager));
            same.People.Add(N("이바다", LineRole.Handler));
            Assert.NotNull(same.Validate());                      // 이름만으로는 두 사람을 가릴 수 없음

            var mixed = new ApprovalLinePlan();
            mixed.People.Add(new LinePerson { UserId = "lee1", SearchName = "이바다", Role = LineRole.Manager });
            mixed.People.Add(N("이바다", LineRole.Handler));
            Assert.NotNull(mixed.Validate());
        }

        [Fact]
        public void 에듀파인_이름_검색_결과에서_한_명만_고른다()
        {
            var one = new[] { ("lee1", "이바다(교사)"), ("lee2", "이바다솔(교사)"), ("kim1", "김하늘(부장)") };
            Assert.Equal("lee1", ApprovalLinePlan.PickByName(one, "이바다", out int c1));
            Assert.Equal(1, c1);

            // 겸직으로 같은 ID가 두 번 나오면 한 명
            var dupId = new[] { ("lee1", "이바다(교사)"), ("lee1", "이바다(부장)") };
            Assert.Equal("lee1", ApprovalLinePlan.PickByName(dupId, "이 바다", out int c2));
            Assert.Equal(1, c2);

            // 동명이인: 누구인지 모르니 고르지 않음
            var two = new[] { ("lee1", "이바다(교사)"), ("lee9", "이바다(주무관)") };
            Assert.Null(ApprovalLinePlan.PickByName(two, "이바다", out int c3));
            Assert.Equal(2, c3);

            Assert.Null(ApprovalLinePlan.PickByName(one, "박들판", out int c4));
            Assert.Equal(0, c4);
        }
    }

    public class JsAndWaitTests
    {
        [Fact]
        public void JS_문자열_이스케이프()
        {
            Assert.Equal("'a\\'b\\\\c\\n\\x3C/script>'", IePage.Js("a'b\\c\n</script>"));
            Assert.Equal("null", IePage.Js(null));
        }

        [Fact]
        public void 조건이_참이면_바로_끝남()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Assert.True(Waiter.Until(() => true, 5000, 50));
            Assert.True(sw.ElapsedMilliseconds < 1000);
        }

        [Fact]
        public void 시간초과면_false()
        {
            Assert.False(Waiter.Until(() => false, 150, 20));
        }

        [Fact]
        public void 조건의_예외는_아직아님으로_보고_StopException은_전파()
        {
            int n = 0;
            Assert.True(Waiter.Until(() => { if (++n < 3) throw new InvalidOperationException(); return true; }, 2000, 10));
            Assert.Throws<StopException>(() =>
                Waiter.Until(() => false, 2000, 10, () => throw new StopException(StopCode.WindowClosed, "x")));
        }

        [Fact]
        public void 단계실행기_사전조건_실패시_실행하지_않음()
        {
            bool acted = false;
            var runner = new StepRunner(10, null);
            var ex = Assert.Throws<StopException>(() => runner.Run(new[]
            {
                new Step { Code = "t.pre", Pre = () => false, Act = () => acted = true }
            }));
            Assert.False(acted);
            Assert.Equal(StopCode.PreconditionFailed, ex.Code);
            Assert.Equal("t.pre", ex.StepCode);
        }

        [Fact]
        public void 단계실행기_검증실패면_멈추고_다음단계_안함()
        {
            bool second = false;
            var runner = new StepRunner(10, null);
            var ex = Assert.Throws<StopException>(() => runner.Run(new[]
            {
                new Step { Code = "t.a", Act = () => { }, Verify = () => false, TimeoutMs = 100 },
                new Step { Code = "t.b", Act = () => second = true },
            }));
            Assert.Equal(StopCode.VerifyTimeout, ex.Code);
            Assert.False(second);
        }
    }

    public class TaskCardTests
    {
        private static Selectors Load() =>
            Selectors.Load(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "selectors.json"));

        [Fact]
        public void 과제카드_창_설정을_읽고_스크립트는_금지_목록에_걸리지_않는다()
        {
            var s = Load();
            var tc = s.TaskCard;
            Assert.NotNull(tc);
            Assert.Equal("taskChoiseTaskNexacroRP.do", tc.UrlContains);
            Assert.Equal("referTaskTableView", s.DocCard.Id("taskCardInfo"));
            Assert.Equal("aChooseTkcrd", s.DocCard.Id("chooseTaskCard"));
            foreach (var js in new[] { TaskCardScript.ReadAll(tc), TaskCardScript.Select(tc, 3, "TK'1"), TaskCardScript.State(tc), TaskCardScript.Confirm(tc) })
                Assert.False(s.IsForbiddenScript(js));
            // 카드 ID는 따옴표를 풀어 문자열로만 들어간다
            Assert.Contains(@"'TK\'1'", TaskCardScript.Select(tc, 3, "TK'1"));
        }

        [Fact]
        public void 공개여부_칸_틀과_문서처리는_허용된다()
        {
            var s = Load();
            Assert.Equal("othbcAtview6", s.DocCard.TemplateN("limitBasis", 6));
            Assert.Equal("othbcLmtt3", s.DocCard.TemplateN("disclosureEdit", 3));
            Assert.Equal("비공개", s.DocCard.OptionOr("pubtype_not", "?"));
            Assert.False(s.IsForbiddenElement(s.DocCard.Id("processDoc")));
            Assert.True(s.IsForbiddenElement("sanctndoc"));
        }

        [Fact]
        public void 넥사크로_이름에_이상한_글자가_있으면_기능을_끈다()
        {
            var json = File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "selectors.json"))
                .Replace("\"selectFn\": \"fnSelectUnitTkcrd\"", "\"selectFn\": \"alert(1)\"");
            Assert.Null(Selectors.Parse(json).TaskCard);
        }

        [Fact]
        public void 관리과제카드와_활동계획을_다_읽어야_끝난다()
        {
            var tc = Load().TaskCard;
            Assert.False(TaskCardScript.LoadsDone(tc, "", "", out var e0));
            Assert.Null(e0);
            Assert.False(TaskCardScript.LoadsDone(tc, "selectTaskChoiseMngtkCardAjax:0;", "", out _));
            Assert.True(TaskCardScript.LoadsDone(tc, "selectTaskChoiseMngtkCardAjax:0;selectTaskChoiseTkcrdActPlanAjax:0;", "", out _));
            Assert.True(TaskCardScript.LoadsDone(tc, "", "Y", out _));   // 팝업 구분 Y면 서버를 부르지 않음
            Assert.False(TaskCardScript.LoadsDone(tc, "selectTaskChoiseMngtkCardAjax:-1;", "", out var err));
            Assert.Equal("selectTaskChoiseMngtkCardAjax", err);
        }

        [Fact]
        public void 목록_JSON과_카드_이름()
        {
            var rows = TaskCardScript.ParseRows("{\"n\":2,\"rows\":[[0,\"A1\",\"[수석교사제운영지원]  수석교사제운영지원\",\"10년\",0],[1,\"A2\",\"부서일반사무지원\",\"3년\",1]]}");
            Assert.Equal(2, rows.Count);
            Assert.Equal("[수석교사제운영지원] 수석교사제운영지원", rows[0].Name);
            Assert.True(rows[1].Checked);
            Assert.Empty(TaskCardScript.ParseRows("!NODS"));
            Assert.Equal("수석교사제운영지원", TaskCardScript.CoreName("[수석교사제운영지원] 수석교사제운영지원"));
            Assert.Equal("부서일반사무지원", TaskCardScript.CoreName("부서일반사무지원"));
        }
    }
}
