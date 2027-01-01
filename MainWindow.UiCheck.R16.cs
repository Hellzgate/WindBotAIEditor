using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows;
using WindBotAIEditor.Controls;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;

namespace WindBotAIEditor
{
    /// <summary>
    /// R16 신규 --uicheck 4종: noopBlock / sideboard / runtimeTarget / autoImmunity.
    /// 모두 검사 후 원상 복구한다 (검증 코드가 사용자 설정 파일을 쓰지 않는다).
    /// </summary>
    public partial class MainWindow
    {
        private static string R16ProbeDir()
        {
            var root = Directory.Exists("D:\\")
                ? Path.Combine("D:\\", "rea-out", "_probe", "r16", "tmp_uicheck")
                : Path.Combine(Path.GetTempPath(), "WindBotAIEditor_r16_uicheck");
            Directory.CreateDirectory(root);
            return root;
        }

        /// <summary>R16 noopBlock: CardNoopBlock 입력 → Profile.NoopBlockCards → JSON 왕복 + SettingsMap 28번째 항목 + 코드 생성.</summary>
        public List<string> VerifyNoopBlockUi()
        {
            var problems = new List<string>();
            var oldList = _profile?.NoopBlockCards == null ? null : new List<int>(_profile.NoopBlockCards);
            var oldDirty = _isDirty;
            var oldCard = CardNoopBlock?.CardId ?? 0;
            try
            {
                if (CardNoopBlock == null) { problems.Add("r16 noopBlock: CardNoopBlock 컨트롤 없음"); return problems; }
                if (TxtNoopBlock == null) problems.Add("r16 noopBlock: TxtNoopBlock 텍스트 없음");
                if (TxtNoopBlock != null && TxtNoopBlock.Visibility != Visibility.Visible)
                    problems.Add("r16 noopBlock: TxtNoopBlock 이 보이지 않음");

                var map = SettingsMap();
                if (map.Count != 28) problems.Add("r16 noopBlock: SettingsMap 항목 수 " + map.Count + " (28 기대)");
                if (!map.Any(d => d.Name == "TxtNoopBlock")) problems.Add("r16 noopBlock: SettingsMap 에 TxtNoopBlock 없음");

                if (_profile == null) _profile = new AiProfile();
                _profile.NoopBlockCards = new List<int>();
                UpdateNoopBlockText();

                CardNoopBlock.CardId = 10000090;
                AddNoopBlock(10000090);
                if (!(_profile.NoopBlockCards ?? new List<int>()).Contains(10000090))
                    problems.Add("r16 noopBlock: AddNoopBlock 후 NoopBlockCards 미반영");
                if (TxtNoopBlock != null && (TxtNoopBlock.Text ?? "").IndexOf("10000090", StringComparison.Ordinal) < 0)
                    problems.Add("r16 noopBlock: TxtNoopBlock 표시 미갱신 (" + TxtNoopBlock.Text + ")");
                if (CardNoopBlock.CardId != 0) problems.Add("r16 noopBlock: 추가 후 입력 상자가 비워지지 않음");

                var json = JsonSerializer.Serialize(CurrentProfile(), WindBotProject.JsonOpts);
                var back = JsonSerializer.Deserialize<AiProfile>(json, WindBotProject.JsonOpts);
                if (back != null) RuleMigration.Normalize(back);
                var jsonOk = back != null && back.NoopBlockCards != null && back.NoopBlockCards.Contains(10000090);
                if (!jsonOk) problems.Add("r16 noopBlock: JSON 왕복에서 NoopBlockCards 소실");

                var probeOn = new AiProfile { Engine = "probeR16Noop", NoopBlockCards = new List<int> { 10000090 } };
                var srcOn = RuleCodeGen.Generate(probeOn);
                // R15c: 헬퍼 본체는 항상 방출되지만, 대상 카드가 있으면 NoopBlockCards=[id] + 훅 호출(OnChaining/OnPreActivate)이 추가된다
                var genOk = srcOn.IndexOf("IsNoopBeltCard", StringComparison.Ordinal) >= 0
                            && srcOn.IndexOf("NoopBlockCards = [10000090]", StringComparison.Ordinal) >= 0
                            && srcOn.IndexOf("id == 10000090", StringComparison.Ordinal) >= 0
                            && srcOn.IndexOf("EngineRecordRemovalAttempt(card.Id)", StringComparison.Ordinal) >= 0
                            && srcOn.IndexOf("EngineIsRemovalBlockedThisTurn(card.Id)", StringComparison.Ordinal) >= 0
                            && srcOn.IndexOf("CheckNoopBelt", StringComparison.Ordinal) >= 0;
                if (!genOk) problems.Add("r16 noopBlock: NoopBlockCards 코드생성 누락");

                var probeOff = new AiProfile { Engine = "probeR16NoopOff" };
                var srcOff = RuleCodeGen.Generate(probeOff);
                var offOk = srcOff.IndexOf("NoopBlockCards = []", StringComparison.Ordinal) >= 0
                            && srcOff.IndexOf("id == 10000090", StringComparison.Ordinal) < 0
                            && srcOff.IndexOf("EngineRecordRemovalAttempt(card.Id)", StringComparison.Ordinal) < 0
                            && srcOff.IndexOf("EngineIsRemovalBlockedThisTurn(card.Id)", StringComparison.Ordinal) < 0
                            && srcOff.IndexOf("IsNoopBeltContext(card)", StringComparison.Ordinal) < 0;
                if (!offOk) problems.Add("r16 noopBlock: 빈 NoopBlockCards 인데 안전벨트 훅이 생성됨");

                ClearNoopBlock();
                if ((_profile.NoopBlockCards ?? new List<int>()).Count != 0)
                    problems.Add("r16 noopBlock: 비우기 실패");

                AddR16Metric("noopBlock=OK(map=" + map.Count + ",json=" + (jsonOk ? "OK" : "NG") + ",gen=" + (genOk && offOk ? "OK" : "NG") + ")");
            }
            catch (Exception ex)
            {
                problems.Add("r16 noopBlock: 예외 " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    if (_profile != null)
                    {
                        _profile.NoopBlockCards = oldList ?? new List<int>();
                        UpdateNoopBlockText();
                    }
                    if (CardNoopBlock != null) CardNoopBlock.CardId = oldCard;
                    UpdateSettingBadges();
                    if (!oldDirty) ClearDirty();
                }
                catch { }
            }
            return problems;
        }

        /// <summary>
        /// R16 sideboard: Sides/*.json 로드/UI 편집(matchGame, previousResult, signals, min, swaps)
        /// → 덱 장수/타입 오류 탐지 → 정상 케이스 원자적 저장 왕복 + 백업 검증.
        /// </summary>
        public List<string> VerifySideboardUi()
        {
            var problems = new List<string>();
            var tempRoot = Path.Combine(R16ProbeDir(), "side_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var oldEngine = _profile?.Engine;
            try
            {
                if (SidePanel == null) { problems.Add("r16 sideboard: SidePanel 없음"); return problems; }
                Directory.CreateDirectory(Path.Combine(tempRoot, "Sides"));
                Directory.CreateDirectory(Path.Combine(tempRoot, "Decks"));
                Directory.CreateDirectory(Path.Combine(tempRoot, "Decks"));
                const string deckText =
                    "#created by R16 uicheck\n#main\n97268402\n97268402\n59438930\n#extra\n17242023\n!side\n10045474\n17242023\n";

                var valid = new SideboardDocument
                {
                    SchemaVersion = 1,
                    Enabled = true,
                    Rules = new List<SideboardRule>
                    {
                        new SideboardRule
                        {
                            Id = "g2g3-win-signal",
                            When = new SideboardWhen
                            {
                                MatchGame = new List<int> { 2, 3 },
                                PreviousResult = new List<string> { "Win" },
                                OpponentSignalsAny = new List<int> { 41420027 },
                                OpponentSignalsMin = 1
                            },
                            Swaps = new List<SideboardSwap> { new SideboardSwap { Out = 97268402, In = 10045474, Count = 1 } }
                        },
                        new SideboardRule
                        {
                            Id = "g3-extra",
                            When = new SideboardWhen { MatchGame = new List<int> { 3 } },
                            Swaps = new List<SideboardSwap> { new SideboardSwap { Out = 17242023, In = 17242023, Count = 1 } }
                        }
                    }
                };

                var vrOk = SideboardRulesService.ValidateAgainstDeck(valid, deckText);
                if (!vrOk.Ok) problems.Add("r16 sideboard: 정상 문서가 검증 실패 — " + string.Join("; ", vrOk.Errors.Take(3)));

                var bad = new SideboardDocument
                {
                    SchemaVersion = 1,
                    Enabled = true,
                    Rules = new List<SideboardRule>
                    {
                        new SideboardRule
                        {
                            Id = "bad-count",
                            When = new SideboardWhen { MatchGame = new List<int> { 2 } },
                            Swaps = new List<SideboardSwap> { new SideboardSwap { Out = 97268402, In = 10045474, Count = 5 } }
                        },
                        new SideboardRule
                        {
                            Id = "bad-raw-id",
                            When = new SideboardWhen { MatchGame = new List<int> { 2 } },
                            Swaps = new List<SideboardSwap> { new SideboardSwap { Out = 12345678, In = 10045474, Count = 1 } }
                        },
                        new SideboardRule
                        {
                            Id = "bad-side-missing",
                            When = new SideboardWhen { MatchGame = new List<int> { 3 } },
                            Swaps = new List<SideboardSwap> { new SideboardSwap { Out = 97268402, In = 59438930, Count = 1 } }
                        },
                        new SideboardRule
                        {
                            Id = "bad-type",
                            When = new SideboardWhen { MatchGame = new List<int> { 3 } },
                            Swaps = new List<SideboardSwap> { new SideboardSwap { Out = 17242023, In = 10045474, Count = 1 } }
                        }
                    }
                };
                var vrBad = SideboardRulesService.ValidateAgainstDeck(bad, deckText);
                if (vrBad.Ok) problems.Add("r16 sideboard: 잘못된 문서(장수/raw ID/사이드 부족/타입)를 통과시킴");
                var cdbOpen = CardDatabase.Instance.IsOpen;
                if (vrBad.Errors.Count < (cdbOpen ? 4 : 3))
                    problems.Add("r16 sideboard: 오류 탐지 수 " + vrBad.Errors.Count + " (기대 " + (cdbOpen ? 4 : 3) + "+, CDB " + (cdbOpen ? "연결" : "미연결") + ")");

                // 잘못된 문서는 저장 거부
                var badSavePath = Path.Combine(tempRoot, "Sides", "ZZSideTest.json");
                var badSave = SideboardRulesService.SaveAtomic(badSavePath, bad, tempRoot, deckText);
                if (badSave.Ok) problems.Add("r16 sideboard: 검증 오류 문서가 저장됨");
                if (File.Exists(badSavePath)) problems.Add("r16 sideboard: 거부된 저장이 파일을 만듦");

                // 정상 문서 원자적 저장 → 두 번째 저장 시 백업 스냅샷 + MD5 검증
                var save1 = SideboardRulesService.SaveAtomic(badSavePath, valid, tempRoot, deckText);
                if (!save1.Ok) problems.Add("r16 sideboard: 정상 문서 저장 실패 — " + save1.Error);
                valid.Rules[0].Id = "edited-on-disk";
                var save2 = SideboardRulesService.SaveAtomic(badSavePath, valid, tempRoot, deckText);
                if (!save2.Ok) problems.Add("r16 sideboard: 두 번째 저장 실패 — " + save2.Error);
                if (string.IsNullOrEmpty(save2.BackupDir) || !Directory.Exists(save2.BackupDir))
                    problems.Add("r16 sideboard: 저장 전 백업 스냅샷이 생성되지 않음");
                else if (!RuntimeBackupService.VerifySnapshot(save2.BackupDir, out var backupProblems))
                    problems.Add("r16 sideboard: 백업 MD5 검증 실패 — " + string.Join("; ", backupProblems.Take(3)));

                // 패널: 실제 파일 로드 + UI 필드 편집 + 저장 왕복
                var project = new WindBotProject(tempRoot) { Target = BuildTarget.Iceygo };
                SidePanel.Bind(project, "ZZSideTest", () => deckText, Status, true);
                if (SidePanel.RuleCount != 2) problems.Add("r16 sideboard: 패널 로드 규칙 수 " + SidePanel.RuleCount + " (2 기대)");
                if (!SideboardRulesService.TryLoad(badSavePath, out var onDisk, out var loadErr) || onDisk.Rules.Count != 2)
                    problems.Add("r16 sideboard: 저장본 재로드 실패 — " + loadErr);
                else if (onDisk.Rules[0].Id != "edited-on-disk")
                    problems.Add("r16 sideboard: 저장본 id 불일치 (" + onDisk.Rules[0].Id + ")");

                if (SidePanel.RuleCount == 2)
                {
                    SidePanel.ListSideRules.SelectedIndex = 0;
                    SidePanel.TxtSideRuleId.Text = "ui-edited";
                    SidePanel.ChkSideG3.IsChecked = false;
                    SidePanel.TxtSideSignals.Text = "41420027, 83326048";
                    SidePanel.TxtSideSignalsMin.Text = "2";
                    SidePanel.Document.Rules[0].Swaps[0].Count = 1;
                    var save3 = SidePanel.TrySave();
                    if (!save3.Ok) problems.Add("r16 sideboard: 패널 저장 실패 — " + save3.Error);
                    else if (SideboardRulesService.TryLoad(badSavePath, out var afterUi, out _))
                    {
                        var r0 = afterUi.Rules[0];
                        var uiOk = r0.Id == "ui-edited"
                                   && r0.When != null && r0.When.MatchGame != null && r0.When.MatchGame.Count == 1 && r0.When.MatchGame[0] == 2
                                   && r0.When.OpponentSignalsAny != null && r0.When.OpponentSignalsAny.Contains(83326048)
                                   && r0.When.OpponentSignalsMin == 2;
                        if (!uiOk) problems.Add("r16 sideboard: UI 편집값이 저장본에 반영되지 않음 (id=" + r0.Id + ")");
                    }
                    // UI 오류 탐지: 잘못된 문서를 주입하면 실시간 검증 바가 오류 표시 + 저장 거부
                    SidePanel.ApplyDocument(bad);
                    var uiVr = SidePanel.ValidateNow();
                    if (uiVr.Ok) problems.Add("r16 sideboard: 패널 검증이 오류를 못 잡음");
                    if ((SidePanel.ValidationText ?? "").IndexOf("오류", StringComparison.Ordinal) < 0 && (SidePanel.ValidationText ?? "").IndexOf("✘", StringComparison.Ordinal) < 0)
                        problems.Add("r16 sideboard: 검증 바 문구 미갱신 (" + SidePanel.ValidationText + ")");
                    var badPanelSave = SidePanel.TrySave();
                    if (badPanelSave.Ok) problems.Add("r16 sideboard: 패널이 오류 문서를 저장함");
                }

                // RuntimeBackupService: 스냅샷 생성 → 변경 → MD5 검증 → 원복 왕복
                var restoreRoot = Path.Combine(tempRoot, "restoretest");
                Directory.CreateDirectory(restoreRoot);
                var rf = Path.Combine(restoreRoot, "sample.txt");
                File.WriteAllText(rf, "v1-original");
                var snapDir = RuntimeBackupService.Snapshot(restoreRoot, new[] { rf }, "uicheck");
                File.WriteAllText(rf, "v2-changed");
                var restoreOk = !string.IsNullOrEmpty(snapDir)
                                && RuntimeBackupService.VerifySnapshot(snapDir, out _)
                                && RuntimeBackupService.Restore(snapDir, restoreRoot, out _)
                                && File.ReadAllText(rf) == "v1-original"
                                && RuntimeBackupService.ListSnapshots(restoreRoot).Count >= 2;
                if (!restoreOk) problems.Add("r16 sideboard: RuntimeBackupService 스냅샷/원복 왕복 실패");

                AddR16Metric("sideboard=OK(rules=2,errors=" + vrBad.Errors.Count + ",cdb=" + (cdbOpen ? "on" : "off") +
                             ",backup=" + (string.IsNullOrEmpty(save2.BackupDir) ? "NG" : "OK") +
                             ",restore=" + (restoreOk ? "OK" : "NG") + ")");
            }
            catch (Exception ex)
            {
                problems.Add("r16 sideboard: 예외 " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    if (_profile != null && oldEngine != null) _profile.Engine = oldEngine;
                    SyncSideboardContext();
                    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
                }
                catch { }
            }
            return problems;
        }

        /// <summary>R16 runtimeTarget: PortableIceygo ↔ LegacyEdopro 전환 · 빌드 타깃 전달 · EDOPro write-guard 차단.</summary>
        public List<string> VerifyRuntimeTargetUi()
        {
            var problems = new List<string>();
            var oldOverride = RuntimeLocator.ModeOverride;
            var oldCli = RuntimeLocator.CliIceygoExe;
            var oldTarget = CmbBuildTarget?.SelectedValue as string;
            var edopro = RuntimeLocator.DefaultEdoproCandidates.FirstOrDefault(Directory.Exists) ?? @"D:\edopro";
            try
            {
                if (CmbRuntimeMode == null || CmbBuildTarget == null) { problems.Add("r16 runtimeTarget: 컨트롤 없음"); return problems; }

                // 1) PortableIceygo 전환
                RuntimeLocator.ModeOverride = RuntimeLocator.ModePortable;
                ApplyRuntimeMode(RuntimeLocator.ModePortable, persist: false, switchProject: false);
                var pOk = RuntimeLocator.EffectiveRuntimeMode() == RuntimeLocator.ModePortable
                          && (CmbRuntimeMode.SelectedValue as string) == RuntimeLocator.ModePortable
                          && (CmbBuildTarget.SelectedValue as string) == "iceygo"
                          && CurrentBuildTarget == BuildTarget.Iceygo;
                if (!pOk) problems.Add("r16 runtimeTarget: PortableIceygo 전환 실패 (mode=" + RuntimeLocator.EffectiveRuntimeMode() +
                                       ", build=" + (CmbBuildTarget.SelectedValue as string) + ")");
                if (TxtBuildTargetBadge == null || (TxtBuildTargetBadge.Text ?? "").IndexOf("iceygo", StringComparison.OrdinalIgnoreCase) < 0)
                    problems.Add("r16 runtimeTarget: 빌드바 타깃 배지(iceygo) 미갱신 (" + (TxtBuildTargetBadge == null ? "null" : TxtBuildTargetBadge.Text) + ")");

                // 2) EDOPro 쓰기 가드 — 포터블 모드에서는 EDOPro 폴더 쓰기 차단
                var guardFile = Path.Combine(edopro, "WindBot", "Executors", "ZZR16Guard.dll");
                if (!RuntimeLocator.IsWriteBlocked(guardFile))
                    problems.Add("r16 runtimeTarget: 포터블 모드인데 EDOPro 경로 write-guard 미동작");
                var sideDoc = new SideboardDocument();
                var blockedSave = SideboardRulesService.SaveAtomic(Path.Combine(edopro, "WindBot", "Sides", "zz_r16_guard_test.json"), sideDoc, null, null);
                if (blockedSave.Ok || !blockedSave.Error.Contains("write-guard"))
                    problems.Add("r16 runtimeTarget: SideboardRulesService 쓰기 차단 실패 (" + blockedSave.Error + ")");

                var fakeLegacy = new WindBotProject(Path.Combine(edopro, "WindBot")) { Target = BuildTarget.Legacy };
                var blockedBuild = PluginBuilder.BuildFromSource(fakeLegacy, "ZZR16Guard", "namespace WindBotAIEditor.Guard { public class ZZR16Guard { } }");
                if (blockedBuild.Ok || (blockedBuild.Log ?? "").IndexOf("write-guard", StringComparison.Ordinal) < 0)
                    problems.Add("r16 runtimeTarget: PluginBuilder 쓰기 차단 실패 (" + blockedBuild.Log + ")");

                // 3) LegacyEdopro 전환 — 가드 해제 + 빌드 타깃 legacy
                ApplyRuntimeMode(RuntimeLocator.ModeLegacy, persist: false, switchProject: false);
                var lOk = RuntimeLocator.EffectiveRuntimeMode() == RuntimeLocator.ModeLegacy
                          && (CmbRuntimeMode.SelectedValue as string) == RuntimeLocator.ModeLegacy
                          && (CmbBuildTarget.SelectedValue as string) == "legacy"
                          && CurrentBuildTarget == BuildTarget.Legacy
                          && !RuntimeLocator.IsWriteBlocked(guardFile);
                if (!lOk) problems.Add("r16 runtimeTarget: LegacyEdopro 전환/가드 해제 실패");
                if (TxtBuildTargetBadge == null || (TxtBuildTargetBadge.Text ?? "").IndexOf("legacy", StringComparison.OrdinalIgnoreCase) < 0)
                    problems.Add("r16 runtimeTarget: 빌드바 타깃 배지(legacy) 미갱신 (" + (TxtBuildTargetBadge == null ? "null" : TxtBuildTargetBadge.Text) + ")");

                // 4) OnBuildEngine 타깃 전달 — CmbBuildTarget iceygo 선택 시 exe/출력 경로가 iceygo 로 해석
                CmbBuildTarget.SelectedValue = "iceygo";
                if (ResolveBuildTargetForUi() != BuildTarget.Iceygo)
                    problems.Add("r16 runtimeTarget: CmbBuildTarget=iceygo 인데 CurrentBuildTarget 불일치");
                var outDir = ResolveBuildOutDirForTarget(BuildTarget.Iceygo, out var iceExe);
                var hasIceExe = !string.IsNullOrWhiteSpace(iceExe) && File.Exists(iceExe);
                var legacyExec = Path.Combine(edopro, "WindBot", "Executors");
                var isoOk = !hasIceExe || (!string.IsNullOrWhiteSpace(outDir)
                             && outDir!.TrimEnd('\\').EndsWith("Executors", StringComparison.OrdinalIgnoreCase)
                             && !string.Equals(outDir!.Trim(), legacyExec.Trim(), StringComparison.OrdinalIgnoreCase)
                             && string.Equals(Path.GetDirectoryName(outDir!.TrimEnd('\\')) ?? "", Path.GetDirectoryName(Path.GetFullPath(iceExe!)) ?? "", StringComparison.OrdinalIgnoreCase));
                if (!isoOk) problems.Add("r16 runtimeTarget: iceygo 출력 경로가 iceygo 루트의 Executors 로 격리되지 않음 (" + outDir + ")");
                CmbBuildTarget.SelectedValue = "legacy";
                if (ResolveBuildTargetForUi() != BuildTarget.Legacy)
                    problems.Add("r16 runtimeTarget: CmbBuildTarget=legacy 인데 CurrentBuildTarget 불일치");

                AddR16Metric("runtimeTarget=OK(mode=P<->L,guard=on/off,iceExe=" + (hasIceExe ? "found" : "none") + ")");
            }
            catch (Exception ex)
            {
                problems.Add("r16 runtimeTarget: 예외 " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    RuntimeLocator.ModeOverride = oldOverride;
                    RuntimeLocator.CliIceygoExe = oldCli;
                    if (CmbBuildTarget != null) CmbBuildTarget.SelectedValue = oldTarget ?? "legacy";
                    UpdateRuntimeStatusUi();
                }
                catch { }
            }
            return problems;
        }

        /// <summary>R16 autoImmunity: ScanAutoImmunities 요약 텍스트 갱신 + CDB 미연결 폴백 무크래시 + 코드생성.</summary>
        public List<string> VerifyAutoImmunityUi()
        {
            var problems = new List<string>();
            var paths = CardDatabase.Instance.Paths.ToList();
            try
            {
                if (TxtAutoImmunitySummary == null) { problems.Add("r16 autoImmunity: TxtAutoImmunitySummary 없음"); return problems; }
                if (BtnAutoImmunityPreview == null) problems.Add("r16 autoImmunity: BtnAutoImmunityPreview 없음");

                var textOn = RefreshAutoImmunitySummary();
                var wasOpen = CardDatabase.Instance.IsOpen;
                var scanOn = wasOpen ? (_autoImmunityResult?.ScannedCards ?? 0) : 0;
                if (wasOpen)
                {
                    if (textOn.IndexOf("자동 내성: 완전", StringComparison.Ordinal) < 0)
                        problems.Add("r16 autoImmunity: CDB 연결 상태인데 요약 텍스트 미갱신 (" + textOn + ")");
                    if (_autoImmunityResult == null || scanOn <= 0) problems.Add("r16 autoImmunity: 스캔 결과 캐시 없음/0장");
                    var probe = new AiProfile { Engine = "probeR16Imm" };
                    var src = RuleCodeGen.Generate(probe);
                    if (src.IndexOf("AutoFullImmune", StringComparison.Ordinal) < 0)
                        problems.Add("r16 autoImmunity: 자동 내성 코드생성 누락");
                }

                // CDB 미연결 폴백 — 크래시 0, 빈 스캔, 안내 문구
                CardDatabase.Instance.Close();
                var textOff = RefreshAutoImmunitySummary();
                if (textOff.IndexOf("CDB 미연결", StringComparison.Ordinal) < 0)
                    problems.Add("r16 autoImmunity: CDB 미연결 폴백 문구 없음 (" + textOff + ")");
                var scanOff = CardDatabase.Instance.ScanAutoImmunities();
                if (scanOff.ScannedCards != 0 || scanOff.FullImmune.Count != 0)
                    problems.Add("r16 autoImmunity: CDB 미연결인데 스캔 결과가 비어있지 않음");
                var probeOff = new AiProfile { Engine = "probeR16ImmOff" };
                var srcOff = RuleCodeGen.Generate(probeOff);
                if (srcOff.IndexOf("AutoFullImmune", StringComparison.Ordinal) < 0)
                    problems.Add("r16 autoImmunity: CDB 미연결 상태 코드생성 실패");
                try
                {
                    var w = new AutoImmunityWindow(null);
                    w.Close();
                }
                catch (Exception exW) { problems.Add("r16 autoImmunity: 결과 창 생성 실패 " + exW.Message); }

                AddR16Metric("autoImmunity=OK(cdb=" + (wasOpen ? "on" : "off") + ",fallback=OK,scanOn=" +
                             (wasOpen ? scanOn.ToString() : "n/a") + ")");
            }
            catch (Exception ex)
            {
                problems.Add("r16 autoImmunity: 예외 " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    if (paths.Count > 0) CardDatabase.Instance.OpenMany(paths);
                    RefreshAutoImmunitySummary();
                    UpdateRuntimeStatusUi();
                }
                catch { }
            }
            return problems;
        }
    }
}
