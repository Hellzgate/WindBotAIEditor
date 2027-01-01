using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;

namespace WindBotAIEditor
{
    /// <summary>
    /// R17 신규 --uicheck 1종: profilePicker — <c>Executors\_src\*.rules.json</c> 원클릭 피커.
    /// 실제 런타임은 읽기만 하고, 쓰기는 D:\rea-out\_probe\r17\tmp_uicheck 임시 폴더에서만 한다.
    /// </summary>
    public partial class MainWindow
    {
        private static string R17ProbeDir()
        {
            var root = Directory.Exists("D:\\")
                ? Path.Combine("D:\\", "rea-out", "_probe", "r17", "tmp_uicheck")
                : Path.Combine(Path.GetTempPath(), "WindBotAIEditor_r17_uicheck");
            Directory.CreateDirectory(root);
            return root;
        }

        /// <summary>R17 profilePicker: 컨트롤/1100×700 무클리핑 + _src 스캔(.bak 제외) + 콤보 선택 로드 왕복 + 금지 패턴.</summary>
        public List<string> VerifyProfilePickerUi()
        {
            var problems = new List<string>();
            var tempRoot = Path.Combine(R17ProbeDir(), "prof_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var oldProject = _project;
            var oldProfile = _profile;
            var oldEngineText = TxtEngineName?.Text ?? "";
            var oldTab = Tabs.SelectedIndex;
            var oldRuleTab = RuleTabs == null ? -1 : RuleTabs.SelectedIndex;
            var oldDirty = _isDirty;
            try
            {
                if (CmbProjectProfiles == null || BtnRefreshProfiles == null)
                {
                    problems.Add("r17 profilePicker: CmbProjectProfiles/BtnRefreshProfiles 컨트롤 없음");
                    return problems;
                }
                if (CmbProjectProfiles.Visibility != Visibility.Visible || BtnRefreshProfiles.Visibility != Visibility.Visible)
                    problems.Add("r17 profilePicker: 프로필 피커가 보이지 않음");

                // 1) 1100×700 레이아웃 — 단일행(28px) 유지 + 설정 뷰포트 우측 클리핑 0
                SelectRuleTab(RuleTabIndex.Settings);
                MeasureAt(1100, 700);
                var comboH = CmbProjectProfiles.ActualHeight;
                var btnH = BtnRefreshProfiles.ActualHeight;
                if (comboH <= 0 || comboH > 30) problems.Add("r17 profilePicker: 프로필 콤보 높이 이상 (" + Math.Round(comboH) + "px)");
                if (btnH <= 0 || btnH > 30) problems.Add("r17 profilePicker: 새로고침 버튼 높이 이상 (" + Math.Round(btnH) + "px)");
                if (TxtEngineName == null || TxtEngineName.ActualHeight > 30)
                    problems.Add("r17 profilePicker: 엔진 행 높이가 30px 초과 (" + Math.Round(TxtEngineName?.ActualHeight ?? 0) + "px)");
                if (TxtEngineName != null && TxtEngineName.ActualWidth < 60)
                    problems.Add("r17 profilePicker: 엔진 입력칸이 너무 좁음 (" + Math.Round(TxtEngineName.ActualWidth) + "px)");

                // 카드(Border) 내부 우측 한계까지 비교 — 설정 뷰포트 전체(1056px)가 아니라 왼쪽 카드 안쪽 폭 기준
                double rightX = -1, viewW = -1;
                try
                {
                    Border? card = null;
                    DependencyObject? cur = VisualTreeHelper.GetParent(CmbProjectProfiles);
                    while (cur != null)
                    {
                        if (cur is Border b) { card = b; break; }
                        cur = VisualTreeHelper.GetParent(cur);
                    }
                    if (card != null)
                    {
                        var pt = BtnRefreshProfiles.TransformToAncestor(card)
                            .Transform(new Point(BtnRefreshProfiles.ActualWidth + BtnRefreshProfiles.Margin.Right, 0));
                        rightX = pt.X;
                        viewW = card.ActualWidth - card.Padding.Right - card.BorderThickness.Right;
                    }
                }
                catch { }
                if (viewW > 0 && rightX > viewW + 0.5)
                    problems.Add("r17 profilePicker: 1100x700 에서 프로필 행이 카드 우측으로 잘림 (" + Math.Round(rightX) + " > " + Math.Round(viewW) + ")");
                var ruleTabsH = RuleTabs == null ? 0 : RuleTabs.ActualHeight;
                if (ruleTabsH < 300)
                    problems.Add("r17 profilePicker: 1100x700 규칙 서브탭 영역이 너무 낮음 (" + Math.Round(ruleTabsH) + "px)");

                // 2) 실제 현재 런타임 스캔(읽기 전용) — 파일이 있으면 목록/콤보 일치 확인
                var realCount = 0;
                if (_project != null)
                {
                    var real = ListProfileJsonFiles();
                    realCount = real.Count;
                    foreach (var e in real)
                    {
                        if (string.IsNullOrWhiteSpace(e.DisplayName) || e.DisplayName.IndexOf(".rules.json", StringComparison.OrdinalIgnoreCase) >= 0)
                            problems.Add("r17 profilePicker: 실제 스캔 DisplayName 이상 (" + e.DisplayName + ")");
                        if (!File.Exists(e.FullPath))
                            problems.Add("r17 profilePicker: 실제 스캔 경로 없음 (" + e.FullPath + ")");
                    }
                    if (realCount > 0)
                    {
                        RefreshProjectProfiles();
                        if ((CmbProjectProfiles.Items.Count) != realCount)
                            problems.Add("r17 profilePicker: 실제 런타임 콤보 항목 수 " + CmbProjectProfiles.Items.Count + " ≠ 스캔 " + realCount);
                    }
                }

                // 3) 임시 스테이징 _src — 정본 3종 + .bak 2종(.bak 제외 검증)
                var stageRoot = Path.Combine(tempRoot, "runtime");
                var srcDir = Path.Combine(stageRoot, "Executors", "_src");
                Directory.CreateDirectory(srcDir);
                var seeds = new List<string>();
                var sourceDir = Path.Combine("D:\\edopro", "WindBot", "Executors", "_src");
                if (!Directory.Exists(sourceDir) && _project != null)
                    sourceDir = Path.Combine(_project.ExecutorsDir, "_src");
                var wanted = new[] { "SunGodTimeWizardExecutor", "DarkTimeWizardExecutor", "raisemoonExecutor" };
                if (Directory.Exists(sourceDir))
                {
                    foreach (var n in wanted)
                    {
                        var f = Path.Combine(sourceDir, n + ".rules.json");
                        if (File.Exists(f)) seeds.Add(f);
                    }
                    if (seeds.Count < 3)
                    {
                        foreach (var f in Directory.GetFiles(sourceDir, "*.rules.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                        {
                            if (seeds.Count >= 3) break;
                            if (Path.GetFileName(f).IndexOf(".bak", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            if (!seeds.Contains(f, StringComparer.OrdinalIgnoreCase)) seeds.Add(f);
                        }
                    }
                }
                var seeded = 0;
                foreach (var f in seeds)
                {
                    var name = Path.GetFileName(f);
                    if (name.IndexOf(".bak", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    File.Copy(f, Path.Combine(srcDir, name), true);
                    seeded++;
                }
                if (seeded == 0)
                {
                    // 환경 비의존 폴백: 최소 유효 프로필 3종을 합성한다
                    for (var k = 0; k < 3; k++)
                    {
                        var probeName = "Probe" + (char)('A' + k);
                        var json = "{\n  \"schemaVersion\": 13,\n  \"engine\": \"" + probeName + "\",\n  \"description\": \"r17 uicheck\",\n  \"actions\": [ { \"type\": \"GoToBattlePhase\" } ],\n  \"choices\": [ { \"on\": \"SelectCard\", \"pick\": \"firstAvailable\" } ]\n}\n";
                        File.WriteAllText(Path.Combine(srcDir, probeName + "Executor.rules.json"), json, new UTF8Encoding(false));
                    }
                }
                // .bak* 는 목록에서 제외되어야 한다
                var firstCanonical = Directory.GetFiles(srcDir, "*.rules.json")
                    .FirstOrDefault(x => Path.GetFileName(x).IndexOf(".bak", StringComparison.OrdinalIgnoreCase) < 0);
                if (firstCanonical != null)
                {
                    File.Copy(firstCanonical, Path.Combine(srcDir, "ZZBackup.bak-20260101.rules.json"), true);
                    File.Copy(firstCanonical, Path.Combine(srcDir, "ZZBackup.bak.rules.json"), true);
                    File.Copy(firstCanonical, Path.Combine(srcDir, "ZZBackup.rules.json.bak-20260101"), true);
                    File.WriteAllText(Path.Combine(srcDir, "ZZNotes.txt"), "not a profile");
                }
                var expectedCount = seeded > 0 ? seeded : 3;

                _project = new WindBotProject(stageRoot) { Target = BuildTarget.Iceygo };
                var listed = ListProfileJsonFiles();
                if (listed.Count != expectedCount)
                    problems.Add("r17 profilePicker: 스테이징 스캔 수 " + listed.Count + " (기대 " + expectedCount + ", .bak 제외)");
                if (listed.Any(e => e.FileName.IndexOf(".bak", StringComparison.OrdinalIgnoreCase) >= 0))
                    problems.Add("r17 profilePicker: .bak 파일이 목록에 포함됨");
                for (var i = 1; i < listed.Count; i++)
                    if (string.Compare(listed[i - 1].DisplayName, listed[i].DisplayName, StringComparison.OrdinalIgnoreCase) > 0)
                        problems.Add("r17 profilePicker: 목록 정렬이 이름 오름차순이 아님 (" + listed[i - 1].DisplayName + " > " + listed[i].DisplayName + ")");
                if (listed.Count > 0)
                {
                    var e0 = listed[0];
                    if (e0.ToolTipText.IndexOf(e0.FullPath, StringComparison.OrdinalIgnoreCase) < 0 ||
                        e0.ToolTipText.IndexOf("포터블 번들 사본", StringComparison.Ordinal) < 0)
                        problems.Add("r17 profilePicker: 툴팁에 경로/포터블 안내 없음");
                }

                RefreshProjectProfiles();
                if (CmbProjectProfiles.Items.Count != listed.Count)
                    problems.Add("r17 profilePicker: 콤보 항목 수 " + CmbProjectProfiles.Items.Count + " ≠ 목록 " + listed.Count);

                // 4) 각 프로필 순차 로드(직접 적용) — 예외 0 · 엔진명/경로 동기화 · 규칙 수 원본 일치
                var loadedNames = new List<string>();
                foreach (var entry in listed)
                {
                    if (!ProfileLoader.Read(entry.FullPath, out var expected, out var err) || expected == null)
                    {
                        problems.Add("r17 profilePicker: 원본 판독 실패 " + entry.FileName + " — " + err);
                        continue;
                    }
                    if (!ApplySelectedProfileEntry(entry))
                    {
                        problems.Add("r17 profilePicker: 프로필 적용 실패 " + entry.FileName);
                        continue;
                    }
                    loadedNames.Add(entry.DisplayName);
                    if (_profile == null || !string.Equals(_profile.Engine, expected.Engine, StringComparison.Ordinal))
                        problems.Add("r17 profilePicker: 엔진 불일치 " + entry.DisplayName + " (" + (_profile?.Engine ?? "null") + " ≠ " + expected.Engine + ")");
                    if (!string.Equals((TxtEngineName?.Text ?? "").Trim(), (_profile?.Engine ?? "").Trim(), StringComparison.Ordinal))
                        problems.Add("r17 profilePicker: TxtEngineName 미동기화 " + entry.DisplayName + " (" + TxtEngineName?.Text + ")");
                    if (_actions.Count != expected.Actions.Count || _choices.Count != expected.Choices.Count || _forbids.Count != (expected.Forbids?.Count ?? 0))
                        problems.Add("r17 profilePicker: 규칙 수 불일치 " + entry.DisplayName +
                                     " (행동 " + _actions.Count + "/" + expected.Actions.Count + " · 선택 " + _choices.Count + "/" + expected.Choices.Count + " · 금지 " + _forbids.Count + "/" + (expected.Forbids?.Count ?? 0) + ")");
                    if (_isDirty) problems.Add("r17 profilePicker: 로드 직후 미저장 변경 표시가 남음 " + entry.DisplayName);
                    var expectedFile = RuleCodeGen.ClassName(_profile?.Engine ?? "") + ".rules.json";
                    if (TxtProfilePath == null || (TxtProfilePath.Text ?? "").IndexOf(expectedFile, StringComparison.OrdinalIgnoreCase) < 0)
                        problems.Add("r17 profilePicker: 프로필 경로 표시 미갱신 " + expectedFile);
                }

                // 5) 콤보 선택 이벤트 경로(SelectionChanged → OnProjectProfileSelected → 로드) — 다른 항목 선택 시 전환 확인
                var comboItems = CmbProjectProfiles.Items.Cast<ProfileEntry>().ToList();
                if (comboItems.Count >= 2)
                {
                    var currentIdx = CmbProjectProfiles.SelectedIndex;
                    var other = comboItems[(currentIdx + 1) % comboItems.Count];
                    CmbProjectProfiles.SelectedItem = other;
                    if (!ProfileLoader.Read(other.FullPath, out var expOther, out _) || expOther == null)
                        problems.Add("r17 profilePicker: 콤보 전환 원본 판독 실패");
                    else if (_profile == null || !string.Equals(_profile.Engine, expOther.Engine, StringComparison.Ordinal))
                        problems.Add("r17 profilePicker: 콤보 선택으로 프로필이 전환되지 않음 (" + (_profile?.Engine ?? "null") + " ≠ " + expOther.Engine + ")");
                    if (!ReferenceEquals(CmbProjectProfiles.SelectedItem, other))
                        problems.Add("r17 profilePicker: 콤보 선택 항목이 유지되지 않음");
                }

                // 6) IsForbiddenBundlePath — _src 정본 rules.json 허용 / .bak* · .pdb · .log · .build.json · .cs 차단 / samples .cs 예외
                bool Forbidden(string p) => RuntimeCheckService.IsForbiddenBundlePath(p, out _);
                if (Forbidden("runtime/windbot-iceygo/Executors/_src/SunGodTimeWizardExecutor.rules.json"))
                    problems.Add("r17 profilePicker: _src 정본 rules.json 이 금지로 판정됨");
                if (Forbidden("Executors/_src/raisemoonExecutor.rules.json"))
                    problems.Add("r17 profilePicker: 런타임 상대경로 _src rules.json 이 금지로 판정됨");
                if (!Forbidden("runtime/windbot-iceygo/Executors/_src/SunGodTimeWizardExecutor.rules.json.bak-20260101"))
                    problems.Add("r17 profilePicker: _src .bak- 가 금지되지 않음");
                if (!Forbidden("Executors/_src/X.bak.rules.json"))
                    problems.Add("r17 profilePicker: _src .bak.rules.json 이 금지되지 않음");
                if (!Forbidden("Executors/_src/X.pdb") || !Forbidden("Executors/_src/X.log") ||
                    !Forbidden("Executors/_src/X.build.json") || !Forbidden("Executors/_src/XExecutor.cs"))
                    problems.Add("r17 profilePicker: _src 금지 패턴(.pdb/.log/.build.json/.cs) 통과");
                if (Forbidden("samples/generated-example.cs"))
                    problems.Add("r17 profilePicker: dist samples/*.cs 예제가 금지로 판정됨");

                AddR17Metric("profilePicker=OK(real=" + realCount + ",stage=" + listed.Count + ",loaded=" + loadedNames.Count + "/" + listed.Count +
                             ",comboH=" + Math.Round(comboH) + ",rightEdge=" + Math.Round(rightX) + "/" + Math.Round(viewW) + ",ruleTabsH=" + Math.Round(ruleTabsH) + ")");
            }
            catch (Exception ex)
            {
                problems.Add("r17 profilePicker: 예외 " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    _project = oldProject;
                    if (oldProfile != null)
                    {
                        ApplyProfile(oldProfile);
                        var prev = _suppressDirty;
                        _suppressDirty = true;
                        try { if (TxtEngineName != null) TxtEngineName.Text = oldEngineText; }
                        finally { _suppressDirty = prev; }
                        if (!oldDirty) ClearDirty(); else MarkDirty();
                    }
                    RefreshProjectProfiles();
                    if (oldTab >= 0 && oldTab < Tabs.Items.Count) Tabs.SelectedIndex = oldTab;
                    if (RuleTabs != null && oldRuleTab >= 0 && oldRuleTab < RuleTabs.Items.Count) RuleTabs.SelectedIndex = oldRuleTab;
                    UpdateRuleTabChrome();
                    if (Content is FrameworkElement root) root.UpdateLayout();
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch { }
            }
            return problems;
        }
    }
}
