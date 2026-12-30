using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// 2026-11-02: 생성 코드를 **실제 csc v4.0(C#5)** 으로 컴파일해 검증한다.
    /// <para>배포 빌드(`PluginBuilder`)와 **같은 참조·같은 컴파일러**를 쓰므로 결과가 실빌드와 동일하다.</para>
    /// <para>용도: `rawBody`/`rawMembers` 편집 저장 전 검증 · 빌드 전 사전 검증 · `--check` CLI.</para>
    /// </summary>
    public static class CSharp5Verifier
    {
        public sealed class Diag
        {
            public int Line { get; set; }
            public int Column { get; set; }
            public string Code { get; set; } = "";
            public string Message { get; set; } = "";
            public override string ToString() =>
                (Line > 0 ? "(" + Line + "," + Column + ") " : "") + Code + ": " + Message;
        }

        public sealed class Result
        {
            public bool Ok { get; set; }
            public List<Diag> Items { get; } = new List<Diag>();
            public string Raw { get; set; } = "";
            public string Summary => Ok ? "C#5 OK" : (Items.Count + "건 오류");
        }

        /// <summary>
        /// 생성 소스를 컴파일 검증한다. 성공하면 Ok=true. DLL 은 임시 폴더에 만들고 지운다(실제 배포에는 쓰지 않는다).
        /// <para>2026-12-22 (P1-3): PluginBuilder 와 같은 옵션(호환 빌드 시 YGOSharp.OCGWrapper 제외 + WindBotCompat.dll 참조,
        /// Roslyn 재시도, 타임아웃·비동기 스트림 읽기, D: 우선 임시 경로)을 사용한다.</para>
        /// </summary>
        public static Result Verify(WindBotProject? project, string source, string className,
            BuildTarget target = BuildTarget.Legacy, string? iceygoExe = null)
        {
            var r = new Result();
            if (project == null) { r.Items.Add(new Diag { Code = "VERIFIER", Message = "WindBot 폴더가 열려 있지 않습니다" }); return r; }
            var isIceygo = target == BuildTarget.Iceygo;
            string? resolvedIceygoExe = null;
            if (isIceygo)
            {
                resolvedIceygoExe = PluginBuilder.ResolveIceygoExe(project, iceygoExe);
                if (resolvedIceygoExe == null)
                {
                    r.Items.Add(new Diag { Code = "VERIFIER", Message = "[iceygo] WindBot.exe 경로가 필요합니다 — --iceygo-exe <path> 또는 환경변수 WINDBOT_ICEYGO_EXE" });
                    return r;
                }
                if (!File.Exists(resolvedIceygoExe))
                {
                    r.Items.Add(new Diag { Code = "VERIFIER", Message = "[iceygo] iceygo WindBot.exe 를 찾을 수 없습니다: " + resolvedIceygoExe });
                    return r;
                }
            }
            else if (!File.Exists(project.ExecutorBaseDll)) { r.Items.Add(new Diag { Code = "VERIFIER", Message = "ExecutorBase.dll 이 없습니다" }); return r; }

            var srcText = source ?? "";
            var isCompatBuild = !isIceygo && srcText.Contains("CompatDefaultExecutor", StringComparison.Ordinal);
            string? compatDll = null;
            if (isCompatBuild)
            {
                compatDll = ResolveCompatDll(project);
                if (compatDll == null)
                {
                    r.Items.Add(new Diag { Code = "VERIFIER", Message = "WindBotCompat.dll 을 찾지 못했습니다 (compat\\WindBotCompat.dll)" });
                    return r;
                }
            }

            var dir = PluginBuilder.CreateTempWorkDir("wbverify");
            try
            {
                Directory.CreateDirectory(dir);
                var srcPath = Path.Combine(dir, className + ".cs");
                var outPath = Path.Combine(dir, className + ".dll");
                File.WriteAllText(srcPath, srcText, new UTF8Encoding(false));

                var args = new StringBuilder();
                args.Append("/nologo /target:library /platform:x86 /optimize+ ");
                args.Append($"/out:\"{outPath}\" ");
                if (isIceygo)
                {
                    // net48 iceygo WindBot.exe 직접 참조 (ExecutorBase/YGOSharp/WindBotCompat 제외)
                    args.Append($"/reference:\"{resolvedIceygoExe}\" ");
                    args.Append("/reference:System.Runtime.Serialization.dll ");
                }
                else
                {
                    args.Append($"/reference:\"{project.ExecutorBaseDll}\" ");
                    // B-70: 호환 모드에서는 YGOSharp.OCGWrapper.dll 을 참조하지 않는다 (PluginBuilder 와 동일)
                    if (!isCompatBuild && File.Exists(project.YgoSharpOcgDll)) args.Append($"/reference:\"{project.YgoSharpOcgDll}\" ");
                    if (File.Exists(project.YgoSharpNetDll)) args.Append($"/reference:\"{project.YgoSharpNetDll}\" ");
                    args.Append("/reference:System.Runtime.Serialization.dll ");
                    if (compatDll != null) args.Append($"/reference:\"{compatDll}\" ");
                }
                args.Append($"\"{srcPath}\"");

                var psi = new ProcessStartInfo
                {
                    FileName = PluginBuilder.CscPath,
                    Arguments = args.ToString(),
                    WorkingDirectory = project.Root,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                if (!File.Exists(PluginBuilder.CscPath))
                {
                    r.Items.Add(new Diag { Code = "VERIFIER", Message = "csc.exe 를 찾을 수 없습니다: " + PluginBuilder.CscPath });
                    return r;
                }

                var run = PluginBuilder.RunCsc(psi);
                var log = run.Log ?? "";
                r.Raw = log;
                r.Ok = !run.TimedOut && run.ExitCode == 0 && File.Exists(outPath);
                if (!r.Ok) Parse(log, srcPath, r.Items);

                // 호환 빌드(CompatDefaultExecutor) + iceygo 의 C#6+ 징후일 때만 Roslyn(C# 7.3) 으로 재시도 — 일반 빌드는 C#5 엄격 검증 유지
                if (!r.Ok && !run.TimedOut && (isCompatBuild || (isIceygo && PluginBuilder.LooksLikeCSharp6(log))))
                {
                    var rosRefs = new List<string>(RoslynBuilder.FrameworkRefs());
                    if (isIceygo)
                    {
                        rosRefs.Add(resolvedIceygoExe!);
                    }
                    else
                    {
                        rosRefs.Add(project.ExecutorBaseDll);
                        if (!isCompatBuild && File.Exists(project.YgoSharpOcgDll)) rosRefs.Add(project.YgoSharpOcgDll);
                        if (File.Exists(project.YgoSharpNetDll)) rosRefs.Add(project.YgoSharpNetDll);
                        if (compatDll != null) rosRefs.Add(compatDll);
                    }

                    var stagedPath = outPath + ".roslyn.tmp.dll";
                    if (RoslynBuilder.TryBuild(new[] { srcPath }, rosRefs, stagedPath, className, out var rosLog))
                    {
                        r.Ok = true;
                        r.Items.Clear();
                        r.Raw = r.Raw + Environment.NewLine + "— csc(C#5) 실패 → Roslyn(C# 7.3) 로 검증했습니다 —" + Environment.NewLine + rosLog;
                    }
                    else
                    {
                        try { if (File.Exists(stagedPath)) File.Delete(stagedPath); } catch { }
                        r.Raw = r.Raw + Environment.NewLine + "— Roslyn 재시도 실패 —" + Environment.NewLine + rosLog;
                        if (r.Items.Count == 0)
                        {
                            var first = (rosLog ?? "").Split('\n');
                            var msg = first.Length > 0 ? first[0].Trim() : "Roslyn 검증 실패";
                            r.Items.Add(new Diag { Code = "VERIFIER", Message = string.IsNullOrWhiteSpace(msg) ? "Roslyn 검증 실패" : msg });
                        }
                    }
                }

                if (!r.Ok && r.Items.Count == 0)
                    r.Items.Add(new Diag { Code = "VERIFIER", Message = string.IsNullOrWhiteSpace(log) ? "csc 실패(로그 없음)" : log.Split('\n')[0] });
            }
            catch (Exception ex)
            {
                r.Items.Add(new Diag { Code = "VERIFIER", Message = ex.GetType().Name + ": " + ex.Message });
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
            return r;
        }

        /// <summary>호환 빌드용 WindBotCompat.dll — WindBot 폴더에 있으면 그것, 없으면 앱 compat 폴더의 원본.</summary>
        private static string? ResolveCompatDll(WindBotProject project)
        {
            try
            {
                var baseDir = Path.GetDirectoryName(project.ExecutorBaseDll) ?? project.Root;
                var target = Path.Combine(baseDir, "WindBotCompat.dll");
                if (File.Exists(target)) return target;
                var source = Path.Combine(AppContext.BaseDirectory, "compat", "WindBotCompat.dll");
                if (File.Exists(source)) return source;
            }
            catch { }
            return null;
        }

        /// <summary>`파일(줄,열): error CSxxxx: 메시지` 형태를 파싱</summary>
        private static void Parse(string log, string srcPath, List<Diag> into)
        {
            foreach (var raw in (log ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                var m = Regex.Match(raw, @"^(?<f>[^(]+)\((?<l>\d+),(?<c>\d+)\):\s*error\s+(?<code>CS\d+):\s*(?<msg>.+)$");
                if (!m.Success) continue;
                var file = m.Groups["f"].Value.Trim();
                if (!string.Equals(Path.GetFileName(file), Path.GetFileName(srcPath), StringComparison.OrdinalIgnoreCase)) continue;
                into.Add(new Diag
                {
                    Line = int.Parse(m.Groups["l"].Value),
                    Column = int.Parse(m.Groups["c"].Value),
                    Code = m.Groups["code"].Value,
                    Message = m.Groups["msg"].Value.Trim()
                });
                if (into.Count >= 40) break;
            }
        }

        /// <summary>2026-11-02: 안드로이드에서 문제가 되는 API 1건</summary>
        public sealed class Hit
        {
            public int Line { get; set; }
            public string Note { get; set; } = "";
            public string Excerpt { get; set; } = "";
            public override string ToString() =>
                (Line > 0 ? "L" + Line + " " : "") + Note + (Excerpt.Length > 0 ? "  ← " + Excerpt : "");
        }

        /// <summary>
        /// 2026-11-02: **Windows/Android 둘 다** 돌아가야 하므로, 안드로이드 트리밍 BCL 에 없는 API 를 찾는다.
        /// 결과는 경고가 아니라 **빌드 게이트**로 쓴다(AiProfile.AndroidSafeCheck).
        /// </summary>
        public static List<Hit> ScanForbiddenApis(string source)
        {
            var hits = new List<Hit>();
            if (string.IsNullOrEmpty(source)) return hits;

            // 주석은 제외 — 생성 코드 주석의 API 이름("없음: FileSystemInfo.Delete")을 오탐하지 않도록
            var raw = source.Replace("\r\n", "\n");
            var codeLines = raw.Split('\n');
            var code = new StringBuilder();
            var starts = new List<int>();
            var inBlock = false;
            foreach (var line in codeLines)
            {
                var l = line;
                if (inBlock)
                {
                    var e2 = l.IndexOf("*/", StringComparison.Ordinal);
                    if (e2 < 0) { l = ""; } else { l = l.Substring(e2 + 2); inBlock = false; }
                }
                var s2 = l.IndexOf("/*", StringComparison.Ordinal);
                if (s2 >= 0) { l = l.Substring(0, s2); inBlock = true; }
                var c2 = l.IndexOf("//", StringComparison.Ordinal);
                if (c2 >= 0) l = l.Substring(0, c2);
                starts.Add(code.Length);
                code.Append(l).Append('\n');
            }
            var text = code.ToString();

            var rules = new (string Pattern, string Note)[]
            {
                // 파일 IO — 안드로이드 트리밍 BCL 에 없음 (B-42 실측)
                (@"\bFile\.AppendAllText\s*\(", "File.AppendAllText 없음 → File.AppendText + StreamWriter"),
                (@"\bFile\.ReadAllText\s*\(", "File.ReadAllText 없음 → StreamReader"),
                (@"\bFile\.WriteAllText\s*\(", "File.WriteAllText 없음 → StreamWriter"),
                (@"\bFile\.ReadAllLines\s*\(", "File.ReadAllLines 없음"),
                (@"\bFile\.OpenWrite\s*\(", "File.OpenWrite 없음"),
                (@"\bPath\.GetTempPath\s*\(", "Path.GetTempPath 없음"),
                (@"\bPath\.GetRelativePath\s*\(", "Path.GetRelativePath 는 .NET Core 전용"),
                (@"\bFileSystemInfo\s*\.\s*Delete\s*\(", "FileSystemInfo.Delete 는 .NET 4.8 전용 → File.Delete"),
                (@"new\s+System\.IO\.FileInfo\s*\([^)]*\)\s*\.Delete\s*\(", "FileSystemInfo.Delete 는 .NET 4.8 전용 → File.Delete"),
                // LINQ — Any/OrderBy/FirstOrDefault 는 없음 (Where/ToList/Count/Contains/Select 는 있음)
                (@"\.Any\s*\(", "LINQ .Any() 없음 → .Count(...) > 0 또는 직접 루프"),
                (@"\.All\s*\(", "LINQ .All() 없음 → 직접 루프"),
                (@"\.OrderBy(Descending)?\s*\(", "LINQ .OrderBy() 없음 → List.Sort / 직접 비교"),
                (@"\.FirstOrDefault\s*\(", "LINQ .FirstOrDefault() 없음 → 직접 루프"),
                (@"\.First\s*\(", "LINQ .First() 없음 → 직접 루프"),
                (@"\.Select\s*\([^)]*\)\s*\.ToList\s*\(", "LINQ Select+ToList (동작은 하나 트리밍 위험)"),
                // 기타
                (@"\bArray\.Empty\s*<", "Array.Empty<T> 없음 → new T[0]"),
                (@"\bIReadOnly(List|Collection|Dictionary)\b", "IReadOnly* 없음"),
                (@"\bTask\.(Run|Delay|WaitAll)\s*\(", "Task 사용 불가(트리밍 + 스레드)"),
                (@"\bAppContext\.", "AppContext 없음"),
                (@"\basync\s+\w+\s+\w+\s*\(", "async 메서드 불가")
            };

            foreach (var (pattern, note) in rules)
            {
                foreach (Match m in Regex.Matches(text, pattern))
                {
                    var line = 1;
                    for (var i = 0; i < starts.Count; i++)
                    {
                        var next = i + 1 < starts.Count ? starts[i + 1] : text.Length;
                        if (m.Index >= starts[i] && m.Index < next) { line = i + 1; break; }
                    }
                    var excerpt = line - 1 < codeLines.Length ? codeLines[line - 1].Trim() : "";
                    if (excerpt.Length > 90) excerpt = excerpt.Substring(0, 90) + "…";
                    hits.Add(new Hit { Line = line, Note = note, Excerpt = excerpt });
                    if (hits.Count >= 40) return hits;
                }
            }
            return hits;
        }
    }
}
