using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WindBotAIEditor.Services;

namespace WindBotAIEditor.Cli
{
    /// <summary>
    /// R20 항목 11: `--gen-diff` — 현재 코드젠(Generate) 결과를 골든 .cs 와 바이트/줄 단위로 비교한다.
    /// <para>형식: --gen-diff &lt;rules1.json&gt; [&lt;rules2.json&gt; ...] [--golden &lt;golden.cs&gt;]
    /// [--baseline-dir &lt;dir&gt;] [--target legacy|iceygo|both] [--cdb-root &lt;path&gt;] [--json]</para>
    /// <para>0-diff 보장 검증용 — 파일 쓰기 없음.</para>
    /// </summary>
    internal static class GenDiffCli
    {
        internal sealed class DiffResult
        {
            public string Rules { get; set; } = "";
            public string Target { get; set; } = "";
            public string Baseline { get; set; } = "";
            public string Mode { get; set; } = "compare";   // compare | hash
            public bool Ok { get; set; }
            public string Sha256 { get; set; } = "";
            public string GoldenSha256 { get; set; } = "";
            public int Bytes { get; set; }
            public int GoldenBytes { get; set; }
            public int FirstDiffLine { get; set; }
            public int Added { get; set; }
            public int Removed { get; set; }
            public string Error { get; set; } = "";
            public string Diff { get; set; } = "";
        }

        internal sealed class CompareResult
        {
            public bool Identical { get; set; }
            public int FirstDiffLine { get; set; }
            public int ExpectedLines { get; set; }
            public int ActualLines { get; set; }
            public int Added { get; set; }
            public int Removed { get; set; }
            public string DiffText { get; set; } = "";
        }

        /// <summary>허용 옵션 — 직접 호출 테스트용 공개.</summary>
        public static int Run(string[] args)
        {
            try
            {
                string? golden = null, baselineDir = null, cdbRoot = null;
                var targetSpec = "legacy";
                var json = false;
                var rulesPaths = new List<string>();
                for (var i = 1; i < args.Length; i++)
                {
                    var a = args[i];
                    if (string.Equals(a, "--golden", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 >= args.Length) return Usage("--golden 뒤에 골든 .cs 경로가 필요합니다");
                        golden = args[++i];
                        continue;
                    }
                    if (string.Equals(a, "--baseline-dir", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 >= args.Length) return Usage("--baseline-dir 뒤에 폴더가 필요합니다");
                        baselineDir = args[++i];
                        continue;
                    }
                    if (string.Equals(a, "--target", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 >= args.Length) return Usage("--target 뒤에 legacy|iceygo|both 가 필요합니다");
                        targetSpec = (args[++i] ?? "").Trim().ToLowerInvariant();
                        if (targetSpec != "legacy" && targetSpec != "iceygo" && targetSpec != "both")
                            return Usage("알 수 없는 --target 값: " + targetSpec + " (expected legacy|iceygo|both)");
                        continue;
                    }
                    if (string.Equals(a, "--cdb-root", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 >= args.Length) return Usage("--cdb-root 뒤에 경로가 필요합니다");
                        cdbRoot = args[++i];
                        continue;
                    }
                    if (string.Equals(a, "--json", StringComparison.OrdinalIgnoreCase)) { json = true; continue; }
                    if (a.StartsWith("--", StringComparison.Ordinal))
                        return Usage("알 수 없는 --gen-diff 옵션: " + a);
                    rulesPaths.Add(a);
                }

                if (rulesPaths.Count == 0)
                    return Usage("--gen-diff <rules.json> [<rules.json> ...] [--golden <golden.cs>] [--baseline-dir <dir>] [--target legacy|iceygo|both] [--cdb-root <path>] [--json]");
                if (!string.IsNullOrEmpty(golden) && rulesPaths.Count > 1)
                    return Usage("--golden 은 rules.json 이 1개일 때만 사용할 수 있습니다 (여러 개는 --baseline-dir 사용)");
                if (!string.IsNullOrEmpty(golden) && targetSpec == "both")
                    return Usage("--golden 과 --target both 는 함께 쓸 수 없습니다 (골든 파일이 1개)");
                if (!string.IsNullOrEmpty(baselineDir) && !Directory.Exists(baselineDir))
                    return Usage("--baseline-dir 폴더가 없습니다: " + Path.GetFullPath(baselineDir));
                if (!string.IsNullOrEmpty(golden) && !File.Exists(golden))
                    return Usage("--golden 파일이 없습니다: " + Path.GetFullPath(golden));

                var cdb = App.EnsureCardDatabase(null, cdbRoot);
                if (cdb == 0)
                    Console.Error.WriteLine("WARN CDB 0 — --cdb-root <D:\\edopro\\repositories> 없이는 별칭 결과가 달라질 수 있습니다");

                var targets = targetSpec == "both"
                    ? new[] { BuildTarget.Legacy, BuildTarget.Iceygo }
                    : new[] { targetSpec == "iceygo" ? BuildTarget.Iceygo : BuildTarget.Legacy };

                var results = new List<DiffResult>();
                var compareMode = !string.IsNullOrEmpty(golden) || !string.IsNullOrEmpty(baselineDir);
                var formatError = false;

                foreach (var rawRule in rulesPaths)
                {
                    var rulesPath = Path.GetFullPath(rawRule);
                    if (!File.Exists(rulesPath))
                    {
                        Console.Error.WriteLine("GEN-DIFF RULES MISSING " + rulesPath);
                        return 2;
                    }
                    if (!ProfileLoader.Read(rulesPath, out var profile, out var guardErr) || profile == null)
                    {
                        Console.Error.WriteLine("GEN-DIFF RULES FORMAT ERROR: " + guardErr + " (" + rulesPath + ")");
                        formatError = true;
                        continue;
                    }
                    foreach (var target in targets)
                    {
                        var res = new DiffResult
                        {
                            Rules = rulesPath,
                            Target = TargetName(target),
                            Baseline = ""
                        };
                        results.Add(res);
                        string src;
                        try { src = RuleCodeGen.Generate(profile, target); }
                        catch (Exception ex)
                        {
                            res.Ok = false;
                            res.Error = "GEN ERROR: " + ex.Message;
                            continue;
                        }
                        var actualBytes = new UTF8Encoding(false).GetBytes(src);
                        res.Bytes = actualBytes.Length;
                        res.Sha256 = Sha256Hex(actualBytes);

                        // 기준 파일 해석
                        string? baselinePath;
                        bool explicitBaseline;
                        if (!string.IsNullOrEmpty(golden))
                        {
                            baselinePath = Path.GetFullPath(golden);
                            explicitBaseline = true;
                        }
                        else if (!string.IsNullOrEmpty(baselineDir))
                        {
                            baselinePath = ResolveBaselineInDir(Path.GetFullPath(baselineDir), rulesPath, target, targetSpec == "both");
                            explicitBaseline = true;
                        }
                        else
                        {
                            baselinePath = ResolveDefaultBaseline(rulesPath, target, targetSpec == "both");
                            explicitBaseline = false;
                        }

                        if (string.IsNullOrEmpty(baselinePath))
                        {
                            // 기본 모드에서 <stem>.cs 가 없으면 해시 테이블만 출력 (blueprint §1-5)
                            res.Mode = "hash";
                            res.Ok = true;
                            if (json)
                            {
                                // JSON 은 마지막에 일괄 출력
                            }
                            else
                            {
                                Console.WriteLine("GEN-DIFF HASH " + res.Target + " sha256=" + res.Sha256 + " bytes=" + res.Bytes + " " + Path.GetFileName(rulesPath));
                            }
                            continue;
                        }

                        res.Baseline = baselinePath;
                        if (!File.Exists(baselinePath))
                        {
                            if (explicitBaseline)
                            {
                                res.Ok = false;
                                res.Error = "GEN-DIFF BASELINE MISSING: " + baselinePath;
                                continue;
                            }
                            res.Mode = "hash";
                            res.Ok = true;
                            if (!json)
                                Console.WriteLine("GEN-DIFF HASH " + res.Target + " sha256=" + res.Sha256 + " bytes=" + res.Bytes + " " + Path.GetFileName(rulesPath));
                            continue;
                        }

                        compareMode = true;
                        var goldenBytes = File.ReadAllBytes(baselinePath);
                        res.GoldenBytes = goldenBytes.Length;
                        res.GoldenSha256 = Sha256Hex(goldenBytes);
                        res.Mode = "compare";
                        if (goldenBytes.Length == actualBytes.Length && BytesEqual(goldenBytes, actualBytes))
                        {
                            res.Ok = true;
                            res.FirstDiffLine = 0;
                            if (!json)
                                Console.WriteLine("GEN-DIFF OK " + res.Target + " " + Path.GetFileName(rulesPath) + " -> " +
                                                  Path.GetFileName(baselinePath) + " sha256=" + res.Sha256 + " bytes=" + res.Bytes);
                            continue;
                        }

                        res.Ok = false;
                        var goldenText = Encoding.UTF8.GetString(goldenBytes);
                        var cmp = CompareText(goldenText, src);
                        res.FirstDiffLine = cmp.FirstDiffLine;
                        res.Added = cmp.Added;
                        res.Removed = cmp.Removed;
                        res.Diff = cmp.DiffText;
                        if (!json)
                        {
                            Console.WriteLine("GEN-DIFF FAIL " + res.Target + " " + Path.GetFileName(rulesPath) + " -> " +
                                              Path.GetFileName(baselinePath) + " firstDiffLine=" + cmp.FirstDiffLine +
                                              " +" + cmp.Added + "/-" + cmp.Removed +
                                              " goldenSha256=" + res.GoldenSha256 + " actualSha256=" + res.Sha256);
                            if (!string.IsNullOrEmpty(cmp.DiffText)) Console.WriteLine(cmp.DiffText);
                        }
                    }
                }

                if (json)
                {
                    var payload = new
                    {
                        ok = !formatError && results.All(r => r.Ok),
                        compare = compareMode,
                        files = results.Select(r => new
                        {
                            rules = r.Rules,
                            target = r.Target,
                            mode = r.Mode,
                            ok = r.Ok,
                            baseline = r.Baseline,
                            sha256 = r.Sha256,
                            goldenSha256 = r.GoldenSha256,
                            bytes = r.Bytes,
                            goldenBytes = r.GoldenBytes,
                            firstDiffLine = r.FirstDiffLine,
                            added = r.Added,
                            removed = r.Removed,
                            error = r.Error,
                            diff = r.Diff
                        }).ToArray()
                    };
                    Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions
                    {
                        WriteIndented = true,
                        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                    }));
                }

                if (formatError) return 5;
                foreach (var r in results)
                {
                    if (!r.Ok && !json)
                    {
                        if (!string.IsNullOrEmpty(r.Error) && string.IsNullOrEmpty(r.Diff))
                            Console.Error.WriteLine(r.Error);
                    }
                }
                if (compareMode)
                {
                    var bad = results.Count(r => !r.Ok);
                    if (bad == 0)
                    {
                        if (!json) Console.WriteLine("GEN-DIFF OK (0 diffs) files=" + results.Count);
                        return 0;
                    }
                    if (!json) Console.WriteLine("GEN-DIFF FAIL (" + bad + " diffs) files=" + results.Count);
                    return 1;
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("GEN-DIFF ERROR " + ex.Message);
                return 3;
            }
        }

        private static int Usage(string msg)
        {
            Console.Error.WriteLine(msg);
            Console.Error.WriteLine("전체 도움말: WindBotAIEditor.exe --help");
            return 2;
        }

        internal static string TargetName(BuildTarget target) => target == BuildTarget.Iceygo ? "iceygo" : "legacy";

        internal static string StemOf(string rulesPath)
        {
            var name = Path.GetFileName(rulesPath);
            if (name.EndsWith(".rules.json", StringComparison.OrdinalIgnoreCase))
                return name.Substring(0, name.Length - ".rules.json".Length);
            if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return name.Substring(0, name.Length - 5);
            return Path.GetFileNameWithoutExtension(name);
        }

        internal static string ResolveBaselineInDir(string dir, string rulesPath, BuildTarget target, bool both)
        {
            var stem = StemOf(rulesPath);
            var t = TargetName(target);
            var cand = Path.Combine(dir, stem + "_" + t + ".cs");
            if (File.Exists(cand)) return cand;
            if (!both)
            {
                var plain = Path.Combine(dir, stem + ".cs");
                if (File.Exists(plain)) return plain;
            }
            return cand;
        }

        internal static string? ResolveDefaultBaseline(string rulesPath, BuildTarget target, bool both)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(rulesPath)) ?? ".";
            var stem = StemOf(rulesPath);
            var t = TargetName(target);
            var suffixed = Path.Combine(dir, stem + "_" + t + ".cs");
            var plain = Path.Combine(dir, stem + ".cs");
            if (both) return File.Exists(suffixed) ? suffixed : (File.Exists(plain) ? plain : null);
            if (File.Exists(plain)) return plain;
            if (File.Exists(suffixed)) return suffixed;
            return null;
        }

        internal static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (var i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        internal static string Sha256Hex(byte[] bytes)
        {
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(bytes);
            var sb = new StringBuilder(hash.Length * 2);
            for (var i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }

        /// <summary>
        /// 줄 단위 비교 — 동일하면 Identical=true, 다르면 첫 diff 줄 번호와 prefix/suffix 기반 요약 unified diff 를 만든다.
        /// 대용량 생성 C# (수백 KB) 에서도 O(n) 으로 동작하도록 LCS 대신 공통 접두/접미 경계를 사용한다.
        /// </summary>
        public static CompareResult CompareText(string expected, string actual, int maxDiffLines = 80, int context = 3)
        {
            var cmp = new CompareResult();
            var eLines = SplitLines(expected);
            var aLines = SplitLines(actual);
            cmp.ExpectedLines = eLines.Length;
            cmp.ActualLines = aLines.Length;
            if (string.Equals(expected, actual, StringComparison.Ordinal))
            {
                cmp.Identical = true;
                return cmp;
            }
            var prefix = 0;
            var minLen = Math.Min(eLines.Length, aLines.Length);
            while (prefix < minLen && string.Equals(eLines[prefix], aLines[prefix], StringComparison.Ordinal)) prefix++;
            var suffix = 0;
            while (suffix < minLen - prefix &&
                   string.Equals(eLines[eLines.Length - 1 - suffix], aLines[aLines.Length - 1 - suffix], StringComparison.Ordinal))
                suffix++;
            var eStart = prefix;
            var eEnd = eLines.Length - suffix;   // exclusive
            var aStart = prefix;
            var aEnd = aLines.Length - suffix;
            var removed = Math.Max(0, eEnd - eStart);
            var added = Math.Max(0, aEnd - aStart);
            cmp.FirstDiffLine = prefix + 1;
            cmp.Removed = removed;
            cmp.Added = added;

            var sb = new StringBuilder();
            sb.AppendLine("--- golden (" + eLines.Length + " lines)");
            sb.AppendLine("+++ generated (" + aLines.Length + " lines)");
            sb.AppendLine("@@ -" + (eStart + 1) + "," + removed + " +" + (aStart + 1) + "," + added + " @@");
            var emitted = 0;
            // 앞 문맥
            var ctxBeforeStart = Math.Max(0, eStart - context);
            for (var i = ctxBeforeStart; i < eStart && emitted < maxDiffLines; i++, emitted++)
                sb.AppendLine(" " + eLines[i]);
            // 삭제 블록
            for (var i = eStart; i < eEnd && emitted < maxDiffLines; i++, emitted++)
                sb.AppendLine("-" + eLines[i]);
            // 추가 블록
            for (var i = aStart; i < aEnd && emitted < maxDiffLines; i++, emitted++)
                sb.AppendLine("+" + aLines[i]);
            // 뒤 문맥
            for (var i = eEnd; i < eLines.Length && i < eEnd + context && emitted < maxDiffLines; i++, emitted++)
                sb.AppendLine(" " + eLines[i]);
            var totalBlock = removed + added + (eStart - ctxBeforeStart) + Math.Min(context, eLines.Length - eEnd);
            if (emitted < totalBlock || emitted >= maxDiffLines)
                sb.AppendLine("... (diff 생략: " + removed + " removed / " + added + " added lines, maxDiffLines=" + maxDiffLines + ")");
            cmp.DiffText = sb.ToString().TrimEnd();
            return cmp;
        }

        private static string[] SplitLines(string s)
        {
            if (s.Length == 0) return Array.Empty<string>();
            var normalized = s.Replace("\r\n", "\n").Replace('\r', '\n');
            var arr = normalized.Split('\n');
            // 후행 개행이 만드는 빈 마지막 요소는 줄 수에서 제외 (파일 끝 줄바꿈 관례)
            if (arr.Length > 0 && arr[arr.Length - 1].Length == 0)
                Array.Resize(ref arr, arr.Length - 1);
            return arr;
        }
    }
}
