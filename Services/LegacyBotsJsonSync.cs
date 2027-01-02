using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using WindBotAIEditor.Models;

namespace WindBotAIEditor.Services
{
    public enum LegacyBotsSyncOutcome
    {
        /// <summary>포터블/프로젝트 없음/레거시 bots.json 미감지/비-봇 덱 이름 등 안전하게 건너뜀.</summary>
        NoOp,
        /// <summary>이미 같은 Deck 또는 Name 항목이 있어 수정 없음(멱등).</summary>
        Unchanged,
        /// <summary>신규 항목을 추가하고 bots.json 을 원자적으로 저장함.</summary>
        Added,
        /// <summary>기존 bots.json 이 손상되어 해석할 수 없음 — 파일을 건드리지 않음.</summary>
        InvalidBotsJson,
        /// <summary>저장 중 예외 — 파일은 원본 유지(가능한 한).</summary>
        Failed
    }

    public sealed class LegacyBotsSyncResult
    {
        public LegacyBotsSyncOutcome Outcome { get; init; }
        public bool Changed => Outcome == LegacyBotsSyncOutcome.Added;
        public string Message { get; init; } = "";
        public string Deck { get; init; } = "";
        public string EntryName { get; init; } = "";
        public string BotsJsonPath { get; init; } = "";
        public string BackupPath { get; init; } = "";
    }

    /// <summary>
    /// R21: '봇 목록 (로비 AI)' 탭 제거에 따라, 레거시 EDOPro 폴더의 bots.json 을
    /// 규칙/덱 저장 시 자동으로 갱신한다.
    /// <para>불변식:
    ///  · 포터블(iceygo) 런타임 또는 프로젝트 없음 → 완전 no-op (생성/수정 금지)
    ///  · 레거시 bots.json 이 실제로 존재할 때만 동작 (없으면 만들지 않음)
    ///  · 저장 대상이 레거시 봇 덱(AI_&lt;이름&gt;.ydk)일 때만 동작
    ///  · 기존 항목/순서/알 수 없는 추가 속성을 100% 보존 (JsonNode 로 파일 전체를 다룸)
    ///  · Deck(대소문자 무시) 또는 Name 이 이미 있으면 멱등 no-op
    ///  · 실제 추가 시에만 bots.json.bak(고정 1개 롤링) 백업 + tmp→교체 원자적 저장
    /// </para>
    /// </summary>
    public static class LegacyBotsJsonSync
    {
        public const string BackupSuffix = ".bak";
        public const int DefaultDifficulty = 3;
        public const int DefaultMasterRule = 5;

        private static readonly JsonSerializerOptions WriteOpts = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        };

        /// <summary>
        /// 덱 이름 정규화 — "AI_MyBot.ydk" / "MyBot" → "MyBot".
        /// 비어 있거나 경로 문자/잘못된 파일 문자/상위 경로가 있으면 null.
        /// </summary>
        public static string? NormalizeDeckName(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var s = raw!.Trim();
            if (s.IndexOf('/') >= 0 || s.IndexOf('\\') >= 0) return null;
            if (s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            if (s.EndsWith(".ydk", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
            if (s.StartsWith("AI_", StringComparison.OrdinalIgnoreCase)) s = s[3..];
            s = s.Trim();
            if (s.Length == 0 || s == "." || s == "..") return null;
            if (s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            return s;
        }

        /// <summary>
        /// 레거시 bots.json 자동 동기화 본체. 예외를 밖으로 던지지 않는다.
        /// </summary>
        /// <param name="project">현재 프로젝트. null/포터블이면 no-op.</param>
        /// <param name="deckName">저장 대상 덱/엔진 이름 (예: "MyBot", "AI_MyBot.ydk").</param>
        /// <param name="engineName">현재 열린 엔진 이름(선택). 기존 항목의 Name 매칭과 신규 Name 기본값에 사용.</param>
        public static LegacyBotsSyncResult Sync(WindBotProject? project, string? deckName, string? engineName = null)
        {
            try
            {
                if (project == null)
                    return new LegacyBotsSyncResult { Outcome = LegacyBotsSyncOutcome.NoOp, Message = "프로젝트 없음" };
                if (project.IsPortable)
                    return new LegacyBotsSyncResult { Outcome = LegacyBotsSyncOutcome.NoOp, Message = "포터블 iceygo 런타임 — bots.json 사용 안 함" };
                if (string.IsNullOrWhiteSpace(project.Root) || !Directory.Exists(project.Root))
                    return new LegacyBotsSyncResult { Outcome = LegacyBotsSyncOutcome.NoOp, Message = "레거시 루트 없음" };

                var deck = NormalizeDeckName(deckName);
                if (deck == null)
                    return new LegacyBotsSyncResult { Outcome = LegacyBotsSyncOutcome.NoOp, Message = "빈/잘못된 덱 이름" };

                var botsPath = project.BotsJson;
                if (!File.Exists(botsPath))
                    return new LegacyBotsSyncResult { Outcome = LegacyBotsSyncOutcome.NoOp, Message = "레거시 bots.json 없음 — 생성하지 않음", Deck = deck };

                // 레거시 봇 덱 판정: Decks\AI_<deck>.ydk 가 실제 존재해야 한다.
                // (일반 플레이어 덱/비-봇 덱 이름은 여기서 걸러져 오동작하지 않는다)
                var deckPath = project.DeckPath(deck);
                if (!File.Exists(deckPath))
                    return new LegacyBotsSyncResult { Outcome = LegacyBotsSyncOutcome.NoOp, Message = "AI_" + deck + ".ydk 없음 — 비-봇 덱", Deck = deck, BotsJsonPath = botsPath };

                var engine = (engineName ?? "").Trim();
                if (engine.IndexOf('/') >= 0 || engine.IndexOf('\\') >= 0 || engine.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    engine = "";

                var text = File.ReadAllText(botsPath, Encoding.UTF8);
                JsonNode? rootNode;
                try
                {
                    rootNode = JsonNode.Parse(text);
                }
                catch (JsonException ex)
                {
                    return new LegacyBotsSyncResult { Outcome = LegacyBotsSyncOutcome.InvalidBotsJson, Message = "bots.json 손상 — 수정하지 않음: " + ex.Message, Deck = deck, BotsJsonPath = botsPath };
                }
                catch (Exception ex)
                {
                    return new LegacyBotsSyncResult { Outcome = LegacyBotsSyncOutcome.InvalidBotsJson, Message = "bots.json 읽기 실패 — 수정하지 않음: " + ex.Message, Deck = deck, BotsJsonPath = botsPath };
                }
                if (rootNode is not JsonArray bots)
                    return new LegacyBotsSyncResult { Outcome = LegacyBotsSyncOutcome.InvalidBotsJson, Message = "bots.json 최상위가 배열이 아님 — 수정하지 않음", Deck = deck, BotsJsonPath = botsPath };

                var nameCandidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { deck, "AI_" + deck };
                if (engine.Length > 0) nameCandidates.Add(engine);

                foreach (var node in bots)
                {
                    if (node is not JsonObject obj) continue;
                    var entryDeck = ReadStringProperty(obj, "deck");
                    if (entryDeck.Length > 0)
                    {
                        var norm = NormalizeDeckName(entryDeck);
                        if (norm != null && string.Equals(norm, deck, StringComparison.OrdinalIgnoreCase))
                            return new LegacyBotsSyncResult
                            {
                                Outcome = LegacyBotsSyncOutcome.Unchanged,
                                Message = "이미 등록된 덱(Deck 일치) — 변경 없음",
                                Deck = deck, EntryName = ReadStringProperty(obj, "name"), BotsJsonPath = botsPath
                            };
                    }
                    var entryName = ReadStringProperty(obj, "name");
                    if (entryName.Length > 0 && nameCandidates.Contains(entryName))
                        return new LegacyBotsSyncResult
                        {
                            Outcome = LegacyBotsSyncOutcome.Unchanged,
                            Message = "이미 등록된 봇(Name 일치) — 변경 없음",
                            Deck = deck, EntryName = entryName, BotsJsonPath = botsPath
                        };
                }

                var newName = engine.Length > 0 ? engine : deck;
                if (newName.StartsWith("AI_", StringComparison.OrdinalIgnoreCase))
                    newName = newName[3..].Trim();
                if (newName.Length == 0) newName = deck;

                var newEntry = new JsonObject
                {
                    ["name"] = newName,
                    ["deck"] = deck,
                    ["difficulty"] = DefaultDifficulty,
                    ["masterRules"] = new JsonArray { DefaultMasterRule }
                };
                bots.Add(newEntry);

                var json = bots.ToJsonString(WriteOpts);
                json = json.Replace("\r\n", "\n").Replace("\n", "\r\n");

                var backupPath = botsPath + BackupSuffix;
                var tmpPath = botsPath + ".tmp";
                try
                {
                    File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
                    // 고정 이름 1개만 유지(타임스탬프 파일 무한 증식 방지)
                    File.Copy(botsPath, backupPath, true);
                    try
                    {
                        File.Replace(tmpPath, botsPath, null);
                    }
                    catch
                    {
                        File.Move(tmpPath, botsPath, true);
                    }
                }
                catch (Exception ex)
                {
                    try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                    return new LegacyBotsSyncResult
                    {
                        Outcome = LegacyBotsSyncOutcome.Failed,
                        Message = "저장 실패 — 원본 유지: " + ex.Message,
                        Deck = deck, EntryName = newName, BotsJsonPath = botsPath, BackupPath = backupPath
                    };
                }

                return new LegacyBotsSyncResult
                {
                    Outcome = LegacyBotsSyncOutcome.Added,
                    Message = "레거시 bots.json 자동 갱신됨",
                    Deck = deck, EntryName = newName, BotsJsonPath = botsPath, BackupPath = backupPath
                };
            }
            catch (Exception ex)
            {
                return new LegacyBotsSyncResult { Outcome = LegacyBotsSyncOutcome.Failed, Message = "예외 — 무시: " + ex.Message };
            }
        }

        private static string ReadStringProperty(JsonObject obj, string propertyName)
        {
            foreach (var kv in obj)
            {
                if (!string.Equals(kv.Key, propertyName, StringComparison.OrdinalIgnoreCase)) continue;
                if (kv.Value is JsonValue v && v.TryGetValue<string>(out var s)) return (s ?? "").Trim();
                return "";
            }
            return "";
        }
    }
}
