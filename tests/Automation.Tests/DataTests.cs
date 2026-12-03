using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using GongmunHelper.Data;
using Xunit;

namespace GongmunHelper.Automation.Tests
{
    public class SecureStoreTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "gh-test-" + Guid.NewGuid().ToString("N"));

        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        [Fact]
        public void 저장한_내용을_다시_읽는다()
        {
            var s = new SecureStore(_dir);
            s.Save("staff", new List<StaffMember> { new StaffMember { UserId = "abc01", Name = "홍길동" } });
            var back = s.Load("staff", () => new List<StaffMember>());
            Assert.Equal("홍길동", back.Single().Name);
        }

        [Fact]
        public void 파일은_평문이_아니다()
        {
            var s = new SecureStore(_dir);
            s.Save("staff", new List<StaffMember> { new StaffMember { UserId = "secret-id-123", Name = "홍길동" } });
            string raw = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(_dir, "staff.dat")));
            Assert.DoesNotContain("secret-id-123", raw);
            Assert.DoesNotContain("홍길동", raw);
        }

        [Fact]
        public void 손상되면_백업에서_읽는다()
        {
            var s = new SecureStore(_dir);
            s.Save("x", new AppSettings { HistoryDays = 100 });
            s.Save("x", new AppSettings { HistoryDays = 200 });   // 이전 것은 .bak
            File.WriteAllBytes(Path.Combine(_dir, "x.dat"), new byte[] { 1, 2, 3, 4, 5 });
            Assert.Equal(100, s.Load("x", () => new AppSettings()).HistoryDays);
        }

        [Fact]
        public void 없으면_기본값()
        {
            Assert.Equal(365, new SecureStore(_dir).Load("none", () => new AppSettings()).HistoryDays);
        }

        [Fact]
        public void 이상한_이름은_거부()
        {
            Assert.Throws<ArgumentException>(() => new SecureStore(_dir).Save("..\\evil", 1));
        }

        [Fact]
        public void 명단_저장시_빈줄과_중복ID를_정리()
        {
            var d = new AppData(new SecureStore(_dir));
            d.SaveStaff(new List<StaffMember>
            {
                new StaffMember { UserId = " a1 ", Name = "가" },
                new StaffMember { UserId = "A1", Name = "나" },
                new StaffMember { UserId = "", Name = "다" },
                new StaffMember { UserId = "", Name = " " },
            });
            Assert.Equal(new[] { "a1", "" }, d.Staff.Select(s => s.UserId));   // ID 없는 사람도 남김, 빈 이름은 버림
            Assert.Equal(2, new AppData(new SecureStore(_dir)).Staff.Count);
        }

        [Fact]
        public void 보존기간이_지난_기록은_지운다()
        {
            var now = new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc);
            var list = new List<HistoryRecord>
            {
                new HistoryRecord { HandlerId = "old", At = "2025-01-01T00:00:00Z" },
                new HistoryRecord { HandlerId = "new", At = "2026-11-01T00:00:00Z" },
            };
            Assert.Equal(new[] { "new" }, History.Prune(list, 365, now).Select(h => h.HandlerId));
        }

        [Fact]
        public void 설정값은_범위안으로()
        {
            var n = new AppSettings { ConfidentRatio = 99, HistoryDays = 1 }.Normalized();
            Assert.Equal(1.6, n.ConfidentRatio);
            Assert.Equal(30, n.HistoryDays);
        }

        [Fact]
        public void 역할은_정해진_값만()
        {
            Assert.Equal("clerk", new AppSettings { Role = "clerk" }.Normalized().Role);
            Assert.Equal("", new AppSettings { Role = "admin" }.Normalized().Role);
            Assert.Equal("", new AppSettings().Normalized().Role);
        }

        [Fact]
        public void 이름으로_찾은_사용자ID를_저장하고_열쇠를_옮긴다()
        {
            var d = new AppData(new SecureStore(_dir));
            d.SaveStaff(new List<StaffMember>
            {
                new StaffMember { Name = "김부장", Dept = "교무부", IsHead = true },
                new StaffMember { Name = "이바다", Dept = "교무부", HeadId = "~김부장|교무부" },
                new StaffMember { Name = "박들판", Dept = "연구부", UserId = "park1" },
            });
            d.SaveSettings(new AppSettings { Role = "head", Me = "~김부장|교무부" });
            d.AddHistory(new HistoryRecord { HandlerId = "~이바다|교무부", At = DateTime.UtcNow.ToString("o") });

            var moved = d.LearnUserIds(new Dictionary<string, string>
            {
                ["~김부장|교무부"] = "kimbj",
                ["~이바다|교무부"] = "park1",       // 이미 다른 사람이 쓰는 ID는 넣지 않음
            });
            Assert.Equal(new[] { "~김부장|교무부" }, moved.Keys);

            var again = new AppData(new SecureStore(_dir));   // 저장까지 됐는지
            Assert.Equal("kimbj", again.Staff.Single(s => s.Name == "김부장").UserId);
            Assert.Equal("", again.Staff.Single(s => s.Name == "이바다").UserId);
            Assert.Equal("kimbj", again.Staff.Single(s => s.Name == "이바다").HeadId);   // 부장 연결도 새 열쇠로
            Assert.Equal("kimbj", again.Settings.Me);
            Assert.Equal("~이바다|교무부", again.History.Single().HandlerId);
        }

        [Fact]
        public void 대장_기록은_다시_불러오면_바꾸고_직접_배부한_기록은_남긴다()
        {
            var d = new AppData(new SecureStore(_dir));
            string now = DateTime.UtcNow.ToString("o");
            d.AddHistory(new HistoryRecord { HandlerId = "mine", At = now });
            d.ImportRegisterHistory(new List<HistoryRecord>
            {
                new HistoryRecord { HandlerId = "a", At = now, Words = new List<string> { "늘봄" } },
                new HistoryRecord { HandlerId = "b", At = now },
            });
            Assert.Equal(3, d.History.Count);
            int n = d.ImportRegisterHistory(new List<HistoryRecord> { new HistoryRecord { HandlerId = "c", At = now } });
            Assert.Equal(1, n);
            Assert.Equal(new[] { "c", "mine" }, d.History.Select(h => h.HandlerId).OrderBy(x => x));
            Assert.Equal("register", d.History.Single(h => h.HandlerId == "c").Src);
            Assert.Null(d.History.Single(h => h.HandlerId == "mine").Src);
        }
    }
}
