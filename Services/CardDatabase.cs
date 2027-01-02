using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// cards.cdb (SQLite) 읽기 — 여러 DB 를 동시에 참조한다.
    /// EDOPro 표준 스키마: texts(id, name, desc), datas(id, ot, alias, setcode, type, atk, def, level, race, attribute, category)
    /// </summary>
    public sealed class CardDatabase : IDisposable
    {
        /// <summary>2026-12-22 (P2-4): 연결별 스키마 capability 캐시.</summary>
        private sealed class ConnEntry
        {
            public SqliteConnection Conn { get; }
            public string Path { get; }
            /// <summary>존재하는 texts.strN 컬럼의 효과 인덱스(0 = str1). 구형 cdb 는 비어 있거나 일부만 있다.</summary>
            public List<int> StrColumns { get; } = new List<int>();
            public bool HasDatas { get; set; }

            public ConnEntry(SqliteConnection conn, string path)
            {
                Conn = conn;
                Path = path;
            }
        }

        private readonly List<ConnEntry> _conns = new();
        private readonly Dictionary<int, string> _nameCache = new();

        /// <summary>B-12: 카드 ID → 같은 이름 ID 목록 (지연 생성 · cdb 재로드 시 무효화)</summary>
        private Dictionary<int, IReadOnlyList<int>>? _aliasIndex;

        public IReadOnlyList<string> Paths => _paths;
        private readonly List<string> _paths = new();

        /// <summary>R16 보정: 우선순위 순으로 여는 cdb 연결 상한(성능·메모리 보호). 후보가 이보다 많으면 상위 것만 연다.
        /// UI 상단바/런타임 탭은 '로드 수 / 후보 수'를 함께 표시해 후보 목록과 혼동하지 않게 한다.</summary>
        public const int MaxConnections = 64;

        public bool IsOpen => _conns.Count > 0;

        public static CardDatabase Instance { get; } = new CardDatabase();

        /// <summary>여러 cdb 를 우선순위 순으로 연다. 성공한 것만 유지(최대 MaxConnections 개).</summary>
        public bool OpenMany(IEnumerable<string> paths)
        {
            Close();
            foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (_conns.Count >= MaxConnections) break;
                try
                {
                    if (!File.Exists(path)) continue;
                    var cs = new SqliteConnectionStringBuilder
                    {
                        DataSource = path,
                        Mode = SqliteOpenMode.ReadOnly,
                        Cache = SqliteCacheMode.Shared
                    }.ToString();
                    var conn = new SqliteConnection(cs);
                    conn.Open();
                    // 스키마 확인
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='texts' LIMIT 1";
                        if (cmd.ExecuteScalar() == null) { conn.Dispose(); continue; }
                    }
                    var entry = new ConnEntry(conn, path);
                    DetectCapabilities(entry);
                    _conns.Add(entry);
                    _paths.Add(path);
                }
                catch { /* 다음 후보 */ }
            }
            return _conns.Count > 0;
        }

        /// <summary>연결의 texts 컬럼(str1..str16)·datas 테이블 존재 여부를 한 번만 조사해 캐시한다.</summary>
        private static void DetectCapabilities(ConnEntry entry)
        {
            try
            {
                var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = entry.Conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA table_info(texts)";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) cols.Add(Convert.ToString(r.GetValue(1)) ?? "");
                }
                for (var i = 1; i <= 16; i++)
                    if (cols.Contains("str" + i)) entry.StrColumns.Add(i - 1);

                using (var cmd = entry.Conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='datas' LIMIT 1";
                    entry.HasDatas = cmd.ExecuteScalar() != null;
                }
            }
            catch { /* capability 조회 실패 시 기본(구형) 가정 */ }
        }

        public void Close()
        {
            foreach (var e in _conns) { try { e.Conn.Dispose(); } catch { } }
            _conns.Clear();
            _paths.Clear();
            _nameCache.Clear();
            _aliasIndex = null;
            _autoImmunity = null;
        }

        public void Dispose() => Close();

        /// <summary>같은 카드 ID 의 **모든 cdb 이름**(한국어·영문 등). 이미지 검색 폴백에 쓴다(2026-11-08).</summary>
        public IReadOnlyList<string> NamesOf(int id)
        {
            var list = new List<string>();
            if (id <= 0) return list;
            foreach (var entry in _conns)
            {
                try
                {
                    using var cmd = entry.Conn.CreateCommand();
                    cmd.CommandText = "SELECT name FROM texts WHERE id=$id LIMIT 1";
                    cmd.Parameters.AddWithValue("$id", id);
                    var o = cmd.ExecuteScalar();
                    if (o == null || o == DBNull.Value) continue;
                    string n = Convert.ToString(o) ?? "";
                    if (n.Length > 0 && !list.Contains(n)) list.Add(n);
                }
                catch { }
            }
            return list;
        }

        public string NameOf(int id)
        {
            if (id <= 0) return "";
            if (_nameCache.TryGetValue(id, out var cached)) return cached;

            string name = "";
            foreach (var entry in _conns)
            {
                try
                {
                    using var cmd = entry.Conn.CreateCommand();
                    cmd.CommandText = "SELECT name FROM texts WHERE id=$id LIMIT 1";
                    cmd.Parameters.AddWithValue("$id", id);
                    var o = cmd.ExecuteScalar();
                    if (o != null && o != DBNull.Value)
                    {
                        name = Convert.ToString(o) ?? "";
                        if (name.Length > 0) break;
                    }
                }
                catch { }
            }
            _nameCache[id] = name;
            return name;
        }

        /// <summary>
        /// B-12: 같은 이름 카드(대체 일러 / 재록)의 ID 목록. 첫 번째는 항상 요청한 <paramref name="id"/>.
        /// 로드된 모든 cdb 에서 name → id[] 맵을 만들고, 이름 집합이 하나라도 겹치면 같은 그룹으로 본다(전이 1단계).
        /// 이름 비교는 Trim() + 대소문자 무시. 이름이 없는 카드는 자기 자신만.
        /// </summary>
        public IReadOnlyList<int> AliasesOf(int id)
        {
            if (id <= 0) return Array.Empty<int>();
            var index = EnsureAliasIndex();
            if (index.TryGetValue(id, out var list)) return list;
            list = new[] { id };          // 이름이 없는 카드(커스텀) — 자기 자신만
            index[id] = list;
            return list;
        }

        /// <summary>별칭 인덱스가 만들어졌는지 (진단용)</summary>
        public bool HasAliasIndex => _aliasIndex != null;

        /// <summary>
        /// B-24: 카드 ID 를 일괄 변환한 뒤 별칭 인덱스만 버린다 (연결은 유지).
        /// 다음 <see cref="AliasesOf"/> 호출이 새 ID 로 다시 만든다.
        /// </summary>
        public void InvalidateAliases() => _aliasIndex = null;

        /// <summary>별칭 그룹이 2개 이상인 카드 수 (진단용 — 인덱스가 없으면 만든다)</summary>
        public int AliasGroupCount
        {
            get
            {
                var index = EnsureAliasIndex();
                return index.Values.Count(v => v.Count > 1);
            }
        }

        /// <summary>
        /// name → id[] + id → name[] 를 한 번만 만들어 캐시한다.
        /// (같은 이름이 여러 언어 cdb 에 흩어져 있어도 합집합으로 묶는다)
        /// </summary>
        private Dictionary<int, IReadOnlyList<int>> EnsureAliasIndex()
        {
            if (_aliasIndex != null) return _aliasIndex;

            var namesById = new Dictionary<int, HashSet<string>>();
            var idsByName = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);

            foreach (var entry in _conns)
            {
                try
                {
                    using var cmd = entry.Conn.CreateCommand();
                    cmd.CommandText = "SELECT id, name FROM texts WHERE name IS NOT NULL AND name <> ''";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var cid = r.GetInt32(0);
                        var name = (r.IsDBNull(1) ? "" : (Convert.ToString(r.GetValue(1)) ?? "")).Trim();
                        if (name.Length == 0) continue;

                        if (!namesById.TryGetValue(cid, out var set))
                        {
                            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            namesById[cid] = set;
                        }
                        set.Add(name);

                        if (!idsByName.TryGetValue(name, out var ids))
                        {
                            ids = new List<int>();
                            idsByName[name] = ids;
                        }
                        if (!ids.Contains(cid)) ids.Add(cid);
                    }
                }
                catch { /* 깨진 cdb 는 건너뛴다 */ }
            }

            // R20 항목 9-1(b): datas.alias 관계도 union-find 로 합친다.
            //   영문 CDB 와 한국어/프리 CDB 는 텍스트 이름이 달라 이름 매칭만으로는 연결되지 않는다.
            //   (예: 24203750↔24203749, 프리 ID↔정식 ID 의 alias 체인)
            var parent = new Dictionary<int, int>();
            int FindRoot(int x)
            {
                int p;
                if (!parent.TryGetValue(x, out p)) { parent[x] = x; return x; }
                if (p == x) return x;
                int root = FindRoot(p);
                parent[x] = root;
                return root;
            }
            void UnionIds(int a, int b)
            {
                if (a <= 0 || b <= 0) return;
                int ra = FindRoot(a);
                int rb = FindRoot(b);
                if (ra == rb) return;
                if (ra < rb) parent[rb] = ra; else parent[ra] = rb;
            }

            foreach (var kv in namesById)
            {
                FindRoot(kv.Key);
                foreach (var name in kv.Value)
                {
                    if (!idsByName.TryGetValue(name, out var ids)) continue;
                    foreach (var other in ids) UnionIds(kv.Key, other);
                }
            }

            // 2026 (R20): CDB 여러 개에 같은 ID 의 alias 가 충돌하는 경우(예: 러시 듀얼 팩/prerelease)가 있어
            //   ID별 alias 후보가 정확히 1개일 때만(일관된 관계) union 한다. 충돌 ID 는 이름 매칭만 사용한다.
            var aliasTargets = new Dictionary<int, HashSet<int>>();
            foreach (var entry in _conns)
            {
                if (!entry.HasDatas) continue;
                try
                {
                    using var cmd = entry.Conn.CreateCommand();
                    cmd.CommandText = "SELECT id, alias FROM datas WHERE alias IS NOT NULL AND alias <> 0";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        if (r.IsDBNull(0) || r.IsDBNull(1)) continue;
                        var cid = r.GetInt32(0);
                        var alias = r.GetInt32(1);
                        if (cid <= 0 || alias <= 0 || cid == alias) continue;
                        if (!aliasTargets.TryGetValue(cid, out var set))
                        {
                            set = new HashSet<int>();
                            aliasTargets[cid] = set;
                        }
                        set.Add(alias);
                    }
                }
                catch { /* datas 테이블이 없거나 깨진 cdb 는 건너뛴다 */ }
            }
            foreach (var kv in aliasTargets)
            {
                if (kv.Value.Count != 1) continue;
                foreach (var alias in kv.Value) UnionIds(kv.Key, alias);
            }

            var groups = new Dictionary<int, SortedSet<int>>();
            foreach (var id in parent.Keys.ToList())
            {
                var root = FindRoot(id);
                if (!groups.TryGetValue(root, out var members))
                {
                    members = new SortedSet<int>();
                    groups[root] = members;
                }
                members.Add(id);
            }
            var index = new Dictionary<int, IReadOnlyList<int>>(parent.Count);
            foreach (var members in groups.Values)
            {
                var list = members.ToList();
                foreach (var id in list) index[id] = list;
            }
            _aliasIndex = index;
            return index;
        }

        /// <summary>이름으로 카드 ID 역검색 — 원본(alias=0) 우선, 그 다음 낮은 ID</summary>
        public int FindIdByName(string exactOrPartial)
        {
            if (string.IsNullOrWhiteSpace(exactOrPartial)) return 0;
            var key = exactOrPartial.Trim();

            foreach (var entry in _conns)
            {
                try
                {
                    using var cmd = entry.Conn.CreateCommand();
                    if (!entry.HasDatas)
                    {
                        cmd.CommandText = "SELECT t.id FROM texts t WHERE t.name=$n LIMIT 1";
                    }
                    else
                    {
                        cmd.CommandText = @"SELECT t.id FROM texts t LEFT JOIN datas d ON d.id=t.id
                                            WHERE t.name=$n
                                            ORDER BY (CASE WHEN d.alias IS NULL OR d.alias=0 THEN 0 ELSE 1 END), t.id
                                            LIMIT 1";
                    }
                    cmd.Parameters.AddWithValue("$n", key);
                    var o = cmd.ExecuteScalar();
                    if (o != null && o != DBNull.Value) return Convert.ToInt32(o);
                }
                catch { }
            }
            var hit = Search(key, 5);
            return hit.Count > 0 ? hit[0].Id : 0;
        }

        // =====================================================================================
        // R15c (2027-01-01): 열린 CDB 텍스트 자동 내성 4종 분류기
        //   design: D:\rea-out\_probe\r15c\engine_upgrade_neon_design.md §3
        //   factpack: D:\rea-out\_probe\r15c\engine_upgrade_factpack.md §3
        //   - 40개 CDB 를 우선순위 순으로 texts(id,name,desc) 1회 벌크 스캔(첫 등장 ID 채택)
        //   - 비공식 ID(>= 500000000, Deck Master 오염) 제외 · 9자리 프리릴리즈(< 500000000) 유지
        //   - self_uncond(무조건 자기 자신)만 정적 테이블로 수록 — 조건부/부여/타인 대상은 오탐이므로 제외
        //   - PartialTyped(초월흑룡 마법/몬스터 한정)는 MonsterEffectImmune 에만 편입(함정 오판 차단)
        //   - NonTargetImmune 은 '몬스터 존에 존재하는 한' 조건만 런타임 베이스 가드(MonsterZone)로 검증
        // =====================================================================================

        /// <summary>R15c 자동 내성 분류 결과(오름차순 ID 목록, 공식 ID self_uncond).</summary>
        public sealed class AutoImmunityScanResult
        {
            public List<int> FullImmune { get; } = new List<int>();
            public List<int> NonTargetImmune { get; } = new List<int>();
            public List<int> MonsterEffectImmune { get; } = new List<int>();
            public List<int> DestroyImmune { get; } = new List<int>();
            public int ScannedCards { get; set; }
            public int OfficialCards { get; set; }
        }

        private AutoImmunityScanResult? _autoImmunity;

        /// <summary>R16: 자동 내성 스캔 캐시만 버린다 (연결은 유지 — UI [CDB 재스캔]용).</summary>
        public void InvalidateAutoImmunity() => _autoImmunity = null;

        private sealed class AutoImmHit
        {
            public string Kind = "";
            public string Scope = "unknown";
            public bool Granted;
            public bool Cond;
        }

        private static readonly Regex AutoRxSentSplit = new Regex(@"(?<=[.!?])\s+(?=[①-⑳●\[""A-Za-z가-힣])", RegexOptions.Compiled);
        private static readonly Regex AutoRxCondKo = new Regex(
            @"(존재하는 한|있는 한|경우|때에|때,|때\.|동안|이 턴|턴 종료시까지|종료시까지|엔드 페이즈시까지|이상|이하|" +
            @"통상 소환한|링크 소환한|특수 소환한|특수 소환된|특수 소환에 성공|엑시즈 소재를 가지고 있는|" +
            @"소재로 하고 있는|소재로 한|융합 소환에 성공|소환에 성공했을 경우|소환했을 경우|" +
            @"의식 소환한|융합 소환한|싱크로 소환한|엑시즈 소환한|링크 소환한|융합 소환된|싱크로 소환된|엑시즈 소환된|링크 소환된|" +
            @"엑스트라 몬스터 존|메인 몬스터 존|마법 & 함정 존|" +
            @"장착하고 있는|장착 카드를 장착|장착되어 있는 한|장착한 이 카드|장착 카드를 장착한|" +
            @"를 대상으로 하고 발동|대상으로 하여 발동|대상으로 하고 발동|의 효과로 특수 소환한|어드밴스 소환을 위해|" +
            @"를 릴리스했을 경우|을 릴리스했을 경우|발동했을 경우|했을 경우|놓여 있는|놓여진|카운터가|" +
            @"\d+\s*(?:번|장|개|종류|턴)까지|\d+\s*(?:번|장|개)만|매 턴|1턴에 \d+번|이 카드가 .{0,24}존재|" +
            @"상대 턴에|자신 턴에|자신 메인|상대 메인|공격 표시|수비 표시|카드명이|" +
            @"효과를 얻는다|이하의 효과를 얻|을 얻고|록스|맥시멈 모드|【조건】)", RegexOptions.Compiled);
        private static readonly Regex AutoRxCondEn = new Regex(
            @"\b(while|if|unless|during|this turn|until|as long as|equipped with|when|for the rest of this turn|once per turn|" +
            @"[A-Z][a-z]+ Summoned|Summoned using|with .* as material|remains|every|each turn|turn)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex AutoRxSubj = new Regex(
            @"(?:이 카드|그 카드|그 몬스터|장착 몬스터|토큰|" +
            @"(?:자신|상대) 필드의[^,]{0,34}?(?:몬스터|카드)|" +
            @"필드의[^,]{0,30}?(?:몬스터|카드)|" +
            @"(?:자신|상대)의[^,]{0,30}?(?:몬스터|카드)|" +
            @"""[^""]+""|'[^']+'|「[^」]+」|『[^』]+』|" +
            @"[가-힣A-Za-z0-9""]+ 몬스터|몬스터|카드)(?:는|은|도|가|이)", RegexOptions.Compiled);
        private static readonly Regex AutoRxSelfSubj = new Regex(@"이 카드(?:는|은|도|가)", RegexOptions.Compiled);
        private static readonly Regex AutoRxBound = new Regex(@"[:：●【】]|다\.\s", RegexOptions.Compiled);
        private static readonly Regex AutoRxImmuneVerb = new Regex(@"받지\s*않(?:는다|으며|고|습니다|고서|는)", RegexOptions.Compiled);
        private static readonly Regex AutoRxDestroyVerb = new Regex(@"파괴되지\s*않(?:는다|으며|는|고|습니다|고서|을)", RegexOptions.Compiled);

        private static string AutoNorm(string d)
        {
            var s = (d ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " ");
            s = Regex.Replace(s, @"\s*/\s*", "/");
            s = Regex.Replace(s, @"\s+", " ");
            return s.Trim();
        }

        private static List<string> AutoSentences(string d)
        {
            var list = new List<string>();
            foreach (var p in AutoRxSentSplit.Split(d))
            {
                var t = p.Trim();
                if (t.Length > 0) list.Add(t);
            }
            if (list.Count == 0) list.Add(d);
            return list;
        }

        private static bool AutoHasHangul(string s)
        {
            for (var i = 0; i < s.Length; i++)
                if (s[i] >= '\uAC00' && s[i] <= '\uD7A3') return true;
            return false;
        }

        private static bool AutoHasLatin(string s)
        {
            for (var i = 0; i < s.Length; i++)
            {
                var c = s[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) return true;
            }
            return false;
        }

        private static int AutoLastBoundary(string s)
        {
            var last = -1;
            foreach (Match m in AutoRxBound.Matches(s))
                last = m.Index + m.Length;
            return last;
        }

        private static string AutoScopeOf(string sent, int verbPos)
        {
            var pre = sent.Substring(0, Math.Min(verbPos, sent.Length));
            Match? last = null;
            foreach (Match m in AutoRxSubj.Matches(pre)) last = m;
            if (last == null) return "unknown";
            return AutoRxSelfSubj.IsMatch(last.Value) ? "self" : "other";
        }

        private static bool AutoGrantContext(List<string> sents, int idx)
        {
            var s = sents[idx];
            var prev = idx > 0 ? sents[idx - 1] : "";
            if ((s.Contains("얻는다") || s.Contains("얻고") || s.Contains("이하의 효과를 얻")) && s.Contains("●"))
                return true;
            if (s.StartsWith("●", StringComparison.Ordinal))
            {
                if (prev.Contains("얻는다") || prev.Contains("효과를 얻") || prev.Contains("이하의 효과"))
                    return true;
                // R15c fix: bullet may follow a non-grant sentence (e.g. 4059313 갓 브레이즈 캐논)
                for (var back = 2; back <= 4; back++)
                {
                    if (idx - back < 0) break;
                    var pv = sents[idx - back];
                    if (pv.StartsWith("●", StringComparison.Ordinal)) break;
                    if (pv.Contains("얻는다") || pv.Contains("얻고") || pv.Contains("효과를 얻") || pv.Contains("이하의 효과를 얻"))
                        return true;
                }
            }
            if (s.Contains("얻는다") && Regex.IsMatch(s, @"그 몬스터|그 카드|그 카드를")) return true;
            if (Regex.IsMatch(s, @"이하의 효과를 얻|효과를 얻는다") && s.Contains("●")) return true;
            return false;
        }

        private static bool AutoCondOf(string sent, int verbPos, List<string> sents, int idx, bool granted)
        {
            if (granted) return true;
            var pre = sent.Substring(0, Math.Min(verbPos, sent.Length));
            if (AutoRxCondKo.IsMatch(pre)) return true;
            if (idx > 0)
            {
                var prev = sents[idx - 1];
                if ((prev.Contains("얻는다") || prev.Contains("이하의 효과")) && (sent.StartsWith("●", StringComparison.Ordinal) || sent.Contains("●")))
                    return true;
                // "또한, 이 카드는 …" 이 앞 문장의 같은 번호 효과 조건을 이어받는 경우(예: '존재하는 한' → '또한 이 카드는 … 받지 않는다')
                if (sent.StartsWith("또한", StringComparison.Ordinal) && AutoRxCondKo.IsMatch(prev)) return true;
            }
            return false;
        }

        private static void AutoKoImmunity(string sent, List<string> sents, int idx, List<AutoImmHit> hits)
        {
            var granted = AutoGrantContext(sents, idx);
            foreach (Match m in AutoRxImmuneVerb.Matches(sent))
            {
                var vpos = m.Index + m.Length;
                var b = AutoLastBoundary(sent.Substring(0, m.Index));
                var start = Math.Max(b, m.Index - 60);
                // v3 감사 기준과 동일한 보수적 윈도: 경계 이전/60자 창 밖(음수 시작)이면 판정하지 않는다(오탐 0 유지)
                var local = start < 0 ? "" : sent.Substring(start, m.Index - start).Trim();
                if (Regex.IsMatch(local, @"데미지\s*(?:를|도|가|의)?\s*$") || local.EndsWith("데미지를", StringComparison.Ordinal)
                    || (local.Length >= 14 && local.Substring(local.Length - 14).Contains("데미지를")) || (local.Length < 14 && local.Contains("데미지를")))
                    continue;
                string? kind = null;
                var winStart = Math.Max(0, m.Index - 90);
                var window = sent.Substring(winStart, m.Index - winStart);
                if (local.Contains("이외의") && Regex.IsMatch(window, @"대상으로\s*하는|대상으로\s*하지"))
                {
                    if (Regex.IsMatch(local + " " + window,
                        @"대상으로\s*하는\s*(?:효과|카드의 효과|몬스터의 효과)?\s*이외의\s*(?:상대|카드)?.*?(?:상대가\s*발동한\s*효과|상대의\s*효과|상대\s*효과|상대 몬스터의\s*효과)"))
                        kind = "NonTargetImmune";
                }
                if (kind == null && Regex.IsMatch(local, @"대상으로\s*하는\s*(?:몬스터|마법|함정|카드)?\s*(?:의)?\s*효과") && !local.Contains("이외"))
                    kind = "TargetedOnlyImmune";
                if (kind == null)
                {
                    if (Regex.IsMatch(local, @"몬스터\s*(?:의\s*)?효과") && !Regex.IsMatch(local, @"마법|함정|카드\s*효과|카드의\s*효과|다른\s*카드|상대\s*효과")
                        && !Regex.IsMatch(local, @"(?:엑시즈|싱크로|융합|의식|링크|펜듈럼|토큰|효과|일반|리버스|튜너|특수\s*소환)\s*몬스터"))
                        kind = "MonsterEffectImmune";
                    else if (Regex.IsMatch(local, @"마법/함정/몬스터|몬스터/마법/함정|마법/몬스터"))
                        kind = "PartialTypedImmune";
                    else if (Regex.IsMatch(local, @"마법/함정"))
                        kind = "PartialSpellTrapImmune";
                    else if (Regex.IsMatch(local, @"(?:마법|함정)\s*(?:카드)?\s*(?:의)?\s*효과")
                             && !Regex.IsMatch(local, @"다른\s*카드|카드\s*효과|상대\s*효과|상대가\s*발동한\s*효과"))
                        kind = "PartialSpellTrapImmune";
                    else if (Regex.IsMatch(local, @"(?:다른|상대의|상대가\s*발동한|상대|이\s*카드\s*이외의|자신\s*이외의)\s*(?:카드|몬스터)?\s*(?:의)?\s*효과")
                             || Regex.IsMatch(local, @"카드\s*효과") || Regex.IsMatch(local, @"상대가\s*발동한\s*효과") || Regex.IsMatch(local, @"상대\s*효과"))
                        kind = "FullImmune";
                }
                if (kind != null)
                    hits.Add(new AutoImmHit { Kind = kind, Scope = AutoScopeOf(sent, vpos), Granted = granted, Cond = AutoCondOf(sent, vpos, sents, idx, granted) });
            }
        }

        private static void AutoKoDestroy(string sent, List<string> sents, int idx, List<AutoImmHit> hits)
        {
            var granted = AutoGrantContext(sents, idx);
            foreach (Match m in AutoRxDestroyVerb.Matches(sent))
            {
                var vpos = m.Index + m.Length;
                var b = AutoLastBoundary(sent.Substring(0, m.Index));
                var start = Math.Max(b, m.Index - 44);
                // v3 감사 기준과 동일한 보수적 윈도(오탐 0 유지)
                var local = start < 0 ? "" : sent.Substring(start, m.Index - start).Trim();
                var lastEff = -1;
                foreach (Match em in Regex.Matches(local, @"효과|마법|함정|카드"))
                    if (em.Index + em.Length > lastEff) lastEff = em.Index + em.Length;
                if (lastEff < 0) continue;
                var after = local.Substring(lastEff);
                if (after.Contains("전투")) continue;
                if (!Regex.IsMatch(after, @"^\s*(?:카드)?\s*(?:의)?\s*(?:효과)?\s*(?:로는|로도|으로는|으로도|에도|에\s*의해서는|에\s*의하여|로|으로)?\s*$"))
                    continue;
                hits.Add(new AutoImmHit { Kind = "DestroyImmune", Scope = AutoScopeOf(sent, vpos), Granted = granted, Cond = AutoCondOf(sent, vpos, sents, idx, granted) });
            }
        }

        private static void AutoEnHits(string sent, List<AutoImmHit> hits)
        {
            foreach (Match m in Regex.Matches(sent, @"(?:unaffected|not affected)\s+by\s+([^.;,]{1,90})", RegexOptions.IgnoreCase))
            {
                var obj = m.Groups[1].Value.Trim();
                var o = obj.ToLowerInvariant();
                if (Regex.IsMatch(o, @"\b(attacks?|battle|ground-based)\b")) continue;
                var pre = sent.Substring(0, m.Index);
                var selfM = Regex.IsMatch(pre, @"(?:^|[.;:●]\s*|,\s*)(this (?:[a-z]+ )?card|it)\s+(?:is|are|remains)\s*$", RegexOptions.IgnoreCase);
                var sc = selfM ? "self" : "other";
                string kind;
                if (o.Contains("target") && Regex.IsMatch(o, @"unless|except|other than"))
                    kind = "NonTargetImmune";
                else if (Regex.IsMatch(o, @"\b(monster effects?|effects? of monsters|activated effects of monsters|monster's effects)\b") && !Regex.IsMatch(o, @"spell|trap|card"))
                    kind = "MonsterEffectImmune";
                else if (Regex.IsMatch(o, @"\b(spell/trap|spell cards?|trap cards?|trap effects?|spell effects?)\b"))
                    kind = "PartialSpellTrapImmune";
                else if (Regex.IsMatch(o, @"\b(that effect|this effect|that card's effect|its effect|their own effect|the effect of that)\b"))
                    continue;
                else
                    kind = "FullImmune";
                var pre90 = pre.Length > 90 ? pre.Substring(pre.Length - 90) : pre;
                hits.Add(new AutoImmHit { Kind = kind, Scope = sc, Granted = false, Cond = AutoRxCondEn.IsMatch(pre90) });
            }
            foreach (Match m in Regex.Matches(sent, @"(?:cannot be destroyed|can't be destroyed|is not destroyed|are not destroyed|isn't destroyed|aren't destroyed)\s*(by\s+[^.;,]{1,70})?", RegexOptions.IgnoreCase))
            {
                var obj = m.Groups[1].Success ? m.Groups[1].Value.Trim() : "";
                if (obj.Length == 0) continue;
                var o = obj.ToLowerInvariant();
                if (!Regex.IsMatch(o, @"card effects?|spell/trap|monster effects?|spell effects?|trap effects?|spell cards?|trap cards?|opponent's")) continue;
                var pre = sent.Substring(0, m.Index);
                var selfM = Regex.IsMatch(pre, @"(?:^|[.;:●]\s*|,\s*)(this (?:[a-z]+ )?card|it)\s+(?:is|are|cannot|can't|remains)\s*(?:also\s*)?$", RegexOptions.IgnoreCase)
                            || Regex.IsMatch(pre, @"(this (?:[a-z]+ )?card)\s+(?:and [^.]{0,30}?)?cannot$", RegexOptions.IgnoreCase);
                var sc = selfM ? "self" : "other";
                var pre90 = pre.Length > 90 ? pre.Substring(pre.Length - 90) : pre;
                hits.Add(new AutoImmHit { Kind = "DestroyImmune", Scope = sc, Granted = false, Cond = AutoRxCondEn.IsMatch(pre90) });
            }
        }

        /// <summary>
        /// R15c: 열려 있는 모든 CDB 의 texts.desc 를 1회 벌크 스캔해 4종 자동 내성 ID 목록을 만든다.
        /// 결과는 연결이 바뀌기 전까지 캐시한다(Close 에서 무효화).
        /// </summary>
        public AutoImmunityScanResult ScanAutoImmunities()
        {
            if (_autoImmunity != null) return _autoImmunity;
            var res = new AutoImmunityScanResult();
            var seen = new HashSet<int>();
            var descs = new List<KeyValuePair<int, string>>();
            foreach (var entry in _conns)
            {
                try
                {
                    // 테스트용 오버레이 CDB(over_test.cdb — 공식 ID 중복/실험 텍스트)는 자동 분류에서 제외한다.
                    var baseName = Path.GetFileName(entry.Path) ?? "";
                    if (baseName.IndexOf("over_test", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    using var cmd = entry.Conn.CreateCommand();
                    cmd.CommandText = "SELECT id, name, desc FROM texts";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        int cid;
                        try { cid = Convert.ToInt32(r.GetValue(0)); } catch { continue; }
                        if (cid <= 0 || !seen.Add(cid)) continue;
                        descs.Add(new KeyValuePair<int, string>(cid, r.IsDBNull(2) ? "" : (Convert.ToString(r.GetValue(2)) ?? "")));
                    }
                }
                catch { /* 깨진 cdb 는 건너뛴다 */ }
            }
            res.ScannedCards = descs.Count;

            var full = new HashSet<int>();
            var nonTarget = new HashSet<int>();
            var monEff = new HashSet<int>();
            var destroy = new HashSet<int>();

            foreach (var kv in descs)
            {
                var cid = kv.Key;
                if (cid >= 500000000) continue;   // 비공식(Deck Master 등) 제외
                res.OfficialCards++;
                var desc = AutoNorm(kv.Value);
                if (desc.Length == 0) continue;
                // 프리필터: 내성 문구가 전혀 없으면 문장 분리/정규식 생략
                if (!(desc.Contains("받지 않") || desc.Contains("파괴되지 않") || desc.Contains("unaffected")
                      || desc.Contains("not affected") || desc.Contains("cannot be destroyed") || desc.Contains("not destroyed")
                      || desc.Contains("destroyed by") || desc.Contains("affected by")))
                    continue;
                var sents = AutoSentences(desc);
                var hits = new List<AutoImmHit>();
                for (var idx = 0; idx < sents.Count; idx++)
                {
                    var sent = sents[idx];
                    if (AutoHasHangul(sent) && (sent.Contains("받지") || sent.Contains("파괴되지")))
                    {
                        AutoKoImmunity(sent, sents, idx, hits);
                        if (sent.Contains("파괴되지")) AutoKoDestroy(sent, sents, idx, hits);
                    }
                    else if (AutoHasLatin(sent) && Regex.IsMatch(sent, @"unaffected|destroyed|affected by", RegexOptions.IgnoreCase))
                    {
                        AutoEnHits(sent, hits);
                    }
                }
                if (hits.Count == 0) continue;
                foreach (var h in hits)
                {
                    if (h.Scope != "self" || h.Granted) continue;
                    switch (h.Kind)
                    {
                        case "FullImmune":
                            if (!h.Cond) full.Add(cid);
                            break;
                        case "PartialTypedImmune":
                        case "MonsterEffectImmune":
                            if (!h.Cond) monEff.Add(cid);
                            break;
                        case "DestroyImmune":
                            if (!h.Cond) destroy.Add(cid);
                            break;
                        case "NonTargetImmune":
                            // 조건은 런타임 베이스 가드(MonsterZone/Faceup/!Disabled)가 이미 강제하는
                            // '몬스터 존에 존재하는 한'만 허용. 링크 소환 조건(사로스)은 제외(엔진 헬퍼에서 별도 처리).
                            var mzOnly = !h.Cond || (desc.Contains("몬스터 존에 존재하는 한") && !desc.Contains("링크 소환한"));
                            if (mzOnly) nonTarget.Add(cid);
                            break;
                    }
                }
            }

            res.FullImmune.AddRange(full.OrderBy(x => x));
            res.NonTargetImmune.AddRange(nonTarget.OrderBy(x => x));
            res.MonsterEffectImmune.AddRange(monEff.OrderBy(x => x));
            res.DestroyImmune.AddRange(destroy.OrderBy(x => x));
            _autoImmunity = res;
            return res;
        }

        public class CardInfo
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
            public string Desc { get; set; } = "";
            public int Type { get; set; }
            public int Atk { get; set; }
            public int Def { get; set; }
            public int Level { get; set; }
            public long Race { get; set; }
            public int Attribute { get; set; }
            public int Alias { get; set; }
            /// <summary>어느 cdb 에서 찾았는지</summary>
            public string Source { get; set; } = "";

            /// <summary>
            /// 2026-11-01: `texts.str1`~`str16` — `aux.Stringid(id, n)` 로 표시되는 **효과별 설명 문자열**.
            /// 효과번호(desc)를 사람이 읽을 수 있게 라벨에 붙일 때 쓴다.
            /// </summary>
            public string[] EffectStrings { get; set; } = new string[16];
        }

        /// <summary>2026-11-01: 효과번호 n(0부터) 의 설명 문자열 — 없으면 빈 문자열.</summary>
        public string EffectText(int cardId, int index)
        {
            if (cardId <= 0 || index < 0 || index >= 16) return "";
            var info = Info(cardId);
            if (info?.EffectStrings == null || info.EffectStrings.Length <= index) return "";
            return info.EffectStrings[index] ?? "";
        }

        /// <summary>
        /// 2026-12-22 (P2-4): 연결별 capability 캐시를 써서 texts.str1~str16 중 **실제 존재하는 컬럼만** 조회한다.
        /// 구형 cdb 에 strN 이 없어도 SELECT 실패로 카드 정보가 null 이 되지 않는다.
        /// </summary>
        private static string BuildInfoSql(ConnEntry entry)
        {
            var sb = new System.Text.StringBuilder();
            if (entry.HasDatas)
            {
                sb.Append("SELECT t.id, t.name, t.desc, d.type, d.atk, d.def, d.level, d.race, d.attribute, d.alias");
            }
            else
            {
                sb.Append("SELECT t.id, t.name, t.desc, 0, 0, 0, 0, 0, 0, 0");
            }
            foreach (var idx in entry.StrColumns)
                sb.Append(", t.str").Append(idx + 1);
            if (entry.HasDatas)
                sb.Append(" FROM texts t LEFT JOIN datas d ON d.id = t.id WHERE t.id=$id LIMIT 1");
            else
                sb.Append(" FROM texts t WHERE t.id=$id LIMIT 1");
            return sb.ToString();
        }

        public CardInfo? Info(int id)
        {
            if (id <= 0) return null;
            foreach (var entry in _conns)
            {
                try
                {
                    using var cmd = entry.Conn.CreateCommand();
                    cmd.CommandText = BuildInfoSql(entry);
                    cmd.Parameters.AddWithValue("$id", id);
                    using var r = cmd.ExecuteReader();
                    if (!r.Read()) continue;
                    var info = new CardInfo
                    {
                        Id = r.GetInt32(0),
                        Name = r.IsDBNull(1) ? "" : r.GetString(1),
                        Desc = r.IsDBNull(2) ? "" : r.GetString(2),
                        Type = r.IsDBNull(3) ? 0 : r.GetInt32(3),
                        Atk = r.IsDBNull(4) ? 0 : r.GetInt32(4),
                        Def = r.IsDBNull(5) ? 0 : r.GetInt32(5),
                        Level = r.IsDBNull(6) ? 0 : r.GetInt32(6),
                        Race = r.IsDBNull(7) ? 0 : r.GetInt64(7),
                        Attribute = r.IsDBNull(8) ? 0 : r.GetInt32(8),
                        Alias = r.IsDBNull(9) ? 0 : r.GetInt32(9),
                        Source = entry.Path
                    };
                    for (var j = 0; j < entry.StrColumns.Count; j++)
                    {
                        var col = 10 + j;
                        var effIdx = entry.StrColumns[j];
                        try
                        {
                            info.EffectStrings[effIdx] = (col < r.FieldCount && !r.IsDBNull(col))
                                ? (Convert.ToString(r.GetValue(col)) ?? "")
                                : "";
                        }
                        catch { info.EffectStrings[effIdx] = ""; }
                    }
                    return info;
                }
                catch { }
            }
            return null;
        }

        /// <summary>이름(부분)으로 검색 — 여러 DB 결과를 병합.</summary>
        /// <summary>
        /// B-28: 에라타 전(Pre-Errata) 카드 이름인지. EDOPro 는 에라타 전 카드를 이름 뒤 `(Pre-Errata)` 로 별개 ID 로 갖는다.
        /// </summary>
        public static bool IsPreErrataName(string? name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("(Pre-Errata)", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("프리 에라타", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("프리에라타", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>B-28: 검색 결과에 에라타 전 카드를 포함할지 (기본 false = 숨김)</summary>
        public static bool ShowPreErrata { get; set; }

        public List<CardInfo> Search(string keyword, int limit = 200)        {
            var results = new List<CardInfo>();
            var seen = new HashSet<int>();
            if (!IsOpen) return results;

            foreach (var entry in _conns)
            {
                var conn = entry.Conn;
                try
                {
                    using var cmd = conn.CreateCommand();
                    var fromSql = entry.HasDatas
                        ? "FROM texts t LEFT JOIN datas d ON d.id=t.id"
                        : "FROM texts t";
                    var colsSql = entry.HasDatas
                        ? "SELECT t.id, t.name, d.type, d.atk, d.def, d.level"
                        : "SELECT t.id, t.name, 0, 0, 0, 0";
                    if (string.IsNullOrWhiteSpace(keyword))
                    {
                        cmd.CommandText = colsSql + " " + fromSql +
                                            " WHERE t.name IS NOT NULL AND t.name <> '' ORDER BY t.id LIMIT $lim";
                    }
                    else
                    {
                        // 2026-12-22 (P2-4): LIKE 와일드카드(%/_/\) 이스케이프 — 사용자가 입력한 %/_ 를 리터럴로 검색
                        cmd.CommandText = colsSql + " " + fromSql +
                                            @" WHERE t.name LIKE $kw ESCAPE '\' ORDER BY length(t.name), t.id LIMIT $lim";
                        cmd.Parameters.AddWithValue("$kw", "%" + EscapeLike(keyword.Trim()) + "%");
                    }
                    cmd.Parameters.AddWithValue("$lim", limit);

                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        int id = r.GetInt32(0);
                        if (!seen.Add(id)) continue;
                        string nm = r.IsDBNull(1) ? "" : r.GetString(1);
                        // B-28: 에라타 전 카드는 기본으로 숨긴다 (⚙ AI 설정에서 표시 가능)
                        if (!ShowPreErrata && IsPreErrataName(nm)) continue;
                        results.Add(new CardInfo
                        {
                            Id = id,
                            Name = nm,
                            Type = r.IsDBNull(2) ? 0 : r.GetInt32(2),
                            Atk = r.IsDBNull(3) ? 0 : r.GetInt32(3),
                            Def = r.IsDBNull(4) ? 0 : r.GetInt32(4),
                            Level = r.IsDBNull(5) ? 0 : r.GetInt32(5),
                            Source = Path.GetFileName(Path.GetDirectoryName(conn.DataSource) ?? "") + "/" + Path.GetFileName(conn.DataSource)
                        });
                        if (results.Count >= limit) return results;
                    }
                }
                catch { }
            }
            return results;
        }

        /// <summary>LIKE 패턴에서 %, _, \ 를 리터럴로 취급하도록 이스케이프한다(ESCAPE '\' 와 함께 사용).</summary>
        private static string EscapeLike(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        }

        /// <summary>
        /// 후보 cdb 목록 (우선순위 순).
        /// 1) EDOPro/repositories/languages/**/cards.cdb (한국어 폴더 우선)
        /// 2) EDOPro/languages/Korean/cards.cdb
        /// 3) WindBot/cards.cdb, EDOPro/expansions/*.cdb
        /// </summary>
        public static List<string> FindCandidates(string windBotRoot, string? preferred = null)
        {
            var result = new List<string>();
            void Add(string? p)
            {
                if (!string.IsNullOrWhiteSpace(p) && File.Exists(p) && !result.Contains(p!, StringComparer.OrdinalIgnoreCase))
                    result.Add(p!);
            }

            Add(preferred);

            var edopro = Directory.GetParent(windBotRoot)?.FullName ?? windBotRoot;

            // 1) repositories/languages 전부
            try
            {
                var repoLangs = Path.Combine(edopro, "repositories", "languages");
                if (Directory.Exists(repoLangs))
                {
                    var files = Directory.GetFiles(repoLangs, "*.cdb", SearchOption.AllDirectories)
                        .Where(f => !Path.GetFileName(f).StartsWith("__empty", StringComparison.OrdinalIgnoreCase))
                        .Where(f => !Path.GetFileName(f).Equals("EDITME.cdb", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(f => Path.GetFileName(f).Equals("cards.cdb", StringComparison.OrdinalIgnoreCase))
                        .ThenBy(f => ScoreKorean(f))
                        .ThenByDescending(f => new FileInfo(f).Length)
                        .ToList();
                    foreach (var f in files) Add(f);
                }
            }
            catch { }

            // 2) EDOPro/languages/Korean
            Add(Path.Combine(edopro, "languages", "Korean", "cards.cdb"));
            Add(Path.Combine(windBotRoot, "languages", "Korean", "cards.cdb"));

            // 3) 기타
            Add(Path.Combine(windBotRoot, "cards.cdb"));
            Add(Path.Combine(edopro, "cards.cdb"));

            try
            {
                var exp = Path.Combine(edopro, "expansions");
                if (Directory.Exists(exp))
                    foreach (var f in Directory.GetFiles(exp, "*.cdb").OrderBy(x => x))
                        Add(f);
            }
            catch { }

            return result;
        }

        private static int ScoreKorean(string path)
        {
            var p = path.Replace("/", "\\").ToLowerInvariant();
            if (p.Contains("한국어")) return 0;
            if (p.Contains("korean")) return 1;
            return 2;
        }
    }
}

