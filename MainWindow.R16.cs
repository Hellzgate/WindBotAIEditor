using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;

namespace WindBotAIEditor
{
    /// <summary>
    /// R16: 런타임 모드 · 빌드 타깃 · R15c 안전장치 UI · BO3 사이딩 컨텍스트 연결.
    /// </summary>
    public partial class MainWindow
    {
        private RuntimeLocator.CdbSource? _lastCdbSource;
        private CardDatabase.AutoImmunityScanResult? _autoImmunityResult;
        private bool _r16UiReady;
        private bool _r16SuppressRuntimeEvent;
        private readonly List<string> _r16MetricList = new();

        /// <summary>--uicheck r16 보고용 핵심 수치.</summary>
        public string R16Metrics => string.Join(" ", _r16MetricList);

        internal void AddR16Metric(string s) { if (!string.IsNullOrEmpty(s)) _r16MetricList.Add(s); }

        /// <summary>
        /// R16 검증용: GUI 로드 → CurrentProfile → JSON 저장 파이프라인을 지정 경로에 그대로 실행한다.
        /// (실서비스 rules.json 은 읽기만 하고, 출력은 별도 경로에 쓴다 — 무손실 왕복 검증)
        /// </summary>
        public bool SaveProfileToPath(string outPath, out string error)
        {
            error = "";
            try
            {
                CommitGrids();
                var p = CurrentProfile();
                WriteProfileAtomicWithBackup(outPath, System.Text.Json.JsonSerializer.Serialize(p, WindBotProject.JsonOpts));
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        internal BuildTarget ResolveBuildTargetForUi() => CurrentBuildTarget;

        /// <summary>OnBuildEngine 과 같은 타깃별 exe/출력 경로 해석 (--uicheck 검증용으로 공유).</summary>
        internal string? ResolveBuildOutDirForTarget(BuildTarget target, out string? iceExe)
        {
            iceExe = null;
            if (target != BuildTarget.Iceygo) return _project?.ExecutorsDir;
            iceExe = RuntimeLocator.ResolveIceygoExe();
            if (string.IsNullOrWhiteSpace(iceExe)) return null;
            return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(iceExe)) ?? ".", "Executors");
        }

        public static List<ChoiceOption> BuildTargetOptions => new()
        {
            new ChoiceOption { Id = "iceygo", Label = "iceygo (권장 · BO3)" },
            new ChoiceOption { Id = "legacy", Label = "legacy (기존 EDOPro)" }
        };

        public static List<ChoiceOption> RuntimeModeOptions => new()
        {
            new ChoiceOption { Id = RuntimeLocator.ModePortable, Label = "포터블 iceygo (권장 · BO3 사이딩 지원)" },
            new ChoiceOption { Id = RuntimeLocator.ModeLegacy, Label = "기존 EDOPro WindBot (레거시)" }
        };

        private void InitR16Ui()
        {
            if (CmbBuildTarget != null)
            {
                CmbBuildTarget.ItemsSource = BuildTargetOptions;
                var target = RuntimeLocator.IsPortableMode() ? "iceygo" : "legacy";
                CmbBuildTarget.SelectedValue = target;
            }
            if (CmbRuntimeMode != null) CmbRuntimeMode.ItemsSource = RuntimeModeOptions;
            _r16UiReady = true;
            UpdateBuildTargetBadge();
            UpdateRuntimeStatusUi();
            RefreshAutoImmunitySummary();
            UpdateNoopBlockText();
            UpdateRawHookStatus();
        }

        private BuildTarget CurrentBuildTarget =>
            string.Equals(CmbBuildTarget?.SelectedValue as string, "iceygo", StringComparison.OrdinalIgnoreCase)
                ? BuildTarget.Iceygo
                : BuildTarget.Legacy;

        private void OnBuildTargetChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_r16UiReady) return;
            var target = CurrentBuildTarget;
            if (TxtBuildTargetHint != null)
                TxtBuildTargetHint.Text = target == BuildTarget.Iceygo ? "→ iceygo DLL (WindBot.exe 직접 참조)" : "→ legacy DLL (EDOPro Executors)";
            UpdateBuildTargetBadge();
            Status("빌드 타깃: " + (target == BuildTarget.Iceygo ? "iceygo (권장 · BO3)" : "legacy (기존 EDOPro)"));
        }

        /// <summary>R16 보정: AI 설정 하단 빌드바의 현재 빌드 타깃 상태 배지 갱신.</summary>
        private void UpdateBuildTargetBadge()
        {
            if (TxtBuildTargetBadge == null) return;
            var isIce = string.Equals(CmbBuildTarget?.SelectedValue as string, "iceygo", StringComparison.OrdinalIgnoreCase);
            TxtBuildTargetBadge.Text = isIce ? "타깃: iceygo (포터블)" : "타깃: legacy";
        }

        /// <summary>R16 보정: 규칙 서브탭 변경 — ⑥ BO3 사이딩 활성 시 조건식 미리보기 바를 숨겨 스왑 그리드·검증 바를 넓힌다.</summary>
        private void OnRuleTabChanged(object sender, SelectionChangedEventArgs e)
        {
            // RuleTabs 내부 DataGrid/ListBox 의 SelectionChanged 도 버블링되므로 발신자를 확인한다.
            if (!ReferenceEquals(sender, RuleTabs)) return;
            UpdateRuleTabChrome();
        }

        internal void UpdateRuleTabChrome()
        {
            try
            {
                if (PnlCondPreview == null || RuleTabs == null) return;
                PnlCondPreview.Visibility = RuleTabs.SelectedIndex == RuleTabIndex.Sideboard
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }
            catch { }
        }

        // ================= 런타임 모드 / 상태 =================

        private string CurrentEffectiveRuntimeMode()
        {
            if (!string.IsNullOrWhiteSpace(RuntimeLocator.ModeOverride))
                return RuntimeLocator.NormalizeMode(RuntimeLocator.ModeOverride);
            return RuntimeLocator.EffectiveRuntimeMode();
        }

        private void SetBuildTargetForMode(string mode)
        {
            if (CmbBuildTarget == null) return;
            CmbBuildTarget.SelectedValue = mode == RuntimeLocator.ModePortable ? "iceygo" : "legacy";
            UpdateBuildTargetBadge();
        }

        private void UpdateRuntimeStatusUi()
        {
            if (CmbRuntimeMode == null) return;
            try
            {
                var mode = CurrentEffectiveRuntimeMode();
                var prev = _r16SuppressRuntimeEvent;
                _r16SuppressRuntimeEvent = true;
                try { CmbRuntimeMode.SelectedValue = mode; }
                finally { _r16SuppressRuntimeEvent = prev; }
            }
            catch { }

            // WindBot.exe 경로 + MD5 축약
            if (TxtRuntimeExePath != null)
            {
                string? exe = null;
                try { exe = RuntimeLocator.ResolveIceygoExe(out var source); } catch { }
                if (!string.IsNullOrWhiteSpace(exe))
                {
                    var exists = File.Exists(exe);
                    var md5 = exists ? RuntimeLocator.ShortMd5(exe) : "없음";
                    TxtRuntimeExePath.Text = (exists ? "iceygo WindBot.exe: " : "iceygo WindBot.exe 경로(파일 없음): ") + exe +
                                             "  ·  MD5 " + md5;
                    TxtRuntimeExePath.ToolTip = exe;
                }
                else
                {
                    TxtRuntimeExePath.Text = "iceygo WindBot.exe 없음 — 번들 runtime\\windbot-iceygo\\WindBot.exe 를 배치하거나 설정에 경로를 지정하세요";
                    TxtRuntimeExePath.ToolTip = RuntimeLocator.PortableExe;
                }
            }

            // CDB 출처 — R16 보정: 후보 파일 수(Files.Count)가 아니라 실제 연결된 수(Paths.Count)를 함께 보여
            // 상단바(로드 수)와 일치시킨다. 후보가 상한(64)을 넘으면 "(후보 N개 중 상위 M개)"로 이유를 드러낸다.
            var cdbText = "";
            var srcForCdb = _lastCdbSource ?? RuntimeLocator.ResolveCdbSources(null, null);
            if (srcForCdb.IsOpen)
            {
                var loaded = CardDatabase.Instance.IsOpen ? CardDatabase.Instance.Paths.Count : 0;
                cdbText = "CDB(읽기 전용): " + srcForCdb.Label + " · " + loaded + "개 로드";
                if (srcForCdb.Files.Count > loaded)
                    cdbText += " (후보 " + srcForCdb.Files.Count + "개 중 상위 " + loaded + "개)";
            }
            else
                cdbText = "CDB 미연결 — EDOPro 폴더 또는 cdb\\ 지정 시 카드명·자동 내성 스캔 활성화";
            if (TxtCdbSourceStatus != null) TxtCdbSourceStatus.Text = cdbText;
            if (TxtCdbSourceBadge != null) TxtCdbSourceBadge.Text = cdbText;
        }

        private void OnRuntimeModeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_r16UiReady || _r16SuppressRuntimeEvent) return;
            var mode = RuntimeLocator.NormalizeMode(CmbRuntimeMode.SelectedValue as string);
            if (mode.Length == 0) return;
            ApplyRuntimeMode(mode, persist: !HeadlessMode, switchProject: !HeadlessMode);
        }

        /// <summary>런타임 모드 적용 — UI 상태 갱신, (GUI) 설정 저장 + 프로젝트 전환.</summary>
        internal void ApplyRuntimeMode(string mode, bool persist, bool switchProject)
        {
            mode = RuntimeLocator.NormalizeMode(mode);
            if (mode.Length == 0) return;
            if (persist)
            {
                try
                {
                    var s = AppSettings.Load();
                    s.RuntimeMode = mode;
                    s.Save();
                }
                catch { }
            }
            if (!persist)
                RuntimeLocator.ModeOverride = mode;   // 헤드리스/테스트: 파일 설정을 건드리지 않고 유효 모드만 전환
            SetBuildTargetForMode(mode);
            UpdateRuntimeStatusUi();
            if (!switchProject) return;
            if (mode == RuntimeLocator.ModePortable)
            {
                if (!TryOpenPortableRuntime())
                {
                    Status("포터블 iceygo 런타임을 열지 못했습니다 — WindBot.exe 경로를 확인하세요");
                    if (!HeadlessMode)
                        MessageBox.Show("포터블 iceygo WindBot.exe 를 찾지 못했습니다.\n경로: " + RuntimeLocator.PortableExe, "런타임 모드");
                }
            }
            else
            {
                var ed = FindEdoproRoot();
                if (!string.IsNullOrWhiteSpace(ed)) OpenEdopro(ed!);
                else
                {
                    PromptForEdopro();
                    if (_project == null || _project.IsPortable)
                        Status("기존 EDOPro 폴더를 찾지 못했습니다 — [런타임 · 검증 · 배포] 에서 폴더를 여세요");
                }
            }
        }

        /// <summary>포터블 iceygo 런타임을 현재 프로젝트로 연다. exe 가 없으면 false.</summary>
        private bool TryOpenPortableRuntime()
        {
            var exe = RuntimeLocator.ResolveIceygoExe();
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return false;
            string root;
            try { root = Path.GetDirectoryName(Path.GetFullPath(exe)) ?? ""; } catch { return false; }
            if (root.Length == 0) return false;

            App.WindBotRoot = root;
            App.EdoproRoot = FindEdoproRoot();   // EDOPro 는 읽기 전용(CDB/테마/리플레이) 보조 경로로만 유지
            _project = new WindBotProject(root) { Target = BuildTarget.Iceygo };
            DuelLogLocator.SetWindBotRoot(root);
            TxtRoot.Text = root;

            OpenCardDatabase(App.EdoproRoot);
            if (!string.IsNullOrWhiteSpace(App.EdoproRoot))
            {
                try { ThemeCatalog.Instance.Load(App.EdoproRoot); } catch { }
                if (!HeadlessMode) { try { PreReleaseCatalog.Instance.StartScan(App.EdoproRoot); } catch { } }
            }
            LoadBots();
            LoadDecks();
            RefreshDialogFiles();
            UpdatePreReleaseWarning();
            SetBuildTargetForMode(RuntimeLocator.ModePortable);
            UpdateRuntimeStatusUi();
            RefreshProjectProfiles();   // R17: _src\*.rules.json 프로필 피커 갱신
            Status("포터블 iceygo 런타임 열림: " + root);
            return true;
        }

        private string FindEdoproRoot()
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(App.EdoproRoot) && Directory.Exists(App.EdoproRoot) &&
                    File.Exists(Path.Combine(App.EdoproRoot, "EDOPro.exe"))) return App.EdoproRoot;
                var saved = AppSettings.Load().EdoproPath;
                if (!string.IsNullOrWhiteSpace(saved) && AppSettings.LooksLikeEdopro(saved)) return saved!;
                foreach (var c in RuntimeLocator.DefaultEdoproCandidates)
                    if (AppSettings.LooksLikeEdopro(c)) return c;
            }
            catch { }
            return "";
        }

        // ================= R15c 안전장치 (NoopBlockCards / 자동 내성) =================

        private void UpdateNoopBlockText()
        {
            if (TxtNoopBlock == null) return;
            var ids = _profile?.NoopBlockCards;
            if (ids == null || ids.Count == 0) { TxtNoopBlock.Text = "(없음)"; return; }
            var sb = new StringBuilder();
            foreach (var id in ids)
            {
                if (sb.Length > 0) sb.Append(", ");
                var nm = CardDatabase.Instance.IsOpen ? CardDatabase.Instance.NameOf(id) : "";
                sb.Append(id).Append(nm.Length > 0 ? "(" + nm + ")" : "");
            }
            TxtNoopBlock.Text = sb.ToString();
        }

        private void OnAddNoopBlock(object sender, RoutedEventArgs e) => AddNoopBlock(CardNoopBlock?.CardId ?? 0);
        private void OnClearNoopBlock(object sender, RoutedEventArgs e) => ClearNoopBlock();

        internal bool AddNoopBlock(int id)
        {
            if (id <= 0) { Status("카드를 먼저 선택하세요"); return false; }
            if (_profile == null) return false;
            _profile.NoopBlockCards ??= new List<int>();
            if (!_profile.NoopBlockCards.Contains(id)) _profile.NoopBlockCards.Add(id);
            if (CardNoopBlock != null) CardNoopBlock.CardId = 0;
            UpdateNoopBlockText();
            MarkDirty();
            try { UpdateSettingBadges(); } catch { }
            Status("헛발동 안전벨트 카드 추가: " + id + " (총 " + _profile.NoopBlockCards.Count + "개)");
            return true;
        }

        internal void ClearNoopBlock()
        {
            _profile?.NoopBlockCards?.Clear();
            if (CardNoopBlock != null) CardNoopBlock.CardId = 0;
            UpdateNoopBlockText();
            MarkDirty();
            try { UpdateSettingBadges(); } catch { }
            Status("헛발동 안전벨트 목록을 비웠습니다");
        }

        /// <summary>40 CDB 자동 내성 4종 요약 텍스트 갱신 (CDB 미연결 → 안전 폴백).</summary>
        public string RefreshAutoImmunitySummary()
        {
            try
            {
                if (TxtAutoImmunitySummary == null) return "";
                if (!CardDatabase.Instance.IsOpen)
                {
                    _autoImmunityResult = null;
                    TxtAutoImmunitySummary.Text = "자동 내성: CDB 미연결 (스캔 생략) — 수동 내성 목록·NoopBlockCards 는 정상 적용";
                    return TxtAutoImmunitySummary.Text;
                }
                var r = CardDatabase.Instance.ScanAutoImmunities();
                _autoImmunityResult = r;
                TxtAutoImmunitySummary.Text = "자동 내성: 완전 " + r.FullImmune.Count + " · 비대상 " + r.NonTargetImmune.Count +
                                              " · 몬스터효과 " + r.MonsterEffectImmune.Count + " · 파괴 " + r.DestroyImmune.Count +
                                              " (공식 " + r.OfficialCards + " / 전체 " + r.ScannedCards + "장)";
                return TxtAutoImmunitySummary.Text;
            }
            catch (Exception ex)
            {
                _autoImmunityResult = null;
                try { TxtAutoImmunitySummary.Text = "자동 내성: 스캔 오류 — " + ex.Message; } catch { }
                return TxtAutoImmunitySummary?.Text ?? "";
            }
        }

        private void OnAutoImmunityPreview(object sender, RoutedEventArgs e)
        {
            try
            {
                RefreshAutoImmunitySummary();
                var w = new AutoImmunityWindow(_autoImmunityResult) { Owner = this };
                w.ShowDialog();
                RefreshAutoImmunitySummary();
            }
            catch (Exception ex) { Status("자동 내성 결과 창 실패: " + ex.Message); }
        }

        // ================= TryCustomSelectCard 상태 배지 =================

        private static readonly Regex RawHookRegex = new Regex(@"\bIList<ClientCard>\s+TryCustomSelectCard\s*\(([^)]*)\)", RegexOptions.Compiled);

        /// <summary>rawMembers 의 TryCustomSelectCard 선언 감지 — 4인자/5인자/미선언 + rawMembers 줄 수.</summary>
        public string UpdateRawHookStatus()
        {
            if (TxtRawHookStatus == null) return "";
            var raw = _profile?.RawMembers ?? "";
            var m = string.IsNullOrEmpty(raw) ? Match.Empty : RawHookRegex.Match(raw);
            if (!m.Success)
            {
                TxtRawHookStatus.Text = "TryCustomSelectCard 미선언";
                return TxtRawHookStatus.Text;
            }
            var rawArgs = m.Groups[1].Value.Trim();
            var argc = rawArgs.Length == 0 ? 0 : rawArgs.Split(',').Length;
            var lines = raw.Replace("\r\n", "\n").Split('\n').Length;
            TxtRawHookStatus.Text = "TryCustomSelectCard (" + argc + "인자) · rawMembers " + lines + "줄";
            return TxtRawHookStatus.Text;
        }

        // ================= ⑥ BO3 사이딩 컨텍스트 =================

        private void SyncSideboardContext()
        {
            if (SidePanel == null) return;
            var project = _project;
            var engine = (_profile?.Engine ?? "").Trim();
            if (project == null || engine.Length == 0)
            {
                SidePanel.Bind(project, engine, null, Status, HeadlessMode);
                return;
            }
            SidePanel.Bind(project, engine, () => CurrentDeck().text, Status, HeadlessMode);
        }

        // ================= 5번 탭 핸들러 (자가 점검 / 백업 복원) =================

        private void OnRuntimeCheck(object sender, RoutedEventArgs e)
        {
            var res = RuntimeCheckService.RuntimeCheck(RuntimeLocator.ResolveIceygoExe());
            var lines = new List<RuntimeCheckService.CheckItem>();
            lines.Add(new RuntimeCheckService.CheckItem
            {
                Name = "런타임 자가 점검",
                Status = res.Ok ? "ok" : (res.FailCount > 0 ? "fail" : "warn"),
                Detail = res.ExitLabel + " · " + res.RuntimeDir
            });
            lines.AddRange(res.Items);
            ListIssues.ItemsSource = null;
            ListIssues.ItemsSource = lines.Select(i => "[" + i.Status + "] " + i.Name + " — " + i.Detail).ToList();
            Status("런타임 자가 점검: " + res.ExitLabel + " (fail " + res.FailCount + " / warn " + res.WarnCount + ")");
            TxtRunHint.Text = "런타임 자가 점검 " + res.ExitLabel + " — 상세는 ② 프로젝트 검증 목록";
        }

        private void OnRestoreBackup(object sender, RoutedEventArgs e)
        {
            if (HeadlessMode) return;
            if (_project == null) { MessageBox.Show("런타임/EDOPro 폴더를 먼저 여세요.", "백업 복원"); return; }
            try
            {
                var w = new BackupRestoreWindow(_project.Root) { Owner = this };
                w.ShowDialog();
                if (w.Restored)
                {
                    Status(w.RestoreMessage);
                    OpenCardDatabase(_project.IsPortable ? FindEdoproRoot() : App.EdoproRoot);
                    LoadBots();
                    LoadDecks();
                    RefreshDialogFiles();
                    SyncSideboardContext();
                    RefreshProjectProfiles();   // R17: 백업 복원 후 _src 프로필 목록 갱신
                    UpdateRuntimeStatusUi();
                }
            }
            catch (Exception ex) { MessageBox.Show("백업 복원 창 실패: " + ex.Message); }
        }
    }
}
