using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// R16: 런타임 자산(Executors/*.dll, Sides/*.json, rules.json 등) 덮어쓰기 직전 타임스탬프 스냅샷.
    /// <para>저장 위치: &lt;RuntimeRoot&gt;\_backup\&lt;yyyyMMdd_HHmmss&gt;\ (최근 20개 유지, manifest.json 에 MD5 기록).</para>
    /// </summary>
    public static class RuntimeBackupService
    {
        public const int KeepSnapshots = 20;

        public sealed class ManifestEntry
        {
            public string Path { get; set; } = "";
            public long Size { get; set; }
            public string Md5 { get; set; } = "";
        }

        public sealed class SnapshotManifest
        {
            public int SchemaVersion { get; set; } = 1;
            public string CreatedAt { get; set; } = "";
            public string Reason { get; set; } = "";
            public List<ManifestEntry> Files { get; set; } = new();
        }

        public sealed class SnapshotInfo
        {
            public string Dir { get; set; } = "";
            public string Name { get; set; } = "";
            public string CreatedAt { get; set; } = "";
            public string Reason { get; set; } = "";
            public int FileCount { get; set; }
            public override string ToString() => Name + (Reason.Length > 0 ? " · " + Reason : "") + " (" + FileCount + "개)";
        }

        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()
        };

        public static string BackupRoot(string runtimeRoot) => Path.Combine(runtimeRoot, "_backup");

        /// <summary>
        /// 지정한 파일들 중 존재하는 것을 스냅샷 폴더에 복사한다.
        /// 반환: 스냅샷 폴더 경로 (복사할 파일이 없으면 빈 문자열).
        /// </summary>
        public static string Snapshot(string runtimeRoot, IEnumerable<string> files, string reason = "")
        {
            try
            {
                if (string.IsNullOrWhiteSpace(runtimeRoot)) return "";
                var root = Path.GetFullPath(runtimeRoot);
                var existing = new List<string>();
                foreach (var f in files ?? Enumerable.Empty<string>())
                {
                    if (string.IsNullOrWhiteSpace(f)) continue;
                    string full;
                    try { full = Path.GetFullPath(f); } catch { continue; }
                    if (!File.Exists(full)) continue;
                    if (!existing.Contains(full, StringComparer.OrdinalIgnoreCase)) existing.Add(full);
                }
                if (existing.Count == 0) return "";

                var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var dest = Path.Combine(BackupRoot(root), stamp);
                if (Directory.Exists(dest))
                    dest = Path.Combine(BackupRoot(root), stamp + "_" + DateTime.Now.Millisecond.ToString("000"));
                Directory.CreateDirectory(dest);

                var manifest = new SnapshotManifest
                {
                    CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Reason = reason ?? ""
                };
                foreach (var src in existing)
                {
                    var rel = RelativeUnder(root, src);
                    var dst = Path.Combine(dest, rel);
                    var dir = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.Copy(src, dst, true);
                    manifest.Files.Add(new ManifestEntry
                    {
                        Path = rel.Replace('\\', '/'),
                        Size = new FileInfo(dst).Length,
                        Md5 = RuntimeLocator.Md5File(dst)
                    });
                }
                WriteManifest(dest, manifest);
                PruneOldSnapshots(root, KeepSnapshots);
                return dest;
            }
            catch { return ""; }
        }

        private static string RelativeUnder(string root, string full)
        {
            try
            {
                var r = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                if (full.StartsWith(r, StringComparison.OrdinalIgnoreCase))
                    return full.Substring(r.Length);
            }
            catch { }
            return Path.GetFileName(full);
        }

        private static void WriteManifest(string snapshotDir, SnapshotManifest manifest)
        {
            var tmp = Path.Combine(snapshotDir, "manifest.json.tmp");
            File.WriteAllText(tmp, JsonSerializer.Serialize(manifest, JsonOpts), new UTF8Encoding(false));
            var path = Path.Combine(snapshotDir, "manifest.json");
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        public static SnapshotManifest? ReadManifest(string snapshotDir)
        {
            try
            {
                var p = Path.Combine(snapshotDir, "manifest.json");
                if (!File.Exists(p)) return null;
                return JsonSerializer.Deserialize<SnapshotManifest>(File.ReadAllText(p, Encoding.UTF8), JsonOpts);
            }
            catch { return null; }
        }

        /// <summary>최근 스냅샷 목록(최신 먼저).</summary>
        public static List<SnapshotInfo> ListSnapshots(string runtimeRoot)
        {
            var list = new List<SnapshotInfo>();
            try
            {
                var root = BackupRoot(runtimeRoot);
                if (!Directory.Exists(root)) return list;
                foreach (var d in Directory.GetDirectories(root))
                {
                    var m = ReadManifest(d);
                    if (m == null) continue;
                    list.Add(new SnapshotInfo
                    {
                        Dir = d,
                        Name = Path.GetFileName(d),
                        CreatedAt = m.CreatedAt,
                        Reason = m.Reason,
                        FileCount = m.Files?.Count ?? 0
                    });
                }
                list = list.OrderByDescending(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch { }
            return list;
        }

        /// <summary>스냅샷의 모든 파일 크기·MD5가 manifest 와 일치하는지 확인.</summary>
        public static bool VerifySnapshot(string snapshotDir, out List<string> problems)
        {
            problems = new List<string>();
            var m = ReadManifest(snapshotDir);
            if (m == null) { problems.Add("manifest.json 없음/판독 실패"); return false; }
            if (m.Files == null) { problems.Add("manifest.files 없음"); return false; }
            foreach (var e in m.Files)
            {
                var rel = (e.Path ?? "").Replace('/', Path.DirectorySeparatorChar);
                var full = Path.Combine(snapshotDir, rel);
                if (!File.Exists(full)) { problems.Add("백업 파일 없음: " + e.Path); continue; }
                var fi = new FileInfo(full);
                if (fi.Length != e.Size) problems.Add("크기 불일치: " + e.Path);
                var md5 = RuntimeLocator.Md5File(full);
                if (!string.Equals(md5, e.Md5, StringComparison.OrdinalIgnoreCase))
                    problems.Add("MD5 불일치: " + e.Path);
            }
            return problems.Count == 0;
        }

        /// <summary>MD5 확인 후 스냅샷 파일을 런타임 루트로 원복한다.</summary>
        public static bool Restore(string snapshotDir, string runtimeRoot, out string message)
        {
            message = "";
            if (!VerifySnapshot(snapshotDir, out var problems))
            {
                message = "백업 검증 실패: " + string.Join("; ", problems.Take(5));
                return false;
            }
            // 원복 직전 상태도 스냅샷(되돌리기 사고 방지)
            var m = ReadManifest(snapshotDir);
            var targets = new List<string>();
            if (m?.Files != null)
                foreach (var e in m.Files)
                    targets.Add(Path.Combine(runtimeRoot, (e.Path ?? "").Replace('/', Path.DirectorySeparatorChar)));
            Snapshot(runtimeRoot, targets, "pre-restore");

            try
            {
                foreach (var e in m!.Files!)
                {
                    var rel = (e.Path ?? "").Replace('/', Path.DirectorySeparatorChar);
                    var src = Path.Combine(snapshotDir, rel);
                    var dst = Path.Combine(runtimeRoot, rel);
                    var dir = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    var tmp = dst + ".restore.tmp";
                    File.Copy(src, tmp, true);
                    try { File.Replace(tmp, dst, null); }
                    catch
                    {
                        if (File.Exists(dst))
                        {
                            var bak = dst + ".bak-restore-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                            try { File.Delete(bak); } catch { }
                            try { File.Move(dst, bak); } catch { }
                        }
                        File.Move(tmp, dst);
                    }
                }
                message = "원복 완료: " + (m.Files?.Count ?? 0) + "개 파일 ← " + Path.GetFileName(snapshotDir);
                return true;
            }
            catch (Exception ex)
            {
                message = "원복 실패: " + ex.Message;
                return false;
            }
        }

        private static void PruneOldSnapshots(string runtimeRoot, int keep)
        {
            try
            {
                var root = BackupRoot(runtimeRoot);
                if (!Directory.Exists(root)) return;
                var dirs = Directory.GetDirectories(root)
                    .Where(d => File.Exists(Path.Combine(d, "manifest.json")))
                    .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                    .ToList();
                for (var i = keep; i < dirs.Count; i++)
                {
                    try { Directory.Delete(dirs[i], true); } catch { }
                }
            }
            catch { }
        }
    }
}
