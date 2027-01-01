using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;

namespace WindBotAIEditor
{
    public partial class MainWindow
    {
        /// <summary>
        /// R16: 봇 패키지 ZIP 내보내기 — [런타임 · 검증 · 배포] 탭으로 이관.
        /// 포터블 iceygo(runtime\windbot-iceygo\...) / 기존 EDOPro 설치 ZIP(WindBot\Executors + install.ps1) 선택.
        /// </summary>
        private void OnExportBot(object sender, RoutedEventArgs e)
        {
            if (_project == null) { MessageBox.Show("런타임/EDOPro 폴더를 먼저 여세요.", "봇 패키지 ZIP"); return; }
            CommitGrids();

            BotEntry? bot = GridBots.SelectedItem as BotEntry;
            if (bot == null || string.IsNullOrWhiteSpace(bot.Name))
            {
                var engine0 = (TxtEngineName.Text ?? "").Trim();
                if (engine0.Length == 0)
                {
                    MessageBox.Show("봇 목록에서 내보낼 항목을 선택하거나 엔진 이름을 입력하세요.", "봇 패키지 ZIP");
                    return;
                }
                bot = new BotEntry { Name = engine0, Deck = engine0, Difficulty = 3, MasterRules = new List<int> { 5 } };
            }
            if (string.IsNullOrWhiteSpace(bot.Deck))
            {
                MessageBox.Show("이 봇에는 덱(엔진) 이름이 없습니다.", "봇 패키지 ZIP");
                return;
            }

            // R16: 내보내기 형식 선택 — 포터블 프로젝트면 포터블 패키지만 허용
            BotPackageExporter.BotExportMode mode;
            if (_project.IsPortable)
            {
                mode = BotPackageExporter.BotExportMode.IceygoPortable;
            }
            else
            {
                var ans = MessageBox.Show(
                    "어떤 형식으로 내보낼까요?" + Environment.NewLine + Environment.NewLine +
                    "예 = 포터블 iceygo 패키지 (runtime\\windbot-iceygo\\Executors|Decks|Sides|Dialogs + 설치방법.txt)" + Environment.NewLine +
                    "아니요 = 기존 EDOPro 설치 ZIP (WindBot\\Executors + bots-entry.json + install.ps1 + 설치.exe)" + Environment.NewLine +
                    "취소 = 내보내기 취소",
                    "봇 패키지 ZIP — 형식 선택", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (ans == MessageBoxResult.Cancel) return;
                mode = ans == MessageBoxResult.Yes
                    ? BotPackageExporter.BotExportMode.IceygoPortable
                    : BotPackageExporter.BotExportMode.LegacyEdopro;
            }

            var exportDir = Directory.Exists("D:\\")
                ? Path.Combine("D:\\", "WindBotBots")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WindBotBots");
            try { Directory.CreateDirectory(exportDir); } catch { }

            var suffix = mode == BotPackageExporter.BotExportMode.IceygoPortable ? "-iceygo-portable.zip" : "-bot.zip";
            var sfd = new SaveFileDialog
            {
                Title = mode == BotPackageExporter.BotExportMode.IceygoPortable
                    ? "포터블 iceygo 봇 패키지 저장"
                    : "배포용 ZIP 저장 (이 파일을 상대방에게 보내면 됩니다)",
                FileName = BotPackageExporter.SafeFileName(bot.Name) + suffix,
                Filter = "ZIP 파일|*.zip",
                InitialDirectory = Directory.Exists(exportDir)
                    ? exportDir
                    : (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            };
            if (sfd.ShowDialog() != true) return;

            // DLL 은 '마지막으로 컴파일된 결과'를 그대로 담는다 → 규칙 '내용'이 바뀌었으면 경고
            string stale = "";
            try
            {
                var warn = BotPackageExporter.StaleWarning(_project, bot);
                if (warn.Length > 0) stale = "⚠ " + warn + Environment.NewLine + Environment.NewLine;
            }
            catch { }

            var res = BotPackageExporter.Export(_project, bot, sfd.FileName, mode);
            if (!res.Ok)
            {
                MessageBox.Show("내보내기 실패: " + res.Error, "봇 패키지 ZIP");
                return;
            }

            Status("봇 패키지 ZIP 생성: " + res.ZipPath + (mode == BotPackageExporter.BotExportMode.IceygoPortable ? " (포터블 iceygo)" : " (레거시 EDOPro)"));
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "/select,\"" + res.ZipPath + "\"",
                    UseShellExecute = true
                });
            }
            catch { }
            var guide = mode == BotPackageExporter.BotExportMode.IceygoPortable
                ? "받는 사람은 포터블 번들 폴더(= WindBotAIEditor.exe 가 있는 폴더)에 ZIP 을 풀면 runtime\\windbot-iceygo\\ 아래로 실행기·덱·사이딩·대사가 들어갑니다. EDOPro 설치는 건드리지 않습니다."
                : "받는 사람은 ZIP 을 풀고 ① 설치.exe 더블클릭 또는 ② install.ps1 실행 또는 ③ 설치방법.txt 대로 수동 설치하면 됩니다." + Environment.NewLine +
                  "안드로이드 EDOPro 는 설치.exe/ps1 없이 설치방법.txt 의 [안드로이드] 절대로 복사하면 됩니다.";
            MessageBox.Show(
                stale + "봇 패키지 ZIP 을 만들었습니다." + Environment.NewLine + Environment.NewLine + res.ZipPath + Environment.NewLine + Environment.NewLine +
                "포함된 파일:" + Environment.NewLine + "  " + string.Join(Environment.NewLine + "  ", res.Files) + Environment.NewLine + Environment.NewLine + guide,
                "봇 패키지 ZIP");
        }
    }
}
