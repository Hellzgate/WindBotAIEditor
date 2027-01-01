using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using WindBotAIEditor.Services;

namespace WindBotAIEditor
{
    /// <summary>R16: 직전 스냅샷 목록에서 선택 → MD5 검증 → 원복.</summary>
    public partial class BackupRestoreWindow : Window
    {
        private readonly string _runtimeRoot;
        private List<RuntimeBackupService.SnapshotInfo> _snaps = new();
        public bool Restored { get; private set; }
        public string RestoreMessage { get; private set; } = "";

        public BackupRestoreWindow(string runtimeRoot)
        {
            InitializeComponent();
            _runtimeRoot = runtimeRoot ?? "";
            TxtBackupRoot.Text = RuntimeBackupService.BackupRoot(_runtimeRoot);
            LoadSnapshots();
        }

        private void LoadSnapshots()
        {
            _snaps = RuntimeBackupService.ListSnapshots(_runtimeRoot);
            ListSnapshots.ItemsSource = _snaps;
            if (_snaps.Count == 0)
            {
                TxtBackupState.Text = "백업 스냅샷이 없습니다 — 규칙 저장/사이딩 저장 시 자동 생성됩니다.";
                BtnRestore.IsEnabled = false;
            }
            else
            {
                ListSnapshots.SelectedIndex = 0;
                BtnRestore.IsEnabled = true;
            }
        }

        private void OnRefresh(object sender, RoutedEventArgs e) => LoadSnapshots();

        private void OnSnapshotSelected(object sender, SelectionChangedEventArgs e)
        {
            if (ListSnapshots.SelectedItem is not RuntimeBackupService.SnapshotInfo info)
            {
                TxtBackupDetail.Text = "";
                return;
            }
            var sb = new StringBuilder();
            sb.AppendLine("생성: " + info.CreatedAt + " · 사유: " + info.Reason);
            var ok = RuntimeBackupService.VerifySnapshot(info.Dir, out var problems);
            sb.AppendLine(ok ? "MD5 검증: OK" : "MD5 검증: 문제 " + problems.Count + "건");
            foreach (var prob in problems.Take(5)) sb.AppendLine("  ✘ " + prob);
            var m = RuntimeBackupService.ReadManifest(info.Dir);
            if (m?.Files != null)
                foreach (var f in m.Files)
                    sb.AppendLine("  " + f.Md5 + "  " + f.Size.ToString().PadLeft(9) + "  " + f.Path);
            TxtBackupDetail.Text = sb.ToString();
            TxtBackupState.Text = ok ? "원복 가능 — MD5 일치" : "백업 손상 — 원복 불가";
            BtnRestore.IsEnabled = ok;
        }

        private void OnRestore(object sender, RoutedEventArgs e)
        {
            if (ListSnapshots.SelectedItem is not RuntimeBackupService.SnapshotInfo info) return;
            if (MessageBox.Show("이 백업으로 원복할까요?\n" + info.Name + "\n(원복 전 현재 상태도 자동 백업됩니다)",
                    "런타임 백업 원복", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (RuntimeBackupService.Restore(info.Dir, _runtimeRoot, out var msg))
            {
                Restored = true;
                RestoreMessage = msg;
                TxtBackupState.Text = msg;
            }
            else
            {
                RestoreMessage = msg;
                TxtBackupState.Text = msg;
                MessageBox.Show(msg, "원복 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnClose(object sender, RoutedEventArgs e) => Close();
    }
}
