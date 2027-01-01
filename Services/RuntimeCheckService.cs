using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// R16: --runtime-check / --bundle-verify 공용 진단 서비스.
    /// </summary>
    public static class RuntimeCheckService
    {
        public sealed class CheckItem
        {
            public string Name { get; set; } = "";
            /// <summary>ok | warn | fail</summary>
            public string Status { get; set; } = "ok";
            public string Detail { get; set; } = "";
        }

        public sealed class RuntimeCheckResult
        {
            public string RuntimeDir { get; set; } = "";
            public string ExePath { get; set; } = "";
            public List<CheckItem> Items { get; } = new();
            public int FailCount => Items.Count(i => i.Status == "fail");
            public int WarnCount => Items.Count(i => i.Status == "warn");
            public bool Ok => FailCount == 0 && WarnCount == 0;
            public string ExitLabel => Ok ? "OK" : "FAIL(" + FailCount + " fail / " + WarnCount + " warn)";
        }

        public sealed class BundleVerifyResult
        {
            public string Target { get; set; } = "";
            public List<string> Problems { get; } = new();
            public List<string> Info { get; } = new();
            public bool Ok => Problems.Count == 0;
        }

        public sealed class ManifestItem
        {
            public long Size { get; set; }
            public string Md5 { get; set; } = "";
        }

        public sealed class RuntimeManifest
        {
            public int SchemaVersion { get; set; } = 1;
            public string BuiltAt { get; set; } = "";
            public string RuntimeName { get; set; } = "windbot-iceygo";
            public string TargetFramework { get; set; } = "net48";
            public Dictionary<string, ManifestItem> Files { get; set; } = new();
        }

        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()
        };

        // ---------- --runtime-check ----------

        public static RuntimeCheckResult RuntimeCheck(string? iceygoExe = null)
        {
            var res = new RuntimeCheckResult();
            var exe = iceygoExe;
            if (string.IsNullOrWhiteSpace(exe))
                exe = RuntimeLocator.ResolveIceygoExe();
            if (string.IsNullOrWhiteSpace(exe))
            {
                res.Items.Add(new CheckItem { Name = "WindBot.exe", Status = "fail", Detail = "iceygo WindBot.exe 경로를 찾지 못했습니다 (--iceygo-exe / WINDBOT_ICEYGO_EXE / 설정 / runtime\\windbot-iceygo)" });
                return res;
            }
            try { exe = Path.GetFullPath(exe!); } catch { }
            res.ExePath = exe!;
            var dir = Path.GetDirectoryName(exe!) ?? ".";
            res.RuntimeDir = dir;

            // 1) WindBot.exe
            if (File.Exists(exe!))
            {
                var fi = new FileInfo(exe!);
                res.Items.Add(new CheckItem { Name = "WindBot.exe", Status = "ok", Detail = fi.Length + " B · MD5 " + RuntimeLocator.Md5File(exe!) });
            }
            else res.Items.Add(new CheckItem { Name = "WindBot.exe", Status = "fail", Detail = "없음: " + exe });

            // 2) WindBot.exe.config
            var config = Path.Combine(dir, "WindBot.exe.config");
            if (File.Exists(config))
                res.Items.Add(new CheckItem { Name = "WindBot.exe.config", Status = "ok", Detail = new FileInfo(config).Length + " B · MD5 " + RuntimeLocator.Md5File(config) });
            else
                res.Items.Add(new CheckItem { Name = "WindBot.exe.config", Status = "fail", Detail = "없음: " + config });

            // 3) manifest.json MD5
            var manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath))
            {
                res.Items.Add(new CheckItem { Name = "manifest.json", Status = "warn", Detail = "없음: " + manifestPath });
            }
            else
            {
                try
                {
                    var manifest = JsonSerializer.Deserialize<RuntimeManifest>(File.ReadAllText(manifestPath, Encoding.UTF8), JsonOpts);
                    if (manifest?.Files == null || manifest.Files.Count == 0)
                        res.Items.Add(new CheckItem { Name = "manifest.json", Status = "fail", Detail = "files 항목이 비어 있습니다" });
                    else
                    {
                        var bad = new List<string>();
                        foreach (var kv in manifest.Files)
                        {
                            var full = Path.Combine(dir, kv.Key.Replace('/', Path.DirectorySeparatorChar));
                            if (!File.Exists(full)) { bad.Add(kv.Key + " 없음"); continue; }
                            var fi = new FileInfo(full);
                            if (kv.Value.Size > 0 && fi.Length != kv.Value.Size) bad.Add(kv.Key + " 크기 " + fi.Length + "≠" + kv.Value.Size);
                            var md5 = RuntimeLocator.Md5File(full);
                            if (!string.Equals(md5, kv.Value.Md5, StringComparison.OrdinalIgnoreCase))
                                bad.Add(kv.Key + " MD5 " + md5 + "≠" + kv.Value.Md5);
                        }
                        if (bad.Count == 0)
                            res.Items.Add(new CheckItem { Name = "manifest.json", Status = "ok", Detail = "MD5 일치 " + manifest.Files.Count + "개" });
                        else
                            res.Items.Add(new CheckItem { Name = "manifest.json", Status = "fail", Detail = string.Join("; ", bad.Take(5)) });
                    }
                }
                catch (Exception ex)
                {
                    res.Items.Add(new CheckItem { Name = "manifest.json", Status = "fail", Detail = "판독 실패: " + ex.Message });
                }
            }

            // 4) .NET Framework 4.8
            var has48 = RuntimeLocator.IsDotNet48Installed(out var release);
            res.Items.Add(new CheckItem
            {
                Name = ".NET Framework 4.8",
                Status = has48 ? "ok" : "fail",
                Detail = "NDP\\v4\\Full Release=" + release + (has48 ? " (≥528040)" : " (<528040 — net48 런타임 필요)")
            });

            // 5) csc.exe
            if (File.Exists(RuntimeLocator.CscPath))
                res.Items.Add(new CheckItem { Name = "csc.exe", Status = "ok", Detail = RuntimeLocator.CscPath });
            else
                res.Items.Add(new CheckItem { Name = "csc.exe", Status = "fail", Detail = "없음: " + RuntimeLocator.CscPath });

            // 6) 디렉토리
            foreach (var sub in new[] { "Decks", "Dialogs", "Executors", "Sides" })
            {
                var p = Path.Combine(dir, sub);
                if (Directory.Exists(p))
                    res.Items.Add(new CheckItem { Name = sub + "/", Status = "ok", Detail = "확인" });
                else
                    res.Items.Add(new CheckItem { Name = sub + "/", Status = "warn", Detail = "없음: " + p });
            }

            // 7) Sides/*.json 스키마 v1 + 대응 덱 장수 검증 (CDB 읽기 전용 — 없으면 타입 검사 완화)
            var cdbSource = RuntimeLocator.ResolveCdbSources(dir);
            if (cdbSource.IsOpen)
            {
                try { CardDatabase.Instance.OpenMany(cdbSource.Files); } catch { }
            }

            var sidesDir = Path.Combine(dir, "Sides");
            if (Directory.Exists(sidesDir))
            {
                var files = Directory.GetFiles(sidesDir, "*.json").OrderBy(x => x).ToArray();
                if (files.Length == 0)
                    res.Items.Add(new CheckItem { Name = "Sides/*.json", Status = "ok", Detail = "0개 (no-change)" });
                foreach (var sf in files)
                {
                    var fn = Path.GetFileName(sf);
                    if (!SideboardRulesService.TryLoad(sf, out var doc, out var err))
                    {
                        res.Items.Add(new CheckItem { Name = "Sides/" + fn, Status = "fail", Detail = "로드 실패: " + err });
                        continue;
                    }
                    var vr = SideboardRulesService.ValidateDocument(doc);
                    var shortName = Path.GetFileNameWithoutExtension(sf);
                    var deckPath = Path.Combine(dir, "Decks", "AI_" + shortName + ".ydk");
                    if (!File.Exists(deckPath))
                    {
                        vr.Warnings.Add("대응 덱 없음: AI_" + shortName + ".ydk");
                    }
                    else
                    {
                        var deckText = File.ReadAllText(deckPath, Encoding.UTF8);
                        var vr2 = SideboardRulesService.ValidateAgainstDeck(doc, deckText);
                        vr.Errors.AddRange(vr2.Errors);
                        foreach (var w in vr2.Warnings) if (!vr.Warnings.Contains(w)) vr.Warnings.Add(w);
                    }
                    if (vr.Errors.Count > 0)
                        res.Items.Add(new CheckItem { Name = "Sides/" + fn, Status = "fail", Detail = string.Join("; ", vr.Errors.Take(3)) });
                    else if (vr.Warnings.Count > 0)
                        res.Items.Add(new CheckItem { Name = "Sides/" + fn, Status = "warn", Detail = "규칙 " + doc.Rules.Count + " · " + string.Join("; ", vr.Warnings.Take(3)) });
                    else
                        res.Items.Add(new CheckItem { Name = "Sides/" + fn, Status = "ok", Detail = "스키마 v1 · 규칙 " + doc.Rules.Count + " · 덱 무결성 OK" });
                }
            }
            return res;
        }

        // ---------- --bundle-verify ----------

        public static readonly string[] BundleRequiredFiles =
        {
            "WindBotAIEditor.exe",
            "runtime/windbot-iceygo/WindBot.exe",
            "runtime/windbot-iceygo/WindBot.exe.config",
            "runtime/windbot-iceygo/manifest.json",
            "compat/WindBotCompat.dll",
            "MANUAL.md",
            "QUICKSTART.txt"
        };

        /// <summary>bundle 내 상대경로가 배포 금지 패턴인지.</summary>
        public static bool IsForbiddenBundlePath(string relPath, out string reason)
        {
            reason = "";
            var rel = (relPath ?? "").Replace('\\', '/').TrimStart('/');
            var name = rel.Contains('/') ? rel.Substring(rel.LastIndexOf('/') + 1) : rel;
            var lower = rel.ToLowerInvariant();
            var lname = name.ToLowerInvariant();
            // R17: 런타임 Executors/_src 의 정본 <클래스>.rules.json 은 번들 허용(명시).
            //      .bak* 는 아래 금지 규칙이 계속 차단하므로 여기서 먼저 반환하지 않는다.
            if (lower.Contains("executors/_src/") && lname.EndsWith(".rules.json") && !lname.Contains(".bak")) return false;
            if (lname.Contains(".bak"))
            { reason = "백업 파일"; return true; }
            if (lname.EndsWith(".pdb")) { reason = "PDB"; return true; }
            if (lname.EndsWith(".log") || lname == "duel-log.txt") { reason = "로그"; return true; }
            // R17: 편집기 빌드 부산물(.build.json)과 C# 소스(.cs)는 번들 금지 (dist samples/*.cs 예제는 예외)
            if (lname.EndsWith(".build.json")) { reason = "빌드 스탬프"; return true; }
            if (lname.EndsWith(".cs") && !lower.StartsWith("samples/")) { reason = "소스 파일"; return true; }
            if (lname == "settings.json") { reason = "사용자 설정"; return true; }
            if (lname.EndsWith(".key") || lname.EndsWith(".pem") || lname.EndsWith(".pfx") || lname == ".env")
            { reason = "비밀/인증서 파일"; return true; }
            if (lower == "install-assets/botinstaller.cs" || lower == "install-assets/botinstaller.exe")
            { reason = "설치 프로그램 소스/빌드"; return true; }
            if (lower.StartsWith("install-assets/carddata/")) { reason = "개발용 카드 데이터"; return true; }
            if (lower.StartsWith("docs/tutorial/shots/")) { reason = "원본 스크린샷"; return true; }
            if (lower.StartsWith("logs/") || lower.StartsWith("_backup/")) { reason = "런타임 로그/백업"; return true; }
            return false;
        }

        private sealed class BundleEntry
        {
            public string Rel { get; set; } = "";
            public long Size { get; set; }
            public Func<string, byte[]> Read { get; set; } = _ => Array.Empty<byte>();
            public bool Exists => Read != null;
        }

        public static BundleVerifyResult BundleVerify(string target)
        {
            var res = new BundleVerifyResult { Target = target };
            if (string.IsNullOrWhiteSpace(target))
            {
                res.Problems.Add("대상 경로가 비어 있습니다");
                return res;
            }
            ZipArchive? openZip = null;
            try
            {
                var full = Path.GetFullPath(target);
                var map = new Dictionary<string, BundleEntry>(StringComparer.OrdinalIgnoreCase);
                if (Directory.Exists(full))
                {
                    var root = full.TrimEnd('\\', '/');
                    foreach (var f in Directory.GetFiles(full, "*", SearchOption.AllDirectories))
                    {
                        var rel = f.Substring(root.Length + 1).Replace('\\', '/');
                        var fi = new FileInfo(f);
                        var path = f;
                        map[rel] = new BundleEntry { Rel = rel, Size = fi.Length, Read = _ => File.ReadAllBytes(path) };
                    }
                }
                else if (File.Exists(full) && full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    // ZIP 은 manifest 검증까지 열어 둔다(항목 스트림을 나중에 읽으므로 using 으로 조기 Dispose 금지)
                    openZip = ZipFile.OpenRead(full);
                    foreach (var e in openZip.Entries)
                    {
                        if (e.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                        var rel = e.FullName.Replace('\\', '/');
                        var entry = e;
                        map[rel] = new BundleEntry
                        {
                            Rel = rel,
                            Size = entry.Length,
                            Read = _ =>
                            {
                                using var s = entry.Open();
                                using var ms = new MemoryStream();
                                s.CopyTo(ms);
                                return ms.ToArray();
                            }
                        };
                    }
                }
                else
                {
                    res.Problems.Add("대상이 폴더 또는 .zip 이 아닙니다: " + full);
                    return res;
                }

                // 1) 필수 파일
                foreach (var req in BundleRequiredFiles)
                {
                    if (map.ContainsKey(req)) res.Info.Add("필수 OK: " + req);
                    else res.Problems.Add("필수 파일 없음: " + req);
                }

                // 2) 금지 패턴 0건
                foreach (var rel in map.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    if (IsForbiddenBundlePath(rel, out var why))
                        res.Problems.Add("금지 파일: " + rel + " (" + why + ")");
                }

                // 3) runtime manifest 검증
                const string manifestRel = "runtime/windbot-iceygo/manifest.json";
                if (map.TryGetValue(manifestRel, out var manEntry))
                {
                    try
                    {
                        var manifest = JsonSerializer.Deserialize<RuntimeManifest>(
                            Encoding.UTF8.GetString(manEntry.Read(manifestRel)), JsonOpts);
                        if (manifest?.Files == null || manifest.Files.Count == 0)
                            res.Problems.Add("runtime manifest.json: files 항목이 비어 있습니다");
                        else
                        {
                            var checkedN = 0;
                            foreach (var kv in manifest.Files)
                            {
                                var rel = "runtime/windbot-iceygo/" + kv.Key.Replace('\\', '/').TrimStart('/');
                                if (!map.TryGetValue(rel, out var be))
                                {
                                    res.Problems.Add("manifest 항목 파일 없음: " + rel);
                                    continue;
                                }
                                if (be.Size != kv.Value.Size)
                                    res.Problems.Add("manifest 크기 불일치: " + rel + " (" + be.Size + "≠" + kv.Value.Size + ")");
                                var bytes = be.Read(rel);
                                var md5 = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(bytes));
                                if (!string.Equals(md5, kv.Value.Md5, StringComparison.OrdinalIgnoreCase))
                                    res.Problems.Add("manifest MD5 불일치: " + rel + " (" + md5 + "≠" + kv.Value.Md5 + ")");
                                checkedN++;
                            }
                            if (checkedN > 0) res.Info.Add("manifest 검증: " + checkedN + "개 항목 MD5 일치");
                        }
                    }
                    catch (Exception ex)
                    {
                        res.Problems.Add("runtime manifest.json 판독 실패: " + ex.Message);
                    }
                }

                res.Info.Add("총 엔트리 " + map.Count + "개");
            }
            catch (Exception ex)
            {
                res.Problems.Add("검증 중 예외: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try { openZip?.Dispose(); } catch { }
            }
            return res;
        }

        /// <summary>dist 런타임용 manifest.json 생성 도우미 — 지정 폴더의 파일 목록으로 manifest 를 만든다.</summary>
        public static RuntimeManifest BuildManifest(string runtimeDir, IEnumerable<string> relativeFiles, string builtAt = null)
        {
            var manifest = new RuntimeManifest
            {
                BuiltAt = string.IsNullOrWhiteSpace(builtAt) ? DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") : builtAt
            };
            foreach (var rel in relativeFiles)
            {
                var full = Path.Combine(runtimeDir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full)) continue;
                manifest.Files[rel.Replace('\\', '/')] = new ManifestItem
                {
                    Size = new FileInfo(full).Length,
                    Md5 = RuntimeLocator.Md5File(full)
                };
            }
            return manifest;
        }

        public static void WriteManifest(string runtimeDir, RuntimeManifest manifest)
        {
            File.WriteAllText(Path.Combine(runtimeDir, "manifest.json"),
                JsonSerializer.Serialize(manifest, JsonOpts), new UTF8Encoding(false));
        }
    }
}
