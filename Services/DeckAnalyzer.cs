using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// P1-12 (2026-12-22): AI 덱(.ydk) → 봇 파이프라인용 정적 분석기.
    /// <para>.ydk 를 섹션(#main/#extra/!side) 별로 파싱하고, <c>cards.cdb</c> 메타(이름·타입·레벨·ATK/DEF·Setcode·str1~16·별칭)와
    /// EDOPro <c>c&lt;ID&gt;.lua</c> 스크립트의 정적 사실(aux.Stringid/SetDescription 옵션desc 후보, HINTMSG/SelectUnselectGroup,
    /// EFFECT_INDESTRUCTABLE_EFFECT, EFFECT_SUMMON_PROC, SetCountLimit/EVENT_TO_GRAVE)을 구조화 JSON 으로 돌려준다.</para>
    /// <para>파일 쓰기 없음 · 카드 DB 는 읽기 전용으로만 연다.</para>
    /// </summary>
    public static class DeckAnalyzer
    {
        public const string FormatVersion = "1.0";

        // ---------------------------------------------------------------- 모델

        public sealed class DeckCardSections
        {
            public int Main { get; set; }
            public int Extra { get; set; }
            public int Side { get; set; }
        }

        public sealed class OptionDescCandidate
        {
            /// <summary>cdb strN 인덱스(0부터) = desc 하위 비트. 모르면 -1.</summary>
            public int Index { get; set; } = -1;
            /// <summary>옵션 desc = (카드ID &lt;&lt; 20) | n 또는 Lua 의 숫자 desc.</summary>
            public long Desc { get; set; }
            public string Text { get; set; } = "";
            public string Source { get; set; } = "";
        }

        public sealed class LuaFacts
        {
            public bool Found { get; set; }
            public string Path { get; set; } = "";
            public List<OptionDescCandidate> OptionDescs { get; set; } = new List<OptionDescCandidate>();
            public List<long> RawSetDescriptions { get; set; } = new List<long>();
            public List<string> HintTokens { get; set; } = new List<string>();
            public List<long> Hints { get; set; } = new List<long>();
            public bool UsesHintSelectMsg { get; set; }
            public bool UsesSelectUnselectGroup { get; set; }
            /// <summary>SelectUnselectGroup 이 있으면 WindBot 은 항상 max=1 로 호출한다 → whenHint 로 분기.</summary>
            public bool SelectUnselectMaxOne { get; set; }
            public bool UsesSelectGroup { get; set; }
            public bool IndestructibleEffect { get; set; }
            public bool IndestructibleBattle { get; set; }
            public bool SummonProc { get; set; }
            public List<int> SetCountLimits { get; set; } = new List<int>();
            public bool IsOncePerTurn { get; set; }
            public bool UsesEventToGrave { get; set; }
        }

        public sealed class DeckCardAnalysis
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
            public string Section { get; set; } = "main";
            public DeckCardSections Counts { get; set; } = new DeckCardSections();
            public int Count { get; set; }
            public bool InCdb { get; set; }
            public string CdbSource { get; set; } = "";
            public string Desc { get; set; } = "";
            public int Type { get; set; }
            public string CardKind { get; set; } = "";
            public int Level { get; set; }
            public int Atk { get; set; }
            public int Def { get; set; }
            public long Race { get; set; }
            public int Attribute { get; set; }
            public long Setcode { get; set; }
            public int ThemeCode { get; set; }
            public int AliasId { get; set; }
            public List<int> Aliases { get; set; } = new List<int>();
            public List<OptionDescCandidate> EffectStrings { get; set; } = new List<OptionDescCandidate>();
            public LuaFacts Lua { get; set; } = new LuaFacts();
            public List<string> Notes { get; set; } = new List<string>();
        }

        public sealed class DeckAnalysisResult
        {
            public string FormatVersion { get; set; } = DeckAnalyzer.FormatVersion;
            public string File { get; set; } = "";
            public string GeneratedAt { get; set; } = "";
            public string EdoproDir { get; set; } = "";
            public List<string> CdbPaths { get; set; } = new List<string>();
            public DeckCardSections Counts { get; set; } = new DeckCardSections();
            public int UniqueCardCount { get; set; }
            public List<DeckCardAnalysis> Cards { get; set; } = new List<DeckCardAnalysis>();
            public Dictionary<int, int> ThemeSetcodes { get; set; } = new Dictionary<int, int>();
            public List<string> Warnings { get; set; } = new List<string>();
            public string Summary { get; set; } = "";
        }

        // ---------------------------------------------------------------- 공개 API

        /// <summary>ydk 문자열을 섹션별 카드 ID 목록으로 파싱한다(중복 유지).</summary>
        public static (List<int> Main, List<int> Extra, List<int> Side) ParseDeck(string content)
        {
            var main = new List<int>();
            var extra = new List<int>();
            var side = new List<int>();
            var section = "main";
            foreach (var raw in (content ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.Trim().TrimStart('\uFEFF');
                if (line.Length == 0) continue;
                var sec = WindBotProject.SectionOf(line);
                if (sec != null) { section = sec; continue; }
                if (WindBotProject.IsCommentOrMarker(line)) continue;
                if (!int.TryParse(line, out var id) || id <= 0) continue;
                if (section == "extra") extra.Add(id);
                else if (section == "side") side.Add(id);
                else main.Add(id);
            }
            return (main, extra, side);
        }

        /// <summary>
        /// .ydk 파일을 정적 분석한다. 카드 DB 는 <paramref name="cdbRoot"/>(파일 또는 폴더) 우선,
        /// 없으면 <paramref name="edoproDir"/> 기준으로 <see cref="CardDatabase.FindCandidates"/> 를 사용한다.
        /// </summary>
        public static DeckAnalysisResult Analyze(string ydkPath, string? edoproDir = null, string? cdbRoot = null)
        {
            var full = Path.GetFullPath(ydkPath);
            if (!File.Exists(full)) throw new FileNotFoundException("덱 파일이 없습니다: " + full, full);
            var text = File.ReadAllText(full, Encoding.UTF8);
            var (main, extra, side) = ParseDeck(text);

            var dir = ResolveEdoproDir(edoproDir, full);
            var cdbPaths = EnsureCardDatabase(dir, cdbRoot);
            var luaIndex = BuildLuaIndex(dir);

            var result = new DeckAnalysisResult
            {
                File = full,
                GeneratedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                EdoproDir = dir ?? "",
                CdbPaths = cdbPaths.ToList(),
                Counts = new DeckCardSections { Main = main.Count, Extra = extra.Count, Side = side.Count }
            };

            if (result.CdbPaths.Count == 0)
                result.Warnings.Add("CDB 0개 — 카드 이름/메타 없이 ID 와 Lua 사실만 출력합니다. --cdb-root <cdb폴더|파일> 로 지정하세요.");
            if (dir == null)
                result.Warnings.Add("EDOPro 폴더를 찾지 못했습니다 — c<ID>.lua 정적 분석을 건너뜁니다. --edopro <폴더> 로 지정하세요.");

            if (main.Count < 40 || main.Count > 60)
                result.Warnings.Add("메인 덱 " + main.Count + "장 (정상 40~60장)");
            if (extra.Count > 15)
                result.Warnings.Add("엑스트라 덱 " + extra.Count + "장 (최대 15장)");
            if (side.Count > 15)
                result.Warnings.Add("사이드 덱 " + side.Count + "장 (최대 15장)");
            if (main.Count == 0)
                result.Warnings.Add("메인 덱 카드가 0장입니다 (#main 섹션 확인)");

            // 카드별 섹션 장수
            var order = new List<int>();
            var mainCount = new Dictionary<int, int>();
            var extraCount = new Dictionary<int, int>();
            var sideCount = new Dictionary<int, int>();
            void Tally(List<int> ids, Dictionary<int, int> map)
            {
                foreach (var id in ids)
                {
                    if (!order.Contains(id)) order.Add(id);
                    map.TryGetValue(id, out var c);
                    map[id] = c + 1;
                }
            }
            Tally(main, mainCount);
            Tally(extra, extraCount);
            Tally(side, sideCount);
            // 대부분 메인에 있는 카드가 먼저, 나머지는 등장 순서
            order.Sort((a, b) =>
            {
                var ca = mainCount.TryGetValue(a, out var x) ? x : 0;
                var cb = mainCount.TryGetValue(b, out var y) ? y : 0;
                return cb.CompareTo(ca);
            });

            var themes = new Dictionary<int, int>();
            foreach (var id in order)
            {
                var card = AnalyzeCard(id, luaIndex);
                mainCount.TryGetValue(id, out var m);
                extraCount.TryGetValue(id, out var ex);
                sideCount.TryGetValue(id, out var sd);
                card.Counts = new DeckCardSections { Main = m, Extra = ex, Side = sd };
                card.Count = m + ex + sd;
                card.Section = m > 0 ? "main" : (ex > 0 ? "extra" : "side");
                if (!card.InCdb) card.Notes.Add("cdb에서 찾을 수 없음");
                if (card.Lua.Found == false && !string.IsNullOrEmpty(dir)) card.Notes.Add("c" + id + ".lua 없음");
                if (card.ThemeCode != 0)
                {
                    themes.TryGetValue(card.ThemeCode, out var tc);
                    themes[card.ThemeCode] = tc + card.Count;
                }
                result.Cards.Add(card);
            }
            result.UniqueCardCount = result.Cards.Count;

            // 테마 setcode 빈도순
            foreach (var kv in themes.OrderByDescending(k => k.Value).ThenBy(k => k.Key))
                result.ThemeSetcodes[kv.Key] = kv.Value;

            var luaFound = result.Cards.Count(c => c.Lua.Found);
            result.Summary = "cards=" + result.Cards.Count + " main=" + main.Count + "/" + extra.Count + "/" + side.Count +
                             " cdb=" + result.CdbPaths.Count + " lua=" + luaFound + "/" + result.Cards.Count +
                             " warnings=" + result.Warnings.Count;
            return result;
        }

        /// <summary>분석 결과를 JSON 문자열로 직렬화한다(camelCase · 비ASCII 그대로).</summary>
        public static string ToJson(DeckAnalysisResult result, bool indented = true)
        {
            var opts = new JsonSerializerOptions
            {
                WriteIndented = indented,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never
            };
            return JsonSerializer.Serialize(result, opts);
        }

        // ---------------------------------------------------------------- 내부: 경로/DB

        private static string? ResolveEdoproDir(string? explicitDir, string ydkPath)
        {
            if (!string.IsNullOrWhiteSpace(explicitDir) && Directory.Exists(explicitDir))
                return Path.GetFullPath(explicitDir);

            // ydk 경로에서 위로 올라가 EDOPro 폴더(script/repositories 보유) 탐색
            var p = Path.GetDirectoryName(ydkPath) ?? "";
            for (var i = 0; i < 6 && !string.IsNullOrEmpty(p); i++)
            {
                if (Directory.Exists(Path.Combine(p, "repositories")) || Directory.Exists(Path.Combine(p, "script")))
                    return p;
                if (Directory.Exists(Path.Combine(p, "WindBot"))) return p;
                p = Path.GetDirectoryName(p) ?? "";
            }
            try
            {
                var saved = AppSettings.Load().EdoproPath;
                if (!string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved)) return saved;
            }
            catch { }
            if (Directory.Exists(@"D:\edopro")) return @"D:\edopro";
            return null;
        }

        private static List<string> EnsureCardDatabase(string? edoproDir, string? cdbRoot)
        {
            if (CardDatabase.Instance.IsOpen) return CardDatabase.Instance.Paths.ToList();
            var candidates = new List<string>();
            try
            {
                if (!string.IsNullOrWhiteSpace(cdbRoot))
                {
                    var croot = Path.GetFullPath(cdbRoot);
                    if (File.Exists(croot)) candidates.Add(croot);
                    else if (Directory.Exists(croot))
                    {
                        candidates.AddRange(Directory.EnumerateFiles(croot, "*.cdb",
                            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                            .OrderBy(x => x));
                    }
                }
                if (candidates.Count == 0 && !string.IsNullOrWhiteSpace(edoproDir) && Directory.Exists(edoproDir))
                {
                    var windbot = Path.Combine(edoproDir, "WindBot");
                    if (!Directory.Exists(windbot)) windbot = edoproDir;
                    candidates.AddRange(CardDatabase.FindCandidates(windbot));
                }
                candidates = candidates.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToList();
                if (candidates.Count == 0) return new List<string>();
                CardDatabase.Instance.OpenMany(candidates);
            }
            catch { }
            return CardDatabase.Instance.Paths.ToList();
        }

        private static long ReadSetcode(CardDatabase.CardInfo? info)
        {
            if (info == null || string.IsNullOrWhiteSpace(info.Source)) return 0;
            try
            {
                var cs = new SqliteConnectionStringBuilder
                {
                    DataSource = info.Source,
                    Mode = SqliteOpenMode.ReadOnly,
                    Cache = SqliteCacheMode.Shared
                }.ToString();
                using var conn = new SqliteConnection(cs);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT setcode FROM datas WHERE id=$id LIMIT 1";
                cmd.Parameters.AddWithValue("$id", info.Id);
                var o = cmd.ExecuteScalar();
                if (o == null || o == DBNull.Value) return 0;
                return Convert.ToInt64(o);
            }
            catch { return 0; }
        }

        // ---------------------------------------------------------------- 내부: Lua 인덱스/분석

        private static readonly Regex RxLuaFile = new Regex(@"^c(\d+)\.lua$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxStringId = new Regex(@"aux\s*\.\s*Stringid\s*\(\s*(\d+)\s*,\s*(\d+)", RegexOptions.Compiled);
        private static readonly Regex RxSetDescriptionNum = new Regex(@"SetDescription\s*\(\s*(\d+)\s*\)", RegexOptions.Compiled);
        private static readonly Regex RxHintMsg = new Regex(@"\bHINTMSG_[A-Z0-9_]+\b", RegexOptions.Compiled);
        private static readonly Regex RxSetCountLimit = new Regex(@"SetCountLimit\s*\(\s*(-?\d+)", RegexOptions.Compiled);
        private static readonly Regex RxHintSelectMsg = new Regex(@"\bHINT_SELECTMSG\b", RegexOptions.Compiled);
        private static readonly Regex RxSelectUnselectGroup = new Regex(@"\bSelectUnselectGroup\s*\(", RegexOptions.Compiled);
        private static readonly Regex RxSelectGroup = new Regex(@"\bSelectGroup\s*\(", RegexOptions.Compiled);
        private static readonly Regex RxIndestructibleEffect = new Regex(@"\bEFFECT_INDESTRUCTABLE_EFFECT\b", RegexOptions.Compiled);
        private static readonly Regex RxIndestructibleBattle = new Regex(@"\bEFFECT_INDESTRUCTABLE_BATTLE\b", RegexOptions.Compiled);
        private static readonly Regex RxSummonProc = new Regex(@"\bEFFECT_SUMMON_PROC\b", RegexOptions.Compiled);
        private static readonly Regex RxEventToGrave = new Regex(@"\bEVENT_TO_GRAVE\b", RegexOptions.Compiled);

        /// <summary>OCGCore constant.lua 의 HINTMSG_* 값 (확인된 것만 수치화하고, 나머지는 토큰명만 남긴다).</summary>
        private static readonly Dictionary<string, long> HintValues = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
        {
            ["HINTMSG_RELEASE"] = 500,
            ["HINTMSG_DISCARD"] = 501,
            ["HINTMSG_DESTROY"] = 502,
            ["HINTMSG_REMOVE"] = 503,
            ["HINTMSG_TOGRAVE"] = 504,
            ["HINTMSG_TOHAND"] = 505,
            ["HINTMSG_ATOHAND"] = 506,
            ["HINTMSG_TODECK"] = 507,
            ["HINTMSG_ATTACK"] = 508,
            ["HINTMSG_SPSUMMON"] = 509,
            ["HINTMSG_SUMMON"] = 510,
            ["HINTMSG_FACEUP"] = 514,
            ["HINTMSG_FACEDOWN"] = 515,
            ["HINTMSG_CONFIRM"] = 526,
            ["HINTMSG_TRIBUTE"] = 531,
            ["HINTMSG_ATTACKTARGET"] = 549,
            ["HINTMSG_EFFECTTARGET"] = 551
        };

        private static Dictionary<int, string> BuildLuaIndex(string? edoproDir)
        {
            var index = new Dictionary<int, string>();
            if (string.IsNullOrWhiteSpace(edoproDir) || !Directory.Exists(edoproDir)) return index;
            // script 를 먼저(있으면), 그 다음 repositories (대부분의 카드 스크립트가 여기 있다)
            var roots = new[] { Path.Combine(edoproDir, "script"), Path.Combine(edoproDir, "repositories") };
            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(root, "c*.lua",
                        new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                    {
                        var name = Path.GetFileName(f);
                        var m = RxLuaFile.Match(name);
                        if (!m.Success) continue;
                        if (!int.TryParse(m.Groups[1].Value, out var id) || id <= 0) continue;
                        if (!index.ContainsKey(id)) index[id] = f;
                    }
                }
                catch { }
            }
            return index;
        }

        private static LuaFacts AnalyzeLua(int cardId, Dictionary<int, List<OptionDescCandidate>> effectStrings, Dictionary<int, string> luaIndex)
        {
            var facts = new LuaFacts();
            if (!luaIndex.TryGetValue(cardId, out var path) || !File.Exists(path)) return facts;
            string script;
            try { script = File.ReadAllText(path, Encoding.UTF8); }
            catch { return facts; }

            facts.Found = true;
            facts.Path = path;

            // 1) aux.Stringid(id, n) → optionDesc 후보
            var seenIndex = new HashSet<int>();
            foreach (Match m in RxStringId.Matches(script))
            {
                if (!int.TryParse(m.Groups[1].Value, out var sid) || sid != cardId) continue;
                if (!int.TryParse(m.Groups[2].Value, out var n)) continue;
                if (n < 0 || n >= 1000 || !seenIndex.Add(n)) continue;
                var desc = ((long)cardId << 20) | (long)n;
                var text = "";
                if (effectStrings.TryGetValue(cardId, out var list))
                {
                    foreach (var e in list)
                    {
                        if (e.Index == n) { text = e.Text; break; }
                    }
                }
                facts.OptionDescs.Add(new OptionDescCandidate { Index = n, Desc = desc, Text = text, Source = "aux.Stringid" });
            }

            // 2) SetDescription(숫자) → 원시 desc 후보 (aux.Stringid 는 위에서 처리)
            foreach (Match m in RxSetDescriptionNum.Matches(script))
            {
                if (!long.TryParse(m.Groups[1].Value, out var v) || v <= 0) continue;
                if (facts.RawSetDescriptions.Contains(v)) continue;
                facts.RawSetDescriptions.Add(v);
                // (카드ID<<20)|n 형태면 설명 문자열을 붙여 후보 목록에도 넣는다
                var low = (int)(v & 0xFFFFF);
                var high = (int)(v >> 20);
                var text = "";
                if (high == cardId && effectStrings.TryGetValue(cardId, out var list))
                {
                    foreach (var e in list)
                    {
                        if (e.Index == low) { text = e.Text; break; }
                    }
                }
                if (facts.OptionDescs.All(o => o.Desc != v))
                    facts.OptionDescs.Add(new OptionDescCandidate { Index = high == cardId ? low : -1, Desc = v, Text = text, Source = "SetDescription" });
            }

            // 3) HINTMSG_* / HINT_SELECTMSG / SelectUnselectGroup
            var hintTokens = new List<string>();
            foreach (Match m in RxHintMsg.Matches(script))
            {
                var tok = m.Value;
                if (!hintTokens.Contains(tok)) hintTokens.Add(tok);
                if (HintValues.TryGetValue(tok, out var hv) && !facts.Hints.Contains(hv)) facts.Hints.Add(hv);
            }
            hintTokens.Sort(StringComparer.Ordinal);
            facts.Hints.Sort();
            facts.HintTokens = hintTokens;
            facts.UsesHintSelectMsg = RxHintSelectMsg.IsMatch(script);
            facts.UsesSelectUnselectGroup = RxSelectUnselectGroup.IsMatch(script);
            facts.SelectUnselectMaxOne = facts.UsesSelectUnselectGroup;
            facts.UsesSelectGroup = RxSelectGroup.IsMatch(script);

            // 4) 파괴 내성 / 무제물 소환 / OPT / 묘지 유발
            facts.IndestructibleEffect = RxIndestructibleEffect.IsMatch(script);
            facts.IndestructibleBattle = RxIndestructibleBattle.IsMatch(script);
            facts.SummonProc = RxSummonProc.IsMatch(script);
            foreach (Match m in RxSetCountLimit.Matches(script))
            {
                if (!int.TryParse(m.Groups[1].Value, out var n)) continue;
                if (facts.SetCountLimits.Count < 32) facts.SetCountLimits.Add(n);
            }
            facts.IsOncePerTurn = facts.SetCountLimits.Any(n => n != 0);
            facts.UsesEventToGrave = RxEventToGrave.IsMatch(script);

            return facts;
        }

        private static DeckCardAnalysis AnalyzeCard(int id, Dictionary<int, string> luaIndex)
        {
            var card = new DeckCardAnalysis { Id = id };
            CardDatabase.CardInfo? info = null;
            try { info = CardDatabase.Instance.Info(id); } catch { }
            if (info != null)
            {
                card.InCdb = true;
                card.Name = info.Name;
                card.Desc = info.Desc;
                card.Type = info.Type;
                card.CardKind = TypeKind(info.Type);
                card.Level = info.Level;
                card.Atk = info.Atk;
                card.Def = info.Def;
                card.Race = info.Race;
                card.Attribute = info.Attribute;
                card.AliasId = info.Alias;
                card.CdbSource = info.Source;
                card.Setcode = ReadSetcode(info);
                card.ThemeCode = (int)(card.Setcode & 0xFFFF);

                // str1~str16 → EffectText index 0..15
                var strings = info.EffectStrings ?? new string[0];
                for (var n = 0; n < strings.Length; n++)
                {
                    var s = strings[n] ?? "";
                    if (s.Length == 0) continue;
                    card.EffectStrings.Add(new OptionDescCandidate
                    {
                        Index = n,
                        Desc = ((long)id << 20) | (long)n,
                        Text = s,
                        Source = "texts.str" + (n + 1)
                    });
                }
            }
            else
            {
                try { card.Name = CardDatabase.Instance.NameOf(id); } catch { }
            }

            try
            {
                var aliases = CardDatabase.Instance.AliasesOf(id);
                if (aliases != null) card.Aliases = aliases.ToList();
            }
            catch { }

            var effectMap = card.EffectStrings.Count == 0
                ? new Dictionary<int, List<OptionDescCandidate>>()
                : new Dictionary<int, List<OptionDescCandidate>> { [id] = card.EffectStrings };
            card.Lua = AnalyzeLua(id, effectMap, luaIndex);
            return card;
        }

        private static string TypeKind(int type)
        {
            // EDOPro type bits: 0x1 monster, 0x2 spell, 0x4 trap
            if ((type & 0x1) != 0) return "monster";
            if ((type & 0x2) != 0) return "spell";
            if ((type & 0x4) != 0) return "trap";
            return "unknown";
        }
    }
}
