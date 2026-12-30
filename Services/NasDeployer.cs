using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using WindBotAIEditor.Models;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// P1-11 (2026-12-22): PC ↔ NAS 봇 동기화·해시 검증 CLI 백엔드 (`--deploy-nas`).
    /// <para>절차: 로컬 DLL/덱 SHA-256·MD5 계산 → (apply 시) NAS 원격 `.bak-시각` 백업 → `scp -O` 업로드 →
    /// 원격 md5sum/sha256sum 과 로컬 해시 비교. **실행 중 프로세스는 절대 종료하지 않는다.**</para>
    /// <para>안전 기본값: <see cref="Deploy"/> 의 apply=false 는 dry-run(계획·해시만 출력)이며,
    /// 실제 업로드는 호출자가 apply=true 를 명시해야 한다.</para>
    /// </summary>
    public static class NasDeployer
    {
        public sealed class NasFileHash
        {
            public string Role { get; set; } = "";          // rules | source | stamp | dll | deck
            public string LocalPath { get; set; } = "";
            public string RemotePath { get; set; } = "";
            public bool Upload { get; set; }
            public bool Exists { get; set; }
            public long Size { get; set; }
            public string Sha256 { get; set; } = "";
            public string Md5 { get; set; } = "";
        }

        public sealed class NasDeployResult
        {
            public bool Ok { get; set; }
            public bool DryRun { get; set; } = true;
            public string RulesPath { get; set; } = "";
            public string WindBotRoot { get; set; } = "";
            public string Engine { get; set; } = "";
            public string ClassName { get; set; } = "";
            public string Host { get; set; } = "";
            public int Port { get; set; }
            public string KeyPath { get; set; } = "";
            public string RemoteWindBotRoot { get; set; } = "";
            public List<NasFileHash> Files { get; set; } = new List<NasFileHash>();
            public List<string> Actions { get; set; } = new List<string>();
            public List<string> Warnings { get; set; } = new List<string>();
            public List<string> Errors { get; set; } = new List<string>();
            public List<string> Log { get; set; } = new List<string>();
            public string NeedNewRoomNotice { get; set; } = "이미 열린 봇 방은 예전 DLL 을 사용합니다 — 새 방을 만들어야 반영됩니다.";
        }

        private sealed class RemoteCheck
        {
            public bool Ok;
            public string RemoteMd5 = "";
            public string RemoteSha256 = "";
            public string Error = "";
        }

        // ---------------------------------------------------------------- 공개 API

        /// <summary>rules.json 경로/명시 폴더에서 WindBot 설치 폴더(ExecutorBase.dll/bots.json 보유)를 찾는다.</summary>
        public static string ResolveWindBotRoot(string rulesPath, string? explicitRoot = null)
        {
            if (!string.IsNullOrWhiteSpace(explicitRoot))
            {
                var r = Path.GetFullPath(explicitRoot);
                if (Directory.Exists(r)) return r;
            }
            var p = Path.GetDirectoryName(Path.GetFullPath(rulesPath)) ?? "";
            for (var i = 0; i < 8 && !string.IsNullOrEmpty(p); i++)
            {
                if (File.Exists(Path.Combine(p, "ExecutorBase.dll")) || File.Exists(Path.Combine(p, "WindBot.exe")) ||
                    File.Exists(Path.Combine(p, "bots.json")))
                    return p;
                p = Path.GetDirectoryName(p) ?? "";
            }
            try
            {
                var saved = AppSettings.Load().EdoproPath;
                if (!string.IsNullOrWhiteSpace(saved))
                {
                    var wb = Path.Combine(saved, "WindBot");
                    if (Directory.Exists(wb)) return wb;
                }
            }
            catch { }
            if (Directory.Exists(@"D:\edopro\WindBot")) return @"D:\edopro\WindBot";
            throw new DirectoryNotFoundException("WindBot 폴더를 찾지 못했습니다 — --windbot <폴더> 로 지정하세요.");
        }

        /// <summary>
        /// 로컬 해시 계산 + (apply=true 면) NAS 백업·업로드·해시 비교를 수행한다.
        /// apply=false(기본) 는 dry-run: 파일 계획/해시만 계산하며 ssh/scp 를 호출하지 않는다.
        /// </summary>
        public static NasDeployResult Deploy(string rulesPath, bool apply = false, string? windbotRoot = null, string? keyPath = null)
        {
            var res = new NasDeployResult
            {
                DryRun = !apply,
                Host = EnvOr("NAS_HOST", "nas@192.168.0.4"),
                Port = int.TryParse(EnvOr("NAS_PORT", "6974"), out var port) ? port : 6974,
                KeyPath = !string.IsNullOrWhiteSpace(keyPath) ? keyPath! : EnvOr("NAS_KEY", @"D:\rea-out\multirole\.ssh\mr_ed25519"),
                RemoteWindBotRoot = EnvOr("NAS_REMOTE_ROOT", "/volume1/docker/multirole/_bot/windbot")
            };
            try
            {
                if (string.IsNullOrWhiteSpace(rulesPath)) { res.Errors.Add("rules.json 경로가 비어 있습니다"); return res; }
                var full = Path.GetFullPath(rulesPath);
                res.RulesPath = full;
                if (!File.Exists(full)) { res.Errors.Add("파일 없음: " + full); return res; }

                // P1-2: 단일 로더(ProfileJsonGuard + 역직렬화 + 마이그레이션 + engine 검사)
                if (!ProfileLoader.Read(full, out var profile, out var loadErr) || profile == null)
                {
                    res.Errors.Add("규칙 JSON 형식이 아닙니다: " + loadErr);
                    return res;
                }
                res.Engine = profile.Engine;

                var root = ResolveWindBotRoot(full, windbotRoot);
                res.WindBotRoot = root;
                var project = new WindBotProject(root);
                var cls = RuleCodeGen.ClassName(profile.Engine);
                res.ClassName = cls;

                var workDir = Path.Combine(project.ExecutorsDir, "_src");
                var srcPath = Path.Combine(workDir, cls + ".cs");
                var stampPath = Path.Combine(workDir, cls + ".build.json");
                var dllPath = Path.Combine(project.ExecutorsDir, cls + ".dll");
                var deckName = "AI_" + profile.Engine + ".ydk";
                var deckPath = FindDeckCaseInsensitive(project.DecksDir, deckName);
                if (deckPath == null) deckPath = Path.Combine(project.DecksDir, deckName);

                var remoteExecutors = res.RemoteWindBotRoot.TrimEnd('/') + "/Executors";
                var remoteDecks = res.RemoteWindBotRoot.TrimEnd('/') + "/Decks";

                res.Files.Add(MakeHash("rules", full, "", false));
                res.Files.Add(MakeHash("source", srcPath, "", false));
                res.Files.Add(MakeHash("stamp", stampPath, "", false));
                var dllEntry = MakeHash("dll", dllPath, remoteExecutors + "/" + cls + ".dll", true);
                res.Files.Add(dllEntry);
                var deckEntry = MakeHash("deck", deckPath, remoteDecks + "/" + Path.GetFileName(deckPath), true);
                res.Files.Add(deckEntry);

                if (!dllEntry.Exists)
                    res.Errors.Add("로컬 DLL 없음: " + dllPath + " — 먼저 --build 로 컴파일하세요");
                if (!deckEntry.Exists)
                    res.Warnings.Add("로컬 덱 파일 없음: " + deckPath + " — 덱 업로드는 건너뜁니다");

                var rulesEntry = res.Files.First(f => f.Role == "rules");
                CheckStamp(res, stampPath, rulesEntry.Sha256);

                // 계획 출력용 액션 목록
                var ts = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                var uploads = res.Files.Where(f => f.Upload && f.Exists).ToList();
                foreach (var f in uploads)
                {
                    res.Actions.Add("backup: ssh " + res.Host + " -p " + res.Port + " \"cp -p '" + f.RemotePath + "' '" + f.RemotePath + ".bak-" + ts + "'\" (원격 파일이 있을 때)");
                    res.Actions.Add("upload: scp -O " + f.LocalPath + " → " + res.Host + ":" + f.RemotePath);
                    res.Actions.Add("verify: ssh " + res.Host + " md5sum/sha256sum " + f.RemotePath + " == local");
                }

                if (res.Errors.Count > 0) return res;
                if (!apply)
                {
                    res.Ok = true;
                    return res;
                }

                // ---- 실제 업로드 (apply=true) ----
                if (!File.Exists(res.KeyPath))
                {
                    res.Errors.Add("SSH 키 없음: " + res.KeyPath);
                    return res;
                }

                foreach (var f in uploads)
                {
                    // 1) 원격 백업 (파일이 있으면 cp -p)
                    var backupCmd = "if [ -f '" + f.RemotePath + "' ]; then cp -p '" + f.RemotePath + "' '" + f.RemotePath + ".bak-" + ts + "'; fi";
                    var bk = RunProcess("ssh", new[]
                    {
                        "-i", res.KeyPath, "-p", res.Port.ToString(), "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=accept-new",
                        res.Host, backupCmd
                    }, 30000);
                    res.Log.Add("ssh backup exit=" + bk.ExitCode + (bk.StdErr.Length > 0 ? " err=" + bk.StdErr.Trim() : ""));
                    if (bk.ExitCode != 0)
                    {
                        res.Errors.Add("원격 백업 실패(" + f.Role + "): " + FirstLine(bk.StdErr, "exit " + bk.ExitCode));
                        return res;
                    }

                    // 2) 업로드 (scp -O 필수 — Synology SFTP 미지원 대비)
                    var up = RunProcess("scp", new[]
                    {
                        "-O", "-q", "-i", res.KeyPath, "-P", res.Port.ToString(),
                        "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=accept-new",
                        f.LocalPath, res.Host + ":" + f.RemotePath
                    }, 120000);
                    res.Log.Add("scp upload " + f.Role + " exit=" + up.ExitCode + (up.StdErr.Length > 0 ? " err=" + up.StdErr.Trim() : ""));
                    if (up.ExitCode != 0)
                    {
                        res.Errors.Add("업로드 실패(" + f.Role + "): " + FirstLine(up.StdErr, "exit " + up.ExitCode));
                        return res;
                    }

                    // 3) 양쪽 해시 비교
                    var chk = VerifyRemote(res, f.RemotePath);
                    if (!chk.Ok)
                    {
                        res.Errors.Add("원격 해시 확인 실패(" + f.Role + "): " + chk.Error);
                        return res;
                    }
                    var md5Ok = string.Equals(chk.RemoteMd5, f.Md5, StringComparison.OrdinalIgnoreCase);
                    var shaOk = string.Equals(chk.RemoteSha256, f.Sha256, StringComparison.OrdinalIgnoreCase);
                    res.Log.Add("verify " + f.Role + " md5(" + f.Md5 + " vs " + chk.RemoteMd5 + ")=" + (md5Ok ? "OK" : "NG") +
                                " sha256=" + (shaOk ? "OK" : "NG"));
                    if (!md5Ok || !shaOk)
                    {
                        res.Errors.Add("해시 불일치(" + f.Role + "): local md5=" + f.Md5 + " sha256=" + f.Sha256 +
                                      " / remote md5=" + chk.RemoteMd5 + " sha256=" + chk.RemoteSha256);
                        return res;
                    }
                }
                res.Ok = res.Errors.Count == 0;
                return res;
            }
            catch (Exception ex)
            {
                res.Errors.Add(ex.GetType().Name + ": " + ex.Message);
                return res;
            }
        }

        /// <summary>배포 결과를 사람이 읽는 텍스트로 만든다.</summary>
        public static string Format(NasDeployResult r, bool includeLog = true)
        {
            var sb = new StringBuilder();
            sb.AppendLine((r.Ok ? "DEPLOY-NAS OK" : "DEPLOY-NAS FAIL") + (r.DryRun ? " (DRY-RUN — 업로드 안 함)" : " (APPLIED)"));
            if (!string.IsNullOrEmpty(r.Engine)) sb.AppendLine("ENGINE " + r.Engine + " class=" + r.ClassName);
            if (!string.IsNullOrEmpty(r.WindBotRoot)) sb.AppendLine("WINDBOT " + r.WindBotRoot);
            sb.AppendLine("NAS " + r.Host + ":" + r.Port + " remote=" + r.RemoteWindBotRoot);
            foreach (var f in r.Files)
            {
                if (!f.Exists) { sb.AppendLine("FILE " + f.Role + " (없음) " + f.LocalPath); continue; }
                sb.AppendLine("FILE " + f.Role + " " + f.LocalPath + " size=" + f.Size + " sha256=" + f.Sha256 + " md5=" + f.Md5 +
                              (f.Upload ? " → " + f.RemotePath : ""));
            }
            foreach (var a in r.Actions) sb.AppendLine("ACTION " + a);
            foreach (var w in r.Warnings) sb.AppendLine("WARN " + w);
            if (includeLog) foreach (var l in r.Log) sb.AppendLine("LOG " + l);
            foreach (var e in r.Errors) sb.AppendLine("ERROR " + e);
            if (r.Ok)
                sb.AppendLine(r.DryRun ? "다음 단계: 실제 업로드는 --apply 를 붙이세요." : r.NeedNewRoomNotice);
            return sb.ToString();
        }

        // ---------------------------------------------------------------- 내부

        private static string EnvOr(string name, string fallback)
        {
            var v = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(v) ? fallback : v!;
        }

        private static string FindDeckCaseInsensitive(string decksDir, string deckName)
        {
            try
            {
                if (!Directory.Exists(decksDir)) return Path.Combine(decksDir, deckName);
                foreach (var f in Directory.GetFiles(decksDir, "*.ydk"))
                    if (string.Equals(Path.GetFileName(f), deckName, StringComparison.OrdinalIgnoreCase)) return f;
            }
            catch { }
            return Path.Combine(decksDir, deckName);
        }

        private static NasFileHash MakeHash(string role, string localPath, string remotePath, bool upload)
        {
            var f = new NasFileHash { Role = role, LocalPath = localPath, RemotePath = remotePath, Upload = upload };
            try
            {
                if (!File.Exists(localPath)) return f;
                f.Exists = true;
                f.Size = new FileInfo(localPath).Length;
                f.Sha256 = HashFile(localPath, "SHA256");
                f.Md5 = HashFile(localPath, "MD5");
            }
            catch { }
            return f;
        }

        private static string HashFile(string path, string alg)
        {
            using var fs = File.OpenRead(path);
            using HashAlgorithm h = alg == "MD5" ? MD5.Create() : SHA256.Create();
            return Convert.ToHexString(h.ComputeHash(fs));
        }

        private static void CheckStamp(NasDeployResult res, string stampPath, string rulesSha)
        {
            if (!File.Exists(stampPath))
            {
                res.Warnings.Add("빌드 스탬프 없음: " + stampPath + " — --build 로 다시 만든 DLL 인지 확인하세요");
                return;
            }
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(stampPath));
                var root = doc.RootElement;
                var builtAt = root.TryGetProperty("builtAt", out var b) ? b.GetString() : "";
                var stamped = root.TryGetProperty("rulesSha256", out var r) ? (r.GetString() ?? "") : "";
                if (stamped.Length > 0 && rulesSha.Length > 0 && !string.Equals(stamped, rulesSha, StringComparison.OrdinalIgnoreCase))
                    res.Warnings.Add("빌드 스탬프의 rulesSha256 이 입력 rules.json 과 다릅니다 (builtAt=" + builtAt +
                                     ") — 먼저 --build 로 DLL 을 다시 빌드하세요. NAS 로는 현재 DLL 이 그대로 올라갑니다.");
                else if (stamped.Length == 0)
                    res.Warnings.Add("빌드 스탬프에 rulesSha256 이 비어 있습니다 (CDB 미연결 또는 규칙 파일 부재 상태로 빌드됨)");
            }
            catch (Exception ex)
            {
                res.Warnings.Add("빌드 스탬프 해석 실패: " + ex.Message);
            }
        }

        private static RemoteCheck VerifyRemote(NasDeployResult res, string remotePath)
        {
            var chk = new RemoteCheck();
            var r = RunProcess("ssh", new[]
            {
                "-i", res.KeyPath, "-p", res.Port.ToString(), "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=accept-new",
                res.Host, "sha256sum '" + remotePath + "' 2>/dev/null; md5sum '" + remotePath + "' 2>/dev/null"
            }, 30000);
            if (r.ExitCode != 0)
            {
                chk.Error = FirstLine(r.StdErr, "ssh exit " + r.ExitCode);
                return chk;
            }
            foreach (var raw in r.StdOut.Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                var tok = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)[0];
                if (tok.Length == 64 && IsHex(tok)) chk.RemoteSha256 = tok.ToUpperInvariant();
                else if (tok.Length == 32 && IsHex(tok)) chk.RemoteMd5 = tok.ToUpperInvariant();
            }
            if (chk.RemoteMd5.Length == 0 || chk.RemoteSha256.Length == 0)
            {
                chk.Error = "원격 해시 출력을 해석하지 못했습니다: " + FirstLine(r.StdOut, "(빈 출력)");
                return chk;
            }
            chk.Ok = true;
            return chk;
        }

        private static bool IsHex(string s)
        {
            foreach (var ch in s)
                if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F'))) return false;
            return true;
        }

        private static string FirstLine(string s, string fallback)
        {
            if (string.IsNullOrWhiteSpace(s)) return fallback;
            foreach (var l in s.Replace("\r\n", "\n").Split('\n'))
                if (!string.IsNullOrWhiteSpace(l)) return l.Trim();
            return fallback;
        }

        private static (int ExitCode, string StdOut, string StdErr) RunProcess(string fileName, IEnumerable<string> args, int timeoutMs)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                foreach (var a in args) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                if (p == null) return (-1, "", "프로세스 시작 실패: " + fileName);
                var so = p.StandardOutput.ReadToEndAsync();
                var se = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(true); } catch { }
                    return (-2, "", "시간 초과(" + timeoutMs + "ms): " + fileName);
                }
                try { Task.WaitAll(new Task[] { so, se }, 5000); } catch { }
                return (p.ExitCode, so.IsCompletedSuccessfully ? so.Result : "", se.IsCompletedSuccessfully ? se.Result : "");
            }
            catch (Exception ex)
            {
                return (-1, "", ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
