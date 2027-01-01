using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using WindBotAIEditor.Models;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// R16: BO3 자동 사이딩 규칙(Sides/&lt;DeckShort&gt;.json, 스키마 v1) 로드/원자적 저장/덱 대비 4대 무결성 검증.
    /// <para>JSON 키는 실측 iceygo Sideboard.cs 와 동일: matchGame / previousResult / opponentSignalsMin / out / in / count.</para>
    /// </summary>
    public static class SideboardRulesService
    {
        public const int ExtraFusion = 0x40;
        public const int ExtraSynchro = 0x2000;
        public const int ExtraXyz = 0x800000;
        public const int ExtraLink = 0x4000000;
        public const int ExtraBits = ExtraFusion | ExtraSynchro | ExtraXyz | ExtraLink;

        public static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        };

        // ---------- 경로/이름 ----------

        /// <summary>"AI_SunGodTimeWizard" / "SunGodTimeWizardExecutor" / "SunGodTimeWizard" → "SunGodTimeWizard".</summary>
        public static string DeckShortName(string? engine)
        {
            var raw = (engine ?? "").Trim();
            if (raw.EndsWith(".ydk", StringComparison.OrdinalIgnoreCase)) raw = raw.Substring(0, raw.Length - 4);
            if (raw.StartsWith("AI_", StringComparison.OrdinalIgnoreCase)) raw = raw.Substring(3);
            if (raw.EndsWith("Executor", StringComparison.OrdinalIgnoreCase)) raw = raw.Substring(0, raw.Length - 8);
            return raw;
        }

        public static string RulesPathForDeck(string sidesDir, string engine)
            => Path.Combine(sidesDir, DeckShortName(engine) + ".json");

        /// <summary>엔진명에 대응하는 덱 파일 경로 (Decks\AI_&lt;short&gt;.ydk, 없으면 원본 이름 시도).</summary>
        public static string DeckPathForEngine(string decksDir, string engine)
        {
            var shortName = DeckShortName(engine);
            var p = Path.Combine(decksDir, "AI_" + shortName + ".ydk");
            if (File.Exists(p)) return p;
            var raw = (engine ?? "").Trim();
            if (raw.EndsWith(".ydk", StringComparison.OrdinalIgnoreCase))
            {
                var p2 = Path.Combine(decksDir, raw);
                if (File.Exists(p2)) return p2;
            }
            return p;
        }

        // ---------- 로드/직렬화 ----------

        public static bool TryLoad(string path, out SideboardDocument doc, out string error)
        {
            doc = new SideboardDocument();
            error = "";
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    error = "파일 없음: " + path;
                    return false;
                }
                var text = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(text)) { error = "빈 파일"; return false; }
                var parsed = JsonSerializer.Deserialize<SideboardDocument>(text, JsonOpts);
                if (parsed == null) { error = "JSON 파싱 결과가 비어 있습니다"; return false; }
                parsed.Rules ??= new List<SideboardRule>();
                foreach (var r in parsed.Rules)
                {
                    if (r == null) continue;
                    r.Swaps ??= new List<SideboardSwap>();
                }
                doc = parsed;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        public static string Serialize(SideboardDocument doc) =>
            JsonSerializer.Serialize(doc, JsonOpts);

        // ---------- 덱 파싱 ----------

        public sealed class DeckContents
        {
            public Dictionary<int, int> Main { get; } = new();
            public Dictionary<int, int> Extra { get; } = new();
            public Dictionary<int, int> Side { get; } = new();
            public int MainCount { get; set; }
            public int ExtraCount { get; set; }
            public int SideCount { get; set; }
            public HashSet<int> RawIds { get; } = new();
            public List<int> RawOrder { get; } = new();
        }

        /// <summary>ydk 원문을 섹션별 카드 ID 개수로 파싱한다. raw ID 를 절대 변형하지 않는다.</summary>
        public static DeckContents ParseDeck(string? ydkText)
        {
            var d = new DeckContents();
            if (string.IsNullOrEmpty(ydkText)) return d;
            var section = "main";
            foreach (var raw in ydkText.Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                var sec = WindBotProject.SectionOf(line);
                if (sec != null) { section = sec; continue; }
                if (WindBotProject.IsCommentOrMarker(line)) continue;
                if (!int.TryParse(line, out var id) || id <= 0) continue;
                var target = section == "extra" ? d.Extra : (section == "side" ? d.Side : d.Main);
                target[id] = target.TryGetValue(id, out var c) ? c + 1 : 1;
                d.RawIds.Add(id);
                d.RawOrder.Add(id);
                if (section == "extra") d.ExtraCount++;
                else if (section == "side") d.SideCount++;
                else d.MainCount++;
            }
            return d;
        }

        public static bool IsExtraDeckType(int type) => (type & ExtraBits) != 0;

        /// <summary>CDB 가 열려 있으면 카드 타입(엑스트라 덱 몬스터 여부)을 판정. 없으면 null.</summary>
        private static bool? LookupExtraFlag(int id)
        {
            try
            {
                if (!CardDatabase.Instance.IsOpen) return null;
                var info = CardDatabase.Instance.Info(id);
                if (info == null) return null;
                if (info.Type == 0) return null;
                return IsExtraDeckType(info.Type);
            }
            catch { return null; }
        }

        // ---------- 검증 ----------

        public sealed class ValidationResult
        {
            public List<string> Errors { get; } = new();
            public List<string> Warnings { get; } = new();
            public bool Ok => Errors.Count == 0;
            public string Summary
            {
                get
                {
                    if (Errors.Count == 0 && Warnings.Count == 0) return "OK";
                    var sb = new StringBuilder();
                    if (Errors.Count > 0) sb.Append("오류 ").Append(Errors.Count);
                    if (Warnings.Count > 0)
                    {
                        if (sb.Length > 0) sb.Append(" · ");
                        sb.Append("경고 ").Append(Warnings.Count);
                    }
                    return sb.ToString();
                }
            }
            public string ToDisplayText()
            {
                if (Errors.Count == 0 && Warnings.Count == 0) return "✔ 덱 대비 검증 통과 — 4대 무결성 OK";
                var lines = new List<string>();
                foreach (var e in Errors) lines.Add("✘ " + e);
                foreach (var w in Warnings) lines.Add("⚠ " + w);
                return string.Join(Environment.NewLine, lines);
            }
        }

        private static readonly string[] ValidResults = { "Win", "Lose", "Draw" };

        /// <summary>구조 검사(스키마 버전·필드 유효성) — 덱 없이도 가능.</summary>
        public static ValidationResult ValidateDocument(SideboardDocument? doc)
        {
            var res = new ValidationResult();
            if (doc == null) { res.Errors.Add("문서가 null"); return res; }
            if (doc.SchemaVersion != SideboardDocument.CurrentVersion)
                res.Errors.Add("schemaVersion=" + doc.SchemaVersion + " (스키마 v1만 지원)");
            if (doc.Rules == null) { res.Warnings.Add("rules 없음"); return res; }
            for (var i = 0; i < doc.Rules.Count; i++)
            {
                var r = doc.Rules[i];
                var label = "규칙 #" + (i + 1) + (string.IsNullOrWhiteSpace(r?.Id) ? "" : " (" + r!.Id + ")");
                if (r == null) { res.Errors.Add(label + ": null 규칙"); continue; }
                if (string.IsNullOrWhiteSpace(r.Id)) res.Warnings.Add(label + ": id 없음 (엔진은 rule" + i + " 로 표시)");
                var when = r.When;
                if (when != null)
                {
                    if (when.MatchGame != null)
                        foreach (var g in when.MatchGame)
                            if (g != 2 && g != 3) res.Warnings.Add(label + ": matchGame=" + g + " (2=G2, 3=G3)");
                    if (when.PreviousResult != null)
                        foreach (var pr in when.PreviousResult)
                            if (!ValidResults.Contains(pr ?? "", StringComparer.OrdinalIgnoreCase))
                                res.Errors.Add(label + ": previousResult 값 '" + pr + "' (Win/Lose/Draw만 허용)");
                    if (when.OpponentSignalsAny != null)
                        foreach (var sig in when.OpponentSignalsAny)
                            if (sig <= 0) res.Errors.Add(label + ": opponentSignalsAny 에 0 이하 ID");
                    if (when.OpponentSignalsMin.HasValue && when.OpponentSignalsMin.Value < 1)
                        res.Warnings.Add(label + ": opponentSignalsMin=" + when.OpponentSignalsMin.Value + " (엔진은 최소 1로 보정)");
                }
                if (r.Swaps == null || r.Swaps.Count == 0)
                {
                    res.Warnings.Add(label + ": swaps 없음 (no-op 규칙)");
                    continue;
                }
                for (var s = 0; s < r.Swaps.Count; s++)
                {
                    var sw = r.Swaps[s];
                    if (sw == null) { res.Errors.Add(label + ": swaps[" + s + "] null"); continue; }
                    if (sw.Out <= 0) res.Errors.Add(label + ": swaps[" + s + "].out 이 0 이하");
                    if (sw.In <= 0) res.Errors.Add(label + ": swaps[" + s + "].in 이 0 이하");
                    if (sw.Count <= 0) res.Errors.Add(label + ": swaps[" + s + "].count 가 0 이하 (" + sw.Count + ")");
                }
            }
            return res;
        }

        /// <summary>
        /// 현재 덱(.ydk) 대비 4대 무결성 검증:
        /// ① out 카드가 메인/엑스트라 덱에 count장 이상 ② in 카드가 사이드 덱에 count장 이상
        /// ③ 타입 일치(비엑스트라↔비엑스트라 / 엑스트라↔엑스트라) + 스왑 후 장수 보존
        /// ④ 카드 ID 가 덱 파일의 raw ID 그대로 (별칭/정규화 치환 금지)
        /// </summary>
        public static ValidationResult ValidateAgainstDeck(SideboardDocument? doc, string? ydkText, bool cdbAvailable = false)
        {
            var res = ValidateDocument(doc);
            if (string.IsNullOrWhiteSpace(ydkText))
            {
                res.Warnings.Add("덱 파일이 없어 덱 대비 검증을 건너뜁니다");
                return res;
            }
            var deck = ParseDeck(ydkText);
            if (doc?.Rules == null) return res;

            var cdbOpen = cdbAvailable || CardDatabase.Instance.IsOpen;
            if (!cdbOpen)
                res.Warnings.Add("CDB 미연결 — 타입 일치 검사는 덱 섹션 기준으로 완화합니다");

            // 원본 장수(스왑 전)
            var origMain = deck.MainCount;
            var origExtra = deck.ExtraCount;
            var origSide = deck.SideCount;

            for (var i = 0; i < doc.Rules.Count; i++)
            {
                var rule = doc.Rules[i];
                if (rule == null || rule.Swaps == null || rule.Swaps.Count == 0) continue;
                var label = "규칙 #" + (i + 1) + (string.IsNullOrWhiteSpace(rule.Id) ? "" : " (" + rule.Id + ")");

                // 규칙 하나를 원본 덱 사본에 순차 적용해 시뮬레이션
                var main = new Dictionary<int, int>(deck.Main);
                var extra = new Dictionary<int, int>(deck.Extra);
                var side = new Dictionary<int, int>(deck.Side);

                static int CountOf(Dictionary<int, int> m, int id) => m.TryGetValue(id, out var c) ? c : 0;
                static void Add(Dictionary<int, int> m, int id, int delta)
                {
                    var c = CountOf(m, id) + delta;
                    if (c <= 0) m.Remove(id);
                    else m[id] = c;
                }

                for (var s = 0; s < rule.Swaps.Count; s++)
                {
                    var sw = rule.Swaps[s];
                    if (sw == null || sw.Out <= 0 || sw.In <= 0 || sw.Count <= 0) continue;
                    var slabel = label + " swaps[" + s + "]";

                    // ④ raw ID 존재 — 덱 파일의 raw ID 그대로인지
                    if (!deck.RawIds.Contains(sw.Out))
                        res.Errors.Add(slabel + ": out=" + sw.Out + " 가 덱 파일의 raw ID 에 없습니다 (별칭/정규 ID 치환 금지)");
                    if (!deck.RawIds.Contains(sw.In))
                        res.Errors.Add(slabel + ": in=" + sw.In + " 가 덱 파일의 raw ID 에 없습니다 (별칭/정규 ID 치환 금지)");

                    // ① out 보유(메인/엑스트라)
                    var outExtra = CountOf(extra, sw.Out);
                    var outMain = CountOf(main, sw.Out);
                    bool outIsExtra;
                    if (outExtra >= sw.Count) outIsExtra = true;
                    else if (outMain >= sw.Count) outIsExtra = false;
                    else
                    {
                        if (outExtra == 0 && outMain == 0)
                            res.Errors.Add(slabel + ": out=" + sw.Out + " 가 메인/엑스트라 덱에 없습니다");
                        else
                            res.Errors.Add(slabel + ": out=" + sw.Out + " 보유 부족 (필요 " + sw.Count + ", 메인 " + outMain + " / 엑스트라 " + outExtra + ")");
                        continue;
                    }

                    // ② in 사이드 보유
                    var inSide = CountOf(side, sw.In);
                    if (inSide < sw.Count)
                    {
                        res.Errors.Add(slabel + ": in=" + sw.In + " 사이드 보유 부족 (필요 " + sw.Count + ", 사이드 " + inSide + ")");
                        continue;
                    }

                    // ③ 타입 일치
                    var inExtraFlag = LookupExtraFlag(sw.In);
                    if (inExtraFlag.HasValue)
                    {
                        if (inExtraFlag.Value != outIsExtra)
                            res.Errors.Add(slabel + ": 타입 불일치 — out=" + sw.Out + (outIsExtra ? " (엑스트라)" : " (메인)") +
                                           ", in=" + sw.In + (inExtraFlag.Value ? " (엑스트라)" : " (메인)"));
                    }
                    else
                    {
                        // CDB 미연결/타입 미상: 덱의 in 카드가 어느 섹션에도 없으므로 out 섹션 기준으로만 진행(경고는 위에서 1회)
                    }
                    var inIsExtra = inExtraFlag ?? outIsExtra;

                    // 적용
                    if (outIsExtra) Add(extra, sw.Out, -sw.Count);
                    else Add(main, sw.Out, -sw.Count);
                    if (inIsExtra) Add(extra, sw.In, sw.Count);
                    else Add(main, sw.In, sw.Count);
                    Add(side, sw.In, -sw.Count);
                    Add(side, sw.Out, sw.Count);
                }

                // 장수 보존
                var newMain = main.Values.Sum();
                var newExtra = extra.Values.Sum();
                var newSide = side.Values.Sum();
                if (newMain != origMain)
                    res.Errors.Add(label + ": 스왑 후 메인 덱 장수 변화 (" + origMain + " → " + newMain + ")");
                if (newExtra != origExtra)
                    res.Errors.Add(label + ": 스왑 후 엑스트라 덱 장수 변화 (" + origExtra + " → " + newExtra + ")");
                if (newSide != origSide)
                    res.Errors.Add(label + ": 스왑 후 사이드 덱 장수 변화 (" + origSide + " → " + newSide + ")");
            }
            return res;
        }

        // ---------- 저장 ----------

        public sealed class SaveResult
        {
            public bool Ok { get; set; }
            public string Error { get; set; } = "";
            public string Path { get; set; } = "";
            public string BackupDir { get; set; } = "";
            public ValidationResult Validation { get; set; } = new ValidationResult();
        }

        /// <summary>
        /// 원자적 저장(.tmp → 교체) + 직전 스냅샷 백업(&lt;RuntimeRoot&gt;\_backup\&lt;시각&gt;\).
        /// 구조 오류가 있거나 ydkText 를 준 경우 덱 대비 무결성 오류가 있으면 저장을 거부한다.
        /// </summary>
        public static SaveResult SaveAtomic(string path, SideboardDocument doc, string? runtimeRoot = null, string? ydkText = null)
        {
            var res = new SaveResult { Path = path };
            if (string.IsNullOrWhiteSpace(path)) { res.Error = "저장 경로가 없습니다"; return res; }
            res.Validation = ydkText != null ? ValidateAgainstDeck(doc, ydkText) : ValidateDocument(doc);
            if (!res.Validation.Ok)
            {
                res.Error = "검증 오류 " + res.Validation.Errors.Count + "건 — " + string.Join("; ", res.Validation.Errors.Take(3));
                return res;
            }
            if (RuntimeLocator.IsWriteBlocked(path))
            {
                res.Error = RuntimeLocator.WriteBlockedMessage(path);
                return res;
            }
            try
            {
                var full = Path.GetFullPath(path);
                var dir = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var root = !string.IsNullOrWhiteSpace(runtimeRoot)
                    ? Path.GetFullPath(runtimeRoot)
                    : (Directory.GetParent(dir ?? ".")?.FullName ?? dir ?? ".");
                if (File.Exists(full))
                    res.BackupDir = RuntimeBackupService.Snapshot(root, new[] { full }, "sideboard-save");

                var json = Serialize(doc);
                var tmp = full + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(full))
                {
                    try { File.Replace(tmp, full, null); }
                    catch
                    {
                        File.Copy(tmp, full, true);
                        try { File.Delete(tmp); } catch { }
                    }
                }
                else
                {
                    File.Move(tmp, full);
                }
                res.Ok = true;
                return res;
            }
            catch (Exception ex)
            {
                res.Error = ex.GetType().Name + ": " + ex.Message;
                return res;
            }
        }
    }
}
