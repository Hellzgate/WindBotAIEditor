using System;
using System.Collections.Generic;
using System.IO;
using WindBotAIEditor.Services;

namespace WindBotAIEditor.Cli
{
    /// <summary>
    /// R20 항목 11: `--gen` CLI 핸들러 — App.xaml.cs 에서 Cli 폴더로 분리 (동작 100% 동일).
    /// </summary>
    internal static class GenCli
    {
        public static int RunGenSource(string[] args)
        {
            try
            {
                var target = BuildTarget.Legacy;
                string? iceygoExe = null, outDir = null, cdbRootArg = null;
                var pos = new List<string>();
                for (var i = 1; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--cdb-root", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) { cdbRootArg = args[++i]; continue; }
                    if (App.TryParseTargetFlag(args, ref i, ref target, ref iceygoExe, ref outDir)) continue;
                    if (args[i].StartsWith("--", StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine("알 수 없는 --gen 옵션: " + args[i]);
                        return 2;
                    }
                    pos.Add(args[i]);
                }
                if (pos.Count < 2) return App.UsageError("--gen <profile.json> <out.cs> [<windbotFolder>] [--target legacy|iceygo] [--cdb-root <폴더|cdb>]");
                var profilePath = Path.GetFullPath(pos[0]);
                var outPath = Path.GetFullPath(pos[1]);
                if (!File.Exists(profilePath)) { Console.Error.WriteLine("파일 없음: " + profilePath); return 2; }
                // P1-2: ProfileLoader — 형식 검사 + 역직렬화 + 정규화 통합
                if (!ProfileLoader.Read(profilePath, out var profile, out var guardErr) || profile == null)
                {
                    Console.Error.WriteLine("RULES FORMAT ERROR: " + guardErr + " (" + profilePath + ")");
                    return 5;
                }
                // B-12: --gen 도 별칭을 해석한다 (EDOPro 경로는 3번째 인자 → 없으면 저장된 설정/번들 CDB)
                var cdb = App.EnsureCardDatabase(pos.Count >= 3 ? Path.GetFullPath(pos[2]) : null, cdbRootArg);
                App.WarnIfNoCdb(cdb);
                var src = RuleCodeGen.Generate(profile, target);
                foreach (var w in RuleCodeGen.Warnings) Console.WriteLine("WARN " + w);
                Console.WriteLine("CDB " + cdb + " aliases=" + CardDatabase.Instance.AliasGroupCount +
                                  (App.LastCdbSource != null ? " source=" + App.LastCdbSource.Label : ""));
                if (target == BuildTarget.Iceygo) Console.WriteLine("target=iceygo");
                var dir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(outPath, src, new System.Text.UTF8Encoding(false));
                Console.WriteLine("OK " + outPath);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("ERROR " + ex.Message);
                return 3;
            }
        }
    }
}
