using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// Executor 파생 클래스를 생성하고 .NET Framework csc 로 컴파일해 Executors/*.dll 을 만든다.
    /// WindBot 은 시작 시 Executors/*.dll 을 Assembly.LoadFrom + GetTypes + Activator.CreateInstance 로 로드한다.
    /// </summary>
    public static class PluginBuilder
    {
        /// <summary>메타데이터에서 확인된 ExecutorType 값 (WindBot.Game.AI.ExecutorType)</summary>
        public static readonly string[] ExecutorTypes =
        {
            "Summon", "SpSummon", "Repos", "MonsterSet", "SpellSet",
            "Activate", "SummonOrSet", "GoToBattlePhase", "GoToMainPhase2", "GoToEndPhase"
        };

        /// <summary>.NET Framework 4.0 csc — WindBot(4.0) 대상 어셈블리를 만든다.</summary>
        public static string CscPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            @"Microsoft.NET\Framework\v4.0.30319\csc.exe");

        public class Registration
        {
            public string Type { get; set; } = "Summon";   // ExecutorType
            public int Code { get; set; }                  // 카드 ID
            public string Comment { get; set; } = "";
            public override string ToString() => $"{Type} / {Code}";
        }

        public class BuildRequest
        {
            public string EngineName { get; set; } = "MyDeck";
            public string Description { get; set; } = "";
            public List<Registration> Registrations { get; set; } = new List<Registration>();
            public string ExtraCode { get; set; } = "";
        }

        public static bool IsValidIdentifier(string name) =>
            !string.IsNullOrWhiteSpace(name) && Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$");

        /// <summary>
        /// 엔진(덱) 이름 → C# 클래스 이름.
        /// 2026-11-02: 덱 이름에 **공백/기호**가 있어도 된다(`[Deck("Sun God Time Wizard", ...)]`).
        /// 클래스 이름만 식별자로 정리한다(공백·기호 제거, 숫자로 시작하면 앞에 `_`).
        /// </summary>
        public static string ClassName(string engineName)
        {
            var raw = (engineName ?? "").Trim();
            if (raw.EndsWith("Executor", StringComparison.OrdinalIgnoreCase)) raw = raw.Substring(0, raw.Length - 8);
            var sb = new StringBuilder();
            foreach (var ch in raw)
            {
                if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '_')
                    sb.Append(ch);
            }
            var name = sb.ToString();
            if (name.Length == 0) name = "Deck";
            if (name[0] >= '0' && name[0] <= '9') name = "_" + name;
            return name + "Executor";
        }

        public static string GenerateSource(BuildRequest req)
        {
            var cls = ClassName(req.EngineName);
            var sb = new StringBuilder();
            sb.AppendLine("// WindBot AI Editor — generated executor");
            sb.AppendLine("// engine : " + cls);
            if (!string.IsNullOrWhiteSpace(req.Description))
                sb.AppendLine("// note   : " + req.Description.Replace("\n", " ").Replace("\r", " "));
            sb.AppendLine("using System;");
            sb.AppendLine("using System.Collections.Generic;");
            sb.AppendLine("using WindBot.Game;");
            sb.AppendLine("using WindBot.Game.AI;");
            sb.AppendLine();
            sb.AppendLine("namespace WindBot.Game.AI.Decks");
            sb.AppendLine("{");
            sb.AppendLine("    public class " + cls + " : Executor");
            sb.AppendLine("    {");
            sb.AppendLine("        public " + cls + "(GameAI ai, Duel duel) : base(ai, duel)");
            sb.AppendLine("        {");
            foreach (var r in req.Registrations)
            {
                if (!string.IsNullOrWhiteSpace(r.Comment))
                    sb.AppendLine("            // " + r.Comment.Replace("\r", " ").Replace("\n", " "));
                sb.AppendLine($"            AddExecutor(ExecutorType.{r.Type}, {r.Code});");
            }
            sb.AppendLine("        }");
            if (!string.IsNullOrWhiteSpace(req.ExtraCode))
            {
                sb.AppendLine();
                foreach (var line in req.ExtraCode.Replace("\r\n", "\n").Split('\n'))
                    sb.AppendLine("        " + line);
            }
            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }

        public class BuildResult
        {
            public bool Ok { get; set; }
            public string Log { get; set; } = "";
            public string OutputPath { get; set; } = "";
            public string SourcePath { get; set; } = "";
        }

        public static BuildResult Build(WindBotProject project, BuildRequest req, string? rulesSha256Override = null)
        {
            return BuildFromSource(project, ClassName(req.EngineName), GenerateSource(req), rulesSha256Override);
        }

        /// <summary>csc 컴파일 타임아웃 (ms). 초과하면 프로세스를 종료하고 실패로 처리한다.</summary>
        public const int CscTimeoutMs = 120000;

        internal sealed class CscRunResult
        {
            public int ExitCode { get; set; }
            public string Log { get; set; } = "";
            public bool TimedOut { get; set; }
        }

        /// <summary>
        /// 2026-12-22 (P1-3): csc 실행 공통 처리 — 비동기 스트림 읽기(파이프 교착 방지) + 타임아웃.
        /// PluginBuilder 와 CSharp5Verifier 가 같은 실행기를 쓴다.
        /// </summary>
        internal static CscRunResult RunCsc(ProcessStartInfo psi, int timeoutMs = CscTimeoutMs)
        {
            var res = new CscRunResult();
            try
            {
                using var p = Process.Start(psi);
                if (p == null) { res.ExitCode = -1; res.Log = "컴파일 프로세스를 시작하지 못했습니다"; return res; }

                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();

                if (!p.WaitForExit(timeoutMs))
                {
                    res.TimedOut = true;
                    try { if (!p.HasExited) p.Kill(true); } catch { }
                    try { p.WaitForExit(5000); } catch { }
                    res.ExitCode = -1;
                }
                else
                {
                    res.ExitCode = p.ExitCode;
                }

                try { Task.WaitAll(new Task[] { outTask, errTask }, 10000); } catch { }
                var stdout = outTask.IsCompletedSuccessfully ? outTask.Result : "";
                var stderr = errTask.IsCompletedSuccessfully ? errTask.Result : "";
                var log = (stdout + "\n" + stderr).Trim();
                if (res.TimedOut)
                {
                    var timeoutNote = "컴파일 타임아웃 (" + timeoutMs + "ms)";
                    log = log.Length > 0 ? timeoutNote + Environment.NewLine + log : timeoutNote;
                }
                res.Log = log;
            }
            catch (Exception ex)
            {
                res.ExitCode = -1;
                res.Log = "컴파일 실행 실패: " + ex.Message;
            }
            return res;
        }

        /// <summary>D: 우선 임시 작업 폴더 (D: 없거나 권한 없으면 Temp).</summary>
        internal static string CreateTempWorkDir(string prefix)
        {
            var roots = new List<string>();
            try { if (Directory.Exists("D:\\")) roots.Add(Path.Combine("D:\\", "rea-out", "_probe")); } catch { }
            roots.Add(Path.GetTempPath());

            foreach (var root in roots)
            {
                try
                {
                    var dir = Path.Combine(root, prefix + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.CreateDirectory(dir);
                    return dir;
                }
                catch { /* 다음 후보 */ }
            }
            var fallback = Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(fallback);
            return fallback;
        }

        /// <summary>
        /// B-70 (2026-11-02): 신버전 호환 베이스 DLL 을 WindBot 폴더에 준비한다.
        /// <para>앱 옆 `compat\WindBotCompat.dll` 을 원본으로, WindBot 폴더에 없거나 내용이 다르면 복사한다.</para>
        /// </summary>
        /// <summary>csc 오류가 C# 6+ 문법 때문인지 판정한다.</summary>
        internal static bool LooksLikeCSharp6(string? log)
        {
            if (string.IsNullOrEmpty(log)) return false;
            foreach (var code in new[] { "CS1056", "CS1519", "CS1520", "CS1002", "CS1026", "CS1525", "CS0116", "CS1031" })
                if (log!.IndexOf(code, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        public static string? EnsureCompatDll(WindBotProject project, out string note)
        {
            note = "";
            try
            {
                var target = Path.Combine(Path.GetDirectoryName(project.ExecutorBaseDll) ?? project.Root, "WindBotCompat.dll");
                var source = Path.Combine(AppContext.BaseDirectory, "compat", "WindBotCompat.dll");
                if (!File.Exists(source))
                {
                    note = "앱 폴더에 compat\\WindBotCompat.dll 이 없습니다: " + source;
                    return File.Exists(target) ? target : null;
                }
                var need = true;
                if (File.Exists(target))
                {
                    try { need = new FileInfo(target).Length != new FileInfo(source).Length; } catch { need = true; }
                }
                if (need)
                {
                    File.Copy(source, target, true);
                    note = "복사됨: " + target;
                }
                else note = "이미 최신";
                return target;
            }
            catch (Exception ex)
            {
                note = ex.Message;
                return null;
            }
        }

        /// <summary>
        /// R10 Phase 2: iceygo 호스트 WindBot.exe 경로 해석 — CLI 옵션(--iceygo-exe) &gt; 환경변수 WINDBOT_ICEYGO_EXE.
        /// 미지정 시 null (legacy WindBot.exe 로의 암묵 폴백 금지).
        /// </summary>
        public static string? ResolveIceygoExe(WindBotProject? project, string? requested)
        {
            // R16: 경로 해석 정본은 RuntimeLocator (CLI → 환경변수 → 설정 → 앱 옆 포터블 → null, legacy 폴백 금지)
            return RuntimeLocator.ResolveIceygoExe(requested);
        }

        /// <summary>R10 Phase 2: iceygo 출력 디렉토리 — --out-dir 우선, 미지정 시 &lt;iceygo exe 폴더&gt;\Executors.</summary>
        public static string ResolveIceygoOutDir(WindBotProject project, string iceygoExePath, string? outDir)
        {
            if (!string.IsNullOrWhiteSpace(outDir)) return Path.GetFullPath(outDir.Trim());
            var dir = Path.GetDirectoryName(Path.GetFullPath(iceygoExePath)) ?? ".";
            return Path.Combine(dir, "Executors");
        }

        /// <summary>
        /// 이미 생성된 C# 소스를 Executors/*.dll 로 컴파일한다.
        /// <paramref name="rulesSha256Override"/> 를 주면 디스크의 rules 파일 대신 그 해시를 빌드 스탬프에 기록한다
        /// (UI 가 빌드 직전에 메모리 프로필을 저장/해시한 경우 스탬프 시점 불일치를 막는다 — P1-1).
        /// <para>R10 Phase 2: <paramref name="target"/> == Iceygo 면 net48 iceygo WindBot.exe 를 직접 참조하고
        /// 출력을 <paramref name="outDir"/>(또는 iceygo exe 옆 Executors) 로 격리한다 — legacy Executors\ 덮어쓰기 원천 차단.</para>
        /// </summary>
        public static BuildResult BuildFromSource(WindBotProject project, string className, string sourceText,
            string? rulesSha256Override = null, BuildTarget target = BuildTarget.Legacy, string? iceygoExe = null, string? outDir = null)
        {
            var result = new BuildResult();
            var cls = className;
            var isIceygo = target == BuildTarget.Iceygo;

            if (!IsValidIdentifier(cls))
                return new BuildResult { Ok = false, Log = "엔진 이름이 C# 식별자로 유효하지 않습니다: " + cls };

            if (!File.Exists(CscPath))
                return new BuildResult { Ok = false, Log = "csc.exe 를 찾을 수 없습니다: " + CscPath };

            string executorsDir;
            string? resolvedIceygoExe = null;
            if (isIceygo)
            {
                resolvedIceygoExe = ResolveIceygoExe(project, iceygoExe);
                if (resolvedIceygoExe == null)
                    return new BuildResult { Ok = false, Log = "[iceygo] WindBot.exe 경로가 필요합니다 — --iceygo-exe <path> 또는 환경변수 WINDBOT_ICEYGO_EXE" };
                if (!File.Exists(resolvedIceygoExe))
                    return new BuildResult { Ok = false, Log = "[iceygo] iceygo WindBot.exe 를 찾을 수 없습니다: " + resolvedIceygoExe };

                executorsDir = ResolveIceygoOutDir(project, resolvedIceygoExe, outDir);
                // R16: EDOPro 무수정 write-guard — 포터블 모드에서는 EDOPro 설치본 하위에 쓰지 않는다
                if (RuntimeLocator.IsWriteBlocked(executorsDir))
                    return new BuildResult { Ok = false, Log = RuntimeLocator.WriteBlockedMessage(executorsDir) };
                // 안전 가드: 어떤 경우에도 legacy Executors\ 를 iceygo 출력으로 덮어쓰지 않는다
                try
                {
                    var iceDir = Path.GetFullPath(executorsDir).TrimEnd('\\', '/');
                    var legacyDirs = new List<string>();
                    if (project.Target == BuildTarget.Legacy) legacyDirs.Add(project.ExecutorsDir);
                    else
                    {
                        // 포터블 프로젝트(런타임 루트)면 _project.ExecutorsDir 는 곧 iceygo 출력이다 —
                        // 대신 설정된 EDOPro 설치본의 WindBot\Executors 를 legacy 보호 대상으로 본다.
                        var ed = AppSettings.Load().EdoproPath;
                        if (!string.IsNullOrWhiteSpace(ed) && Directory.Exists(ed))
                        {
                            var wb = Path.Combine(ed, "WindBot");
                            legacyDirs.Add(Path.Combine(Directory.Exists(wb) ? wb : ed, "Executors"));
                        }
                    }
                    foreach (var ld in legacyDirs)
                    {
                        var legacyDir = Path.GetFullPath(ld).TrimEnd('\\', '/');
                        if (string.Equals(legacyDir, iceDir, StringComparison.OrdinalIgnoreCase))
                            return new BuildResult { Ok = false, Log = "[iceygo] 출력 디렉토리가 legacy Executors 와 같습니다(덮어쓰기 금지): " + iceDir + " — --out-dir 로 격리하세요" };
                    }
                }
                catch { }
                Directory.CreateDirectory(executorsDir);
            }
            else
            {
                if (!File.Exists(project.ExecutorBaseDll))
                    return new BuildResult { Ok = false, Log = "ExecutorBase.dll 이 없습니다. WindBot 폴더를 확인하세요." };
                if (!string.IsNullOrWhiteSpace(outDir))
                {
                    // R16 보정: legacy 타깃도 --out-dir 를 지원한다(참조는 project 의 ExecutorBase/YGOSharp 를 읽기 전용으로 쓰고
                    // 출력 .cs/.dll/스탬프만 지정 폴더에 만든다 → 실서비스 Executors 무수정 회귀 검증용).
                    executorsDir = Path.GetFullPath(outDir!.Trim());
                    if (RuntimeLocator.IsWriteBlocked(executorsDir))
                        return new BuildResult { Ok = false, Log = RuntimeLocator.WriteBlockedMessage(executorsDir) };
                    try
                    {
                        var outFull = executorsDir.TrimEnd('\\', '/');
                        var liveExec = Path.GetFullPath(project.ExecutorsDir).TrimEnd('\\', '/');
                        if (string.Equals(outFull, liveExec, StringComparison.OrdinalIgnoreCase))
                            return new BuildResult { Ok = false, Log = "[legacy] 출력 디렉토리가 실제 Executors 와 같습니다(덮어쓰기 금지): " + outFull + " — --out-dir 로 격리하세요" };
                    }
                    catch { }
                    Directory.CreateDirectory(executorsDir);
                }
                else
                {
                    if (RuntimeLocator.IsWriteBlocked(project.ExecutorsDir))
                        return new BuildResult { Ok = false, Log = RuntimeLocator.WriteBlockedMessage(project.ExecutorsDir) };
                    project.EnsureExecutorsDir();
                    executorsDir = project.ExecutorsDir;
                }
            }

            var workDir = Path.Combine(executorsDir, "_src");
            Directory.CreateDirectory(workDir);

            var srcPath = Path.Combine(workDir, cls + ".cs");
            File.WriteAllText(srcPath, sourceText, new UTF8Encoding(true));

            var outPath = Path.Combine(executorsDir, cls + ".dll");

            if (File.Exists(outPath))
            {
                var backup = outPath + ".bak_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
                try { File.Move(outPath, backup); } catch { /* ignore */ }
            }

            var isCompatBuild = !isIceygo && sourceText != null && sourceText.Contains("CompatDefaultExecutor");
            var args = new StringBuilder();
            args.Append("/nologo /target:library /platform:x86 /optimize+ ");
            args.Append($"/out:\"{outPath}\" ");
            if (isIceygo)
            {
                // iceygo = net48 WindBot.exe 직접 참조 단일 (ExecutorBase/YGOSharp/WindBotCompat 전면 제외)
                args.Append($"/reference:\"{resolvedIceygoExe}\" ");
                args.Append("/reference:System.Runtime.Serialization.dll ");
            }
            else
            {
                args.Append($"/reference:\"{project.ExecutorBaseDll}\" ");
                // B-70: 호환 모드에서는 YGOSharp.OCGWrapper.dll 을 참조하지 않는다
                //   (ExecutorBase.dll 이 같은 형식(NamedCard 등)을 갖고 있어 CS0433 이 난다)
                var compatMode = isCompatBuild;
                if (!compatMode && File.Exists(project.YgoSharpOcgDll)) args.Append($"/reference:\"{project.YgoSharpOcgDll}\" ");
                if (File.Exists(project.YgoSharpNetDll)) args.Append($"/reference:\"{project.YgoSharpNetDll}\" ");
                args.Append("/reference:System.Runtime.Serialization.dll ");
                // B-70 (2026-11-02): 신버전 호환 베이스 — CompatDefaultExecutor 를 쓰는 소스면 참조를 추가한다
                if (sourceText != null && sourceText.Contains("CompatDefaultExecutor"))
                {
                    var compatDll = EnsureCompatDll(project, out var compatNote);
                    if (compatDll == null)
                        return new BuildResult { Ok = false, Log = "WindBotCompat.dll 을 준비하지 못했습니다: " + compatNote };
                    args.Append($"/reference:\"{compatDll}\" ");
                }
            }
            args.Append($"\"{srcPath}\"");

            var psi = new ProcessStartInfo
            {
                FileName = CscPath,
                Arguments = args.ToString(),
                WorkingDirectory = project.Root,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            try
            {
                var run = RunCsc(psi);
                result.Log = run.Log;
                result.Ok = !run.TimedOut && run.ExitCode == 0 && File.Exists(outPath);
                result.OutputPath = outPath;
                result.SourcePath = srcPath;
                if (!result.Ok && string.IsNullOrWhiteSpace(result.Log))
                    result.Log = "csc 종료 코드 " + run.ExitCode;

                // B-70 (2026-11-02): csc v4.0(C#5) 이 C#6+ 문법 때문에 실패하면 **Roslyn(C# 7.3)** 으로 다시 시도한다.
                //   (신버전 실행기 포팅 코드에 `?.` · 문자열 보간 · 식 본문 멤버가 흔하다)
                // 호환 모드는 csc(C#5) 오버로드 해석 차이(예: Enumerable.Sum 모호)도 있으므로 **항상** Roslyn 으로 재시도한다
                // R10: iceygo 타깃도 C#6+ 문법(C#5 실패 로그가 C#6 징후)일 때만 Roslyn 폴백 — 참조는 iceygo exe + FrameworkRefs.
                if (!result.Ok && !run.TimedOut && (isCompatBuild || LooksLikeCSharp6(result.Log)))
                {
                    var isCompat = isCompatBuild;
                    var rosRefs = new List<string>(RoslynBuilder.FrameworkRefs());
                    if (isIceygo)
                    {
                        rosRefs.Add(resolvedIceygoExe!);
                    }
                    else
                    {
                        rosRefs.Add(project.ExecutorBaseDll);
                        // 호환 모드에서는 YGOSharp.* 를 참조하지 않는다 — ExecutorBase.dll 이 같은 형식을 갖고 있어
                        // `YGOSharp.OCGWrapper.NamedCard` 가 두 어셈블리에 존재(CS0433)하게 된다.
                        if (!isCompat && File.Exists(project.YgoSharpOcgDll)) rosRefs.Add(project.YgoSharpOcgDll);
                        // Network 는 NamedCard 중복이 없어 항상 참조한다(실행기가 YGOSharp.Network 를 쓸 수 있다)
                        if (File.Exists(project.YgoSharpNetDll)) rosRefs.Add(project.YgoSharpNetDll);
                        if (isCompat)
                        {
                            var cd = EnsureCompatDll(project, out _);
                            if (cd != null) rosRefs.Add(cd);
                        }
                    }
                    var stagedPath = outPath + ".roslyn.tmp.dll";
                    string rosLog;
                    if (RoslynBuilder.TryBuild(new[] { srcPath }, rosRefs, stagedPath, cls, out rosLog))
                    {
                        try
                        {
                            if (File.Exists(outPath)) File.Delete(outPath);
                            File.Move(stagedPath, outPath);
                            result.Ok = true;
                            result.Log = result.Log + Environment.NewLine + "— csc(C#5) 실패 → Roslyn(C# 7.3) 로 빌드했습니다 —" + Environment.NewLine + rosLog;
                        }
                        catch (Exception exMove)
                        {
                            result.Log += Environment.NewLine + "Roslyn 결과 이동 실패: " + exMove.Message;
                        }
                    }
                    else
                    {
                        try { if (File.Exists(stagedPath)) File.Delete(stagedPath); } catch { }
                        result.Log = result.Log + Environment.NewLine + "— Roslyn 재시도 실패 —" + Environment.NewLine + rosLog;
                    }
                }

                // (2026-10-29) 빌드 스탬프 — 내보내기에서 'DLL 이 규칙보다 오래됐는지'를 **내용(해시)** 으로 판정한다
                //   (파일 수정시각만 보면 규칙을 저장만 해도 오탐이 난다)
                if (result.Ok)
                {
                    try
                    {
                        var rulesPath = Path.Combine(workDir, cls + ".rules.json");
                        var rulesSha = !string.IsNullOrWhiteSpace(rulesSha256Override)
                            ? rulesSha256Override!.Trim().ToUpperInvariant()
                            : (File.Exists(rulesPath) ? Sha256File(rulesPath) : "");
                        var srcSha = Sha256Text(sourceText);
                        var stampPath = Path.Combine(workDir, cls + ".build.json");
                        string json;
                        if (isIceygo)
                        {
                            var hostSha = Sha256File(resolvedIceygoExe!);
                            json = "{" + Environment.NewLine +
                                   "  \"builtAt\": \"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\"," + Environment.NewLine +
                                   "  \"rulesSha256\": \"" + rulesSha + "\"," + Environment.NewLine +
                                   "  \"srcSha256\": \"" + srcSha + "\"," + Environment.NewLine +
                                   "  \"target\": \"iceygo\"," + Environment.NewLine +
                                   "  \"hostExeSha256\": \"" + hostSha + "\"," + Environment.NewLine +
                                   "  \"hostExe\": \"" + resolvedIceygoExe!.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"" + Environment.NewLine +
                                   "}" + Environment.NewLine;
                        }
                        else
                        {
                            json = "{" + Environment.NewLine +
                                   "  \"builtAt\": \"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\"," + Environment.NewLine +
                                   "  \"rulesSha256\": \"" + rulesSha + "\"," + Environment.NewLine +
                                   "  \"srcSha256\": \"" + srcSha + "\"" + Environment.NewLine +
                                   "}" + Environment.NewLine;
                        }
                        File.WriteAllText(stampPath, json, new UTF8Encoding(false));
                    }
                    catch { /* 스탬프 실패는 빌드 결과에 영향을 주지 않는다 */ }
                }
            }
            catch (Exception ex)
            {
                result.Ok = false;
                result.Log = "컴파일 실행 실패: " + ex.Message;
            }

            return result;
        }

        /// <summary>파일 SHA-256 (빌드 스탬프/오래됨 판정용).</summary>
        public static string Sha256File(string path)
        {
            using var fs = File.OpenRead(path);
            using var sha = System.Security.Cryptography.SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(fs));
        }

        /// <summary>문자열 SHA-256 (소스 동일성/메모리 프로필 해시 판정용).</summary>
        public static string Sha256Text(string text)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? "")));
        }
    }
}



