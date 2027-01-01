using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using WindBotAIEditor.Models;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// WindBot 설치 폴더를 다룬다.
    /// 확인된 실제 구조:
    ///   WindBot/bots.json          → EDOPro 로비 AI 리스트 (name/deck/difficulty/masterRules)
    ///   WindBot/Decks/AI_*.ydk     → 덱 레시피
    ///   WindBot/Executors/*.dll    → 커스텀 AI 엔진 (Executor 파생 클래스)
    ///   WindBot/Dialogs/*.json     → 대사
    /// </summary>
    public class WindBotProject
    {
        public string Root { get; }

        public WindBotProject(string root) => Root = root;

        /// <summary>R16: 이 프로젝트의 런타임 타깃. Iceygo = 포터블 runtime\windbot-iceygo 루트.</summary>
        public BuildTarget Target { get; set; } = BuildTarget.Legacy;

        /// <summary>포터블(iceygo) 런타임 루트인가.</summary>
        public bool IsPortable => Target == BuildTarget.Iceygo;

        public string BotsJson => Path.Combine(Root, "bots.json");
        public string DecksDir => Path.Combine(Root, "Decks");
        public string ExecutorsDir => Path.Combine(Root, "Executors");
        public string DialogsDir => Path.Combine(Root, "Dialogs");
        public string SidesDir => Path.Combine(Root, "Sides");
        public string WindBotExe => Path.Combine(Root, "WindBot.exe");
        public string WindBotConfig => Path.Combine(Root, "WindBot.exe.config");
        public string ExecutorBaseDll => Path.Combine(Root, "ExecutorBase.dll");
        public string YgoSharpOcgDll => Path.Combine(Root, "YGOSharp.OCGWrapper.dll");
        public string YgoSharpNetDll => Path.Combine(Root, "YGOSharp.Network.dll");

        public static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        // ---------- bots.json ----------

        public List<BotEntry> LoadBots()
        {
            if (!File.Exists(BotsJson))
                throw new FileNotFoundException("bots.json 을 찾을 수 없습니다.", BotsJson);
            var text = File.ReadAllText(BotsJson, Encoding.UTF8);
            return JsonSerializer.Deserialize<List<BotEntry>>(text, JsonOpts) ?? new List<BotEntry>();
        }

        public void SaveBots(IEnumerable<BotEntry> bots)
        {
            var list = bots.ToList();
            var json = JsonSerializer.Serialize(list, JsonOpts);
            // 원본과 동일한 개행 스타일 유지 (CRLF)
            File.WriteAllText(BotsJson, json.Replace("\n", "\r\n"), new UTF8Encoding(false));
        }

        // ---------- Decks ----------

        public string[] ListDecks()
        {
            if (!Directory.Exists(DecksDir)) return Array.Empty<string>();
            return Directory.GetFiles(DecksDir, "*.ydk")
                .Select(Path.GetFileName)
                .Where(n => n != null)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray()!;
        }

        /// <summary>"ABC" → AI_ABC.ydk 경로</summary>
        public string DeckPath(string deckName)
        {
            var name = deckName.EndsWith(".ydk", StringComparison.OrdinalIgnoreCase)
                ? deckName
                : (deckName.StartsWith("AI_", StringComparison.OrdinalIgnoreCase) ? deckName : "AI_" + deckName) + ".ydk";
            return Path.Combine(DecksDir, name);
        }

        public string ReadDeck(string deckName) => File.ReadAllText(DeckPath(deckName), Encoding.UTF8);

        public void WriteDeck(string deckName, string content)
        {
            Directory.CreateDirectory(DecksDir);
            File.WriteAllText(DeckPath(deckName), content.Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(false));
        }

        /// <summary>
        /// ydk 섹션 마커 판정. 실제 ydk 는 "#main / #extra / !side" 이다.
        /// (예전 코드가 "#!side" 만 검사해서 사이드 덱이 엑스트라로 집계되던 버그가 있었다)
        /// </summary>
        public static string? SectionOf(string line)
        {
            var t = (line ?? "").Trim();
            if (t.Length == 0) return null;
            var l = t.ToLowerInvariant();
            if (l.StartsWith("#main")) return "main";
            if (l.StartsWith("#extra")) return "extra";
            if (l.StartsWith("!side") || l.StartsWith("#!side") || l.StartsWith("#side")) return "side";
            return null;
        }

        /// <summary>카드 ID 가 아닌 주석/마커 줄인지</summary>
        public static bool IsCommentOrMarker(string line)
        {
            var t = (line ?? "").Trim();
            if (t.Length == 0) return true;
            return t.StartsWith("#") || t.StartsWith("!");
        }

        /// <summary>ydk 문자열에서 카드 ID 개수(중복 포함) 세기</summary>
        public static (int main, int extra, int side) CountDeck(string content)
        {
            int main = 0, extra = 0, side = 0;
            var section = "main";
            foreach (var raw in content.Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                var sec = SectionOf(line);
                if (sec != null) { section = sec; continue; }
                if (IsCommentOrMarker(line)) continue;
                if (!int.TryParse(line, out _)) continue;
                if (section == "extra") extra++;
                else if (section == "side") side++;
                else main++;
            }
            return (main, extra, side);
        }

        // ---------- Executors ----------

        public string[] ListExecutors()
        {
            if (!Directory.Exists(ExecutorsDir)) return Array.Empty<string>();
            return Directory.GetFiles(ExecutorsDir, "*.dll")
                .Select(Path.GetFileName)
                .Where(n => n != null)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray()!;
        }

        public void EnsureExecutorsDir() => Directory.CreateDirectory(ExecutorsDir);

        // ---------- Dialogs ----------

        public string[] ListDialogs()
        {
            if (!Directory.Exists(DialogsDir)) return Array.Empty<string>();
            return Directory.GetFiles(DialogsDir, "*.json")
                .Select(Path.GetFileName)
                .Where(n => n != null)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray()!;
        }

        // ---------- 검증 ----------

        public class Issue
        {
            public string Level { get; set; } = "info";   // error | warn | info | ok
            public string Message { get; set; } = "";
            public override string ToString() => $"[{Level}] {Message}";
        }

        public List<Issue> Validate()
        {
            return IsPortable ? ValidatePortable() : ValidateLegacy();
        }

        /// <summary>
        /// R16 포터블(iceygo) 런타임 검증 — bots.json/ExecutorBase.dll 은 없다.
        /// 필수: WindBot.exe · WindBot.exe.config · .NET 4.8 · csc.exe · Executors/Decks/Sides/Dialogs · Sides/*.json 무결성.
        /// </summary>
        public List<Issue> ValidatePortable()
        {
            var issues = new List<Issue>();

            if (!File.Exists(WindBotExe))
                issues.Add(new Issue { Level = "error", Message = $"WindBot.exe 없음: {WindBotExe}" });
            else
                issues.Add(new Issue { Level = "ok", Message = "WindBot.exe 확인" });

            if (!File.Exists(WindBotConfig))
                issues.Add(new Issue { Level = "error", Message = "WindBot.exe.config 없음 — net48 런타임 설정" });
            else
                issues.Add(new Issue { Level = "ok", Message = "WindBot.exe.config 확인" });

            if (!RuntimeLocator.IsDotNet48Installed(out var release))
                issues.Add(new Issue { Level = "error", Message = ".NET Framework 4.8 런타임이 필요합니다 (NDP\\v4\\Full Release=" + release + " < 528040)" });
            else
                issues.Add(new Issue { Level = "ok", Message = ".NET Framework 4.8 확인 (Release " + release + ")" });

            if (!File.Exists(RuntimeLocator.CscPath))
                issues.Add(new Issue { Level = "error", Message = "csc.exe 없음: " + RuntimeLocator.CscPath });
            else
                issues.Add(new Issue { Level = "ok", Message = "csc.exe 확인 (C#5 컴파일러)" });

            foreach (var dir in new[] { DecksDir, DialogsDir, ExecutorsDir, SidesDir })
            {
                if (Directory.Exists(dir))
                    issues.Add(new Issue { Level = "ok", Message = Path.GetFileName(dir) + "/ 확인" });
                else
                    issues.Add(new Issue { Level = "warn", Message = Path.GetFileName(dir) + "/ 폴더 없음: " + dir });
            }

            var executors = ListExecutors();
            issues.Add(new Issue
            {
                Level = executors.Length > 0 ? "ok" : "info",
                Message = $"Executors: {executors.Length}개" + (executors.Length > 0 ? " → " + string.Join(", ", executors) : " (비어 있음)")
            });

            // 덱 장수 검사
            var checkedDecks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void CheckDeck(string deckPath)
            {
                if (!checkedDecks.Add(deckPath)) return;
                try
                {
                    var content = File.ReadAllText(deckPath, Encoding.UTF8);
                    var (main, extra, side) = CountDeck(content);
                    var name = Path.GetFileName(deckPath);
                    if (main < 40 || main > 60)
                        issues.Add(new Issue { Level = "warn", Message = $"덱 '{name}' 메인 덱 {main}장 (정상 40~60장)" });
                    if (extra > 15)
                        issues.Add(new Issue { Level = "warn", Message = $"덱 '{name}' 엑스트라 덱 {extra}장 (최대 15장)" });
                    if (side > 15)
                        issues.Add(new Issue { Level = "warn", Message = $"덱 '{name}' 사이드 덱 {side}장 (최대 15장)" });
                }
                catch (Exception ex)
                {
                    issues.Add(new Issue { Level = "warn", Message = $"덱 '{Path.GetFileName(deckPath)}' 읽기 실패: {ex.Message}" });
                }
            }

            foreach (var d in ListDecks())
                CheckDeck(Path.Combine(DecksDir, d));

            // Sides/*.json 스키마 v1 + 대응 덱 무결성
            if (Directory.Exists(SidesDir))
            {
                var sideFiles = Directory.GetFiles(SidesDir, "*.json");
                issues.Add(new Issue { Level = "info", Message = $"Sides: {sideFiles.Length}개 파일" });
                foreach (var sf in sideFiles)
                {
                    var fn = Path.GetFileName(sf);
                    if (!SideboardRulesService.TryLoad(sf, out var doc, out var err))
                    {
                        issues.Add(new Issue { Level = "error", Message = $"사이드 '{fn}' 로드 실패: {err}" });
                        continue;
                    }
                    var shortName = Path.GetFileNameWithoutExtension(sf);
                    var deckPath = Path.Combine(DecksDir, "AI_" + shortName + ".ydk");
                    var deckText = File.Exists(deckPath) ? SafeRead(deckPath) : null;
                    var vr = SideboardRulesService.ValidateAgainstDeck(doc, deckText);
                    if (deckText == null)
                        vr.Warnings.Add("대응 덱 없음: AI_" + shortName + ".ydk");
                    if (vr.Errors.Count == 0)
                        issues.Add(new Issue
                        {
                            Level = "ok",
                            Message = $"사이드 '{fn}' 스키마 v1 · 규칙 {doc.Rules.Count}개" +
                                      (vr.Warnings.Count > 0 ? " (경고 " + vr.Warnings.Count + ")" : " · 무결성 OK")
                        });
                    else
                        foreach (var e in vr.Errors.Take(5))
                            issues.Add(new Issue { Level = "error", Message = $"사이드 '{fn}': {e}" });
                }
            }

            return issues;
        }

        private static string SafeRead(string path)
        {
            try { return File.ReadAllText(path, Encoding.UTF8); } catch { return ""; }
        }

        private List<Issue> ValidateLegacy()
        {
            var issues = new List<Issue>();

            if (!File.Exists(WindBotExe))
                issues.Add(new Issue { Level = "error", Message = $"WindBot.exe 없음: {WindBotExe}" });
            else
                issues.Add(new Issue { Level = "ok", Message = "WindBot.exe 확인" });

            if (!File.Exists(ExecutorBaseDll))
                issues.Add(new Issue { Level = "error", Message = "ExecutorBase.dll 없음 — 커스텀 엔진 컴파일에 필요" });
            else
                issues.Add(new Issue { Level = "ok", Message = "ExecutorBase.dll 확인" });

            List<BotEntry> bots;
            try
            {
                bots = LoadBots();
                issues.Add(new Issue { Level = "ok", Message = $"bots.json 로드: {bots.Count}개 항목" });
            }
            catch (Exception ex)
            {
                issues.Add(new Issue { Level = "error", Message = "bots.json 로드 실패: " + ex.Message });
                return issues;
            }

            var executors = ListExecutors();
            issues.Add(new Issue
            {
                Level = executors.Length > 0 ? "ok" : "warn",
                Message = $"Executors: {executors.Length}개" + (executors.Length > 0 ? " → " + string.Join(", ", executors) : " (없음 — 기본 51개 엔진만 동작)")
            });

            // 2026-12-22 (P2-6): 중복 봇 이름 검사
            foreach (var g in bots.Where(b => !string.IsNullOrWhiteSpace(b.Name))
                                  .GroupBy(b => b.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                                  .Where(g => g.Count() > 1))
                issues.Add(new Issue { Level = "warn", Message = $"봇 이름 중복: \"{g.Key}\" ({g.Count()}개 항목)" });

            // 덱 장수 검사 (메인 40~60 / 엑스트라·사이드 최대 15) — 같은 파일은 한 번만 검사
            var checkedDecks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void CheckDeckCounts(string deckPath)
            {
                if (!checkedDecks.Add(deckPath)) return;
                try
                {
                    var content = File.ReadAllText(deckPath, Encoding.UTF8);
                    var (main, extra, side) = CountDeck(content);
                    var name = Path.GetFileName(deckPath);
                    if (main < 40 || main > 60)
                        issues.Add(new Issue { Level = "warn", Message = $"덱 '{name}' 메인 덱 {main}장 (정상 40~60장)" });
                    if (extra > 15)
                        issues.Add(new Issue { Level = "warn", Message = $"덱 '{name}' 엑스트라 덱 {extra}장 (최대 15장)" });
                    if (side > 15)
                        issues.Add(new Issue { Level = "warn", Message = $"덱 '{name}' 사이드 덱 {side}장 (최대 15장)" });
                }
                catch (Exception ex)
                {
                    issues.Add(new Issue { Level = "warn", Message = $"덱 '{Path.GetFileName(deckPath)}' 읽기 실패: {ex.Message}" });
                }
            }

            foreach (var b in bots)
            {
                if (string.IsNullOrWhiteSpace(b.Name))
                    issues.Add(new Issue { Level = "warn", Message = $"이름이 빈 항목 (deck={b.Deck})" });

                var deckPath = DeckPath(b.Deck);
                if (!File.Exists(deckPath))
                    issues.Add(new Issue { Level = "error", Message = $"'{b.Name}' 덱 파일 없음: {Path.GetFileName(deckPath)}" });
                else
                    CheckDeckCounts(deckPath);
            }

            var deckFiles = ListDecks();
            issues.Add(new Issue { Level = "info", Message = $"Decks: {deckFiles.Length}개 파일" });
            foreach (var d in deckFiles)
            {
                var full = Path.Combine(DecksDir, d);
                if (File.Exists(full)) CheckDeckCounts(full);
            }

            // 커스텀 엔진(Executors/*.dll) ↔ bots.json deck 이름 연결 검사
            // WindBot 은 "<deck>Executor" 타입을 찾아 덱을 구성하므로 두 이름이 일치해야 한다.
            foreach (var dll in executors)
            {
                var clsName = Path.GetFileNameWithoutExtension(dll);
                var baseName = clsName;
                if (baseName == null) continue;
                if (baseName.EndsWith("Executor", StringComparison.OrdinalIgnoreCase))
                    baseName = baseName[..^"Executor".Length];

                if (!bots.Any(b => string.Equals(b.Deck, baseName, StringComparison.OrdinalIgnoreCase)))
                    issues.Add(new Issue
                    {
                        Level = "warn",
                        Message = $"엔진 '{dll}' 에 대응하는 bots.json 항목이 없습니다 (deck=\"{baseName}\" 필요)"
                    });
                else
                    issues.Add(new Issue { Level = "ok", Message = $"엔진 '{dll}' ↔ bot deck \"{baseName}\" 연결됨" });

                // 2026-12-22 (P2-6): DLL 빌드 스탬프 신선도 — _src/<cls>.rules.json 해시와 build.json 비교
                var srcDir = Path.Combine(ExecutorsDir, "_src");
                var stem = clsName!;
                var rulesPath = Path.Combine(srcDir, stem + ".rules.json");
                if (!File.Exists(rulesPath))
                {
                    var alt = Path.Combine(srcDir, baseName + ".rules.json");
                    if (File.Exists(alt)) { stem = baseName; rulesPath = alt; }
                }
                if (File.Exists(rulesPath))
                {
                    var stampPath = Path.Combine(srcDir, stem + ".build.json");
                    if (!File.Exists(stampPath))
                    {
                        issues.Add(new Issue
                        {
                            Level = "warn",
                            Message = $"DLL 스탬프 없음: '{dll}' — 규칙 '{stem}.rules.json' 있음 ([생성 + 컴파일] 필요)"
                        });
                    }
                    else
                    {
                        try
                        {
                            var stamp = File.ReadAllText(stampPath, Encoding.UTF8);
                            var stamped = "";
                            try
                            {
                                using var doc = JsonDocument.Parse(stamp);
                                if (doc.RootElement.TryGetProperty("rulesSha256", out var h))
                                    stamped = h.GetString() ?? "";
                            }
                            catch { }
                            var current = PluginBuilder.Sha256File(rulesPath);
                            if (stamped.Length == 0 || !string.Equals(stamped.Trim(), current, StringComparison.OrdinalIgnoreCase))
                                issues.Add(new Issue
                                {
                                    Level = "warn",
                                    Message = $"DLL 스탬프 신선도: '{dll}' 이 규칙 '{stem}.rules.json' 보다 오래됐습니다 ([생성 + 컴파일] 필요)"
                                });
                            else
                                issues.Add(new Issue { Level = "ok", Message = $"DLL 스탬프 최신: '{dll}'" });
                        }
                        catch (Exception ex)
                        {
                            issues.Add(new Issue { Level = "warn", Message = $"DLL 스탬프 읽기 실패: '{dll}' — {ex.Message}" });
                        }
                    }
                }
            }


            // 봇이 참조하지 않는 덱
            var usedDecks = bots.Select(b => Path.GetFileName(DeckPath(b.Deck))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var d in deckFiles.Where(d => !usedDecks.Contains(d)))
                issues.Add(new Issue { Level = "info", Message = $"봇 미등록 덱: {d}" });

            return issues;
        }
    }
}

