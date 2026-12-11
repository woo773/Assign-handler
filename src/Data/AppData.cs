using System;
using System.Collections.Generic;
using System.Linq;

namespace GongmunHelper.Data
{
    /// <summary>담당자 명단·배부 기록·설정을 한곳에서 읽고 쓴다. 모두 DPAPI로 암호화된다.</summary>
    public sealed class AppData
    {
        private readonly SecureStore _store;
        private readonly object _gate = new object();

        public List<StaffMember> Staff { get; private set; }
        public List<HistoryRecord> History { get; private set; }
        public AppSettings Settings { get; private set; }
        /// <summary>과제카드 편철 기록</summary>
        public List<TaskCardRecord> TaskCards { get; private set; }

        private const int MaxTaskCardRecords = 5000;

        public AppData(SecureStore store)
        {
            _store = store;
            Settings = (_store.Load("settings", () => new AppSettings()) ?? new AppSettings()).Normalized();
            Staff = _store.Load("staff", () => new List<StaffMember>()) ?? new List<StaffMember>();
            History = Data.History.Prune(_store.Load("history", () => new List<HistoryRecord>()) ?? new List<HistoryRecord>(),
                Settings.HistoryDays, DateTime.UtcNow);
            TaskCards = PruneTaskCards(_store.Load("tkcrd", () => new List<TaskCardRecord>()) ?? new List<TaskCardRecord>());
            // 과제카드·공람그룹 목록은 재실행해도 그대로 쓴다. 설정의 [새로 불러오기]를 누르면 다음 업무 때 새로 읽는다 (2026-12-11 사용자 지시)
        }

        /// <summary>저장해 둔 과제카드 목록을 지운다 (다음 공문에서 과제카드 창을 열어 새로 읽음). 역할·본인·기관이 바뀌었을 때.</summary>
        public void ClearTaskCardList()
        {
            lock (_gate) _store.Delete("tkcards");
        }

        /// <summary>저장해 둔 공람그룹 목록을 지운다. 역할·본인·기관이 바뀌었을 때.</summary>
        public void ClearViewerGroups()
        {
            lock (_gate) _store.Delete("vgroups");
        }

        /// <summary>저장해 둔 공람그룹 목록 (없으면 null)</summary>
        public ViewerGroupList LoadViewerGroups()
        {
            lock (_gate)
            {
                var l = _store.Load<ViewerGroupList>("vgroups", () => null);
                return l != null && l.Groups != null && l.Groups.Count > 0 ? l : null;
            }
        }

        /// <summary>공람지정 창에서 읽은 공람그룹 목록을 저장하고 '새로 불러오기' 표시를 끈다 (빈 목록은 저장하지 않음)</summary>
        public ViewerGroupList SaveViewerGroups(IEnumerable<SavedViewerGroup> groups)
        {
            var list = (groups ?? Enumerable.Empty<SavedViewerGroup>())
                .Where(g => g != null && !string.IsNullOrWhiteSpace(g.Id) && !string.IsNullOrWhiteSpace(g.Name))
                .Take(500)
                .Select(g => new SavedViewerGroup { Id = g.Id.Trim(), Name = g.Name.Length > 200 ? g.Name.Substring(0, 200) : g.Name, Tree = g.Tree ?? "" })
                .ToList();
            if (list.Count == 0) return null;
            var l = new ViewerGroupList { At = DateTime.UtcNow.ToString("o"), Groups = list };
            lock (_gate)
            {
                _store.Save("vgroups", l);
                var f = LoadFlagsLocked();
                f.ViewerGroups = false;
                _store.Save("listflags", f);
            }
            return l;
        }

        /// <summary>다음 업무 때 새로 읽을 목록 표시</summary>
        public ListRefreshFlags RefreshFlags
        {
            get { lock (_gate) return LoadFlagsLocked(); }
        }

        /// <summary>설정의 [새로 불러오기]: 두 목록 모두 다음 업무 때 새로 읽게 표시 (지금 목록은 새로 읽기 전까지 그대로 씀)</summary>
        public void MarkListsForRefresh()
        {
            lock (_gate) _store.Save("listflags", new ListRefreshFlags { TaskCards = true, ViewerGroups = true });
        }

        private ListRefreshFlags LoadFlagsLocked() =>
            _store.Load<ListRefreshFlags>("listflags", () => null) ?? new ListRefreshFlags();

        // ── 인증서 암호 (공문을 열 때 묻는 창에 자동 입력). 따로 DPAPI 파일에 두고, 화면(UI)으로는 보내지 않는다 ──

        internal sealed class CertSecret
        {
            [Newtonsoft.Json.JsonProperty("p")] public string Password { get; set; }
            /// <summary>한 번 거절되면(틀린 암호로 보임) 다시 저장할 때까지 자동 입력을 멈춘다</summary>
            [Newtonsoft.Json.JsonProperty("paused")] public bool Paused { get; set; }
        }

        /// <summary>저장된 암호가 있는가, 멈춤 상태인가 (UI 표시용. 암호 자체는 돌려주지 않음)</summary>
        public (bool saved, bool paused) CertState()
        {
            lock (_gate)
            {
                var s = _store.Load<CertSecret>("cert", () => null);
                return (s != null && !string.IsNullOrEmpty(s.Password), s != null && s.Paused);
            }
        }

        /// <summary>자동 입력에 쓸 암호. 없거나 멈춤이면 null.</summary>
        public string CertPasswordForUse()
        {
            lock (_gate)
            {
                var s = _store.Load<CertSecret>("cert", () => null);
                return s == null || s.Paused || string.IsNullOrEmpty(s.Password) ? null : s.Password;
            }
        }

        public void SaveCertPassword(string password)
        {
            lock (_gate)
            {
                if (string.IsNullOrEmpty(password)) { _store.Delete("cert"); return; }
                if (password.Length > 100) throw new ArgumentException("too_long");
                _store.Save("cert", new CertSecret { Password = password, Paused = false });
            }
        }

        public void PauseCertPassword()
        {
            lock (_gate)
            {
                var s = _store.Load<CertSecret>("cert", () => null);
                if (s == null) return;
                s.Paused = true;
                _store.Save("cert", s);
            }
        }

        /// <summary>과제카드 편철 기록 하나 더하기 (보존기간은 배부 기록과 같다)</summary>
        public void AddTaskCard(TaskCardRecord r)
        {
            if (r == null || string.IsNullOrWhiteSpace(r.CardId) || string.IsNullOrWhiteSpace(r.Name)) return;
            lock (_gate)
            {
                if (string.IsNullOrEmpty(r.At)) r.At = DateTime.UtcNow.ToString("o");
                r.Words = (r.Words ?? new List<string>()).Where(w => !string.IsNullOrWhiteSpace(w)).Take(30).ToList();
                r.Dept = (r.Dept ?? "").Length > 100 ? r.Dept.Substring(0, 100) : (r.Dept ?? "");
                r.Name = r.Name.Length > 200 ? r.Name.Substring(0, 200) : r.Name;
                TaskCards = PruneTaskCards(new List<TaskCardRecord>(TaskCards) { r });
                _store.Save("tkcrd", TaskCards);
            }
        }

        private List<TaskCardRecord> PruneTaskCards(IEnumerable<TaskCardRecord> list)
        {
            var limit = DateTime.UtcNow.AddDays(-Settings.HistoryDays);
            var kept = list.Where(h => h != null && (!DateTime.TryParse(h.At, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var t) || t.ToUniversalTime() >= limit)).ToList();
            if (kept.Count > MaxTaskCardRecords) kept = kept.Skip(kept.Count - MaxTaskCardRecords).ToList();
            return kept;
        }

        public void SaveStaff(List<StaffMember> staff)
        {
            lock (_gate)
            {
                // 사용자ID는 업무분장표에 없는 경우가 많아 비어 있어도 저장한다 (지정할 때 필요)
                Staff = (staff ?? new List<StaffMember>())
                    .Where(s => s != null && !string.IsNullOrWhiteSpace(s.Name))
                    .Select(s => { s.UserId = (s.UserId ?? "").Trim(); s.Name = s.Name.Trim(); return s; })
                    .GroupBy(s => s.UserId.Length > 0 ? "id:" + s.UserId.ToLowerInvariant() : "nm:" + s.Name + "|" + s.Dept)
                    .Select(g => g.First())
                    .ToList();
                _store.Save("staff", Staff);
            }
        }

        /// <summary>명단에서 사람을 가리키는 열쇠. UI의 staffKey와 같아야 한다 (ID가 있으면 ID, 없으면 '~이름|부서').</summary>
        public static string KeyOf(StaffMember s) =>
            !string.IsNullOrEmpty(s.UserId) ? s.UserId : "~" + s.Name + "|" + s.Dept;

        /// <summary>
        /// 결재선 지정 중 이름 검색으로 알아낸 사용자ID를 명단에 넣는다 (열쇠 → ID).
        /// 사람의 열쇠가 '~이름|부서'에서 ID로 바뀌므로 부장 연결·배부 기록·'나' 설정도 함께 옮긴다.
        /// 이미 ID가 있는 사람이나, 같은 ID를 다른 사람이 쓰고 있으면 건드리지 않는다.
        /// 돌려주는 값: 실제로 바꾼 (옛 열쇠 → 새 열쇠).
        /// </summary>
        public Dictionary<string, string> LearnUserIds(IDictionary<string, string> learned)
        {
            var moved = new Dictionary<string, string>(StringComparer.Ordinal);
            if (learned == null || learned.Count == 0) return moved;
            lock (_gate)
            {
                foreach (var kv in learned)
                {
                    string id = (kv.Value ?? "").Trim();
                    if (string.IsNullOrEmpty(kv.Key) || id.Length == 0) continue;
                    if (Staff.Any(s => string.Equals(s.UserId, id, StringComparison.OrdinalIgnoreCase))) continue;
                    var person = Staff.FirstOrDefault(s => string.IsNullOrEmpty(s.UserId) && KeyOf(s) == kv.Key);
                    if (person == null) continue;
                    person.UserId = id;
                    moved[kv.Key] = id;
                }
                if (moved.Count == 0) return moved;

                foreach (var s in Staff)
                    if (!string.IsNullOrEmpty(s.HeadId) && moved.TryGetValue(s.HeadId, out var nk)) s.HeadId = nk;
                foreach (var h in History)
                    if (!string.IsNullOrEmpty(h.HandlerId) && moved.TryGetValue(h.HandlerId, out var nk)) h.HandlerId = nk;
                _store.Save("staff", Staff);
                _store.Save("history", History);
                if (!string.IsNullOrEmpty(Settings.Me) && moved.TryGetValue(Settings.Me, out var me))
                {
                    Settings.Me = me;
                    _store.Save("settings", Settings);
                }
            }
            return moved;
        }

        public void SaveSettings(AppSettings s)
        {
            lock (_gate)
            {
                Settings = (s ?? new AppSettings()).Normalized();
                _store.Save("settings", Settings);
                History = Data.History.Prune(History, Settings.HistoryDays, DateTime.UtcNow);
                _store.Save("history", History);
            }
        }

        public void AddHistory(HistoryRecord r)
        {
            if (r == null || string.IsNullOrEmpty(r.HandlerId)) return;
            lock (_gate)
            {
                if (string.IsNullOrEmpty(r.At)) r.At = DateTime.UtcNow.ToString("o");
                r.Words = (r.Words ?? new List<string>()).Where(w => !string.IsNullOrWhiteSpace(w)).Take(30).ToList();
                var list = new List<HistoryRecord>(History) { r };
                History = Data.History.Prune(list, Settings.HistoryDays, DateTime.UtcNow);
                _store.Save("history", History);
            }
        }

        /// <summary>
        /// 문서등록대장에서 만든 기록을 넣는다. 예전에 대장에서 넣은 기록은 지우고 새것으로 바꾼다
        /// (같은 대장을 다시 불러와도 겹치지 않게). 이 프로그램으로 배부한 기록은 그대로 둔다.
        /// </summary>
        public int ImportRegisterHistory(List<HistoryRecord> records)
        {
            lock (_gate)
            {
                var clean = (records ?? new List<HistoryRecord>())
                    .Where(r => r != null && !string.IsNullOrEmpty(r.HandlerId))
                    .Select(r =>
                    {
                        r.Src = Data.History.RegisterSource;
                        r.Corrected = false;
                        r.Dept = (r.Dept ?? "").Length > 100 ? r.Dept.Substring(0, 100) : (r.Dept ?? "");
                        r.Words = (r.Words ?? new List<string>()).Where(w => !string.IsNullOrWhiteSpace(w)).Take(30).ToList();
                        if (string.IsNullOrEmpty(r.At)) r.At = DateTime.UtcNow.ToString("o");
                        return r;
                    })
                    .ToList();
                var list = History.Where(h => h.Src != Data.History.RegisterSource).Concat(clean)
                    .OrderBy(h => h.At, StringComparer.Ordinal)
                    .ToList();
                History = Data.History.Prune(list, Settings.HistoryDays, DateTime.UtcNow);
                _store.Save("history", History);
                return History.Count(h => h.Src == Data.History.RegisterSource);
            }
        }

        /// <summary>저장해 둔 과제카드 목록 (없으면 null)</summary>
        public TaskCardList LoadTaskCardList()
        {
            lock (_gate)
            {
                var l = _store.Load<TaskCardList>("tkcards", () => null);
                return l != null && l.Cards != null && l.Cards.Count > 0 ? l : null;
            }
        }

        /// <summary>과제카드 창에서 읽은 목록을 저장 (빈 목록은 저장하지 않음)</summary>
        public TaskCardList SaveTaskCardList(IEnumerable<SavedTaskCard> cards)
        {
            var list = (cards ?? Enumerable.Empty<SavedTaskCard>())
                .Where(c => c != null && !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.Name))
                .Take(3000)
                .Select(c => new SavedTaskCard { Id = c.Id.Trim(), Name = c.Name.Length > 200 ? c.Name.Substring(0, 200) : c.Name, Period = c.Period ?? "" })
                .ToList();
            if (list.Count == 0) return null;
            var l = new TaskCardList { At = DateTime.UtcNow.ToString("o"), Cards = list };
            lock (_gate)
            {
                _store.Save("tkcards", l);
                var f = LoadFlagsLocked();
                f.TaskCards = false;
                _store.Save("listflags", f);
            }
            return l;
        }

        public void ClearHistory()
        {
            lock (_gate)
            {
                History = new List<HistoryRecord>();
                _store.Delete("history");
                TaskCards = new List<TaskCardRecord>();
                _store.Delete("tkcrd");
            }
        }
    }
}
