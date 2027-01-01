using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// R16: 포터블 iceygo 런타임 · 읽기 전용 CDB · 쓰기 가드 경로 해석의 단일 정본.
    /// <para>iceygo WindBot.exe 우선순위: ① CLI --iceygo-exe ② 환경변수 WINDBOT_ICEYGO_EXE
    /// ③ AppSettings.IceygoRuntimePath ④ &lt;BaseDir&gt;\runtime\windbot-iceygo\WindBot.exe ⑤ null (legacy 폴백 금지).</para>
    /// <para>CDB 우선순위: ① CLI --cdb-root ② 번들 cdb\*.cdb 또는 runtime\windbot-iceygo\cards.cdb
    /// ③ 기존 EDOPro 설치본(repositories\**\*.cdb, expansions\*.cdb) ④ 빈 목록(안전 폴백).</para>
    /// </summary>
    public static class RuntimeLocator
    {
        public const string ModePortable = "PortableIceygo";
        public const string ModeLegacy = "LegacyEdopro";

        /// <summary>CLI --iceygo-exe 값 (프로세스 수명 동안 유지).</summary>
        public static string? CliIceygoExe { get; set; }

        /// <summary>CLI --cdb-root 값.</summary>
        public static string? CliCdbRoot { get; set; }

        /// <summary>헤드리스 자기검사(runtimeTarget)용 모드 강제 — null 이면 설정을 따른다.</summary>
        public static string? ModeOverride { get; set; }

        public static string PortableRuntimeDir =>
            Path.Combine(AppContext.BaseDirectory, "runtime", "windbot-iceygo");

        public static string PortableExe => Path.Combine(PortableRuntimeDir, "WindBot.exe");

        public static string PortableConfig => Path.Combine(PortableRuntimeDir, "WindBot.exe.config");

        public static string PortableManifest => Path.Combine(PortableRuntimeDir, "manifest.json");

        public static string CscPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            @"Microsoft.NET\Framework\v4.0.30319\csc.exe");

        public static string[] DefaultEdoproCandidates => new[] { @"D:\edopro", @"C:\edopro", @"D:\EDOPro", @"C:\EDOPro" };

        public static string NormalizeMode(string? mode)
        {
            if (string.Equals(mode, ModePortable, StringComparison.OrdinalIgnoreCase)) return ModePortable;
            if (string.Equals(mode, ModeLegacy, StringComparison.OrdinalIgnoreCase)) return ModeLegacy;
            return "";
        }

        /// <summary>현재 유효 런타임 모드. 미설정(최초 실행)이면 앱 옆 포터블 런타임 존재 여부로 결정한다.</summary>
        public static string EffectiveRuntimeMode(AppSettings? settings = null)
        {
            if (!string.IsNullOrWhiteSpace(ModeOverride)) return NormalizeMode(ModeOverride);
            settings ??= AppSettings.Load();
            var saved = NormalizeMode(settings.RuntimeMode);
            if (saved.Length > 0) return saved;
            return File.Exists(PortableExe) ? ModePortable : ModeLegacy;
        }

        public static bool IsPortableMode(AppSettings? settings = null)
            => EffectiveRuntimeMode(settings) == ModePortable;

        /// <summary>
        /// iceygo WindBot.exe 해석. CLI/환경변수로 명시한 경로는 존재 확인 없이 그대로 돌려준다
        /// (호출부가 "찾을 수 없습니다" 오류를 낸다 — 기존 동작 유지). 설정/번들 경로는 존재할 때만 채택한다.
        /// </summary>
        public static string? ResolveIceygoExe(string? cliOverride = null)
            => ResolveIceygoExe(out _, cliOverride);

        public static string? ResolveIceygoExe(out string source, string? cliOverride = null)
        {
            source = "";
            string? raw = null;
            if (!string.IsNullOrWhiteSpace(cliOverride)) { raw = cliOverride; source = "cli"; }
            else if (!string.IsNullOrWhiteSpace(CliIceygoExe)) { raw = CliIceygoExe; source = "cli"; }
            if (raw == null)
            {
                var env = Environment.GetEnvironmentVariable("WINDBOT_ICEYGO_EXE");
                if (!string.IsNullOrWhiteSpace(env)) { raw = env; source = "env"; }
            }
            if (raw == null)
            {
                try
                {
                    var s = AppSettings.Load();
                    if (!string.IsNullOrWhiteSpace(s.IceygoRuntimePath))
                    {
                        var cand = s.IceygoRuntimePath!.Trim();
                        try
                        {
                            if (Directory.Exists(cand)) cand = Path.Combine(cand, "WindBot.exe");
                            else if (!File.Exists(cand)) cand = "";
                        }
                        catch { cand = ""; }
                        if (cand.Length > 0) { raw = cand; source = "settings"; }
                    }
                }
                catch { }
            }
            if (raw == null && File.Exists(PortableExe))
            {
                raw = PortableExe;
                source = "portable";
            }
            if (string.IsNullOrWhiteSpace(raw)) return null;
            try
            {
                var full = Path.GetFullPath(raw!.Trim());
                if (Directory.Exists(full)) full = Path.Combine(full, "WindBot.exe");
                return full;
            }
            catch { return raw!.Trim(); }
        }

        public static string? ResolveIceygoRuntimeDir(string? cliOverride = null)
        {
            var exe = ResolveIceygoExe(cliOverride);
            if (string.IsNullOrWhiteSpace(exe)) return null;
            try { return Path.GetDirectoryName(Path.GetFullPath(exe)); } catch { return Path.GetDirectoryName(exe); }
        }

        public sealed class CdbSource
        {
            public List<string> Files { get; } = new List<string>();
            /// <summary>cli | bundle | edopro | none</summary>
            public string Origin { get; set; } = "none";
            public string Label { get; set; } = "CDB 미연결";
            public bool IsOpen => Files.Count > 0;
        }

        /// <summary>읽기 전용 CDB 후보 해석 — 우선순위 ①CLI ②번들 ③기존 EDOPro ④빈 목록.</summary>
        public static CdbSource ResolveCdbSources(string? windBotRoot = null, string? cdbRootArg = null)
        {
            var res = new CdbSource();
            var explicitRoot = !string.IsNullOrWhiteSpace(cdbRootArg) ? cdbRootArg : CliCdbRoot;
            if (!string.IsNullOrWhiteSpace(explicitRoot))
            {
                // R16 보정: 명시적 --cdb-root 는 최우선이자 최종 선택이다 — 지정 폴더에 cdb 가 없으면
                // 다른 EDOPro 경로로 몰래 폴백하지 않고 "CDB 0개"로 끝낸다(클린 환경 E2E·격리 검증 가능).
                AddCdbRoot(res, explicitRoot!, recurse: true);
                NormalizeAndDedup(res);
                if (res.Files.Count > 0)
                {
                    res.Origin = "cli";
                    res.Label = "CLI --cdb-root · " + explicitRoot;
                }
                else
                {
                    res.Origin = "none";
                    res.Label = "CDB 없음 (--cdb-root: " + explicitRoot + ")";
                }
                return res;
            }

            // ② 번들 내부 사용자 배치 CDB
            try
            {
                var baseDir = AppContext.BaseDirectory;
                var cdbDir = Path.Combine(baseDir, "cdb");
                if (Directory.Exists(cdbDir))
                {
                    foreach (var f in Directory.GetFiles(cdbDir, "*.cdb").OrderBy(x => x))
                        AddUnique(res.Files, f);
                }
                var bundleCards = Path.Combine(baseDir, "runtime", "windbot-iceygo", "cards.cdb");
                if (File.Exists(bundleCards)) AddUnique(res.Files, bundleCards);
            }
            catch { }
            if (res.Files.Count > 0)
            {
                NormalizeAndDedup(res);
                res.Origin = "bundle";
                res.Label = "번들 CDB";
                return res;
            }

            // ③ 기존 EDOPro 설치본
            try
            {
                if (!string.IsNullOrWhiteSpace(windBotRoot) && Directory.Exists(windBotRoot))
                {
                    var wr = windBotRoot!;
                    if (Directory.Exists(Path.Combine(wr, "repositories")) || Directory.Exists(Path.Combine(wr, "WindBot")))
                        ScanEdoproTree(wr, res);
                    foreach (var f in CardDatabase.FindCandidates(wr)) AddUnique(res.Files, f);
                }
            }
            catch { }
            var edoproRoots = new List<string>();
            try
            {
                var saved = AppSettings.Load().EdoproPath;
                if (!string.IsNullOrWhiteSpace(saved)) edoproRoots.Add(saved);
            }
            catch { }
            edoproRoots.AddRange(DefaultEdoproCandidates);
            foreach (var er in edoproRoots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(er)) continue;
                try { ScanEdoproTree(er, res); } catch { }
                if (res.Files.Count > 0)
                {
                    NormalizeAndDedup(res);
                    res.Origin = "edopro";
                    res.Label = "EDOPro · " + er;
                    return res;
                }
            }
            NormalizeAndDedup(res);
            res.Origin = "none";
            res.Label = "CDB 미연결";
            return res;
        }

        /// <summary>
        /// R16 보정: 후보 CDB 목록을 정규화 전체 경로 기준(대소문자 무시)으로 다시 한 번 dedup한다.
        /// (FindCandidates + ScanEdoproTree 가 같은 파일을 서로 다른 표기로 추가해도 1개만 남긴다.
        ///  참고: 2027-01-01 실측 EDOPro D:\edopro 후보 128개는 중복이 아니라 실제 서로 다른 파일이며,
        ///  상단바 64개는 CardDatabase.OpenMany 의 연결 상한(MaxConnections=64) 때문 — UI 는 '로드 수/후보 수'를 함께 표시한다.)</summary>
        private static void NormalizeAndDedup(CdbSource res)
        {
            if (res.Files.Count <= 1) return;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var keep = new List<string>(res.Files.Count);
            foreach (var f in res.Files)
            {
                string norm;
                try { norm = Path.GetFullPath(f); } catch { continue; }
                if (seen.Add(norm)) keep.Add(norm);
            }
            res.Files.Clear();
            res.Files.AddRange(keep);
        }

        private static void ScanEdoproTree(string edoproRoot, CdbSource res)
        {
            var wb = Path.Combine(edoproRoot, "WindBot");
            var scanRoot = Directory.Exists(wb) ? wb : edoproRoot;
            foreach (var f in CardDatabase.FindCandidates(scanRoot)) AddUnique(res.Files, f);
            var repos = Path.Combine(edoproRoot, "repositories");
            if (Directory.Exists(repos))
            {
                foreach (var f in Directory.GetFiles(repos, "*.cdb", SearchOption.AllDirectories).OrderBy(x => x))
                {
                    var bn = Path.GetFileName(f);
                    if (bn.StartsWith("__empty", StringComparison.OrdinalIgnoreCase)) continue;
                    if (bn.Equals("EDITME.cdb", StringComparison.OrdinalIgnoreCase)) continue;
                    AddUnique(res.Files, f);
                }
            }
            var exp = Path.Combine(edoproRoot, "expansions");
            if (Directory.Exists(exp))
                foreach (var f in Directory.GetFiles(exp, "*.cdb").OrderBy(x => x))
                    AddUnique(res.Files, f);
        }

        private static void AddCdbRoot(CdbSource res, string root, bool recurse)
        {
            try
            {
                var full = Path.GetFullPath(root.Trim());
                if (File.Exists(full))
                {
                    if (full.EndsWith(".cdb", StringComparison.OrdinalIgnoreCase)) AddUnique(res.Files, full);
                    return;
                }
                if (!Directory.Exists(full)) return;
                var opts = new EnumerationOptions { RecurseSubdirectories = recurse, IgnoreInaccessible = true };
                foreach (var f in Directory.EnumerateFiles(full, "*.cdb", opts).OrderBy(x => x))
                    AddUnique(res.Files, f);
            }
            catch { }
        }

        private static void AddUnique(List<string> list, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.GetFullPath(path);
                if (!File.Exists(full)) return;
                if (!list.Contains(full, StringComparer.OrdinalIgnoreCase)) list.Add(full);
            }
            catch { }
        }

        /// <summary>경로가 EDOPro 설치 폴더 하위인가 (설정 EdoproPath + 자동 감지 후보).</summary>
        public static bool IsUnderEdoproRoot(string? path, string? configuredEdoproPath = null)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string full;
            try { full = Path.GetFullPath(path); } catch { return false; }
            var roots = new List<string>();
            try
            {
                var cfg = configuredEdoproPath ?? AppSettings.Load().EdoproPath;
                if (!string.IsNullOrWhiteSpace(cfg)) roots.Add(cfg!);
            }
            catch { }
            roots.AddRange(DefaultEdoproCandidates);
            foreach (var r in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(r)) continue;
                try
                {
                    var root = Path.GetFullPath(r).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                    if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
                    if (string.Equals(full.TrimEnd('\\', '/'), Path.GetFullPath(r).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch { }
            }
            return false;
        }

        /// <summary>
        /// EDOPro 무수정 write-guard — PortableIceygo 모드에서 출력 경로가 EDOPro 설치본 하위면 쓰기를 차단한다.
        /// </summary>
        public static bool IsWriteBlocked(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                var s = AppSettings.Load();
                if (EffectiveRuntimeMode(s) != ModePortable) return false;
                return IsUnderEdoproRoot(path, s.EdoproPath);
            }
            catch { return false; }
        }

        public static string WriteBlockedMessage(string path)
            => "EDOPro 무수정 write-guard: 포터블(iceygo) 모드에서는 EDOPro 폴더에 쓰지 않습니다 — " + path;

        /// <summary>Windows .NET Framework 4.8 설치 여부 (NDP\v4\Full Release >= 528040).</summary>
        public static bool IsDotNet48Installed(out int release)
        {
            release = 0;
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                    using var key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full");
                    if (key == null) continue;
                    var v = key.GetValue("Release");
                    if (v == null) continue;
                    var r = Convert.ToInt32(v);
                    if (r > release) release = r;
                }
                catch { }
            }
            return release >= 528040;
        }

        public static string Md5File(string path)
        {
            using var fs = File.OpenRead(path);
            using var md5 = MD5.Create();
            return Convert.ToHexString(md5.ComputeHash(fs));
        }

        public static string ShortMd5(string path)
        {
            try
            {
                if (!File.Exists(path)) return "";
                var h = Md5File(path);
                return h.Length >= 12 ? h.Substring(0, 12) : h;
            }
            catch { return ""; }
        }
    }
}
