using System;
using System.IO;
using System.Text.Json;
using System.Windows;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;

namespace WindBotAIEditor
{
    /// <summary>
    /// R20 항목 11: MainWindow.xaml.cs 에서 분리한 프로필 원자적 저장/백업 블록 (partial · 로직 무변경).
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>덱/프로필 전환·창 닫기 전 "저장/버리기/취소" 확인. HeadlessMode 면 확인 없이 통과.</summary>
        private bool ConfirmUnsavedBeforeSwitch(string actionLabel)
        {
            if (!_isDirty) return true;
            if (HeadlessMode) return true;
            var r = MessageBox.Show(
                "저장하지 않은 규칙 변경 사항이 있습니다." + Environment.NewLine +
                actionLabel + " 하기 전에 저장할까요?" + Environment.NewLine + Environment.NewLine +
                "예 = 저장 후 진행 / 아니요 = 저장하지 않고 진행 / 취소 = 작업 취소",
                "미저장 변경", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
            if (r == MessageBoxResult.Cancel) return false;
            if (r == MessageBoxResult.No) return true;
            try { CommitGrids(); } catch { }
            if (SaveProfileObject(CurrentProfile(), out var err))
            {
                var note = TakeLegacyBotsSyncNote();
                if (note.Length > 0) Status(note);
                return true;
            }
            if (!HeadlessMode) MessageBox.Show("저장 실패: " + err, "규칙 저장", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        /// <summary>프로필을 .tmp → 기존 파일 .bak-시각(최근 10개) → 원자적 교체로 저장한다.</summary>
        private bool SaveProfileObject(AiProfile p, out string error)
        {
            error = "";
            try
            {
                var path = ProfilePath;
                if (string.IsNullOrEmpty(path)) { error = "프로필 경로가 없습니다"; return false; }
                WriteProfileAtomicWithBackup(path, JsonSerializer.Serialize(p, WindBotProject.JsonOpts));
                RecordSavedUndoState(p);
                ClearDirty();
                // R21: 레거시 EDOPro 폴더 + 레거시 봇 덱일 때만 bots.json 자동 갱신(포터블은 서비스가 no-op)
                _pendingLegacyBotsSyncNote = SyncLegacyBotsAfterSave(p.Engine, p.Engine);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static void WriteProfileAtomicWithBackup(string path, string json)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, json, ProfileUtf8NoBom);
            if (File.Exists(path))
            {
                var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                var bak = path + ".bak-" + stamp;
                if (File.Exists(bak)) bak = path + ".bak-" + stamp + "-" + DateTime.Now.Millisecond.ToString("000");
                File.Copy(path, bak, true);
                RotateProfileBackups(path, ProfileBackupKeep);
                try
                {
                    File.Replace(tmp, path, null);
                }
                catch
                {
                    // 일부 파일시스템은 Replace 미지원 — 임시파일 내용으로 교체 후 정리
                    File.Copy(tmp, path, true);
                    try { File.Delete(tmp); } catch { }
                }
            }
            else
            {
                File.Move(tmp, path);
            }
        }

        private static void RotateProfileBackups(string path, int keep)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(dir)) return;
                var files = Directory.GetFiles(dir, Path.GetFileName(path) + ".bak-*");
                if (files.Length <= keep) return;
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < files.Length - keep; i++)
                {
                    try { File.Delete(files[i]); } catch { }
                }
            }
            catch { }
        }
    }
}
