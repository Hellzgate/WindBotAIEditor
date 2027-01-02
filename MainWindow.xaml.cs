using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;
using Condition = WindBotAIEditor.Models.Condition;

namespace WindBotAIEditor
{
    /// <summary>
    /// 2026-11-01: 조건 "그룹" 배지 색 — 같은 그룹 번호는 같은 색(괄호로 묶인다는 표시).
    /// 0(기본)은 회색. 테마와 무관하게 고정 팔레트를 쓴다(그룹 구분이 목적이므로).
    /// </summary>
    public sealed class ConditionGroupBrushConverter : System.Windows.Data.IValueConverter
    {
        private static readonly Color[] Palette =
        {
            Color.FromRgb(0x4F, 0x74, 0xB8),   // 1 파랑
            Color.FromRgb(0xA8, 0x4E, 0x63),   // 2 분홍
            Color.FromRgb(0x4E, 0x8A, 0x4E),   // 3 초록
            Color.FromRgb(0xA8, 0x7C, 0x3A),   // 4 주황
            Color.FromRgb(0x7A, 0x5E, 0xA8),   // 5 보라
            Color.FromRgb(0x3F, 0x82, 0x8A),   // 6 청록
        };

        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            int g = 0;
            try { g = value == null ? 0 : System.Convert.ToInt32(value); } catch { g = 0; }
            if (g <= 0) return new SolidColorBrush(Color.FromRgb(0x45, 0x45, 0x4C));
            return new SolidColorBrush(Palette[(g - 1) % Palette.Length]);
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>2026-11-01: 그룹 표시 문자열 — 0 은 "—", 나머지는 "1", "2" …</summary>
    public sealed class ConditionGroupTextConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            int g = 0;
            try { g = value == null ? 0 : System.Convert.ToInt32(value); } catch { g = 0; }
            return g <= 0 ? "—" : g.ToString();
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }
    public partial class MainWindow : Window
    {
        private WindBotProject? _project;
        private AiProfile _profile = new AiProfile();
        private string[] _allDecks = Array.Empty<string>();

        // ===== P0-2: 미저장 편집 보호 / 원자적 저장 =====
        /// <summary>헤드리스(--uicheck/--shot 등) 모드 — 설정 저장·모달·타이머·백그라운드 스캔을 차단한다.</summary>
        public bool HeadlessMode { get; }
        private bool _isDirty;
        private bool _suppressDirty = true;
        private bool _skipDirtyPromptOnce;
        private bool _deckChangeBusy;
        private string? _lastDeckFile;
        private const int ProfileBackupKeep = 10;
        private static readonly UTF8Encoding ProfileUtf8NoBom = new UTF8Encoding(false);
        /// <summary>미저장 편집 여부 (--uicheck/테스트용 공개)</summary>
        public bool IsDirty => _isDirty;

        private readonly ObservableCollection<BotEntry> _bots = new();
        private readonly ObservableCollection<ActionRule> _actions = new();
        private readonly ObservableCollection<ChoiceRule> _choices = new();
        private readonly ObservableCollection<ForbidRule> _forbids = new();
        private readonly ObservableCollection<FinishTrigger> _triggers = new();
        private readonly ObservableCollection<OppTrigger> _opps = new();
        private readonly ObservableCollection<RouteSet> _routes = new();
        private readonly ObservableCollection<RouteSet> _routesSecond = new();

        /// <summary>⑤ 탭에서 지금 편집 중인 트랙 (false = 선공, true = 후공)</summary>
        private bool _routeSecondTrack;

        /// <summary>왼쪽 목록에서 고른 루트 1벌 (오른쪽 단계 카드·진입 조건의 대상)</summary>
        private RouteSet? _selectedRouteSet;

        /// <summary>조건을 편집 중인 순위 (null 이면 선택한 루트의 진입 조건을 편집)</summary>
        private RouteOption? _selectedRouteOption;

        /// <summary>⑤ 탭 UI 재구성 중 재진입 방지 (ItemsSource 재바인딩 → SelectionChanged)</summary>
        private bool _routeUiBusy;

        // ===== 콤보박스 바인딩용 정적 목록 =====
        public static List<string> ExecutorTypes => PluginBuilder.ExecutorTypes.ToList();
        public static List<ConditionKind> ConditionKinds => Models.ConditionKind.All;
        public static List<PickPolicy> PickPolicies => PickPolicy.All;
        public static List<ResistantModeOption> ResistantModes => ResistantModeOption.All;
        public static List<ExecutorTypeOption> ExecutorTypeOptions => ExecutorTypeOption.All;   // 2026-11-01: 한글 라벨
        /// <summary>2026-11-01: 조건 그룹 번호 콤보 (0 = 기본)</summary>
        public static List<int> CondGroupNumbers => System.Linq.Enumerable.Range(0, 10).ToList();
        public static List<ChoiceKind> ChoiceKinds => ChoiceKind.All;
        public static List<ForbidAction> ForbidActions => ForbidAction.All;
        public static List<TurnScopeOption> TurnScopes => TurnScopeOption.All;
        public static List<FinishZone> FinishZones => FinishZone.All;
        public static List<FinishAction> FinishActions => FinishAction.All;
        public static List<string> Ops => new() { ">=", "<=", "==", "!=", ">", "<" };
        public static List<ChoiceOption> Sides => new()
        {
            new ChoiceOption { Id = "me", Label = "나(AI)" },
            new ChoiceOption { Id = "enemy", Label = "상대" },
        };
        public static List<string> Joins => new() { "and", "or" };
        public static List<ConditionModeOption> ConditionModes => ConditionModeOption.All;
        public static List<HintOption> HintOptions => HintOption.All;
        public static List<RaceOption> Races => RaceOption.All;
        public static ObservableCollection<ThemeOption> Themes => ThemeCatalog.Instance.All;
        public static List<ChainBasisOption> ChainBases => ChainBasisOption.All;
        public static List<SummonZoneOption> SummonZones => SummonZoneOption.All;
        public static List<PositionOption> Positions => PositionOption.All;
        public static List<OptionIndexOption> OptionIndexes => OptionIndexOption.All;   // 2026-11-01: 옵션(0=첫째)

        private static readonly List<ChoiceOption> RpsChoices = new()
        {
            new ChoiceOption { Id = "random", Label = "랜덤 (기본)" },
            new ChoiceOption { Id = "1",      Label = "1 고정" },
            new ChoiceOption { Id = "2",      Label = "2 고정" },
            new ChoiceOption { Id = "3",      Label = "3 고정" },
        };

        private static readonly List<ChoiceOption> TurnChoices = new()
        {
            new ChoiceOption { Id = "random", Label = "랜덤 (기본)" },
            new ChoiceOption { Id = "first",  Label = "선공" },
            new ChoiceOption { Id = "second", Label = "후공" },
        };

        public MainWindow() : this(false) { }

        public MainWindow(bool headless)
        {
            HeadlessMode = headless;
            InitializeComponent();

            GridBots.ItemsSource = _bots;
            GridActions.ItemsSource = _actions;
            GridChoices.ItemsSource = _choices;
            GridForbids.ItemsSource = _forbids;
            GridTriggers.ItemsSource = _triggers;
            GridOpps.ItemsSource = _opps;
            UpdateRouteTrackUi();

            CardPanel.ApplyCardRequested += OnApplyCardFromDb;
            StartEffectDescTimer();   // B-45: 효과번호 후보 로드 + 5분 자동 갱신

            CmbRps.ItemsSource = RpsChoices;
            CmbRps.SelectedValue = "random";
            CmbTurnChoice.ItemsSource = TurnChoices;
            CmbTurnChoice.SelectedValue = "random";
            CmbChainBasis.ItemsSource = ChainBases;
            CmbChainBasis.SelectedValue = "code";
            CmbFreePlaySetKind.ItemsSource = FreePlaySetKindOption.All;   // B-15
            CmbFreePlaySetKind.SelectedValue = "all";
            UpdateFreePlaySetSpellUi();
            InitR16Ui();   // R16: 빌드 타깃 · 런타임 모드 · BO3 사이딩 패널 초기화

            ChkDarkMode.IsChecked = AppSettings.Load().DarkMode;
            Loaded += (_, __) =>
            {
                UpdateProfilePath();
                var spec = Environment.GetEnvironmentVariable("WB_AUTO");
                if (!string.IsNullOrWhiteSpace(spec))
                {
                    var parts = spec.Split(':');
                    var deck = "AI_" + parts[0] + ".ydk";
                    if (ListDecks.ItemsSource is IEnumerable<string> items && items.Contains(deck))
                        ListDecks.SelectedItem = deck;
                    if (parts.Length > 1 && int.TryParse(parts[1], out var t1)) Tabs.SelectedIndex = t1;
                    if (parts.Length > 2 && int.TryParse(parts[2], out var t2)) SelectRuleTab(t2);
                }
            };
            ApplyTheme(ChkDarkMode.IsChecked == true);

            UpdateRuleSummary();
            // B-24: 카탈로그 스캔(백그라운드)이 끝나면 상태줄 경고를 갱신한다
            PreReleaseCatalog.Instance.Ready += OnPreReleaseCatalogReady;
            TryAutoDetect(silent: true);

            HookDirtyTracking();
            _suppressDirty = false;
            _isDirty = false;
            UpdateProfilePath();
        }

        // ================= 테마 =================

        private bool _suppressThemeSave;

        private void OnThemeChanged(object sender, RoutedEventArgs e)
            => ApplyTheme(ChkDarkMode.IsChecked == true);

        private void ApplyTheme(bool dark)
        {
            var dict = new ResourceDictionary
            {
                Source = new Uri(dark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative)
            };
            var md = Application.Current.Resources.MergedDictionaries;
            if (md.Count > 0) md[0] = dict; else md.Add(dict);

            if (!HeadlessMode && !_suppressThemeSave)
            {
                var s = AppSettings.Load();
                s.DarkMode = dark;
                s.Save();
            }
        }

        /// <summary>R16 보정: --shot 테마 강제 전환 — 테마 사전과 다크 모드 체크박스 UI 를 함께 동기화하고
        /// 사용자 설정(settings.json)은 건드리지 않는다.</summary>
        internal void ApplyThemeForShot(bool dark)
        {
            _suppressThemeSave = true;
            try
            {
                if (ChkDarkMode != null) ChkDarkMode.IsChecked = dark;
                ApplyTheme(dark);
            }
            finally { _suppressThemeSave = false; }
        }

        // ================= 시작 / 경로 =================

        private void TryAutoDetect(bool silent)
        {
            var saved = AppSettings.Load();
            var mode = RuntimeLocator.EffectiveRuntimeMode(saved);
            if (mode == RuntimeLocator.ModePortable)
            {
                if (TryOpenPortableRuntime()) return;
                Status("포터블 iceygo WindBot.exe 를 찾지 못했습니다 — [런타임 · 검증 · 배포] 탭에서 경로를 확인하세요");
            }
            if (!string.IsNullOrWhiteSpace(saved.EdoproPath) && AppSettings.LooksLikeEdopro(saved.EdoproPath))
            {
                OpenEdopro(saved.EdoproPath);
                return;
            }

            foreach (var c in RuntimeLocator.DefaultEdoproCandidates)
            {
                if (AppSettings.LooksLikeEdopro(c)) { OpenEdopro(c); return; }
            }

            PromptForEdopro();
            UpdateRuntimeStatusUi();
        }

        private void PromptForEdopro()
        {
            if (HeadlessMode) return;   // P1-10: 헤드리스에서는 모달을 띄우지 않는다
            var dlg = new OpenFolderDialog { Title = "EDOPro 폴더를 선택하세요 (EDOPro.exe 가 있는 폴더)" };
            if (dlg.ShowDialog() != true) return;

            if (!AppSettings.LooksLikeEdopro(dlg.FolderName))
            {
                var r = MessageBox.Show("이 폴더에서 EDOPro.exe 또는 WindBot 폴더를 찾지 못했습니다." + Environment.NewLine + "그래도 사용할까요?",
                    "EDOPro 폴더", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (r != MessageBoxResult.Yes) return;
            }
            OpenEdopro(dlg.FolderName);
        }

        private void OnAutoDetect(object sender, RoutedEventArgs e) => PromptForEdopro();

        private void OnBrowseRoot(object sender, RoutedEventArgs e) => PromptForEdopro();

        private void OnOpenRoot(object sender, RoutedEventArgs e) => OpenEdopro(TxtRoot.Text);

        private void OpenEdopro(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            {
                MessageBox.Show("폴더가 존재하지 않습니다:" + Environment.NewLine + path, "열기");
                return;
            }

            var edopro = path;
            var windbot = Path.Combine(path, "WindBot");
            if (!File.Exists(Path.Combine(windbot, "WindBot.exe")))
            {
                if (File.Exists(Path.Combine(path, "WindBot.exe")))
                {
                    windbot = path;
                    edopro = Directory.GetParent(path)?.FullName ?? path;
                }
                else
                {
                    MessageBox.Show("이 폴더에서 WindBot\\WindBot.exe 를 찾지 못했습니다." + Environment.NewLine +
                                    "EDOPro.exe 가 있는 폴더를 선택해 주세요.", "EDOPro 폴더");
                    return;
                }
            }

            App.EdoproRoot = edopro;
            App.WindBotRoot = windbot;
            _project = new WindBotProject(windbot) { Target = BuildTarget.Legacy };
            DuelLogLocator.SetWindBotRoot(windbot);   // 2026-11-01: duel-log 를 WindBot 폴더에서도 읽는다
            TxtRoot.Text = edopro;

            var settings = AppSettings.Load();
            settings.EdoproPath = edopro;
            if (!HeadlessMode) settings.Save();

            OpenCardDatabase(edopro);
            try { ThemeCatalog.Instance.Load(edopro); } catch { }
            UpdateProfilePath();
            // B-24: 프리릴리즈 / 정규 카드 ID 매핑을 백그라운드에서 만든다 (UI 를 막지 않는다)
            if (!HeadlessMode) PreReleaseCatalog.Instance.StartScan(edopro);
            LoadBots();
            LoadDecks();
            RefreshDialogFiles();
            UpdatePreReleaseWarning();
            UpdateRuntimeStatusUi();
            RefreshProjectProfiles();   // R17: Executors\_src\*.rules.json 프로필 피커 갱신
            Status("EDOPro 열림: " + edopro + " · 테마 " + ThemeCatalog.Instance.All.Count + "개");
        }

        /// <summary>
        /// R16: CDB 읽기 전용 연결 — 우선순위는 RuntimeLocator.ResolveCdbSources
        /// (① CLI --cdb-root ② 번들 cdb ③ 기존 EDOPro repositories/expansions ④ 안전 폴백).
        /// </summary>
        private void OpenCardDatabase(string? edoproRoot)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(edoproRoot) && Directory.Exists(edoproRoot))
                    EffectCatalog.Instance.Load(edoproRoot!);
            }
            catch { }

            string? windRoot = null;
            if (_project != null) windRoot = _project.IsPortable ? _project.Root : null;
            if (windRoot == null && !string.IsNullOrWhiteSpace(edoproRoot))
            {
                var wb = Path.Combine(edoproRoot!, "WindBot");
                windRoot = Directory.Exists(wb) ? wb : edoproRoot;
            }
            var src = RuntimeLocator.ResolveCdbSources(windRoot, null);
            _lastCdbSource = src;
            if (!src.IsOpen)
            {
                TxtCdb.Text = "카드DB: 없음 (CDB 미연결)";
                UpdateRuntimeStatusUi();
                Status("CDB 를 찾지 못했습니다 — 규칙 편집·iceygo 컴파일은 정상 동작합니다");
                return;
            }

            CardDatabase.Instance.OpenMany(src.Files);
            // 2026-11-01: DB 가 열렸으니 효과 라벨을 새 형식(strN 포함)으로 다시 만든다
            try
            {
                EffectDescCatalog.Instance.ResetLabels();
                foreach (var c in _choices) c.ResetOptionChoices();   // 옵션desc 후보도 카드DB 기준으로 재생성
                RefreshEffectDescs(true);
            }
            catch { }
            var opened = CardDatabase.Instance.Paths.Count;
            // R16 보정: Label 에 '읽기 전용' 이 중복되지 않게 여기서 한 번만 붙인다(로드 수는 연결 수, 후보 수는 런타임 탭에 표시).
            TxtCdb.Text = $"카드DB {opened}개 · {src.Label} (읽기 전용)";
            UpdateRuntimeStatusUi();
            RefreshAutoImmunitySummary();
            Status($"카드 DB {opened}개 연결 ({src.Label})");
        }

        private void OnReloadCdb(object sender, RoutedEventArgs e)
        {
            var root = _project != null && _project.IsPortable
                ? (string.IsNullOrEmpty(App.EdoproRoot) ? FindEdoproRoot() : App.EdoproRoot)
                : (string.IsNullOrEmpty(App.EdoproRoot) ? App.WindBotRoot : App.EdoproRoot);
            OpenCardDatabase(root);
        }

        // ================= 프로필 =================

        private string ProfilePath =>
            _project == null ? "" : Path.Combine(_project.ExecutorsDir, "_src", RuleCodeGen.ClassName(_profile.Engine) + ".rules.json");

        private void UpdateProfilePath()
        {
            if (TxtProfilePath == null) return;
            var baseText = _project == null ? "" : "→ " + ProfilePath;
            TxtProfilePath.Text = baseText + (_isDirty && baseText.Length > 0 ? "  ● 미저장 변경" : "");
        }

        private void OnEngineNameChanged(object sender, TextChangedEventArgs e) => UpdateProfilePath();

        private AiProfile CurrentProfile()
        {
            _profile.Engine = (TxtEngineName.Text ?? "").Trim();
            _profile.Description = (TxtEngineDesc.Text ?? "").Trim();
            _profile.FreePlay = ChkFreePlay.IsChecked == true;
            _profile.DebugEffectLog = ChkDebugEffect.IsChecked == true;
            _profile.RpsHand = (CmbRps.SelectedValue as string) ?? "random";
            _profile.TurnChoice = (CmbTurnChoice.SelectedValue as string) ?? "random";
            _profile.DialogFile = (CmbDialog.SelectedValue as string) ?? "";
            _profile.ChainBasis = (CmbChainBasis.SelectedValue as string) ?? "code";
            _profile.AvoidColumnCard = CardAvoidColumn?.CardId ?? 0;
            _profile.SameNameAliases = ChkSameNameAliases.IsChecked == true;   // B-12
            _profile.ShowPreErrata = ChkShowPreErrata.IsChecked == true;       // B-28
            _profile.DefaultSummonPosition = (CmbDefaultPosition.SelectedValue as string) ?? "attack";   // B-31
            _profile.AttackOnlyWinnable = ChkAttackOnlyWinnable.IsChecked == true;   // B-36
            _profile.LinkPlaceAware = ChkLinkPlace.IsChecked == true;              // N-5
            _profile.RouteAuthoritative = ChkRouteAuthoritative.IsChecked == true;  // B-73 (2026-11-02)
            _profile.SkipResistantGlobal = ChkSkipResistantGlobal.IsChecked == true;   // 2026-11-01
            _profile.SkipDestructImmuneOnDestroy = ChkSkipDestructImmune.IsChecked == true;   // 2026-11-01
            _profile.SkipEffectImmuneTargets = ChkSkipEffectImmune.IsChecked == true;         // 2026-11-02
            _profile.SkipEffectImmuneNegate = ChkSkipEffectImmuneNegate.IsChecked == true;    // 2026-11-02
            _profile.NegateCardIds ??= new List<int>();
            _profile.SkipDestructImmuneDestroy = ChkSkipDestructImmuneDestroy.IsChecked == true;   // 2026-11-02
            _profile.AndroidSafeCheck = ChkAndroidSafe.IsChecked == true;                            // 2026-11-02
            _profile.DestroyCardIds ??= new List<int>();
            _profile.EffectImmuneCards ??= new List<int>();
            _profile.FreePlaySetSpell = ChkFreePlaySetSpell.IsChecked == true;                     // B-15
            _profile.FreePlaySetSpellKind = (CmbFreePlaySetKind.SelectedValue as string) ?? "all";
            _profile.FreePlaySetSpellExclude ??= new List<int>();
            _profile.FreePlayProtectExtra = ChkFreePlayProtectExtra.IsChecked == true;              // B-16
            _profile.NoopBlockCards ??= new List<int>();                                           // R16 / R15c 안전벨트
            _profile.Actions = _actions.ToList();
            _profile.Choices = _choices.ToList();
            _profile.Forbids = _forbids.ToList();
            _profile.Triggers = _triggers.ToList();
            _profile.OppTriggers = _opps.ToList();
            _profile.Routes = _routes;
            _profile.RoutesSecond = _routesSecond;
            _profile.Route = null;          // 구형 단일 루트는 더 이상 쓰지 않는다
            _profile.RouteSecond = null;
            return _profile;
        }

        private void ApplyProfile(AiProfile p)
        {
            var prevSuppress = _suppressDirty;
            _suppressDirty = true;
            try { ApplyProfileCore(p); }
            finally
            {
                _suppressDirty = prevSuppress;
                UpdateProfilePath();
            }
        }

        private void ApplyProfileCore(AiProfile p)
        {
            _profile = p;
            TxtEngineName.Text = p.Engine;
            TxtEngineDesc.Text = p.Description;
            ChkFreePlay.IsChecked = p.FreePlay;
            ChkDebugEffect.IsChecked = p.DebugEffectLog;
            CmbRps.SelectedValue = string.IsNullOrWhiteSpace(p.RpsHand) ? "random" : p.RpsHand;
            CmbTurnChoice.SelectedValue = string.IsNullOrWhiteSpace(p.TurnChoice) ? "random" : p.TurnChoice;
            CmbDialog.SelectedValue = string.IsNullOrWhiteSpace(p.DialogFile) ? "" : p.DialogFile;
            CmbChainBasis.SelectedValue = string.IsNullOrWhiteSpace(p.ChainBasis) ? "code" : p.ChainBasis;
            if (CardAvoidColumn != null) CardAvoidColumn.CardId = p.AvoidColumnCard;
            if (ChkSameNameAliases != null) ChkSameNameAliases.IsChecked = p.SameNameAliases;   // B-12
            if (ChkAttackOnlyWinnable != null) ChkAttackOnlyWinnable.IsChecked = p.AttackOnlyWinnable;   // B-36
            if (ChkLinkPlace != null) ChkLinkPlace.IsChecked = p.LinkPlaceAware;   // N-5
            if (ChkRouteAuthoritative != null) ChkRouteAuthoritative.IsChecked = p.RouteAuthoritative;   // B-73
            if (CmbDefaultPosition != null) CmbDefaultPosition.SelectedValue = string.IsNullOrWhiteSpace(p.DefaultSummonPosition) ? "attack" : p.DefaultSummonPosition;   // B-31
            if (ChkSkipResistantGlobal != null) ChkSkipResistantGlobal.IsChecked = p.SkipResistantGlobal;   // 2026-11-01
            if (ChkSkipDestructImmune != null) ChkSkipDestructImmune.IsChecked = p.SkipDestructImmuneOnDestroy;   // 2026-11-01
            if (ChkSkipEffectImmune != null) ChkSkipEffectImmune.IsChecked = p.SkipEffectImmuneTargets;   // 2026-11-02
            if (ChkSkipEffectImmuneNegate != null) ChkSkipEffectImmuneNegate.IsChecked = p.SkipEffectImmuneNegate;   // 2026-11-02
            p.NegateCardIds ??= new List<int>();
            if (CardNegate != null) CardNegate.CardId = 0;
            UpdateNegateText();
            if (ChkSkipDestructImmuneDestroy != null) ChkSkipDestructImmuneDestroy.IsChecked = p.SkipDestructImmuneDestroy;   // 2026-11-02
            if (ChkAndroidSafe != null) ChkAndroidSafe.IsChecked = p.AndroidSafeCheck;                  // 2026-11-02
            p.DestroyCardIds ??= new List<int>();
            if (CardDestroy != null) CardDestroy.CardId = 0;
            UpdateDestroyCardText();
            p.EffectImmuneCards ??= new List<int>();
            if (CardEffectImmune != null) CardEffectImmune.CardId = 0;
            UpdateEffectImmuneText();
            if (ChkShowPreErrata != null) ChkShowPreErrata.IsChecked = p.ShowPreErrata;          // B-28
            Services.CardDatabase.ShowPreErrata = p.ShowPreErrata;

            // B-15: 자유 플레이 마함 세트
            p.FreePlaySetSpellExclude ??= new List<int>();
            if (ChkFreePlaySetSpell != null) ChkFreePlaySetSpell.IsChecked = p.FreePlaySetSpell;
            if (CmbFreePlaySetKind != null)
                CmbFreePlaySetKind.SelectedValue = FreePlaySetKindOption.Find(p.FreePlaySetSpellKind).Id;
            if (CardFreePlaySetExclude != null) CardFreePlaySetExclude.CardId = 0;
            UpdateFreePlaySetSpellUi();

            // B-16: 자유 플레이 엑스트라 덱 릴리스 보호 (키가 없던 구형 파일은 기본 ON)
            if (ChkFreePlayProtectExtra != null) ChkFreePlayProtectExtra.IsChecked = p.FreePlayProtectExtra;
            // B-46: 제물 여력 가드 예외 카드
            p.FreePlayTributeGuardExcept ??= new List<int>();
            if (CardTributeGuardExcept != null) CardTributeGuardExcept.CardId = 0;
            UpdateTributeGuardExceptText();
            p.DestructibleImmuneCards ??= new List<int>();
            if (CardDestructibleImmune != null) CardDestructibleImmune.CardId = 0;
            UpdateDestructibleImmuneText();
            // R16: R15c 헛발동 안전벨트(NoopBlockCards) 양방향 바인딩
            p.NoopBlockCards ??= new List<int>();
            if (CardNoopBlock != null) CardNoopBlock.CardId = 0;
            UpdateNoopBlockText();

            _actions.Clear(); foreach (var x in p.Actions) _actions.Add(x);
            _choices.Clear(); foreach (var x in p.Choices) _choices.Add(x);
            _forbids.Clear(); foreach (var x in p.Forbids ?? new List<ForbidRule>()) _forbids.Add(x);
            _triggers.Clear(); foreach (var x in p.Triggers ?? new List<FinishTrigger>()) _triggers.Add(x);
            _opps.Clear(); foreach (var x in p.OppTriggers ?? new List<OppTrigger>()) _opps.Add(x);
            _routes.Clear(); foreach (var x in p.Routes ?? new ObservableCollection<RouteSet>()) _routes.Add(x);
            _routesSecond.Clear(); foreach (var x in p.RoutesSecond ?? new ObservableCollection<RouteSet>()) _routesSecond.Add(x);

            _selectedRouteSet = null;
            RenumberRoute();
            SelectRouteOption(null);
            UpdateRouteTrackUi();
            GridActions.SelectedIndex = _actions.Count > 0 ? 0 : -1;
            GridChoices.SelectedIndex = _choices.Count > 0 ? 0 : -1;
            OnChoiceSelected(null, null);

            UpdateProfilePath();
            UpdatePreReleaseWarning();           // B-24: 프리릴리즈 경고(자동 변환 없음)
            RefreshEffectDescs(true);            // 2026-11-01: 규칙을 읽은 뒤 효과번호 후보(목록)를 채운다
            // 2026-11-02 (A-6): 설정 배지(기본값/변경됨) + 우클릭 되돌리기 연결
            HookSettingContextMenus();
            UpdateSettingBadges();
            foreach (var c in _choices) c.ResetOptionChoices();   // 2026-11-01: 옵션desc 후보도 규칙 기준으로
            UpdateRawHookStatus();
            SyncSideboardContext();
        }

        private void TryLoadProfile(string engine)
        {
            if (_project == null || string.IsNullOrWhiteSpace(engine)) return;
            if (!_skipDirtyPromptOnce && !ConfirmUnsavedBeforeSwitch("다른 규칙 불러오기")) return;
            var path = Path.Combine(_project.ExecutorsDir, "_src", RuleCodeGen.ClassName(engine) + ".rules.json");
            if (!File.Exists(path))
            {
                _actions.Clear(); _choices.Clear(); _forbids.Clear();
                _triggers.Clear(); _opps.Clear();
                _routes.Clear(); _routesSecond.Clear();
                _selectedRouteSet = null;
                RenumberRoute();
                SelectRouteOption(null);
                UpdateRouteTrackUi();
                GridActions.SelectedIndex = -1;
                UpdatePreReleaseWarning();
                UpdateRawHookStatus();
                SyncSideboardContext();
                ClearDirty();
                return;
            }
            try
            {
                var text = File.ReadAllText(path);
                // P1-2: 분석 덤프(decks-json)를 규칙 JSON 으로 오인하지 않도록 모든 로드 경로에 가드 적용
                if (!ProfileJsonGuard.IsEditorProfile(text, out var why))
                {
                    Status("규칙 불러오기 실패: " + why);
                    return;
                }
                var p = JsonSerializer.Deserialize<AiProfile>(text, WindBotProject.JsonOpts);
                if (p != null)
                {
                    RuleMigration.Normalize(p);
                    ApplyProfile(p);
                    ClearDirty();
                }
                Status($"규칙 불러옴: {Path.GetFileName(path)} (행동 {_actions.Count} / 금지 {_forbids.Count} / " +
                       $"선공 루트 {RouteSetCount(false)}벌 {RouteStepCount(false)}단계 / 후공 루트 {RouteSetCount(true)}벌 {RouteStepCount(true)}단계)");
            }
            catch (Exception ex) { Status("규칙 불러오기 실패: " + ex.Message); }
        }

        private void OnSaveProfile(object sender, RoutedEventArgs e)
        {
            if (_project == null) { MessageBox.Show("EDOPro 폴더를 먼저 여세요."); return; }
            CommitGrids();
            var p = CurrentProfile();
            var path = ProfilePath;
            if (!SaveProfileObject(p, out var err))
            {
                MessageBox.Show("저장 실패: " + err, "오류");
                return;
            }
            Status("규칙 저장: " + path);
            if (!HeadlessMode) MessageBox.Show("저장했습니다." + Environment.NewLine + path, "규칙 저장");
        }

        // ===== P0-2: 미저장 편집 추적 · 확인 · 원자적/백업 저장 =====

        private void HookDirtyTracking()
        {
            foreach (var coll in new INotifyCollectionChanged[]
                     {
                         _actions, _choices, _forbids, _triggers, _opps, _routes, _routesSecond
                     })
                coll.CollectionChanged += OnDirtyCollectionChanged;

            TrackDirty(TxtEngineName);
            TrackDirty(TxtEngineDesc);
            foreach (var cb in new[]
                     {
                         ChkFreePlay, ChkDebugEffect, ChkSameNameAliases, ChkShowPreErrata,
                         ChkAttackOnlyWinnable, ChkLinkPlace, ChkRouteAuthoritative,
                         ChkSkipResistantGlobal, ChkSkipDestructImmune, ChkSkipEffectImmune,
                         ChkSkipEffectImmuneNegate, ChkSkipDestructImmuneDestroy, ChkAndroidSafe,
                         ChkFreePlaySetSpell, ChkFreePlayProtectExtra
                     })
                TrackDirty(cb);
            foreach (var cb in new[]
                     {
                         CmbRps, CmbTurnChoice, CmbDialog, CmbChainBasis,
                         CmbDefaultPosition, CmbFreePlaySetKind
                     })
                TrackDirty(cb);
            foreach (var grid in new[]
                     {
                         GridActions, GridConds, GridChoices, GridChoiceConds,
                         GridForbids, GridForbidConds, GridTriggers, GridOpps
                     })
                if (grid != null) grid.CellEditEnding += OnDirtyCellEditEnding;
        }

        private void TrackDirty(TextBox? tb)
        {
            if (tb != null) tb.TextChanged += (_, __) => MarkDirty();
        }

        private void TrackDirty(CheckBox? cb)
        {
            if (cb == null) return;
            cb.Checked += (_, __) => MarkDirty();
            cb.Unchecked += (_, __) => MarkDirty();
        }

        private void TrackDirty(ComboBox? cb)
        {
            if (cb != null) cb.SelectionChanged += (_, __) => MarkDirty();
        }

        private void OnDirtyCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
                foreach (var it in e.OldItems)
                    if (it is INotifyPropertyChanged np) np.PropertyChanged -= OnTrackedItemPropertyChanged;
            if (e.NewItems != null)
                foreach (var it in e.NewItems)
                    if (it is INotifyPropertyChanged np) np.PropertyChanged += OnTrackedItemPropertyChanged;
            MarkDirty();
        }

        private void OnTrackedItemPropertyChanged(object? sender, PropertyChangedEventArgs e) => MarkDirty();

        private void OnDirtyCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e) => MarkDirty();

        /// <summary>편집으로 인한 변경 표시 (HeadlessMode/로딩 중에는 무시되거나 호출부에서 해제)</summary>
        public void MarkDirty()
        {
            if (_suppressDirty || _isDirty) return;
            _isDirty = true;
            UpdateProfilePath();
        }

        private void ClearDirty()
        {
            _isDirty = false;
            UpdateProfilePath();
        }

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
            if (SaveProfileObject(CurrentProfile(), out var err)) return true;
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
                ClearDirty();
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

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!HeadlessMode && _isDirty && _project != null)
            {
                try { CommitGrids(); } catch { }
                if (!ConfirmUnsavedBeforeSwitch("창 닫기"))
                {
                    e.Cancel = true;
                    return;
                }
            }
            base.OnClosing(e);
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                OnSaveShortcut();
                return;
            }
            base.OnPreviewKeyDown(e);
        }

        private void OnSaveShortcut()
        {
            if (_project == null) { Status("EDOPro 폴더를 먼저 여세요."); return; }
            try { CommitGrids(); } catch { }
            if (!SaveProfileObject(CurrentProfile(), out var err))
            {
                Status("규칙 저장 실패: " + err);
                return;
            }
            Status("규칙 저장(Ctrl+S): " + ProfilePath);
        }

        private void OnLoadProfile(object sender, RoutedEventArgs e)
        {
            if (_project == null) { MessageBox.Show("EDOPro 폴더를 먼저 여세요."); return; }
            var path = ProfilePath;
            if (!File.Exists(path)) { MessageBox.Show("저장된 규칙이 없습니다:" + Environment.NewLine + path, "불러오기"); return; }
            TryLoadProfile((TxtEngineName.Text ?? "").Trim());
        }

        /// <summary>
        /// 2026-11-02: **임의의 규칙 JSON 불러오기** — 템플릿 재사용(패트랩 금지/선택 규칙·전역 설정).
        /// 기본은 **현재 엔진 유지**(규칙/설정만 교체). `파일의 엔진명도 적용` 체크 시 엔진명까지 바꾼다.
        /// 파일에 쓰지 않는다 — [규칙 저장] 을 눌러야 반영된다.
        /// </summary>
        private void OnImportOtherJson(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_project == null) { Status("EDOPro 폴더를 먼저 여세요"); return; }

                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "다른 규칙 JSON 불러오기",
                    Filter = "규칙 JSON (*.json)|*.json|모든 파일 (*.*)|*.*"
                };
                try
                {
                    var dir = Path.GetDirectoryName(ProfilePath);
                    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                    {
                        // R17: 기본 폴더가 없으면 현재 런타임 Executors\_src 로 폴백
                        var srcDir = _project == null ? "" : Path.Combine(_project.ExecutorsDir, "_src");
                        dir = !string.IsNullOrWhiteSpace(srcDir) && Directory.Exists(srcDir) ? srcDir : (_project?.ExecutorsDir ?? "");
                    }
                    if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
                }
                catch { }
                if (dlg.ShowDialog() != true) return;

                var text = File.ReadAllText(dlg.FileName);

                // 2026-11-02: **분석 덤프(decks-json) 오인 방지** — 스키마가 다르면 조용히 0규칙이 되므로 먼저 걸러낸다
                string why;
                if (!ProfileJsonGuard.IsEditorProfile(text, out why))
                {
                    Status("불러오기 실패: " + why);
                    return;
                }

                var p = JsonSerializer.Deserialize<AiProfile>(text, WindBotProject.JsonOpts);
                if (p == null) { Status("불러오기 실패: 규칙 JSON 형식이 아닙니다"); return; }
                RuleMigration.Normalize(p);

                // 2026-11-02: 덮어쓰기 / 추가(병합) 선택
                var info = Path.GetFileName(dlg.FileName) + "  —  행동 " + (p.Actions?.Count ?? 0) +
                           " / 선택 " + (p.Choices?.Count ?? 0) + " / 금지 " + (p.Forbids?.Count ?? 0) +
                           (string.IsNullOrWhiteSpace(p.Engine) ? "" : "  ·  엔진 " + p.Engine);
                var dlgMode = new ImportModeWindow(info) { Owner = this };
                if (dlgMode.ShowDialog() != true) { Status("다른 JSON 불러오기 취소"); return; }
                if (!ConfirmUnsavedBeforeSwitch("다른 JSON 적용")) { Status("다른 JSON 불러오기 취소"); return; }

                if (dlgMode.Mode == ImportModeWindow.ImportMode.Merge)
                {
                    if (_profile == null) { Status("먼저 [규칙 불러오기] 로 현재 프로필을 준비하세요"); return; }
                    var counts = ProfileMerger.MergeInto(_profile, p);
                    ApplyProfile(_profile);   // 병합 결과를 화면에 반영
                    MarkDirty();
                    UpdateRuleSummary();
                    Status("다른 JSON 추가(병합): " + counts.Summary + " · 전역 설정 유지 · [규칙 저장] 으로 반영");
                    return;
                }

                var fileEngine2 = p.Engine ?? "";
                var applyEngine2 = ChkImportApplyEngine.IsChecked == true;
                if (!applyEngine2)
                {
                    var cur2 = (TxtEngineName.Text ?? "").Trim();
                    p.Engine = string.IsNullOrWhiteSpace(cur2) ? fileEngine2 : cur2;
                }

                ApplyProfile(p);
                MarkDirty();
                UpdateRuleSummary();

                var counts2 = "행동 " + _actions.Count + " / 선택 " + _choices.Count + " / 금지 " + _forbids.Count +
                              " / 루트 " + RouteSetCount(false) + "벌";
                // 2026-11-02: 규칙이 하나도 없으면 명확히 알린다 (스키마가 다른 파일을 조용히 여는 것 방지)
                if (_actions.Count + _choices.Count + _forbids.Count == 0)
                {
                    Status("불러왔지만 규칙이 0개입니다 — 에디터 규칙 JSON이 아닐 수 있습니다 (원본 .cs 를 --scaffold 로 변환)");
                    return;
                }
                Status("다른 JSON 덮어쓰기: " + Path.GetFileName(dlg.FileName) + " — " + counts2 +
                       (applyEngine2 ? " · 엔진 적용(" + p.Engine + ")" : " · 엔진 유지(" + p.Engine + ")") +
                       " · [규칙 저장] 으로 반영");
            }
            catch (Exception ex)
            {
                Status("다른 JSON 불러오기 실패: " + ex.Message);
            }
        }

        private void OnPreviewSource(object sender, RoutedEventArgs e)
        {
            CommitGrids();
            try
            {
                var target = CurrentBuildTarget;
                var src = RuleCodeGen.Generate(CurrentProfile(), target);
                TxtBuildLog.Text = "// target=" + (target == BuildTarget.Iceygo ? "iceygo" : "legacy") + Environment.NewLine + src;
            }
            catch (Exception ex) { TxtBuildLog.Text = "생성 실패: " + ex.Message; }
        }

        private void CommitGrids()
        {
            GridActions.CommitEdit(DataGridEditingUnit.Row, true);
            GridConds.CommitEdit(DataGridEditingUnit.Row, true);
            GridChoices.CommitEdit(DataGridEditingUnit.Row, true);
            GridChoiceConds.CommitEdit(DataGridEditingUnit.Row, true);
            GridForbids.CommitEdit(DataGridEditingUnit.Row, true);
            GridForbidConds.CommitEdit(DataGridEditingUnit.Row, true);
            GridTriggers.CommitEdit(DataGridEditingUnit.Row, true);
            GridOpps.CommitEdit(DataGridEditingUnit.Row, true);
            SidePanel?.CommitEdits();   // R16 ⑥ BO3 사이딩 스왑 셀 편집 커밋
        }

        private void OnBuildEngine(object sender, RoutedEventArgs e)
        {
            if (_project == null) { MessageBox.Show("EDOPro 폴더를 먼저 여세요."); return; }
            CommitGrids();

            var p = CurrentProfile();
            if (!PluginBuilder.IsValidIdentifier(RuleCodeGen.ClassName(p.Engine)))
            {
                MessageBox.Show("엔진 이름은 영문/숫자/밑줄만 사용할 수 있습니다 (예: MyDeck).", "이름 오류");
                return;
            }

            var target = CurrentBuildTarget;
            string source;
            try { source = RuleCodeGen.Generate(p, target); }
            catch (Exception ex) { MessageBox.Show("소스 생성 실패: " + ex.Message); return; }

            // 2026-11-02: 빌드 전 C#5 사전 검증 — 실패하면 DLL 을 건드리지 않는다 (R16: 타깃별 참조)
            string preReport;
            var preOk = PreBuildVerify(p, source, out preReport, target);
            if (!preOk)
            {
                TxtBuildLog.Text = preReport + Environment.NewLine + Environment.NewLine + "FAILED (사전 검증)";
                Status("사전 검증 실패 — build log 확인");
                return;
            }

            // P1-1 / P1-1(UI): 빌드 **전에** 원자적·백업 저장을 먼저 수행해 build.json 스탬프가 새 규칙 파일을 해시하도록 한다.
            // 저장 실패는 예외를 삼키지 않고 경고 표시 후 빌드를 중단한다.
            if (!SaveProfileObject(p, out var saveErr))
            {
                var saveMsg = "[저장 실패] 빌드 전에 규칙을 저장하지 못했습니다 — 빌드를 중단했습니다: " + saveErr;
                TxtBuildLog.Text = saveMsg;
                Status("규칙 저장 실패 — 빌드를 중단했습니다");
                if (!HeadlessMode)
                    MessageBox.Show(saveMsg, "규칙 저장 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string? iceExe = null, iceOutDir = null;
            if (target == BuildTarget.Iceygo)
            {
                iceExe = RuntimeLocator.ResolveIceygoExe();
                if (string.IsNullOrWhiteSpace(iceExe) || !File.Exists(iceExe))
                {
                    var msg = "[iceygo] WindBot.exe 경로가 없습니다 — 설정 IceygoRuntimePath / 환경변수 WINDBOT_ICEYGO_EXE / 앱 옆 runtime\\windbot-iceygo\\WindBot.exe 를 확인하세요";
                    TxtBuildLog.Text = msg + Environment.NewLine + Environment.NewLine + "FAILED";
                    Status("iceygo 타깃 빌드 실패 — WindBot.exe 경로 없음");
                    if (!HeadlessMode) MessageBox.Show(msg, "iceygo 타깃 빌드");
                    return;
                }
                // 포터블/iceygo 출력은 항상 iceygo 루트의 Executors 로 명시 격리 (legacy Executors 덮어쓰기 금지)
                iceOutDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(iceExe)) ?? ".", "Executors");
            }

            var res = target == BuildTarget.Iceygo
                ? PluginBuilder.BuildFromSource(_project, RuleCodeGen.ClassName(p.Engine), source, null, target, iceExe, iceOutDir)
                : PluginBuilder.BuildFromSource(_project, RuleCodeGen.ClassName(p.Engine), source);

            var note = "target=" + (target == BuildTarget.Iceygo ? "iceygo" : "legacy") +
                       (target == BuildTarget.Iceygo && !string.IsNullOrWhiteSpace(iceExe) ? " (" + Path.GetFileName(iceExe) + ")" : "") +
                       Environment.NewLine;
            if (p.FreePlay && p.Actions.Count == 0 && p.Triggers.Count == 0)
                note = "[자유 플레이] 행동 규칙이 없어 기본 AI 동작을 자동 추가했습니다. 금지 규칙만 제약으로 적용됩니다." + Environment.NewLine + Environment.NewLine;
            if (RuleCodeGen.Warnings.Count > 0)   // B-12: 별칭 8개 초과 / cdb 미로드
                note += string.Join(Environment.NewLine, RuleCodeGen.Warnings.Select(w => "[별칭] " + w)) + Environment.NewLine + Environment.NewLine;

            TxtBuildLog.Text = (string.IsNullOrWhiteSpace(preReport) ? "" : preReport + Environment.NewLine + Environment.NewLine)
                               + note + res.Log + Environment.NewLine + Environment.NewLine +
                               (res.Ok ? "OK  → " + res.OutputPath : "FAILED");

            if (res.Ok)
            {
                // 규칙 파일은 빌드 직전(SaveProfileObject)에 이미 원자적으로 저장되었다.
                Status("엔진 빌드 성공: " + Path.GetFileName(res.OutputPath) + "  (WindBot 재시작 필요)");
                UpdateProfilePath();
                RefreshProjectProfiles();   // R17: 빌드 후 _src 프로필 목록 갱신
            }
            else Status("엔진 빌드 실패 — 아래 로그 확인");
        }

        // ================= 프리릴리즈 → 정규 카드 ID (B-24) =================

        /// <summary>카탈로그 스캔 완료 (백그라운드 스레드) → UI 스레드에서 경고 갱신</summary>
        private void OnPreReleaseCatalogReady()
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    UpdatePreReleaseWarning();
                    Status("프리릴리즈 카탈로그 준비: " + PreReleaseCatalog.Instance.Stats);
                }));
            }
            catch { /* 창이 닫히는 중 */ }
        }

        /// <summary>지금 화면 기준 덱 파일 이름 + 텍스트 (선택된 덱 → 없으면 엔진 이름으로 추정)</summary>
        private (string? file, string? text) CurrentDeck()
        {
            if (_project == null) return (null, null);
            var file = ListDecks?.SelectedItem as string;
            if (string.IsNullOrEmpty(file))
            {
                var engine = (TxtEngineName?.Text ?? "").Trim();
                if (engine.Length == 0) return (null, null);
                var path = _project.DeckPath(engine);
                if (!File.Exists(path)) return (null, null);
                file = Path.GetFileName(path);
                try { return (file, _project.ReadDeck(file!)); } catch { return (file, null); }
            }

            var text = TxtDeck?.Text;
            if (string.IsNullOrEmpty(text)) { try { text = _project.ReadDeck(file!); } catch { text = null; } }
            return (file, text);
        }

        /// <summary>
        /// B-24: 규칙/덱에 프리릴리즈 ID 가 있으면 상태줄에 경고만 표시한다 (자동 변환 없음).
        /// </summary>
        private void UpdatePreReleaseWarning()
        {
            if (TxtPreReleaseWarn == null) return;
            var catalog = PreReleaseCatalog.Instance;
            if (!catalog.IsReady)
            {
                TxtPreReleaseWarn.Text = catalog.IsScanning ? "(프리릴리즈 분석 중)" : "";
                TxtPreReleaseWarn.ToolTip = null;
                return;
            }

            var ids = PreReleaseConverter.CollectIds(CurrentProfile());
            var (_, deckText) = CurrentDeck();
            if (!string.IsNullOrEmpty(deckText)) ids.AddRange(PreReleaseConverter.DeckIds(deckText));

            var pre = ids.Where(catalog.IsPreRelease).Distinct().OrderBy(x => x).ToList();
            var convertible = pre.Where(catalog.IsReleased).ToList();
            if (pre.Count == 0)
            {
                TxtPreReleaseWarn.Text = "프리릴리즈 카드 없음";
                TxtPreReleaseWarn.ToolTip = catalog.Stats;
                return;
            }
            TxtPreReleaseWarn.Text = "프리릴리즈 " + pre.Count + "장 (정규 변환 가능 " + convertible.Count + "장)";
            TxtPreReleaseWarn.ToolTip = "프리릴리즈 ID: " + string.Join(", ", pre.Select(x => x.ToString()).ToArray()) +
                                        Environment.NewLine + catalog.Stats;
        }

        /// <summary>
        /// B-24: [프리릴리즈 변환] — 규칙 + 덱의 카드 ID 중 같은 이름의 정규 카드가 있는 것만
        /// 미리보기로 보여주고, [적용] 하면 .bak 백업 후 규칙 JSON/덱을 덮어쓴다.
        /// </summary>
        private void OnPreReleaseConvert(object sender, RoutedEventArgs e)
        {
            if (_project == null) { MessageBox.Show("EDOPro 폴더를 먼저 여세요.", "프리릴리즈 변환"); return; }
            CommitGrids();

            var catalog = PreReleaseCatalog.Instance;
            if (!catalog.IsReady)
            {
                catalog.StartScan(string.IsNullOrEmpty(App.EdoproRoot) ? App.WindBotRoot : App.EdoproRoot);
                MessageBox.Show(catalog.IsScanning
                        ? "프리릴리즈 카탈로그를 분석 중입니다. 잠시 후 다시 눌러 주세요."
                        : "프리릴리즈 카탈로그를 만들지 못했습니다 (EDOPro repositories 폴더 확인).",
                    "프리릴리즈 변환");
                return;
            }

            var profile = CurrentProfile();
            var (deckFile, deckText) = CurrentDeck();
            var plan = PreReleaseConverter.Build(profile, deckText);

            if (plan.IsEmpty)
            {
                MessageBox.Show("변환할 카드가 없습니다." + Environment.NewLine + catalog.Stats,
                    "프리릴리즈 변환");
                Status("프리릴리즈 변환: 대상 없음 — " + catalog.Stats);
                return;
            }

            var dlg = new PreReleasePreviewWindow(plan) { Owner = this };
            if (dlg.ShowDialog() != true) return;

            ApplyPreReleasePlan(profile, plan, deckFile);
        }

        /// <summary>
        /// 변환 적용 — 백업(.bak-시각) → 규칙 JSON/덱 덮어쓰기 → 별칭 캐시 무효화 → 그리드·요약 새로고침.
        /// 백업 없이는 절대 덮어쓰지 않는다.
        /// </summary>
        private void ApplyPreReleasePlan(AiProfile profile, PreConvertPlan plan, string? deckFile)
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var backups = new List<string>();
            try
            {
                // 1) 규칙 JSON 백업 (라이브 규칙 파일 = Executors\_src\<엔진>.rules.json)
                var rulesPath = ProfilePath;
                if (!string.IsNullOrEmpty(rulesPath) && File.Exists(rulesPath))
                {
                    var bak = rulesPath + ".bak-" + stamp;
                    File.Copy(rulesPath, bak, true);
                    backups.Add(bak);
                }

                // 2) 덱 파일 백업
                var deckPath = "";
                if (deckFile != null && plan.NewDeckText != null)
                {
                    deckPath = _project!.DeckPath(deckFile);
                    if (File.Exists(deckPath))
                    {
                        var bak = deckPath + ".bak-" + stamp;
                        File.Copy(deckPath, bak, true);
                        backups.Add(bak);
                    }
                }

                // 3) 메모리 모델 변환 (+ 여기서 만든 프로필을 그대로 저장)
                var changed = PreReleaseConverter.Apply(profile, plan.Lookup, out var descChanged);

                // 3-1) 관측된 효과번호(옵션desc) 후보도 새 카드 ID 로 옮긴다 (2026-11-29)
                try
                {
                    var pairs = new Dictionary<int, int>();
                    foreach (var c in plan.Changes)
                        if (!pairs.ContainsKey(c.From)) pairs[c.From] = c.To;
                    var movedDesc = EffectDescCatalog.Instance.RemapCardIds(pairs);
                    if (movedDesc > 0) Status("효과번호 후보 " + movedDesc + "개 · 규칙 효과번호 " + descChanged + "개 재계산");
                }
                catch { }

                if (!string.IsNullOrEmpty(rulesPath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(rulesPath)!);
                    File.WriteAllText(rulesPath, JsonSerializer.Serialize(profile, WindBotProject.JsonOpts),
                        new UTF8Encoding(false));
                }

                if (deckPath.Length > 0 && plan.NewDeckText != null)
                {
                    _project!.WriteDeck(deckFile!, plan.NewDeckText);
                    if (string.Equals(ListDecks.SelectedItem as string, deckFile, StringComparison.OrdinalIgnoreCase))
                        TxtDeck.Text = plan.NewDeckText.Replace("\r\n", "\n").Replace("\n", "\r\n");
                }

                // 4) 같은 이름 카드 별칭(B-12) 캐시 무효화 — 다음 조회에서 새 ID 로 다시 만든다
                CardDatabase.Instance.InvalidateAliases();

                RefreshAfterPreReleaseConvert();
                ClearDirty();
                UpdateRuleSummary();
                UpdatePreReleaseWarning();

                var lines = plan.Changes.Select(c => c.Display).ToList();
                TxtBuildLog.Text = "[프리릴리즈 → 정규 변환] " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                                   Environment.NewLine +
                                   "규칙 " + plan.RuleChangeCount + "곳" +
                                   (plan.DeckChangeCount > 0 ? " · 덱 " + plan.DeckChangeCount + "장" : "") +
                                   " · 필드 " + changed + "개 변경" + Environment.NewLine +
                                   (backups.Count > 0 ? "백업: " + string.Join(Environment.NewLine + "      ", backups.ToArray())
                                                      : "백업: (기존 파일 없음 — 새로 만듦)") + Environment.NewLine +
                                   Environment.NewLine + string.Join(Environment.NewLine, lines.ToArray());

                Status("프리릴리즈 변환 완료: 규칙 " + plan.RuleChangeCount + "곳" +
                       (plan.DeckChangeCount > 0 ? " · 덱 " + plan.DeckChangeCount + "장" : "") +
                       "  (WindBot 재시작 필요)");
                MessageBox.Show("변환했습니다 — 규칙 " + plan.RuleChangeCount + "곳" +
                                (plan.DeckChangeCount > 0 ? " · 덱 " + plan.DeckChangeCount + "장" : "") +
                                Environment.NewLine +
                                (backups.Count > 0 ? "백업: " + backups[0] : "백업 없음(새 파일)") +
                                Environment.NewLine + Environment.NewLine +
                                "엔진 DLL 은 [생성 + 컴파일] 로 다시 빌드해야 적용됩니다.",
                    "프리릴리즈 변환");
            }
            catch (Exception ex)
            {
                MessageBox.Show("변환 실패: " + ex.Message + Environment.NewLine +
                                (backups.Count > 0 ? "백업은 남아 있습니다: " + backups[0] : ""), "오류");
            }
        }

        /// <summary>변환 후 그리드·제외 목록 표시를 다시 읽는다 (List&lt;int&gt; 는 알림이 없다)</summary>
        private void RefreshAfterPreReleaseConvert()
        {
            GridActions.Items.Refresh();
            GridConds.Items.Refresh();
            GridChoices.Items.Refresh();
            GridChoiceConds.Items.Refresh();
            GridForbids.Items.Refresh();
            GridForbidConds.Items.Refresh();
            GridTriggers.Items.Refresh();
            GridOpps.Items.Refresh();
            ItemsRoute?.Items.Refresh();
            UpdateFreePlaySetExcludeText();
            UpdateTributeGuardExceptText();
        }

        // ================= 규칙 편집 =================

        private void OnAddAction(object sender, RoutedEventArgs e)
        {
            _actions.Add(new ActionRule { Type = "Activate", Card = 0 });
            GridActions.SelectedIndex = _actions.Count - 1;
        }

        private void OnRemoveAction(object sender, RoutedEventArgs e)
        {
            if (GridActions.SelectedItem is ActionRule a) _actions.Remove(a);
        }

        private void OnActionSelected(object sender, SelectionChangedEventArgs e)
        {
            if (GridActions.SelectedItem is ActionRule a)
            {
                GridConds.ItemsSource = a.Conditions;
                OnCondGridPreview(GridConds, System.EventArgs.Empty);   // B-80: 미리보기 바 갱신
                TxtCondHeader.Text = $"조건 — {a.Type}" + (a.Card > 0 ? $" / {a.Card}" : " / 카드 무관");
            }
            else
            {
                GridConds.ItemsSource = null;
                ShowCondPreview("", 0, "① 행동 조건");
                TxtCondHeader.Text = "조건 — 모두 만족";
            }
        }

        private void OnAddCondition(object sender, RoutedEventArgs e)
        {
            if (GridActions.SelectedItem is not ActionRule a)
            {
                MessageBox.Show("먼저 행동 규칙을 선택하세요.", "조건 추가");
                return;
            }
            a.Conditions.Add(new Condition { Kind = "enemyMonsterCount", Op = ">=", Value = 1, Side = "enemy", Join = "and" });
            GridConds.Items.Refresh();
        }

        private void OnRemoveCondition(object sender, RoutedEventArgs e)
        {
            if (GridActions.SelectedItem is ActionRule a && GridConds.SelectedItem is Condition c)
            {
                a.Conditions.Remove(c);
                GridConds.Items.Refresh();
            }
        }

        private void OnAddChoice(object sender, RoutedEventArgs e)
        {
            _choices.Add(new ChoiceRule { On = "SelectCard", Pick = "enemyHighestAttack" });
            GridChoices.SelectedIndex = _choices.Count - 1;
            OnChoiceSelected(sender, null);
        }

        private void OnRemoveChoice(object sender, RoutedEventArgs e)
        {
            if (GridChoices.SelectedItem is ChoiceRule c) _choices.Remove(c);
            OnChoiceSelected(sender, null);
        }

        /// <summary>
        /// 2026-11-07: ② 그리드 **필터 열** 클릭 → 내성/무효/뒷면/앞면/사용됨/상대를 한 창에서 설정.
        /// (예전 6개 체크박스 열을 접어 표 폭을 줄였다. 값은 바인딩으로 즉시 반영된다)
        /// </summary>
        private void OnEditChoiceFilters(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not ChoiceRule rule) return;
            var w = new ChoiceFiltersWindow(rule) { Owner = this };
            w.ShowDialog();
            rule.NotifyFilters();
            MarkDirty();
        }

        // ---- 선택 규칙의 조건 (B-6) ----

        private ChoiceRule? SelectedChoice => GridChoices.SelectedItem as ChoiceRule;

        private void OnChoiceSelected(object sender, SelectionChangedEventArgs? e)
        {
            var c = SelectedChoice;

            // 규칙이 바뀌기 전에 조건 그리드의 편집 내용을 먼저 커밋 (입력 유실 방지)
            if (!ReferenceEquals(GridChoiceConds.ItemsSource, c?.Conditions))
                GridChoiceConds.CommitEdit(DataGridEditingUnit.Row, true);

            if (c != null)
            {
                c.Conditions ??= new List<Condition>();
                GridChoiceConds.ItemsSource = c.Conditions;
                OnCondGridPreview(GridChoiceConds, System.EventArgs.Empty);   // B-80: 미리보기 바 갱신
                ChoiceCondTitle.Text = $"규칙: {c.OnName.Label} · 우선 {c.Priority}" +
                                       (c.WhenCard > 0 ? $" · 발동카드 {c.WhenCard}" : " · 발동카드 무관");
            }
            else
            {
                GridChoiceConds.ItemsSource = null;
                ShowCondPreview("", 0, "② 선택 조건");
                ChoiceCondTitle.Text = "선택 규칙 행을 먼저 선택하세요";
            }
            GridChoiceConds.Items.Refresh();
            c?.NotifyConditions();
        }

        private void OnAddChoiceCond(object sender, RoutedEventArgs e)
        {
            var c = SelectedChoice;
            if (c == null)
            {
                MessageBox.Show("먼저 선택 규칙 행을 선택하세요.", "조건 추가");
                return;
            }
            c.Conditions ??= new List<Condition>();
            c.Conditions.Add(new Condition { Kind = "myLp", Op = "<=", Value = 4000, Side = "me", Join = "and" });
            GridChoiceConds.Items.Refresh();
            if (GridChoiceConds.Items.Count > 0) GridChoiceConds.SelectedIndex = GridChoiceConds.Items.Count - 1;
            c.NotifyConditions();
        }

        private void OnRemoveChoiceCond(object sender, RoutedEventArgs e)
        {
            var c = SelectedChoice;
            if (c != null && GridChoiceConds.SelectedItem is Condition cond)
            {
                c.Conditions.Remove(cond);
                GridChoiceConds.Items.Refresh();
                c.NotifyConditions();
            }
        }

        private void OnPickChoiceCondCard(object sender, RoutedEventArgs e)
        {
            if (GridChoiceConds.SelectedItem is not Condition cond)
            {
                MessageBox.Show("조건 행을 먼저 선택하세요.", "카드 선택");
                return;
            }
            if (PickCard(cond.Card) is int v) { cond.Card = v; GridChoiceConds.Items.Refresh(); }
        }

        /// <summary>B-14: 선택 규칙의 제외 카드 목록을 비운다 (셀 안의 × 버튼)</summary>
        private void OnClearChoiceExclude(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ChoiceRule c)
            {
                c.ClearExcludeCards();
                GridChoices.Items.Refresh();
                Status("제외 카드 목록을 비웠습니다 (규칙 우선 " + c.Priority + ")");
            }
        }

        /// <summary>B-31: 기본 소환 표시형식 (공격/수비) — ① 행동에 지정이 없는 카드에 적용</summary>
        private void OnDefaultPositionChanged(object sender, SelectionChangedEventArgs e)
        {
            string pos = (CmbDefaultPosition.SelectedValue as string) ?? "attack";
            if (_profile != null) _profile.DefaultSummonPosition = pos;
            Status("기본 표시형식: " + (pos == "defense" ? "수비" : "공격"));
        }
        /// <summary>B-36: 이길 수 없으면 공격하지 않음 토글</summary>
        private void OnAttackOnlyWinnableChanged(object sender, RoutedEventArgs e)
        {
            bool on = ChkAttackOnlyWinnable.IsChecked == true;
            if (_profile != null) _profile.AttackOnlyWinnable = on;
            Status("이길 수 없으면 공격하지 않음: " + (on ? "ON" : "OFF"));
        }
        /// <summary>N-5: 링크 마커 기반 존 선택 토글</summary>
        private void OnLinkPlaceChanged(object sender, RoutedEventArgs e)
        {
            bool on = ChkLinkPlace.IsChecked == true;
            if (_profile != null) _profile.LinkPlaceAware = on;
            Status("링크 마커 기반 존 선택: " + (on ? "ON" : "OFF"));
        }
        /// <summary>B-73 (2026-11-02): 루트 순서 강제 — ① 액션이 루트 단계를 앞지르지 못하게</summary>
        private void OnRouteAuthoritativeChanged(object sender, RoutedEventArgs e)
        {
            bool on = ChkRouteAuthoritative.IsChecked == true;
            if (_profile != null) _profile.RouteAuthoritative = on;
            Status("⑤ 루트 순서 강제: " + (on ? "ON" : "OFF"));
        }        /// <summary>2026-11-01: 내성 몹 대상 제외 — 전체 기본값 토글</summary>
        private void OnSkipResistantGlobalChanged(object sender, RoutedEventArgs e)
        {
            bool on = ChkSkipResistantGlobal.IsChecked == true;
            if (_profile != null) _profile.SkipResistantGlobal = on;
            Status("내성 몹 대상 제외(전체): " + (on ? "ON" : "OFF"));
        }
        /// <summary>2026-11-01: 파괴 선택에서 파괴 내성 카드 제외 — 전역 토글</summary>
        private void OnSkipDestructImmuneChanged(object sender, RoutedEventArgs e)
        {
            bool on = ChkSkipDestructImmune.IsChecked == true;
            if (_profile != null) _profile.SkipDestructImmuneOnDestroy = on;
            Status("파괴 선택에서 파괴 내성 카드 제외: " + (on ? "ON" : "OFF"));
        }
        /// <summary>B-32: 조건의 테마 제외 카드 목록을 비운다 (셀 안의 × 버튼)</summary>
        private void OnClearCondExclude(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is Condition cond)
            {
                cond.ExcludeCards = new List<int>();
                cond.NotifyExcludeCards();
                GridChoiceConds.Items.Refresh();
                Status("조건의 테마 제외 카드 목록을 비웠습니다");
            }
        }
        /// <summary>B-28: 에라타 전 카드 검색 표시 토글</summary>
        private void OnShowPreErrataChanged(object sender, RoutedEventArgs e)
        {
            Services.CardDatabase.ShowPreErrata = ChkShowPreErrata.IsChecked == true;
            if (_profile != null) _profile.ShowPreErrata = Services.CardDatabase.ShowPreErrata;
            Status("에라타 전 카드 검색 표시: " + (Services.CardDatabase.ShowPreErrata ? "ON" : "OFF"));
        }
        /// <summary>B-26: 테마 일반소환·세트 금지의 예외 카드 목록을 비운다 (셀 안의 × 버튼)</summary>
        private void OnClearForbidThemeExceptions(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ForbidRule f)
            {
                f.ThemeExceptionCards = new List<int>();
                f.NotifyThemeExceptions();
                GridForbids.Items.Refresh();
                Status("테마 예외 카드 목록을 비웠습니다 (우선 " + f.Priority + ")");
            }
        }

        // ================= B-15: 자유 플레이 마법/함정 세트 =================
        /// <summary>B-15: 체크박스 상태에 따라 종류/제외 카드 줄을 보이거나 숨긴다.</summary>
        private void UpdateFreePlaySetSpellUi()
        {
            if (PnlFreePlaySetSpell == null || ChkFreePlaySetSpell == null) return;
            var on = ChkFreePlaySetSpell.IsChecked == true;
            PnlFreePlaySetSpell.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (CmbFreePlaySetKind != null) CmbFreePlaySetKind.IsEnabled = on;
            if (CardFreePlaySetExclude != null) CardFreePlaySetExclude.IsEnabled = on;
            UpdateFreePlaySetExcludeText();
        }

        /// <summary>B-15: 세트 제외 카드 목록 표시 (카드명 → 없으면 ID)</summary>
        private void UpdateFreePlaySetExcludeText()
        {
            if (TxtFreePlaySetExclude == null) return;
            var ids = _profile?.FreePlaySetSpellExclude;
            if (ids == null || ids.Count == 0)
            {
                TxtFreePlaySetExclude.Text = "(없음)";
                return;
            }
            var sb = new System.Text.StringBuilder();
            foreach (var id in ids)
            {
                if (sb.Length > 0) sb.Append(", ");
                var name = CardDatabase.Instance.NameOf(id);
                sb.Append(name.Length > 0 ? name : id.ToString());
            }
            TxtFreePlaySetExclude.Text = sb.ToString();
        }

        private void OnFreePlaySetSpellChanged(object sender, RoutedEventArgs e) => UpdateFreePlaySetSpellUi();

        /// <summary>B-15: 제외 카드 입력 상자의 카드를 목록에 추가</summary>
        private void OnAddFreePlaySetExclude(object sender, RoutedEventArgs e)
            => AddFreePlaySetExclude(CardFreePlaySetExclude?.CardId ?? 0);

        /// <summary>B-15: 제외 카드 목록 비우기</summary>
        private void OnClearFreePlaySetExclude(object sender, RoutedEventArgs e) => ClearFreePlaySetExclude();

        /// <summary>B-15: 제외 카드 추가 본체 (UI/uicheck 공용)</summary>
        private bool AddFreePlaySetExclude(int id)
        {
            if (id <= 0)
            {
                Status("제외 카드: 카드명을 검색해 고른 뒤 [추가] 를 누르세요");
                return false;
            }
            _profile.FreePlaySetSpellExclude ??= new List<int>();
            if (!_profile.FreePlaySetSpellExclude.Contains(id))
                _profile.FreePlaySetSpellExclude.Add(id);
            if (CardFreePlaySetExclude != null) CardFreePlaySetExclude.CardId = 0;
            UpdateFreePlaySetExcludeText();
            Status("세트 제외 카드 추가: " + id + " (총 " + _profile.FreePlaySetSpellExclude.Count + "개)");
            return true;
        }

        /// <summary>B-15: 제외 카드 목록 비우기 본체 (UI/uicheck 공용)</summary>
        private void ClearFreePlaySetExclude()
        {
            _profile.FreePlaySetSpellExclude?.Clear();
            if (CardFreePlaySetExclude != null) CardFreePlaySetExclude.CardId = 0;
            UpdateFreePlaySetExcludeText();
            Status("세트 제외 카드 목록을 비웠습니다");
        }

        /// <summary>B-46: 제물 여력 가드 예외 목록 표시</summary>
        /// <summary>2026-11-01: 파괴 내성 카드 목록 텍스트 갱신</summary>
        private void UpdateDestructibleImmuneText()
        {
            if (TxtDestructibleImmune == null) return;
            var ids = _profile?.DestructibleImmuneCards;
            if (ids == null || ids.Count == 0) { TxtDestructibleImmune.Text = "(없음)"; return; }
            var sb = new StringBuilder();
            foreach (var id in ids)
            {
                if (sb.Length > 0) sb.Append(", ");
                var nm = Services.CardDatabase.Instance.NameOf(id);
                sb.Append(id).Append(nm.Length > 0 ? "(" + nm + ")" : "");
            }
            TxtDestructibleImmune.Text = sb.ToString();
        }

        private void OnAddDestructibleImmune(object sender, RoutedEventArgs e)
            => AddDestructibleImmune(CardDestructibleImmune?.CardId ?? 0);

        private void OnClearDestructibleImmune(object sender, RoutedEventArgs e) => ClearDestructibleImmune();

        private bool AddDestructibleImmune(int id)
        {
            if (id <= 0) { Status("카드를 먼저 선택하세요"); return false; }
            if (_profile == null) return false;
            _profile.DestructibleImmuneCards ??= new List<int>();
            if (!_profile.DestructibleImmuneCards.Contains(id))
                _profile.DestructibleImmuneCards.Add(id);
            if (CardDestructibleImmune != null) CardDestructibleImmune.CardId = 0;
            UpdateDestructibleImmuneText();
            Status("파괴 내성 카드 추가: " + id + " (총 " + _profile.DestructibleImmuneCards.Count + "개)");
            return true;
        }

        private void ClearDestructibleImmune()
        {
            _profile?.DestructibleImmuneCards?.Clear();
            if (CardDestructibleImmune != null) CardDestructibleImmune.CardId = 0;
            UpdateDestructibleImmuneText();
            Status("파괴 내성 카드 목록을 비웠습니다");
        }

        private void UpdateTributeGuardExceptText()
        {
            if (TxtTributeGuardExcept == null) return;
            var ids = _profile?.FreePlayTributeGuardExcept;
            if (ids == null || ids.Count == 0) { TxtTributeGuardExcept.Text = "(없음)"; return; }
            var sb = new System.Text.StringBuilder();
            foreach (var id in ids)
            {
                if (sb.Length > 0) sb.Append(", ");
                var name = CardDatabase.Instance.NameOf(id);
                sb.Append(name.Length > 0 ? name : id.ToString());
            }
            TxtTributeGuardExcept.Text = sb.ToString();
        }

        private void OnAddTributeGuardExcept(object sender, RoutedEventArgs e)
            => AddTributeGuardExcept(CardTributeGuardExcept?.CardId ?? 0);

        private void OnClearTributeGuardExcept(object sender, RoutedEventArgs e) => ClearTributeGuardExcept();

        /// <summary>B-46: 예외 카드 추가 본체 (UI/uicheck 공용)</summary>
        private bool AddTributeGuardExcept(int id)
        {
            if (id <= 0)
            {
                Status("제물 가드 예외: 카드명을 검색해 고른 뒤 [추가] 를 누르세요");
                return false;
            }
            _profile.FreePlayTributeGuardExcept ??= new List<int>();
            if (!_profile.FreePlayTributeGuardExcept.Contains(id))
                _profile.FreePlayTributeGuardExcept.Add(id);
            if (CardTributeGuardExcept != null) CardTributeGuardExcept.CardId = 0;
            UpdateTributeGuardExceptText();
            Status("제물 가드 예외 추가: " + id + " (총 " + _profile.FreePlayTributeGuardExcept.Count + "개)");
            return true;
        }

        /// <summary>B-46: 예외 목록 비우기 본체</summary>
        private void ClearTributeGuardExcept()
        {
            _profile.FreePlayTributeGuardExcept?.Clear();
            if (CardTributeGuardExcept != null) CardTributeGuardExcept.CardId = 0;
            UpdateTributeGuardExceptText();
            Status("제물 가드 예외 목록을 비웠습니다");
        }

        private void OnAddForbid(object sender, RoutedEventArgs e)
        {
            _forbids.Add(new ForbidRule { Card = 0, Action = "Activate", Priority = 100, EffectDesc = -1, TurnScope = "any" });
            GridForbids.SelectedIndex = _forbids.Count - 1;
        }

        private void OnRemoveForbid(object sender, RoutedEventArgs e)
        {
            if (GridForbids.SelectedItem is ForbidRule f) _forbids.Remove(f);
            OnForbidSelected(sender, null);
        }

        // ---- 금지 규칙의 예외 조건 ----

        private ForbidRule? SelectedForbid => GridForbids.SelectedItem as ForbidRule;

        private void OnForbidSelected(object sender, SelectionChangedEventArgs? e)
        {
            var f = SelectedForbid;
            if (f != null)
            {
                f.Conditions ??= new List<Condition>();
                GridForbidConds.ItemsSource = f.Conditions;
                OnCondGridPreview(GridForbidConds, System.EventArgs.Empty);   // B-80: 미리보기 바 갱신
                ForbidCondTitle.Text = $"대상: 카드 {f.Card} · {f.ActionName}";
            }
            else
            {
                GridForbidConds.ItemsSource = null;
                ShowCondPreview("", 0, "③ 금지 조건");
                ForbidCondTitle.Text = "금지 규칙 행을 먼저 선택하세요";
            }
            GridForbidConds.Items.Refresh();
        }

        private void OnAddForbidCond(object sender, RoutedEventArgs e)
        {
            var f = SelectedForbid;
            if (f == null)
            {
                MessageBox.Show("먼저 금지 규칙 행을 선택하세요.", "예외 조건 추가");
                return;
            }
            f.Conditions ??= new List<Condition>();
            f.Conditions.Add(new Condition { Kind = "enemyMonsterCount", Op = ">=", Value = 1, Side = "me", Join = "and" });
            GridForbidConds.Items.Refresh();
            if (GridForbidConds.Items.Count > 0) GridForbidConds.SelectedIndex = GridForbidConds.Items.Count - 1;
        }

        private void OnRemoveForbidCond(object sender, RoutedEventArgs e)
        {
            var f = SelectedForbid;
            if (f != null && GridForbidConds.SelectedItem is Condition c)
            {
                f.Conditions.Remove(c);
                GridForbidConds.Items.Refresh();
            }
        }

        private void OnPickForbidCondCard(object sender, RoutedEventArgs e)
        {
            if (GridForbidConds.SelectedItem is not Condition c)
            {
                MessageBox.Show("예외 조건 행을 먼저 선택하세요.", "카드 선택");
                return;
            }
            if (PickCard(c.Card) is int v) { c.Card = v; GridForbidConds.Items.Refresh(); }
        }

        /// <summary>같은 카드의 행동 규칙 조건을 예외 조건으로 복사 (그룹끼리는 OR).</summary>
        private void OnCopyForbidCondFromAction(object sender, RoutedEventArgs e)
        {
            var f = SelectedForbid;
            if (f == null)
            {
                MessageBox.Show("먼저 금지 규칙 행을 선택하세요.", "행동 조건 복사");
                return;
            }

            var sources = _actions.Where(a => a.Card > 0 && a.Card == f.Card && a.Conditions.Count > 0).ToList();
            if (sources.Count == 0)
            {
                MessageBox.Show($"카드 {f.Card} 에 조건이 설정된 행동 규칙이 없습니다." + Environment.NewLine +
                                "① 행동 · 조건 탭에서 같은 카드의 행동과 조건을 먼저 만드세요.", "행동 조건 복사");
                return;
            }

            var list = new List<Condition>();
            for (int g = 0; g < sources.Count; g++)
            {
                foreach (var c in sources[g].Conditions)
                    list.Add(new Condition { Kind = c.Kind, Op = c.Op, Value = c.Value, Count = c.Count, Card = c.Card, Side = c.Side, Join = c.Join, Not = c.Not, MonsterOnly = c.MonsterOnly, RaceId = c.RaceId, ThemeCode = c.ThemeCode });
                // 그룹 경계: 두 번째 그룹부터는 OR 로 연결
                int first = list.Count - sources[g].Conditions.Count;
                if (g > 0) list[first].Join = "or";
            }

            f.Conditions = list;
            GridForbidConds.ItemsSource = f.Conditions;
            OnCondGridPreview(GridForbidConds, System.EventArgs.Empty);   // B-80: 미리보기 바 갱신
            GridForbidConds.Items.Refresh();
            Status($"예외 조건 {list.Count}개를 행동 규칙에서 복사했습니다.");
        }

        private void OnAddTrigger(object sender, RoutedEventArgs e)
        {
            _triggers.Add(new FinishTrigger { Card = 0, Zone = "myField", WhenDone = "battle", StopOthers = true, Priority = 10, Group = 1 });
            GridTriggers.SelectedIndex = _triggers.Count - 1;
        }

        private void OnRemoveTrigger(object sender, RoutedEventArgs e)
        {
            if (GridTriggers.SelectedItem is FinishTrigger t) _triggers.Remove(t);
        }

        private void OnAddOpp(object sender, RoutedEventArgs e)
        {
            _opps.Add(new OppTrigger { Card = 0, ResponseCard = 0, Priority = 100 });
            GridOpps.SelectedIndex = _opps.Count - 1;
        }

        private void OnRemoveOpp(object sender, RoutedEventArgs e)
        {
            if (GridOpps.SelectedItem is OppTrigger o) _opps.Remove(o);
        }

        // ================= 전개 루트 (선공 / 후공 × N벌) =================

        /// <summary>지금 편집 중인 트랙의 루트 목록</summary>
        private ObservableCollection<RouteSet> ActiveRouteSets => _routeSecondTrack ? _routesSecond : _routes;

        /// <summary>선택한 루트의 단계 목록 (루트가 없으면 빈 목록)</summary>
        private ObservableCollection<RouteStep> ActiveSteps =>
            _selectedRouteSet?.Steps ?? new ObservableCollection<RouteStep>();

        private string TrackName => _routeSecondTrack ? "후공" : "선공";

        private void OnRouteTrackFirst(object sender, RoutedEventArgs e) => SetRouteTrack(false);
        private void OnRouteTrackSecond(object sender, RoutedEventArgs e) => SetRouteTrack(true);

        private void SetRouteTrack(bool second)
        {
            if (_routeSecondTrack != second)
            {
                CommitGrids();              // 편집 중이던 값을 먼저 커밋 (입력 유실 금지)
                _routeSecondTrack = second;
                _selectedRouteSet = null;   // 트랙이 바뀌면 루트 선택도 새로
                SelectRouteOption(null);
            }
            UpdateRouteTrackUi();
        }

        /// <summary>⑤ 탭 전체(트랙 버튼 · 루트 목록 · 단계 카드 · 안내 문구)를 다시 그린다.</summary>
        private void UpdateRouteTrackUi()
        {
            _routeUiBusy = true;
            try
            {
                var sets = ActiveRouteSets;
                if (_selectedRouteSet == null || !sets.Contains(_selectedRouteSet))
                    _selectedRouteSet = sets.Count > 0 ? sets[0] : null;

                var accent = (Brush)FindResource(_routeSecondTrack ? "RouteSecondBrush" : "RouteFirstBrush");

                ListRouteSets.ItemsSource = sets;
                ListRouteSets.Tag = accent;
                ListRouteSets.SelectedItem = _selectedRouteSet;

                ItemsRoute.ItemsSource = _selectedRouteSet?.Steps;
                ItemsRoute.Tag = accent;

                StyleTrackButton(BtnRouteFirst, !_routeSecondTrack, "RouteFirstBrush", "선공 전개");
                StyleTrackButton(BtnRouteSecond, _routeSecondTrack, "RouteSecondBrush", "후공 전개");

                TxtRouteStatus.Text = sets.Count == 0
                    ? "현재: " + TrackName + " 전개 (비어 있음)"
                    : "현재: " + TrackName + " 전개 (" + sets.Count + "벌)";
                TxtRouteStatus.Foreground = accent;

                PnlRouteNotice.BorderBrush = accent;
                TxtRouteNotice.Foreground = accent;
                TxtRouteNotice.Text = RouteNoticeText(sets);

                if (TxtRouteSetsEmpty != null)
                {
                    TxtRouteSetsEmpty.Text = "루트가 없습니다 — 위의 [+ 루트] 로 추가하세요";
                    TxtRouteSetsEmpty.Visibility = sets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                }
                if (TxtRouteEmpty != null)
                {
                    TxtRouteEmpty.Text = _selectedRouteSet == null
                        ? "루트를 선택하면 단계가 표시됩니다"
                        : "이 루트에 단계가 없습니다 — 위의 [+ 단계 추가] 로 추가하세요";
                    TxtRouteEmpty.Visibility = (_selectedRouteSet == null || _selectedRouteSet.Steps.Count == 0)
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
            }
            finally { _routeUiBusy = false; }
            UpdateRuleSummary();
        }

        /// <summary>⑤ 탭 안내 문구 — 트랙 설명 + 루트 선택 규칙 경고.</summary>
        private string RouteNoticeText(IList<RouteSet> sets)
        {
            var lines = new List<string>();
            lines.Add(_routeSecondTrack
                ? "BP 진입 가능 — 선공과 순서가 다를 수 있음"
                : "선공 전개 — 첫 턴에 실행할 순서입니다");

            if (!_routeSecondTrack && _routesSecond.Count == 0 && sets.Count > 0)
                lines.Add("후공 트랙이 비어 있습니다 — 이 선공 루트를 후공에서도 사용합니다");

            if (sets.Count == 0)
                lines.Add("루트가 없습니다 — 이 트랙에서는 전개하지 않습니다");
            else
            {
                if (sets.All(s => !s.IsDefault))
                    lines.Add("기본 루트가 없습니다 — 진입 조건을 만족하는 루트가 없으면 그 턴에는 전개하지 않습니다");

                var noCond = sets.Where(s => !s.IsDefault && (s.Conditions == null || s.Conditions.Count == 0)).ToList();
                if (noCond.Count > 0)
                    lines.Add("진입 조건이 없는 루트는 항상 선택됩니다: " + string.Join(", ", noCond.Select(s => s.DisplayName)));

                var noStep = sets.Where(s => s.Steps == null || s.Steps.Count == 0).ToList();
                if (noStep.Count > 0)
                    lines.Add("단계가 없는 루트는 실행되지 않습니다: " + string.Join(", ", noStep.Select(s => s.DisplayName)));
            }
            return string.Join(Environment.NewLine, lines);
        }

        private void StyleTrackButton(Button btn, bool selected, string brushKey, string label)
        {
            btn.Content = (selected ? "■ " : "   ") + label;
            btn.FontWeight = selected ? FontWeights.Bold : FontWeights.Normal;
            // B-8: 색은 테마 리소스만 사용한다(하드코딩 금지). 라이트/다크 모두 읽히도록 선택 = 강조색 + RouteTrackOnFg,
            //      비선택 = 카드 배경 + 기본 텍스트색.
            btn.SetResourceReference(Control.BackgroundProperty, selected ? brushKey : "CardBg");
            btn.SetResourceReference(Control.BorderBrushProperty, selected ? brushKey : "BorderBrush2");
            btn.SetResourceReference(Control.ForegroundProperty, selected ? "RouteTrackOnFg" : "TextFg");
        }

        /// <summary>⑤ 트랙 버튼이 실제로 쓰는 테마 리소스 키 (--uicheck 보고용)</summary>
        public string TrackButtonKeys(bool selected, bool second) =>
            (selected ? "RouteTrackOnFg" : "TextFg") + "/" + (selected ? (second ? "RouteSecondBrush" : "RouteFirstBrush") : "CardBg");

        /// <summary>버튼 전경/배경의 실제 색 (--uicheck 대비 확인용)</summary>
        public static string BrushColorText(Brush brush)
        {
            if (brush is SolidColorBrush sb) return "#" + sb.Color.R.ToString("X2") + sb.Color.G.ToString("X2") + sb.Color.B.ToString("X2");
            return brush == null ? "(null)" : brush.ToString();
        }

        /// <summary>전경/배경 색 밝기 차이 (0~1). 0.25 미만이면 읽기 어렵다고 본다.</summary>
        public static double ContrastGap(Brush fg, Brush bg)
        {
            if (fg is not SolidColorBrush f || bg is not SolidColorBrush b) return 1;
            Func<Color, double> lum = c => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
            return Math.Abs(lum(f.Color) - lum(b.Color));
        }

        private static RouteStep? RouteStepOf(object sender) =>
            (sender as FrameworkElement)?.DataContext as RouteStep;

        private static RouteOption? RouteOptionOf(object sender) =>
            (sender as FrameworkElement)?.DataContext as RouteOption;

        // ---- 루트 1벌 관리 ----

        private void OnRouteSetSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_routeUiBusy) return;
            var set = ListRouteSets.SelectedItem as RouteSet;
            if (ReferenceEquals(set, _selectedRouteSet)) return;

            CommitGrids();                 // 이전 루트의 조건 편집 내용 커밋 (유실 금지)
            _selectedRouteSet = set;
            SelectRouteOption(null);       // 순위 선택 해제 → 루트 진입 조건 표시
            UpdateRouteTrackUi();
        }

        private void OnAddRouteSet(object sender, RoutedEventArgs e) => AddRouteSet();

        private RouteSet AddRouteSet()
        {
            CommitGrids();
            var sets = ActiveRouteSets;
            var set = new RouteSet
            {
                Name = "루트 " + (sets.Count + 1),
                IsDefault = sets.Count == 0,      // 트랙의 첫 루트는 기본으로
            };
            sets.Add(set);
            AddRouteStep(set);                    // 바로 쓸 수 있게 1단계 + 1순위
            _selectedRouteSet = set;
            RenumberRoute();
            UpdateRouteTrackUi();
            return set;
        }

        private void OnRemoveRouteSet(object sender, RoutedEventArgs e) => RemoveRouteSet(_selectedRouteSet);

        /// <summary>
        /// 2026-11-02: 루트 목록에서 **Delete 키**로 선택한 루트(한 벌)를 삭제한다.
        /// (상단 `− 루트` 버튼과 같은 동작 — 발견하기 쉽도록 키보드 경로도 제공)
        /// </summary>
        private void OnRouteSetsKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Delete) return;
            var set = ListRouteSets?.SelectedItem as RouteSet ?? _selectedRouteSet;
            if (set == null) return;
            e.Handled = true;
            RemoveRouteSet(set);
        }

        private void RemoveRouteSet(RouteSet? set)
        {
            if (set == null) { Status("삭제할 루트를 먼저 선택하세요."); return; }
            CommitGrids();

            var sets = ActiveRouteSets;
            if (!sets.Contains(set)) return;

            var wasDefault = set.IsDefault;
            sets.Remove(set);
            if (wasDefault && sets.Count > 0) sets[0].IsDefault = true;   // 기본 루트는 1개 유지

            if (ReferenceEquals(_selectedRouteSet, set)) _selectedRouteSet = null;
            RenumberRoute();
            UpdateRouteTrackUi();
            SelectRouteOption(null);
            Status("루트 삭제 — " + TrackName + " 전개 " + sets.Count + "벌");
        }

        private void OnMoveRouteSetUp(object sender, RoutedEventArgs e) => MoveRouteSet(-1);
        private void OnMoveRouteSetDown(object sender, RoutedEventArgs e) => MoveRouteSet(+1);

        private void MoveRouteSet(int delta)
        {
            var set = _selectedRouteSet;
            if (set == null) { Status("옮길 루트를 먼저 선택하세요."); return; }
            CommitGrids();

            var sets = ActiveRouteSets;
            var i = sets.IndexOf(set);
            var j = i + delta;
            if (i < 0 || j < 0 || j >= sets.Count) return;
            sets.Move(i, j);
            UpdateRouteTrackUi();
        }

        private void OnSetDefaultRouteSet(object sender, RoutedEventArgs e)
        {
            var set = _selectedRouteSet;
            if (set == null) { Status("기본으로 지정할 루트를 먼저 선택하세요."); return; }
            foreach (var s in ActiveRouteSets) s.IsDefault = ReferenceEquals(s, set);
            UpdateRouteTrackUi();
            Status(TrackName + " 기본 루트 = " + set.DisplayName + " (조건을 만족하는 루트가 없을 때 실행)");
        }

        private void OnRenameRouteSet(object sender, RoutedEventArgs e)
        {
            var set = _selectedRouteSet;
            if (set == null) { Status("이름을 바꿀 루트를 먼저 선택하세요."); return; }
            var name = PromptText("루트 이름", "루트 이름 (예: A콤보):", set.Name);
            if (name == null) return;
            set.Name = name.Trim();
            UpdateRouteTrackUi();
        }

        // ---- 단계 카드 ----

        private void OnAddRoute(object sender, RoutedEventArgs e) => AddRouteStep();

        private RouteStep AddRouteStep()
        {
            var set = _selectedRouteSet;
            if (set == null)
            {
                Status("먼저 [+ 루트] 로 루트를 추가하거나 왼쪽 목록에서 루트를 선택하세요.");
                return null!;
            }
            return AddRouteStep(set);
        }

        private RouteStep AddRouteStep(RouteSet set)
        {
            var step = new RouteStep { Note = "" };
            step.Options.Add(new RouteOption { Rank = 1, Card = 0, Action = "Summon" });
            set.Steps.Add(step);
            set.NotifySteps();
            RenumberRoute();
            SelectRouteOption(step.Options[0]);
            UpdateRouteTrackUi();
            return step;
        }

        private void OnRemoveRouteStep(object sender, RoutedEventArgs e)
        {
            var step = RouteStepOf(sender);
            if (step != null) RemoveRouteStep(step);
        }

        private void RemoveRouteStep(RouteStep step)
        {
            var set = _selectedRouteSet;
            if (set == null) return;
            if (_selectedRouteOption != null && step.Options.Contains(_selectedRouteOption)) SelectRouteOption(null);
            set.Steps.Remove(step);
            set.NotifySteps();
            RenumberRoute();
            UpdateRouteTrackUi();
        }

        private void OnMoveRouteStepUp(object sender, RoutedEventArgs e) => MoveRouteStep(RouteStepOf(sender), -1);
        private void OnMoveRouteStepDown(object sender, RoutedEventArgs e) => MoveRouteStep(RouteStepOf(sender), +1);

        private void MoveRouteStep(RouteStep? step, int delta)
        {
            if (step == null) return;
            var list = ActiveSteps;
            var i = list.IndexOf(step);
            var j = i + delta;
            if (i < 0 || j < 0 || j >= list.Count) return;
            list.Move(i, j);
            RenumberRoute();
        }

        private void OnAddRouteOption(object sender, RoutedEventArgs e)
        {
            var step = RouteStepOf(sender);
            if (step != null) AddRouteOption(step);
        }

        private RouteOption AddRouteOption(RouteStep step)
        {
            var opt = new RouteOption { Rank = step.Options.Count + 1, Card = 0, Action = "Summon" };
            step.Options.Add(opt);
            RenumberRoute();
            SelectRouteOption(opt);
            return opt;
        }

        private void OnRemoveRouteOption(object sender, RoutedEventArgs e)
        {
            var opt = RouteOptionOf(sender);
            if (opt != null) RemoveRouteOption(opt);
        }

        private void RemoveRouteOption(RouteOption opt)
        {
            foreach (var step in ActiveSteps)
            {
                if (!step.Options.Contains(opt)) continue;
                if (step.Options.Count <= 1)
                {
                    Status("한 단계에는 순위가 최소 1개 필요합니다 — 단계 자체를 삭제하세요.");
                    return;
                }
                if (ReferenceEquals(opt, _selectedRouteOption)) SelectRouteOption(null);
                step.Options.Remove(opt);
                break;
            }
            RenumberRoute();
        }

        /// <summary>
        /// 2026-11-02 (A): 순위 [조건] 배지 → 그 단계의 **조건 편집 팝업**을 그 순위로 열어 준다.
        /// (예전에는 아래 조건 그리드의 편집 대상을 바꿨다)
        /// </summary>
        private void OnEditRouteOptionConditions(object sender, RoutedEventArgs e)
        {
            var opt = RouteOptionOf(sender);
            if (opt == null) return;
            SelectRouteOption(opt);
            var step = ActiveSteps.FirstOrDefault(st => st.Options.Contains(opt));
            if (step == null) return;
            int no = ActiveSteps.IndexOf(step) + 1;
            OpenStepConditionsPopup(step, no, opt.Rank);
        }

        /// <summary>
        /// 조건 편집 대상을 고른다.
        /// 순위를 고르면 그 순위의 조건, null 이면 선택한 루트의 <b>진입 조건</b>을 편집한다.
        /// </summary>
        private void SelectRouteOption(RouteOption? opt)
        {
            if (_selectedRouteOption != null && !ReferenceEquals(_selectedRouteOption, opt))
                _selectedRouteOption.IsEditing = false;
            _selectedRouteOption = opt;
            if (opt != null)
            {
                opt.Conditions ??= new List<Condition>();
                opt.IsEditing = true;
            }

            foreach (var step in ActiveSteps)
                foreach (var o in step.Options)
                    o.NotifyConditions();
            _selectedRouteSet?.NotifyConditions();
        }

        /// <summary>아래 조건 그리드에 연결된 조건 목록 (순위 조건 우선, 없으면 루트 진입 조건)</summary>
        private List<Condition>? ConditionTarget =>
            _selectedRouteOption?.Conditions ?? _selectedRouteSet?.Conditions;




        private Condition AddRouteCondition()
        {
            var target = ConditionTarget;
            if (target == null)
            {
                Status("먼저 루트를 선택하세요 (루트 진입 조건) 또는 순위의 [조건] 버튼을 누르세요 (순위 조건).");
                return null!;
            }
            var c = new Condition { Kind = "enemyMonsterCount", Op = ">=", Value = 1, Side = "enemy", Join = "and" };
            target.Add(c);
            _selectedRouteOption?.NotifyConditions();
            _selectedRouteSet?.NotifyConditions();
            return c;
        }



        // ================= 리플레이(.yrpX) → 전개 루트 (B-3) =================

        /// <summary>
        /// [리플레이 가져오기] — 파일 선택 → 미리보기(내 쪽 선택) → [적용] 시 선공/후공 루트를 교체한다.
        /// </summary>
        private void OnImportReplay(object sender, RoutedEventArgs e)
        {
            // 카드명 표시를 위해 cdb 가 닫혀 있으면 조용히 다시 연다
            if (!CardDatabase.Instance.IsOpen)
            {
                var root = string.IsNullOrEmpty(App.EdoproRoot) ? App.WindBotRoot : App.EdoproRoot;
                if (!string.IsNullOrEmpty(root)) OpenCardDatabase(root);
            }

            var dlg = new OpenFileDialog
            {
                Title = "패 테스트 등에서 전개 루트만 기록한 리플레이를 요구합니다.",
                Filter = "EDOPro 리플레이 (*.yrpX)|*.yrpX|모든 파일 (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false
            };
            var replayDir = string.IsNullOrEmpty(App.EdoproRoot) ? "" : Path.Combine(App.EdoproRoot, "replay");
            if (Directory.Exists(replayDir)) dlg.InitialDirectory = replayDir;
            if (dlg.ShowDialog() != true) return;

            ReplayFile replay;
            try
            {
                replay = ReplayParser.Parse(dlg.FileName);
            }
            catch (ReplayFormatException ex)
            {
                MessageBox.Show(ex.Message, "리플레이 가져오기", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            catch (Exception ex)
            {
                MessageBox.Show("리플레이를 읽지 못했습니다: " + ex.Message, "리플레이 가져오기",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var win = new ReplayImportWindow(replay) { Owner = this };
            if (win.ShowDialog() != true) return;

            ApplyReplayRoutes(win.RouteFirst, win.RouteSecond);
        }

        /// <summary>
        /// 추출한 단계를 **선공/후공 트랙에 자동 분배**한다 (P0-1).
        /// 리플레이에 한쪽 트랙만 있으면 그 트랙에만, 양쪽 다 있으면 두 트랙을 각각 교체한다.
        /// 적용 대상 트랙의 기존 루트는 모두 지우고 Name="리플레이"/IsDefault=true 인 1벌로 교체한다.
        /// </summary>
        private void ApplyReplayRoutes(List<RouteStep> first, List<RouteStep> second)
        {
            CommitGrids();
            SelectRouteOption(null);

            var hasFirst = first != null && first.Count > 0;
            var hasSecond = second != null && second.Count > 0;
            if (!hasFirst && !hasSecond)
            {
                MessageBox.Show("이 리플레이에는 선공/후공 어느 트랙에도 전개의 행동이 없습니다." + Environment.NewLine +
                                "다른 리플레이를 사용하세요.",
                    "리플레이 가져오기", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var targets = new List<(bool secondTrack, List<RouteStep> steps)>();
            if (hasFirst) targets.Add((false, first!));
            if (hasSecond) targets.Add((true, second!));

            var parts = new List<string>();
            var existingTotal = 0;
            foreach (var t in targets)
            {
                var count = (t.secondTrack ? _routesSecond : _routes).Count;
                existingTotal += count;
                parts.Add((t.secondTrack ? "후공" : "선공") + " " + t.steps.Count + "단계 (기존 " + count + "벌 교체)");
            }

            if (existingTotal > 0 &&
                MessageBox.Show("리플레이 결과를 다음 트랙에 적용합니다:" + Environment.NewLine +
                                string.Join(Environment.NewLine, parts) + Environment.NewLine + Environment.NewLine +
                                "적용 대상 트랙의 기존 루트를 모두 지우고 리플레이 결과 1벌(Name=\"리플레이\", 기본)로 교체합니다." +
                                Environment.NewLine + Environment.NewLine + "계속할까요?", "리플레이 가져오기",
                                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;

            _selectedRouteSet = null;
            foreach (var t in targets)
            {
                var sets = t.secondTrack ? _routesSecond : _routes;
                sets.Clear();
                var set = new RouteSet { Name = "리플레이", IsDefault = true };
                foreach (var s in t.steps) set.Steps.Add(s);
                sets.Add(set);
            }

            _selectedRouteSet = null;
            RenumberRoute();
            UpdateRouteTrackUi();
            SelectRouteOption(null);
            MarkDirty();
            Status("리플레이 적용 — " + string.Join(" / ", parts));
        }

        private void RenumberRoute()
        {
            foreach (var set in _routes) RenumberRouteSet(set);
            foreach (var set in _routesSecond) RenumberRouteSet(set);
        }

        private static void RenumberRouteSet(RouteSet set)
        {
            RuleMigration.NormalizeRoute(set.Steps);   // Order + 순위 1..N 재정렬
            set.NotifySteps();
        }

        // ================= B-7: 탭 분리 / 가시성 =================

        /// <summary>⚙ AI 설정 탭 하단의 현재 규칙 요약 (행동/선택/금지/트리거/루트 벌 수).</summary>
        private void UpdateRuleSummary()
        {
            if (TxtRuleSummary == null) return;
            var p = CurrentProfile();
            var forbids = p.Forbids == null ? 0 : p.Forbids.Count;
            var triggers = (p.Triggers == null ? 0 : p.Triggers.Count) + (p.OppTriggers == null ? 0 : p.OppTriggers.Count);
            RefreshGroupBadges(GridConds?.ItemsSource);
            RefreshGroupBadges(GridChoiceConds?.ItemsSource);
            RefreshGroupBadges(GridForbidConds?.ItemsSource);

            TxtRuleSummary.Text = "행동 " + p.Actions.Count
                                  + " · 선택 " + p.Choices.Count
                                  + " · 금지 " + forbids
                                  + " · 트리거 " + triggers
                                  + " · 선공 루트 " + RouteSetCount(false) + "벌 / 후공 " + RouteSetCount(true) + "벌";
            UpdateRawHookStatus();
        }

        /// <summary>바깥 탭이 바뀌면 요약을 갱신한다 (안쪽 TabControl/ComboBox 의 이벤트는 무시).</summary>
        private void OnMainTabChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, Tabs)) return;
            UpdateRuleSummary();
            UpdateRuntimeStatusUi();
        }

        // ================= ⑤ 탭 자기검사 (--uicheck, 화면 표시 없음) =================

        public int RouteSetCount(bool second) => (second ? _routesSecond : _routes).Count;

        /// <summary>바깥 탭 개수 (B-7 검사용)</summary>
        public int MainTabCount => Tabs.Items.Count;

        /// <summary>B-7 검사: 이름으로 찾은 컨트롤 수 / 검사한 컨트롤 수</summary>
        public int LayoutControlsFound { get; private set; }
        public int LayoutControlsChecked { get; private set; }

        /// <summary>최소 크기에서 측정한 주요 폭/높이 (--uicheck 숫자 보고용)</summary>
        public string LayoutMetrics { get; private set; } = "";

        /// <summary>현재 규칙 요약 문구 (--uicheck 숫자 보고용)</summary>
        public string RuleSummaryText => TxtRuleSummary == null ? "" : TxtRuleSummary.Text;

        /// <summary>
        /// --uicheck 용: 규칙 JSON 을 읽어 화면 상태로 반영한다 (파일 쓰기 없음 · 규칙 파일은 읽기 전용).
        /// </summary>
        public bool LoadProfileFile(string path)
        {
            try
            {
                var text = File.ReadAllText(path);
                if (!ProfileJsonGuard.IsEditorProfile(text, out _)) return false;
                var p = JsonSerializer.Deserialize<AiProfile>(text, WindBotProject.JsonOpts);
                if (p == null) return false;
                RuleMigration.Normalize(p);
                ApplyProfile(p);
                ClearDirty();
                UpdateRuleSummary();
                return true;
            }
            catch { return false; }
        }

        /// <summary>바깥 탭에 해당 헤더가 있는지</summary>
        public bool HasMainTab(string header) => MainTabIndex(header) >= 0;

        /// <summary>--shot: 헤더로 최상위 탭을 선택한다(없으면 false).</summary>
        public bool SelectMainTab(string header)
        {
            var i = MainTabIndex(header);
            if (i < 0) return false;
            Tabs.SelectedIndex = i;
            return true;
        }

        private int MainTabIndex(string header)
        {
            for (var i = 0; i < Tabs.Items.Count; i++)
                if (Tabs.Items[i] is TabItem ti && string.Equals(Convert.ToString(ti.Header), header, StringComparison.Ordinal))
                    return i;
            return -1;
        }

        /// <summary>B-9: 최상위 탭 순서 (고정 — 6개, R16: 5번 탭 = 런타임 · 검증 · 배포)</summary>
        public static readonly string[] MainTabHeaders =
        {
            "덱", "⚙ AI 설정", "봇 목록 (로비 AI)", "봇 대사", "카드 DB / Lua", "런타임 · 검증 · 배포"
        };

        /// <summary>R16: RuleTabs 7서브탭 인덱스 상수 (0. 기본 · 전역 + ①~⑥).</summary>
        public static class RuleTabIndex
        {
            public const int Settings = 0;
            public const int Actions = 1;
            public const int Choices = 2;
            public const int Forbids = 3;
            public const int Triggers = 4;
            public const int Route = 5;
            public const int Sideboard = 6;
        }

        /// <summary>B-9/R16: ⚙ AI 설정 안의 규칙 서브탭 헤더 — 7개(0 + ①~⑥)</summary>
        public static readonly string[] RuleTabHeaders =
        {
            "0. 기본 · 전역", "① 행동 · 조건", "② 선택 규칙", "③ 금지 규칙", "④ 트리거", "⑤ 전개 루트", "⑥ BO3 사이딩"
        };

        /// <summary>규칙 서브탭(0=설정, 1=① … 5=⑤, 6=⑥ BO3 사이딩)을 ⚙ AI 설정 안에서 선택한다.</summary>
        public bool SelectRuleTab(int index)
        {
            if (index < 0 || index >= RuleTabHeaders.Length) return false;
            if (RuleTabs == null || RuleTabs.Items.Count <= index) return false;
            var setIdx = MainTabIndex("⚙ AI 설정");
            if (setIdx < 0) return false;
            if (Tabs.SelectedIndex != setIdx) Tabs.SelectedIndex = setIdx;
            RuleTabs.SelectedIndex = index;
            UpdateRuleTabChrome();
            return true;
        }

        /// <summary>B-9/R16 검사: 0. 기본 · 전역 + ①~⑥ 7서브탭이 ⚙ AI 설정 하위에 있는지</summary>
        public bool RuleSubTabsOk { get; private set; }

        /// <summary>규칙 서브탭 개수 (--uicheck 보고용)</summary>
        public int RuleSubTabCount => RuleTabs == null ? 0 : RuleTabs.Items.Count;

        /// <summary>B-9 검사: 1100x700 에서 펼친 설정 카드 높이와 규칙 서브탭 영역 높이 (px)</summary>
        public double SettingsCollapsedHeight { get; private set; }
        public double SettingsExpandedHeight { get; private set; }
        public double RuleTabsHeight { get; private set; }

        /// <summary>B-9 검사: 1100x700 에서 ⑤ 루트 목록 / 단계 영역 높이 (px)</summary>
        public double RouteListHeight { get; private set; }
        public double StepsHeight { get; private set; }
        public double RouteListHeightDefault { get; private set; }
        public double StepsHeightDefault { get; private set; }

        /// <summary>B-9 검사: ⑤ 트랙 버튼 전경/배경 색과 테마 키 (대비 확인용)</summary>
        public string TrackButtonMetrics { get; private set; } = "";

        /// <summary>
        /// B-9/R16 자기검사: 최상위 6탭 + ⚙ AI 설정 하위 규칙 서브탭 7개(0 + ①~⑥) · 이동한 컨트롤(FindName) · 창 최소 크기 ·
        /// 설정 카드 기본 접힘/펼침 높이 · 공통 DataGrid 스타일 · 1100x700/1560x1000 에서 ⑤ 루트 목록/단계 높이 ·
        /// 트랙 버튼 대비를 확인한다. 창은 표시하지 않고, 끝나면 원래 탭/크기로 되돌린다.
        /// </summary>
        public List<string> VerifyLayoutUi()
        {
            var problems = new List<string>();
            var oldTab = Tabs.SelectedIndex;
            var oldRuleTab = RuleTabs == null ? -1 : RuleTabs.SelectedIndex;

            // 1) 최상위 탭: 개수(6) + 순서(고정) — ①~⑥ 은 여기에 없다
            var deckIdx = MainTabIndex("덱");
            var setIdx = MainTabIndex("⚙ AI 설정");
            if (MainTabCount != MainTabHeaders.Length)
                problems.Add("최상위 탭 수가 " + MainTabHeaders.Length + "이 아님: " + MainTabCount);
            for (var i = 0; i < MainTabHeaders.Length; i++)
            {
                var actual = i < Tabs.Items.Count && Tabs.Items[i] is TabItem ti ? Convert.ToString(ti.Header) : "(없음)";
                if (!string.Equals(actual, MainTabHeaders[i], StringComparison.Ordinal))
                    problems.Add("탭 순서 불일치 [" + i + "] 기대=" + MainTabHeaders[i] + " 실제=" + actual);
            }
            if (deckIdx < 0) problems.Add("'덱' 탭이 없음");
            if (setIdx < 0) problems.Add("'⚙ AI 설정' 탭이 없음");
            if (deckIdx >= 0 && setIdx >= 0 && setIdx != deckIdx + 1)
                problems.Add("'⚙ AI 설정' 탭이 '덱' 바로 다음이 아님 (" + deckIdx + " → " + setIdx + ")");

            // 2) B-9/R16: 0. 기본 · 전역 + ①~⑥ 은 ⚙ AI 설정 안의 서브탭(RuleTabs) 7개여야 한다
            RuleSubTabsOk = true;
            if (RuleTabs == null) { RuleSubTabsOk = false; problems.Add("규칙 서브탭(RuleTabs)이 없음"); }
            else
            {
                if (RuleTabs.Items.Count != RuleTabHeaders.Length)
                {
                    RuleSubTabsOk = false;
                    problems.Add("규칙 서브탭 수가 " + RuleTabHeaders.Length + "이 아님: " + RuleTabs.Items.Count);
                }
                for (var i = 0; i < RuleTabHeaders.Length && i < RuleTabs.Items.Count; i++)
                {
                    var actual = RuleTabs.Items[i] is TabItem ti ? Convert.ToString(ti.Header) : "(없음)";
                    if (!string.Equals(actual, RuleTabHeaders[i], StringComparison.Ordinal))
                    {
                        RuleSubTabsOk = false;
                        problems.Add("규칙 서브탭 순서 불일치 [" + i + "] 기대=" + RuleTabHeaders[i] + " 실제=" + actual);
                    }
                    if (MainTabIndex(RuleTabHeaders[i]) >= 0)
                    {
                        RuleSubTabsOk = false;
                        problems.Add("규칙 탭이 아직 최상위에 있음: " + RuleTabHeaders[i]);
                    }
                }
            }
            // 중첩 TabControl 이어도 같은 XAML 네임스코프이므로 이름으로 찾을 수 있어야 한다
            if (FindName("GridActions") == null || FindName("ListRouteSets") == null)
            {
                RuleSubTabsOk = false;
                problems.Add("규칙 탭 내용이 창 네임스코프에 없음(이름/중첩 구조 의심)");
            }

            // 2) 이동한 컨트롤이 창 네임스코프에 실제로 있는지 (x:Name 변경 금지 확인)
            string[] names =
            {
                "TxtEngineName", "TxtEngineDesc", "ChkFreePlay", "ChkDebugEffect", "CmbRps", "CmbTurnChoice",
                "CmbDialog", "CmbChainBasis", "CardAvoidColumn", "ChkSameNameAliases", "PnlSettings", "PnlSettingsCard",
                "ChkFreePlaySetSpell", "CmbFreePlaySetKind", "CardFreePlaySetExclude", "TxtFreePlaySetExclude", "PnlFreePlaySetSpell",
                "ChkFreePlayProtectExtra", "CardTributeGuardExcept", "TxtTributeGuardExcept",
                "CardDestructibleImmune", "TxtDestructibleImmune",
                "BtnDestructCandAdd", "BtnDestructCandIgnore", "TxtDestructCand",
                "CardEffectImmune", "TxtEffectImmune", "ChkSkipEffectImmune",
                "CardNegate", "TxtNegate", "BtnNegateDefault", "ChkSkipEffectImmuneNegate",
                "CardDestroy", "TxtDestroy", "BtnDestroyDefault", "ChkSkipDestructImmuneDestroy", "ChkAndroidSafe",
                "BtnImportJson", "ChkImportApplyEngine", "BtnRawBody",
                "TxtSettingsSearch", "TxtSettingsSearchInfo",
                "ChkShowPreErrata", "CmbDefaultPosition", "ChkAttackOnlyWinnable", "ChkLinkPlace", "ChkRouteAuthoritative", "ChkSkipResistantGlobal", "BtnShowRoutedCode",
                "ChkSkipDestructImmune",
                "BtnPreReleaseConvert", "TxtPreReleaseWarn",
                "TxtRuleSummary", "TxtProfilePath", "TxtBuildLog",
                "ListDecks", "TxtDeck", "TxtDeckCardFilter", "ListDeckCards", "TxtDeckInfo",
                "GridActions", "GridConds", "GridChoices", "GridChoiceConds", "GridForbids", "GridForbidConds",
                "GridTriggers", "GridOpps", "ItemsRoute", "ListRouteSets", "CmbDialogFile",
                "BtnRouteFirst", "BtnRouteSecond", "TxtRouteStatus", "TxtRouteNotice", "PnlRouteNotice",
                "TxtRouteEmpty", "TxtRouteSetsEmpty", "ScrollRouteSteps", "PnlCondPreview", "TxtCondPreview", "BtnCopyCondExpr",
                // R16 신규 컨트롤 10종 + R17 프로필 피커 2종 (82 + 10 + 2 = 94)
                "CmbBuildTarget", "CardNoopBlock", "TxtAutoImmunitySummary", "BtnAutoImmunityPreview", "TxtRawHookStatus",
                "SidePanel", "CmbRuntimeMode", "BtnRuntimeCheck", "BtnRestoreBackup", "TxtCdbSourceStatus",
                "CmbProjectProfiles", "BtnRefreshProfiles"
            };
            LayoutControlsChecked = names.Length;
            LayoutControlsFound = 0;
            foreach (var n in names)
            {
                if (FindName(n) != null) LayoutControlsFound++;
                else problems.Add("컨트롤을 찾을 수 없음(이름 변경 의심): " + n);
            }

            // 3) 창 최소 크기 (좁은 창에서 오른쪽이 잘리지 않도록)
            if (MinWidth < 1000) problems.Add("MinWidth 가 1000 미만: " + MinWidth);
            if (MinHeight < 650) problems.Add("MinHeight 가 650 미만: " + MinHeight);

            // 4) 가시성 공통 스타일 (App.xaml 암묵적 스타일)
            if (Application.Current != null && Application.Current.Resources[typeof(DataGrid)] is Style dgStyle)
            {
                var rowH = StyleSetterValue(dgStyle, DataGrid.RowHeightProperty);
                var headH = StyleSetterValue(dgStyle, DataGrid.ColumnHeaderHeightProperty);
                var font = StyleSetterValue(dgStyle, Control.FontSizeProperty);
                if (rowH < 29) problems.Add("DataGrid RowHeight 가 29 미만: " + rowH);
                if (headH < 31) problems.Add("DataGrid ColumnHeaderHeight 가 31 미만: " + headH);
                if (font < 13) problems.Add("DataGrid FontSize 가 13 미만: " + font);
            }
            else problems.Add("App.xaml 에 DataGrid 암묵적 스타일이 없음");

            // 5) 최소 크기에서 실제 레이아웃 측정 (잘림/예외 확인)
            var minW = Math.Max(MinWidth, 1000);
            var minH = Math.Max(MinHeight, 650);

            if (deckIdx >= 0)
            {
                Tabs.SelectedIndex = deckIdx;
                MeasureAt(minW, minH);
                if (ListDecks.ActualWidth < 150)
                    problems.Add("최소 폭에서 덱 목록이 너무 좁음: " + Math.Round(ListDecks.ActualWidth));
                if (TxtDeck.ActualWidth < 280)
                    problems.Add("최소 폭에서 덱 텍스트가 너무 좁음: " + Math.Round(TxtDeck.ActualWidth));
                LayoutMetrics = "deckList=" + Math.Round(ListDecks.ActualWidth) +
                                " deckText=" + Math.Round(TxtDeck.ActualWidth) + "x" + Math.Round(TxtDeck.ActualHeight);
            }

            // 6) ⚙ AI 설정: `0. 기본 · 전역` 서브탭(설정 카드) + 규칙 서브탭(*) + 요약 + 빌드 로그
            //    2026-11-02: 설정 카드를 접는 대신 **0번 서브탭**으로 옮겼다 → 접힘 검사 대신 "탭 내용이 보이는지" 검사
            if (setIdx >= 0)
            {
                Tabs.SelectedIndex = setIdx;
                SelectRuleTab(RuleTabIndex.Settings);                    // 설정 탭을 선택해야 실제 크기가 측정된다
                MeasureAt(minW, minH);

                if (PnlSettings.Visibility != Visibility.Visible)
                    problems.Add("설정 탭 내용이 보이지 않음");
                SettingsCollapsedHeight = PnlSettingsCard.ActualHeight;
                RuleTabsHeight = RuleTabs == null ? 0 : RuleTabs.ActualHeight;
                if (SettingsCollapsedHeight < 60)
                    problems.Add("설정 탭 내용이 너무 작음: " + Math.Round(SettingsCollapsedHeight));
                if (TxtBuildLog.ActualHeight < 60)
                    problems.Add("최소 높이에서 빌드 로그가 너무 낮음: " + Math.Round(TxtBuildLog.ActualHeight));
                if (RuleTabsHeight < 300)
                    problems.Add("최소 높이에서 규칙 서브탭 영역이 너무 낮음: " + Math.Round(RuleTabsHeight));

                LayoutMetrics += " ruleTabsH=" + Math.Round(RuleTabsHeight) +
                                 " buildLogH=" + Math.Round(TxtBuildLog.ActualHeight) +
                                 " settingsTabH=" + Math.Round(SettingsCollapsedHeight);

                UpdateRuleSummary();
                if (TxtRuleSummary.Text.IndexOf("행동", StringComparison.Ordinal) < 0)
                    problems.Add("규칙 요약 문구 없음: " + TxtRuleSummary.Text);
                if (TxtRuleSummary.Text.IndexOf("선공 루트", StringComparison.Ordinal) < 0)
                    problems.Add("규칙 요약에 루트 벌 수가 없음: " + TxtRuleSummary.Text);

                // 2026-11-02: 접기/펼치기 개념 제거 — 설정 탭이 실제로 보이는지만 확인한다
                MeasureAt(minW, minH);
                SettingsExpandedHeight = PnlSettingsCard.ActualHeight;
                var settingsSize = Math.Round(PnlSettings.ActualWidth) + "x" + Math.Round(PnlSettings.ActualHeight);
                if (PnlSettings.ActualHeight < 60)
                    problems.Add("설정 스크롤 영역이 너무 작음: " + Math.Round(PnlSettings.ActualHeight) + "px");

                // B-12: 같은 이름 카드 체크박스가 설정 카드(스크롤 영역) 안에서 실제로 보이는지
                double aliasBottom = -1;
                try
                {
                    var pt = ChkSameNameAliases.TransformToAncestor(PnlSettings)
                        .Transform(new Point(0, ChkSameNameAliases.ActualHeight + ChkSameNameAliases.Margin.Bottom));
                    aliasBottom = pt.Y;
                }
                catch { }
                LayoutMetrics += " aliasChkBottom=" + Math.Round(aliasBottom) + "/viewport=" + Math.Round(PnlSettings.ActualHeight);
                if (aliasBottom < 0) problems.Add("같은 이름 카드 체크박스를 찾을 수 없음");
                else if (aliasBottom > PnlSettings.ActualHeight)
                    problems.Add("같은 이름 카드 체크박스가 설정 카드 스크롤 아래로 밀려 안 보임 (" +
                                 Math.Round(aliasBottom) + " > " + Math.Round(PnlSettings.ActualHeight) + ")");

                LayoutMetrics += " settingsTabH2=" + Math.Round(SettingsExpandedHeight) +
                                 " settings=" + settingsSize;
            }

            // 7) ⑤ 전개 루트: 최소 크기와 기본 크기 모두에서 루트 목록/단계 영역이 실제로 보여야 한다 (B-9: 서브탭)
            if (SelectRuleTab(RuleTabIndex.Route))
            {
                UpdateRouteTrackUi();               // 트랙 버튼 색/문구 갱신
                MeasureAt(minW, minH);
                RouteListHeight = ListRouteSets.ActualHeight;
                StepsHeight = ScrollRouteSteps.ActualHeight;
                if (RouteListHeight <= 0) problems.Add("1100x700 에서 ⑤ 루트 목록 높이가 0: " + Math.Round(RouteListHeight));
                else if (RouteListHeight < 120) problems.Add("1100x700 에서 ⑤ 루트 목록이 너무 낮음: " + Math.Round(RouteListHeight));
                if (StepsHeight <= 0) problems.Add("1100x700 에서 ⑤ 단계 영역 높이가 0: " + Math.Round(StepsHeight));
                else if (StepsHeight < 120) problems.Add("1100x700 에서 ⑤ 단계 영역이 너무 낮음: " + Math.Round(StepsHeight));

                MeasureAt(1560, 1000);
                RouteListHeightDefault = ListRouteSets.ActualHeight;
                StepsHeightDefault = ScrollRouteSteps.ActualHeight;
                if (RouteListHeightDefault <= 0 || StepsHeightDefault <= 0)
                    problems.Add("1560x1000 에서 ⑤ 영역이 0 (" + Math.Round(RouteListHeightDefault) + " / " + Math.Round(StepsHeightDefault) + ")");

                LayoutMetrics += " routeListH=" + Math.Round(RouteListHeight) + " stepsH=" + Math.Round(StepsHeight) +
                                 " default(1560x1000)=routeListH " + Math.Round(RouteListHeightDefault) +
                                 "/stepsH " + Math.Round(StepsHeightDefault);

                // 트랙 버튼: 선택/비선택 모두 전경·배경 대비가 확보되는지 (색은 테마 리소스만 사용)
                var gapFirst = ContrastGap(BtnRouteFirst.Foreground, BtnRouteFirst.Background);
                var gapSecond = ContrastGap(BtnRouteSecond.Foreground, BtnRouteSecond.Background);
                if (gapFirst < 0.25)
                    problems.Add("⑤ 선공 버튼 대비 부족: " + BrushColorText(BtnRouteFirst.Foreground) + " on " + BrushColorText(BtnRouteFirst.Background));
                if (gapSecond < 0.25)
                    problems.Add("⑤ 후공 버튼 대비 부족: " + BrushColorText(BtnRouteSecond.Foreground) + " on " + BrushColorText(BtnRouteSecond.Background));
                TrackButtonMetrics = "first(" + BrushColorText(BtnRouteFirst.Foreground) + " on " + BrushColorText(BtnRouteFirst.Background) + ")"
                                     + " second(" + BrushColorText(BtnRouteSecond.Foreground) + " on " + BrushColorText(BtnRouteSecond.Background) + ")"
                                     + " keys sel=" + TrackButtonKeys(true, _routeSecondTrack) + " off=" + TrackButtonKeys(false, false)
                                     + " " + CheckTrackThemeContrast(problems);
            }

            // 8) R16 ⑥ BO3 사이딩: 최소 크기(1100x700)에서 규칙 목록/스왑 그리드가 모두 보여야 한다
            if (SelectRuleTab(RuleTabIndex.Sideboard))
            {
                MeasureAt(minW, minH);
                var sideRulesH = SidePanel.RulesListHeight;
                var sideSwapsH = SidePanel.SwapsGridHeight;
                if (sideRulesH < 120)
                    problems.Add("1100x700 에서 ⑥ 사이딩 규칙 목록이 너무 낮음: " + Math.Round(sideRulesH));
                if (sideSwapsH < 120)
                    problems.Add("1100x700 에서 ⑥ 사이딩 스왑 그리드가 너무 낮음: " + Math.Round(sideSwapsH));
                LayoutMetrics += " sideRulesH=" + Math.Round(sideRulesH) + " sideSwapsH=" + Math.Round(sideSwapsH);
            }

            Tabs.SelectedIndex = oldTab;
            if (RuleTabs != null && oldRuleTab >= 0 && oldRuleTab < RuleTabs.Items.Count) RuleTabs.SelectedIndex = oldRuleTab;
            UpdateRuleTabChrome();
            Relayout();
            return problems;
        }

        /// <summary>
        /// 라이트/다크 테마 사전을 각각 읽어 ⑤ 트랙 버튼 글자/배경 대비를 검사한다 (테마 상태는 건드리지 않음).
        /// </summary>
        private string CheckTrackThemeContrast(List<string> problems)
        {
            var parts = new List<string>();
            var first = Resources["RouteFirstBrush"] as Brush;
            var second = Resources["RouteSecondBrush"] as Brush;
            foreach (var theme in new[] { "Light", "Dark" })
            {
                try
                {
                    var dict = new ResourceDictionary { Source = new Uri("Themes/" + theme + ".xaml", UriKind.Relative) };
                    var onFg = dict["RouteTrackOnFg"] as Brush;
                    var textFg = dict["TextFg"] as Brush;
                    var cardBg = dict["CardBg"] as Brush;

                    var gFirst = ContrastGap(onFg, first);
                    var gSecond = ContrastGap(onFg, second);
                    var gOff = ContrastGap(textFg, cardBg);
                    parts.Add(theme + "(sel " + gFirst.ToString("0.00") + "/" + gSecond.ToString("0.00") +
                              " off " + gOff.ToString("0.00") + ")");
                    if (gFirst < 0.25) problems.Add(theme + " 테마: 선공 선택 대비 부족 (RouteTrackOnFg on RouteFirstBrush) " + gFirst.ToString("0.00"));
                    if (gSecond < 0.25) problems.Add(theme + " 테마: 후공 선택 대비 부족 (RouteTrackOnFg on RouteSecondBrush) " + gSecond.ToString("0.00"));
                    if (gOff < 0.25) problems.Add(theme + " 테마: 비선택 대비 부족 (TextFg on CardBg) " + gOff.ToString("0.00"));
                }
                catch (Exception ex)
                {
                    problems.Add(theme + " 테마 리소스 확인 실패: " + ex.Message);
                }
            }
            return "themeContrast " + string.Join(" ", parts);
        }

        /// <summary>스타일 Setter 의 double 값 읽기 (없으면 0)</summary>
        private static double StyleSetterValue(Style style, DependencyProperty prop)
        {
            foreach (var setterBase in style.Setters)
                if (setterBase is Setter s && s.Property == prop && s.Value != null)
                {
                    try { return Convert.ToDouble(s.Value); } catch { return 0; }
                }
            return 0;
        }

        /// <summary>지정 크기로 레이아웃만 측정 (창 표시 없음)</summary>
        private void MeasureAt(double w, double h)
        {
            if (Content is not FrameworkElement root) return;
            root.Measure(new Size(w, h));
            root.Arrange(new Rect(0, 0, w, h));
            root.UpdateLayout();
        }

        public int RouteStepCount(bool second) =>
            (second ? _routesSecond : _routes).Sum(s => s.Steps == null ? 0 : s.Steps.Count);

        /// <summary>B-14 검증 요약 (--uicheck 출력용)</summary>
        public string B14Metrics { get; private set; } = "(없음)";

        /// <summary>B-15 검증 요약 (--uicheck 출력용)</summary>
        public string B15Metrics { get; private set; } = "(없음)";

        /// <summary>B-16 검증 요약 (--uicheck 출력용)</summary>
        public string B16Metrics { get; private set; } = "(없음)";

        /// <summary>B-17 검증 요약 (--uicheck 출력용)</summary>
        public string B17Metrics { get; private set; } = "(없음)";

        /// <summary>B-18 검증 요약 (--uicheck 출력용)</summary>
        public string B18Metrics { get; private set; } = "(없음)";

        /// <summary>B-20 검증 요약 (--uicheck 출력용)</summary>
        public string B20Metrics { get; private set; } = "(없음)";

        /// <summary>B-21 검증 요약 (--uicheck 출력용)</summary>
        public string B21Metrics { get; private set; } = "(없음)";

        /// <summary>2026-11-01: 내성 몹 제외 — 전역 옵션 + 규칙별 3상태 검증 요약</summary>
        public string B49Metrics { get; private set; } = "(없음)";

        /// <summary>2026-11-01: 행동 종류 한글 라벨 검증 요약</summary>
        public string B50Metrics { get; private set; } = "(없음)";

        /// <summary>
        /// 2026-11-01: 실행기 타입 콤보 한글화 — ①화면 라벨은 한글 ②**저장값은 영문 Id 유지**(JSON 왕복) 을 확인한다.
        /// Id 가 바뀌면 생성 코드의 `ExecutorType.Summon` 이 깨지므로 회귀 방지가 필요하다.
        /// </summary>
        public List<string> VerifyExecutorTypeLabelUi()
        {
            var problems = new List<string>();
            var opts = ExecutorTypeOption.All;
            if (opts.Count != 10) problems.Add("B-50: 실행기 타입 목록이 10개가 아님 (" + opts.Count + ")");
            foreach (var o in opts)
            {
                if (string.IsNullOrWhiteSpace(o.Id)) problems.Add("B-50: 빈 Id 항목");
                if (string.IsNullOrWhiteSpace(o.Label)) problems.Add("B-50: 빈 라벨 (" + o.Id + ")");
                else if (!System.Text.RegularExpressions.Regex.IsMatch(o.Label, "[가-힣]"))
                    problems.Add("B-50: 라벨이 한글이 아님 (" + o.Id + "=" + o.Label + ")");
            }
            var ids = new System.Collections.Generic.HashSet<string>();
            foreach (var o in opts) if (!ids.Add(o.Id)) problems.Add("B-50: Id 중복 (" + o.Id + ")");
            foreach (var required in PluginBuilder.ExecutorTypes)
                if (ExecutorTypeOption.All.Find(o => o.Id == required) == null)
                    problems.Add("B-50: 필수 타입 누락 (" + required + ")");

            // 모델 바인딩: 콤보에서 고르면 저장값(영문)이 바뀌고, 되읽으면 같은 라벨이 나와야 한다
            var a = new ActionRule { Type = "SpSummon" };
            var aLabelOk = a.TypeName != null && a.TypeName.Id == "SpSummon";
            a.TypeName = ExecutorTypeOption.Find("Summon");
            var aSetOk = a.Type == "Summon";
            var r = new RouteOption { Action = "Attack" };   // 목록에 없는 값도 저장값을 잃지 않아야 한다
            var rUnknownOk = r.ActionTypeName != null && r.ActionTypeName.Id == "Attack";
            r.ActionTypeName = ExecutorTypeOption.Find("SpSummon");
            var rSetOk = r.Action == "SpSummon";

            // JSON 왕복: 영문 Id 가 그대로 유지되는지
            var prof = new AiProfile();
            prof.Actions.Add(new ActionRule { Type = "GoToBattlePhase", Card = 0 });
            var json = JsonSerializer.Serialize(prof, WindBotProject.JsonOpts);
            var back = JsonSerializer.Deserialize<AiProfile>(json, WindBotProject.JsonOpts);
            var jsonOk = back != null && back.Actions.Count == 1 && back.Actions[0].Type == "GoToBattlePhase";

            if (!aLabelOk) problems.Add("B-50: ActionRule.TypeName 이 Type 을 못 읽음");
            if (!aSetOk) problems.Add("B-50: ActionRule 콤보 선택이 Type 에 반영되지 않음");
            if (!rUnknownOk) problems.Add("B-50: RouteOption 이 목록에 없는 Action 값을 잃음");
            if (!rSetOk) problems.Add("B-50: RouteOption 콜보 선택이 Action 에 반영되지 않음");
            if (!jsonOk) problems.Add("B-50: JSON 왕복에서 type 값이 바뀜");

            B50Metrics = "opts=" + opts.Count +
                         " label=" + (aLabelOk ? "OK" : "NG") +
                         " set=" + (aSetOk ? "OK" : "NG") +
                         " unknown=" + (rUnknownOk ? "OK" : "NG") +
                         " route=" + (rSetOk ? "OK" : "NG") +
                         " json=" + (jsonOk ? "OK" : "NG");
            return problems;
        }

        /// <summary>
        /// 2026-11-01: 내성 몹 대상 제외 — ①전역 체크박스 존재/기본값 ②전역 ON 이면 auto 규칙도 필터
        /// ③전역 OFF 면 "제외" 규칙만 ④"제외 안 함" 은 항상 제외 안 함 ⑤구형 `skipResistant:true` 는 on 으로 승격.
        /// </summary>
        public List<string> VerifyResistantUi()
        {
            var problems = new List<string>();
            if (ChkSkipResistantGlobal == null) { problems.Add("B-49: 전역 체크박스(ChkSkipResistantGlobal) 없음"); return problems; }
            if (ChkSkipResistantGlobal.IsChecked != true) problems.Add("B-49: 전역 기본값이 ON 이 아님");

            var json = JsonSerializer.Serialize(CurrentProfile(), WindBotProject.JsonOpts);
            var prof = JsonSerializer.Deserialize<AiProfile>(json, WindBotProject.JsonOpts);
            if (prof == null) { problems.Add("B-49: 프로필 복제 실패"); return problems; }
            RuleMigration.Normalize(prof);

            prof.Choices.Clear();
            prof.Choices.Add(new ChoiceRule { Priority = 1, On = "SelectCard", Pick = "firstAvailable", WhenCard = 70088809, ResistantMode = "auto" });
            prof.Choices.Add(new ChoiceRule { Priority = 2, On = "SelectCard", Pick = "firstAvailable", WhenCard = 93125329, ResistantMode = "off" });
            prof.Choices.Add(new ChoiceRule { Priority = 3, On = "SelectCard", Pick = "firstAvailable", WhenCard = 100458016, ResistantMode = "on" });

            prof.SkipResistantGlobal = true;
            prof.DebugEffectLog = true;   // 로그 생성 검사를 결정적으로
            var srcOn = RuleCodeGen.Generate(prof);
            var onUses = System.Text.RegularExpressions.Regex.Matches(srcOn, @"= FilterResistant\(").Count;
            var globalOnOk = onUses == 2;   // auto + on (off 는 제외)

            prof.SkipResistantGlobal = false;
            var srcOff = RuleCodeGen.Generate(prof);
            var offUses = System.Text.RegularExpressions.Regex.Matches(srcOff, @"= FilterResistant\(").Count;
            var globalOffOk = offUses == 1;  // on 만

            var logOk = srcOn.IndexOf("[AI-EDITOR] skipResistant before=", StringComparison.Ordinal) >= 0;

            var legacy = JsonSerializer.Deserialize<AiProfile>(
                "{\"schemaVersion\":11,\"engine\":\"x\",\"choices\":[{\"on\":\"SelectCard\",\"pick\":\"firstAvailable\",\"whenCard\":1,\"skipResistant\":true}]}",
                WindBotProject.JsonOpts);
            RuleMigration.Normalize(legacy);
            var legacyOk = legacy != null && legacy.SchemaVersion >= 12 && legacy.SkipResistantGlobal
                           && legacy.Choices.Count == 1 && legacy.Choices[0].EffectiveResistantMode == "on";

            if (!globalOnOk) problems.Add("B-49: 전역 ON 인데 auto/on 규칙 필터 수가 다름 (" + onUses + " != 2)");
            if (!globalOffOk) problems.Add("B-49: 전역 OFF 인데 on 규칙만 필터되지 않음 (" + offUses + " != 1)");
            if (!logOk) problems.Add("B-49: skipResistant 로그가 생성되지 않음");
            if (!legacyOk) problems.Add("B-49: 구형 skipResistant:true 승격/전역 기본 ON 실패");

            B49Metrics = "chk=" + (ChkSkipResistantGlobal.IsChecked == true ? "ON" : "OFF") +
                         " globalOn=" + (globalOnOk ? "OK" : "NG") +
                         " globalOff=" + (globalOffOk ? "OK" : "NG") +
                         " log=" + (logOk ? "OK" : "NG") +
                         " legacy=" + (legacyOk ? "OK" : "NG");
            return problems;
        }

        /// <summary>창을 표시하지 않고 레이아웃만 갱신 (템플릿/바인딩 생성)</summary>
        private void Relayout()
        {
            if (Content is not FrameworkElement root) return;
            root.Measure(new Size(1560, 1000));
            root.Arrange(new Rect(0, 0, 1560, 1000));
            root.UpdateLayout();
        }

        private static T? FindChild<T>(DependencyObject? parent) where T : DependencyObject
        {
            if (parent == null) return null;
            var n = VisualTreeHelper.GetChildrenCount(parent);
            for (var i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T hit) return hit;
                var found = FindChild<T>(child);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>
        /// 창을 띄우지 않고 ⑤ 전개 루트 UI 를 조작해 트랙/루트/단계가 서로 섞이지 않는지 검사한다.
        /// 추가한 루트·단계·조건은 모두 제거해 원상 복구한다 (파일 저장 없음).
        /// </summary>
        public List<string> VerifyRouteUi()
        {
            var problems = new List<string>();
            int beforeSetsFirst = _routes.Count, beforeSetsSecond = _routesSecond.Count;
            int beforeStepsFirst = RouteStepCount(false), beforeStepsSecond = RouteStepCount(true);
            var oldTab = Tabs.SelectedIndex;
            var oldTrack = _routeSecondTrack;

            // B-9/R16: 규칙 ①~⑥ 는 ⚙ AI 설정 하위 서브탭(7개)이다. ⑤ 서브탭을 열어야 내용이 측정되어 카드가 생성된다.
            // 0) ⑤ 탭을 실제로 열어 카드 템플릿까지 생성되는지 확인 (XAML 템플릿 오류 검출)
            SelectRuleTab(RuleTabIndex.Route);
            Relayout();

            // 1) 선공 트랙: 루트 추가 → 단계/순위/조건 추가
            SetRouteTrack(false);
            var set = AddRouteSet();
            Relayout();
            if (_routes.Count != beforeSetsFirst + 1) problems.Add("선공 루트 추가 실패");
            if (beforeSetsFirst == 0 && !set.IsDefault) problems.Add("트랙의 첫 루트가 기본으로 지정되지 않음");
            if (!ReferenceEquals(ListRouteSets.SelectedItem, set)) problems.Add("새 루트가 목록에서 선택되지 않음");
            if (!ReferenceEquals(ItemsRoute.ItemsSource, set.Steps)) problems.Add("단계 목록이 선택한 루트로 교체되지 않음");
            if (set.Steps.Count != 1) problems.Add("새 루트의 단계 수가 1이 아님 (" + set.Steps.Count + ")");
            if (set.Steps.Count > 0 && set.Steps[0].Options.Count != 1) problems.Add("새 단계의 순위 수가 1이 아님");

            // 루트/단계가 있는 상태에서도 최소 크기(1100x700)에 목록·단계 영역이 보이는지 (B-8)
            MeasureAt(1100, 700);
            if (ListRouteSets.ActualHeight <= 0)
                problems.Add("루트가 있을 때 ⑤ 루트 목록 높이가 0");
            if (ScrollRouteSteps.ActualHeight <= 0)
                problems.Add("단계가 있을 때 ⑤ 단계 영역 높이가 0");

            var stepCard = ItemsRoute.ItemContainerGenerator.ContainerFromIndex(set.Steps.Count - 1);
            if (stepCard == null) problems.Add("⑤ 단계 카드가 생성되지 않음 (템플릿/바인딩 오류 의심)");
            else if (FindChild<Controls.CardNameBox>(stepCard) == null) problems.Add("⑤ 순위 행(카드 검색 상자)이 생성되지 않음");

            var step = set.Steps[0];
            AddRouteOption(step);
            if (step.Options.Count != 2) problems.Add("순위 추가 실패 (" + step.Options.Count + ")");
            if (step.Options[0].Rank != 1 || step.Options[1].Rank != 2) problems.Add("순위 번호 1..N 재정렬 실패");

            SelectRouteOption(step.Options[1]);
            AddRouteCondition();                                    // 순위 조건
            if (step.Options[1].Conditions.Count != 1) problems.Add("순위 조건 추가 실패");
            if (!step.Options[1].ConditionBadge.Contains("조건 1")) problems.Add("순위 조건 배지 갱신 실패: " + step.Options[1].ConditionBadge);

            SelectRouteOption(null);                                // 루트 진입 조건
            AddRouteCondition();
            if (set.Conditions.Count != 1) problems.Add("루트 진입 조건 추가 실패");
            if (!set.ConditionBadge.Contains("조건 1")) problems.Add("루트 진입 조건 배지 갱신 실패: " + set.ConditionBadge);

            // 2) 기본 루트 라디오(트랙당 1개) + 벌 수 상태 텍스트
            var set2 = AddRouteSet();
            set.Name = "A콤보";
            foreach (var s in _routes) s.IsDefault = ReferenceEquals(s, set2);
            if (set.IsDefault || !set2.IsDefault) problems.Add("기본 루트 라디오(1개만) 실패");
            if (TxtRouteStatus.Text.IndexOf((beforeSetsFirst + 2) + "벌", StringComparison.Ordinal) < 0)
                problems.Add("상태 텍스트에 벌 수가 없음: " + TxtRouteStatus.Text);

            var pFirst = CurrentProfile();
            if (pFirst.Routes.Count != beforeSetsFirst + 2) problems.Add("프로필(선공 루트) 반영 실패");
            if (pFirst.RoutesSecond.Count != beforeSetsSecond) problems.Add("선공 편집이 후공 목록에 섞임");
            if (pFirst.Route != null || pFirst.RouteSecond != null) problems.Add("구형 route/routeSecond 가 비워지지 않음");

            // 3) 코드 생성: 루트 선택 + 벌/단계 이름 + 루트 인덱스 게이트
            var src = RuleCodeGen.Generate(pFirst);
            if (src.IndexOf("SelectRouteFirst", StringComparison.Ordinal) < 0) problems.Add("SelectRouteFirst 미생성");
            if (src.IndexOf("RouteFirst0Step0_R1", StringComparison.Ordinal) < 0) problems.Add("선공 0벌 1단계 메서드 미생성");
            if (src.IndexOf("RouteFirst1Step0_R1", StringComparison.Ordinal) < 0) problems.Add("선공 1벌 1단계 메서드 미생성");
            if (src.IndexOf("_routeSetFirst", StringComparison.Ordinal) < 0) problems.Add("_routeSetFirst 필드 미생성");
            if (src.IndexOf("_routeSetFirst != 0", StringComparison.Ordinal) < 0) problems.Add("루트 인덱스 게이트 미생성");
            if (src.IndexOf("_routeSetFirst = -2", StringComparison.Ordinal) >= 0) problems.Add("기본 루트가 있는데 -2(전개 안 함) 분기가 생성됨");

            // 4) 후공 트랙으로 전환 → 별개 목록
            SetRouteTrack(true);
            if (!ReferenceEquals(ListRouteSets.ItemsSource, _routesSecond)) problems.Add("후공 전환 시 루트 목록 교체 실패");
            if (_routesSecond.Count != beforeSetsSecond) problems.Add("후공 전환에서 목록이 섞임");
            if (TxtRouteStatus.Text.IndexOf("후공 전개", StringComparison.Ordinal) < 0) problems.Add("상태 텍스트가 후공으로 바뀌지 않음: " + TxtRouteStatus.Text);
            if (TxtRouteNotice.Text.IndexOf("BP 진입 가능", StringComparison.Ordinal) < 0) problems.Add("후공 배지 누락");

            var set3 = AddRouteSet();
            if (_routesSecond.Count != beforeSetsSecond + 1) problems.Add("후공 루트 추가 실패");
            if (_routes.Count != beforeSetsFirst + 2) problems.Add("후공 편집이 선공 목록에 섞임");

            var src2 = RuleCodeGen.Generate(CurrentProfile());
            if (src2.IndexOf("SelectRouteSecond", StringComparison.Ordinal) < 0) problems.Add("SelectRouteSecond 미생성");
            if (src2.IndexOf("RouteSecond0Step0_R1", StringComparison.Ordinal) < 0) problems.Add("후공 0벌 1단계 메서드 미생성");
            if (src2.IndexOf("OnRouteSecond", StringComparison.Ordinal) < 0) problems.Add("후공 게이트 미생성");
            if (src2.IndexOf("_routeSetSecond", StringComparison.Ordinal) < 0) problems.Add("후공 루트 상태 필드 미생성");

            // 5) 원상 복구
            RemoveRouteSet(set3);
            SetRouteTrack(false);
            RemoveRouteSet(set2);
            RemoveRouteSet(set);
            RenumberRoute();
            SelectRouteOption(null);
            UpdateRouteTrackUi();
            SelectRuleTab(RuleTabIndex.Route);            // ⑤ 로 복귀 (원래 탭 인덱스는 아래에서 복원)
            SetRouteTrack(oldTrack);
            Relayout();
            if (_routes.Count != beforeSetsFirst || _routesSecond.Count != beforeSetsSecond) problems.Add("원상 복구 실패(루트 벌 수)");
            if (RouteStepCount(false) != beforeStepsFirst || RouteStepCount(true) != beforeStepsSecond) problems.Add("원상 복구 실패(단계 수)");

            // 6) 후공 트랙이 비어 있으면 선공 루트를 후공 게이트로 한 번 더 만든다
            if (_routes.Count > 0 && _routesSecond.Count == 0)
            {
                var fb = RuleCodeGen.Generate(CurrentProfile());
                if (fb.IndexOf("SelectRouteSecond", StringComparison.Ordinal) < 0) problems.Add("후공 빈 트랙 대체(SelectRouteSecond) 미생성");
                if (fb.IndexOf("RouteSecond0Step0_R1", StringComparison.Ordinal) < 0) problems.Add("후공 빈 트랙 대체 단계 메서드 미생성");
            }

            // 7) 리플레이 미리보기 창 XAML/추출 파이프라인 (창은 표시하지 않음)
            try
            {
                var fake = new ReplayFile { PlayerNames = new[] { "[AI] TestBot", "Human" } };
                var preview = new ReplayImportWindow(fake);
                if (preview.SummaryText.Length == 0) problems.Add("리플레이 미리보기 요약이 비어 있음");
                if (preview.Title.Length == 0) problems.Add("리플레이 미리보기 창 제목 없음");
            }
            catch (Exception ex)
            {
                problems.Add("리플레이 미리보기 창 생성 실패: " + ex.Message);
            }
            // 8) ② 선택 규칙 조건(B-6): 그리드 연결 · 배지 · 코드 게이트 · JSON 왕복
            int beforeChoices = _choices.Count;
            SelectRuleTab(RuleTabIndex.Choices);
            Relayout();
            OnAddChoice(null, null);
            var addedChoice = SelectedChoice;
            if (addedChoice == null)
            {
                problems.Add("② 선택 규칙 추가 후 행이 선택되지 않음");
            }
            else
            {
                if (!ReferenceEquals(GridChoiceConds.ItemsSource, addedChoice.Conditions))
                    problems.Add("② 선택 규칙 조건 그리드 연결 실패");
                if (addedChoice.ConditionBadge != "조건 없음")
                    problems.Add("② 조건 배지(없음) 실패: " + addedChoice.ConditionBadge);

                OnAddChoiceCond(null, null);
                if (addedChoice.Conditions.Count != 1) problems.Add("② 선택 규칙 조건 추가 실패");
                if (!addedChoice.ConditionBadge.Contains("조건 1"))
                    problems.Add("② 조건 배지 갱신 실패: " + addedChoice.ConditionBadge);
                if (ChoiceCondTitle.Text.IndexOf("우선", StringComparison.Ordinal) < 0)
                    problems.Add("② 조건 헤더 문구 없음: " + ChoiceCondTitle.Text);

                var withCond = RuleCodeGen.Generate(CurrentProfile());
                if (withCond.IndexOf("Bot.LifePoints <= 4000", StringComparison.Ordinal) < 0)
                    problems.Add("② 선택 규칙 조건 게이트 미생성");

                // JSON 왕복: 조건 1개가 저장 → 재읽기에서 유지
                var json = JsonSerializer.Serialize(CurrentProfile(), WindBotProject.JsonOpts);
                var back = JsonSerializer.Deserialize<AiProfile>(json, WindBotProject.JsonOpts);
                if (back == null || back.Choices == null || !back.Choices.Any(x => x.Conditions != null && x.Conditions.Count == 1))
                    problems.Add("② 선택 규칙 조건 JSON 왕복 실패");

                OnRemoveChoiceCond(null, null);
                if (addedChoice.Conditions.Count != 0) problems.Add("② 선택 규칙 조건 삭제 실패");
                OnRemoveChoice(null, null);
            }
            if (_choices.Count != beforeChoices) problems.Add("② 원상 복구 실패(선택 규칙 수)");

            // 9) ② 선택 규칙 확장(B-14): 테마 카드 우선 / 옵션 desc / 조건 부정·몬스터만
            int beforeB14 = _choices.Count;
            SelectRuleTab(RuleTabIndex.Choices);
            Relayout();
            foreach (var need in new[] { "옵션desc", "테마 (우선)", "몬스터만", "제외 카드 추가", "제외 목록" })
                if (!GridChoices.Columns.Any(col => Convert.ToString(col.Header) == need))
                    problems.Add("B-14 ② 컬럼 없음: " + need);
            foreach (var need in new[] { "몬스터만", "부정(!)" })
                if (!GridChoiceConds.Columns.Any(col => Convert.ToString(col.Header) == need))
                    problems.Add("B-14 ② 조건 컬럼 없음: " + need);

            OnAddChoice(null, null);
            var b14 = SelectedChoice;
            if (b14 == null) problems.Add("B-14 선택 규칙 추가 후 행이 선택되지 않음");
            else
            {
                b14.On = "SelectCard";
                b14.Pick = "themeMatch";
                b14.ThemeCode = 484;                 // SET_RAISE_MOON
                b14.ThemeMonsterOnly = true;
                b14.ExcludeCardAdd = 100458021;      // 스퀴즈
                GridChoices.Items.Refresh();
                Relayout();

                if (!b14.IsThemeMatch) problems.Add("B-14 테마 정책 플래그 실패");
                if (b14.ExcludeCards == null || b14.ExcludeCards.Count != 1 || b14.ExcludeCards[0] != 100458021)
                    problems.Add("B-14 제외 카드 추가 실패");
                if (b14.ExcludeCardText == "(없음)") problems.Add("B-14 제외 카드 표시 실패: " + b14.ExcludeCardText);

                // 테마 칸은 정책=테마 카드 우선 일 때만 보인다 (DataTrigger 확인)
                string rowState = "row=null", themeState = "-", hideState = "-";
                var b14Row = GridChoices.ItemContainerGenerator
                    .ContainerFromIndex(GridChoices.Items.Count - 1) as DependencyObject;
                if (b14Row != null)
                {
                    rowState = "row=OK";
                    var themeBox = FindChild<Controls.OptionSearchBox>(b14Row);
                    if (themeBox == null) problems.Add("B-14 테마 검색 상자 미생성 (선택 규칙 행)");
                    else
                    {
                        themeState = "visible=" + themeBox.Visibility;
                        if (themeBox.Visibility != Visibility.Visible) problems.Add("B-14 테마 정책인데 테마 상자가 숨겨짐");
                    }
                    b14.Pick = "lowestLevel";
                    GridChoices.Items.Refresh();
                    Relayout();
                    themeBox = FindChild<Controls.OptionSearchBox>(b14Row);
                    if (themeBox != null)
                    {
                        hideState = "hidden=" + themeBox.Visibility;
                        if (themeBox.Visibility != Visibility.Collapsed)
                            problems.Add("B-14 테마 정책이 아닌데 테마 상자가 보임");
                    }
                    b14.Pick = "themeMatch";
                    GridChoices.Items.Refresh();
                    Relayout();
                }

                var srcPick = RuleCodeGen.Generate(CurrentProfile());
                if (srcPick.IndexOf("PickByTheme_", StringComparison.Ordinal) < 0) problems.Add("B-14 PickByTheme 헬퍼 미생성");
                if (srcPick.IndexOf("(c.Data.Type & 0x1) == 0", StringComparison.Ordinal) < 0) problems.Add("B-14 몬스터만 판정 미생성");
                if (srcPick.IndexOf(".IsCode(100458021)", StringComparison.Ordinal) < 0) problems.Add("B-14 제외 카드 판정 미생성");

                b14.On = "SelectOption";
                b14.OptionIndex = 1;
                b14.OptionDesc = 1607328404;
                b14.WhenCard = 990000404;   // uicheck 전용 표식 — 실제 프로필의 같은 desc 규칙과 구분
                b14.Conditions.Add(new Condition
                {
                    Kind = "handHasTheme", ThemeCode = 484, MonsterOnly = true, Not = true, Side = "me", Join = "and"
                });
                b14.NotifyConditions();
                GridChoices.Items.Refresh();
                Relayout();

                var srcOpt = RuleCodeGen.Generate(CurrentProfile());
                if (srcOpt.IndexOf("options.Contains(1607328404)", StringComparison.Ordinal) < 0) problems.Add("B-14 옵션 desc 조건 미생성");
                if (srcOpt.IndexOf("!(HandHasThemeMonster(", StringComparison.Ordinal) < 0) problems.Add("B-14 조건 부정 + 몬스터만 미생성");

                // JSON 왕복: 테마/제외/desc/부정이 저장 → 재읽기에서 유지
                var jsonB14 = JsonSerializer.Serialize(CurrentProfile(), WindBotProject.JsonOpts);
                var backB14 = JsonSerializer.Deserialize<AiProfile>(jsonB14, WindBotProject.JsonOpts);
                var ruleB14 = backB14?.Choices?.FirstOrDefault(x => x != null && x.WhenCard == 990000404);
                if (ruleB14 == null) problems.Add("B-14 옵션 desc JSON 왕복 실패");
                else
                {
                    if (ruleB14.ExcludeCards == null || ruleB14.ExcludeCards.Count != 1)
                        problems.Add("B-14 제외 카드 JSON 왕복 실패");
                    if (!ruleB14.Conditions.Any(x => x.Not && x.MonsterOnly && x.ThemeCode == 484))
                        problems.Add("B-14 부정/몬스터만 JSON 왕복 실패");
                }

                OnRemoveChoice(null, null);
                B14Metrics = "cols=OK condCols=OK exclude=" + (b14.ExcludeCards == null ? 0 : b14.ExcludeCards.Count) +
                             " " + rowState + " " + themeState + " " + hideState +
                             " pickHelper=" + (srcPick.IndexOf("PickByTheme_", StringComparison.Ordinal) >= 0 ? "OK" : "NG") +
                             " optDesc=" + (srcOpt.IndexOf("options.Contains(1607328404)", StringComparison.Ordinal) >= 0 ? "OK" : "NG") +
                             " negMon=" + (srcOpt.IndexOf("!(HandHasThemeMonster(", StringComparison.Ordinal) >= 0 ? "OK" : "NG") +
                             " json=" + (ruleB14 != null ? "OK" : "NG");
            }
            if (_choices.Count != beforeB14) problems.Add("B-14 원상 복구 실패(선택 규칙 수)");

            SelectRuleTab(RuleTabIndex.Route);
            Tabs.SelectedIndex = oldTab;      // 호출 전 탭으로 복원
            Relayout();

            return problems;
        }

        /// <summary>
        /// 창을 띄우지 않고 B-15(자유 플레이 마법/함정 세트) UI·코드생성을 검사한다.
        /// 체크박스/종류/제외 카드를 조작 → 코드 생성 3종 → JSON 왕복 → 원상 복구.
        /// </summary>
        public List<string> VerifyFreePlaySetUi()
        {
            var problems = new List<string>();
            var oldTab = Tabs.SelectedIndex;
            var oldOn = ChkFreePlaySetSpell.IsChecked == true;
            var oldKind = (CmbFreePlaySetKind.SelectedValue as string) ?? "all";
            var oldExclude = new List<int>(_profile.FreePlaySetSpellExclude ?? new List<int>());
            var oldFreePlay = ChkFreePlay.IsChecked == true;

            try
            {
                var setIdx = MainTabIndex("⚙ AI 설정");
                if (setIdx < 0) { problems.Add("B-15: ⚙ AI 설정 탭을 찾을 수 없음"); return problems; }
                Tabs.SelectedIndex = setIdx;
                SelectRuleTab(RuleTabIndex.Settings);

                MeasureAt(1100, 700);

                // 1) 옵션 OFF → 종류/제외 줄이 숨겨진다
                ChkFreePlaySetSpell.IsChecked = false;
                UpdateFreePlaySetSpellUi();
                MeasureAt(1100, 700);
                var hidden = PnlFreePlaySetSpell.Visibility;
                if (hidden != Visibility.Collapsed) problems.Add("B-15: 옵션 OFF 인데 종류/제외 줄이 보임 (" + hidden + ")");

                // 2) 옵션 ON → 보이고 조작 가능
                ChkFreePlaySetSpell.IsChecked = true;
                UpdateFreePlaySetSpellUi();
                MeasureAt(1100, 700);
                var shown = PnlFreePlaySetSpell.Visibility;
                var kindEnabled = CmbFreePlaySetKind.IsEnabled;
                if (shown != Visibility.Visible) problems.Add("B-15: 옵션 ON 인데 종류/제외 줄이 숨겨짐 (" + shown + ")");
                if (!kindEnabled) problems.Add("B-15: 옵션 ON 인데 종류 콤보가 비활성");
                if (CmbFreePlaySetKind.Items.Count != 3) problems.Add("B-15: 종류 항목 수 " + CmbFreePlaySetKind.Items.Count + " (3 기대)");
                if (TxtFreePlaySetExclude.ActualHeight <= 0) problems.Add("B-15: 제외 목록 텍스트 높이 0");

                // 종류/제외 줄이 설정 카드(스크롤 영역) 안에서 실제로 보이는지 (B-12 aliasChkBottom 과 같은 방식)
                double panelBottom = -1;
                try
                {
                    var pt = PnlFreePlaySetSpell.TransformToAncestor(PnlSettings)
                        .Transform(new Point(0, PnlFreePlaySetSpell.ActualHeight + PnlFreePlaySetSpell.Margin.Bottom));
                    panelBottom = pt.Y;
                }
                catch { }
                if (panelBottom < 0) problems.Add("B-15: 종류/제외 줄 위치를 계산할 수 없음");
                else if (panelBottom > PnlSettings.ActualHeight)
                    problems.Add("B-15: 종류/제외 줄이 설정 카드 스크롤 아래로 밀려 안 보임 (" +
                                 Math.Round(panelBottom) + " > " + Math.Round(PnlSettings.ActualHeight) + ")");

                // 3) 제외 카드 추가 / 비우기
                CardFreePlaySetExclude.CardId = 14558127;
                AddFreePlaySetExclude(14558127);
                if (!(_profile.FreePlaySetSpellExclude ?? new List<int>()).Contains(14558127))
                    problems.Add("B-15: 제외 카드 추가 실패");
                if (CardFreePlaySetExclude.CardId != 0) problems.Add("B-15: 제외 카드 추가 후 입력 상자가 비워지지 않음");
                var addedText = TxtFreePlaySetExclude.Text ?? "";
                if (addedText.IndexOf("(없음)", StringComparison.Ordinal) >= 0) problems.Add("B-15: 제외 목록 텍스트 미갱신");
                ClearFreePlaySetExclude();
                if ((_profile.FreePlaySetSpellExclude ?? new List<int>()).Count != 0) problems.Add("B-15: 제외 목록 비우기 실패");

                // 4) 코드 생성: 종류 3가지 + 제외 카드(별칭 확장 포함)
                ChkFreePlay.IsChecked = true;
                CardFreePlaySetExclude.CardId = 59438930;
                AddFreePlaySetExclude(59438930);
                var kinds = new[] { "all", "trap", "quick" };
                var expect = new[]
                {
                    "(Card.Data.Type & 0x6) != 0",
                    "(Card.Data.Type & 0x4) != 0",
                    "(Card.Data.Type & 0x2) != 0 && (Card.Data.Type & 0x10000) != 0"
                };
                var seen = new List<string>();
                for (var i = 0; i < kinds.Length; i++)
                {
                    CmbFreePlaySetKind.SelectedValue = kinds[i];
                    // 2026-11-02: 생성 검사는 **최소 프로브**로 — 불러온 프로필에 SpellSet 행이 있어도 오탐하지 않게
                    var probe = new AiProfile
                    {
                        Engine = "probeB15", FreePlay = true, FreePlaySetSpell = true,
                        FreePlaySetSpellKind = kinds[i],
                        FreePlaySetSpellExclude = new List<int> { 59438930 }
                    };
                    var src = RuleCodeGen.Generate(probe);
                    var ok = src.IndexOf("AddExecutor(ExecutorType.SpellSet", StringComparison.Ordinal) >= 0
                             && src.IndexOf("Card.Data != null", StringComparison.Ordinal) >= 0
                             && src.IndexOf(expect[i], StringComparison.Ordinal) >= 0
                             && src.IndexOf("Card.IsCode(59438930)", StringComparison.Ordinal) >= 0;
                    seen.Add(kinds[i] + "=" + (ok ? "OK" : "NG"));
                    if (!ok) problems.Add("B-15: 종류 " + kinds[i] + " 생성 코드 이상");
                }
                if (RuleCodeGen.Generate(CurrentProfile()).IndexOf("Card.IsCode(14558127)", StringComparison.Ordinal) >= 0)
                    problems.Add("B-15: 비운 제외 카드가 생성 코드에 남음");

                // 5) 옵션 OFF → SpellSet 미생성 (회귀) — 프로브로 검사(불러온 프로필의 SpellSet 행과 무관)
                ChkFreePlaySetSpell.IsChecked = false;
                UpdateFreePlaySetSpellUi();
                var offProbe = new AiProfile { Engine = "probeB15off", FreePlay = true, FreePlaySetSpell = false };
                var offOk = RuleCodeGen.Generate(offProbe)
                    .IndexOf("ExecutorType.SpellSet", StringComparison.Ordinal) < 0;
                if (!offOk) problems.Add("B-15: 옵션 OFF 인데 SpellSet 이 생성됨");

                // 6) JSON 왕복 (저장 → 재읽기에서 옵션/종류/제외 유지)
                ChkFreePlaySetSpell.IsChecked = true;
                CmbFreePlaySetKind.SelectedValue = "trap";
                var json = JsonSerializer.Serialize(CurrentProfile(), WindBotProject.JsonOpts);
                var back = JsonSerializer.Deserialize<AiProfile>(json, WindBotProject.JsonOpts);
                RuleMigration.Normalize(back);
                var jsonOk = back != null && back.FreePlaySetSpell && back.FreePlaySetSpellKind == "trap"
                             && back.FreePlaySetSpellExclude != null && back.FreePlaySetSpellExclude.Count == 1
                             && back.FreePlaySetSpellExclude[0] == 59438930;
                if (!jsonOk) problems.Add("B-15: JSON 왕복 실패");

                B15Metrics = "shown=" + shown + "/" + hidden +
                             " kindItems=" + CmbFreePlaySetKind.Items.Count +
                             " kindEnabled=" + (kindEnabled ? "True" : "False") +
                             " panelBottom=" + Math.Round(panelBottom) + "/viewport=" + Math.Round(PnlSettings.ActualHeight) +
                             " excludeAddClear=" + (addedText.Length > 0 ? "OK" : "NG") +
                             " gen=" + string.Join("/", seen) +
                             " offNoSpellSet=" + (offOk ? "OK" : "NG") +
                             " json=" + (jsonOk ? "OK" : "NG");
            }
            finally
            {
                _profile.FreePlaySetSpellExclude = oldExclude;
                if (CardFreePlaySetExclude != null) CardFreePlaySetExclude.CardId = 0;
                ChkFreePlaySetSpell.IsChecked = oldOn;
                CmbFreePlaySetKind.SelectedValue = oldKind;
                ChkFreePlay.IsChecked = oldFreePlay;

                UpdateFreePlaySetSpellUi();
                Tabs.SelectedIndex = oldTab;
                Relayout();
            }
            return problems;
        }

        /// <summary>
        /// 창을 띄우지 않고 B-16(자유 플레이 엑스트라 덱 몬스터 릴리스 금지) UI·코드생성을 검사한다.
        /// 체크박스 가시성 → 코드 생성 ON(3지점 필터) / OFF(0회) → JSON 왕복 → 원상 복구.
        /// </summary>
        public List<string> VerifyProtectExtraUi()
        {
            var problems = new List<string>();
            var oldTab = Tabs.SelectedIndex;
            var oldOn = ChkFreePlayProtectExtra.IsChecked == true;

            try
            {
                var setIdx = MainTabIndex("⚙ AI 설정");
                if (setIdx < 0) { problems.Add("B-16: ⚙ AI 설정 탭을 찾을 수 없음"); return problems; }
                Tabs.SelectedIndex = setIdx;

                MeasureAt(1100, 700);

                // 1) 체크박스가 설정 카드(스크롤 영역) 안에서 실제로 보이는지
                if (ChkFreePlayProtectExtra.Visibility != Visibility.Visible)
                    problems.Add("B-16: 체크박스가 보이지 않음 (" + ChkFreePlayProtectExtra.Visibility + ")");
                if (ChkFreePlayProtectExtra.ActualHeight <= 0)
                    problems.Add("B-16: 체크박스 높이 0");
                if (ChkFreePlayProtectExtra.IsChecked != true)
                    problems.Add("B-16: 체크박스 기본값이 ON 이 아님");
                double chkBottom = -1;
                try
                {
                    var pt = ChkFreePlayProtectExtra.TransformToAncestor(PnlSettings)
                        .Transform(new Point(0, ChkFreePlayProtectExtra.ActualHeight + ChkFreePlayProtectExtra.Margin.Bottom));
                    chkBottom = pt.Y;
                }
                catch { }
                if (chkBottom < 0) problems.Add("B-16: 체크박스 위치를 계산할 수 없음");
                else if (chkBottom > PnlSettings.ActualHeight)
                    problems.Add("B-16: 체크박스가 설정 카드 스크롤 아래로 밀려 안 보임 (" +
                                 Math.Round(chkBottom) + " > " + Math.Round(PnlSettings.ActualHeight) + ")");

                // 2) 옵션 ON → 3지점 필터 + 판정 헬퍼
                ChkFreePlayProtectExtra.IsChecked = true;
                var srcOn = RuleCodeGen.Generate(CurrentProfile());
                var helperOk = srcOn.IndexOf("private static bool IsExtraDeckMonster(ClientCard c)", StringComparison.Ordinal) >= 0
                               && srcOn.IndexOf("private IList<ClientCard> FilterExtraRelease(", StringComparison.Ordinal) >= 0;
                var sumOk = srcOn.IndexOf("if (mode) allowedCards = FilterExtraRelease(allowedCards, min);", StringComparison.Ordinal) >= 0;
                var cardOk = srcOn.IndexOf("if (hint == HintMsg.Release) allowedCards = FilterExtraRelease(allowedCards, min);", StringComparison.Ordinal) >= 0;
                var ritualOk = srcOn.IndexOf("// B-16: 의식 릴리스 후보에서 엑스트라 덱 몬스터 제외", StringComparison.Ordinal) >= 0;
                var bitsOk = srcOn.IndexOf("(t & 0x40) != 0", StringComparison.Ordinal) >= 0
                             && srcOn.IndexOf("(t & 0x2000) != 0", StringComparison.Ordinal) >= 0
                             && srcOn.IndexOf("(t & 0x800000) != 0", StringComparison.Ordinal) >= 0
                             && srcOn.IndexOf("(t & 0x4000000) != 0", StringComparison.Ordinal) >= 0;
                if (!helperOk) problems.Add("B-16: ON 인데 IsExtraDeckMonster/FilterExtraRelease 헬퍼 없음");
                if (!sumOk) problems.Add("B-16: ON 인데 OnSelectSum(mode) 필터 없음");
                if (!cardOk) problems.Add("B-16: ON 인데 OnSelectCard(hint=Release) 필터 없음");
                if (!ritualOk) problems.Add("B-16: ON 인데 OnSelectRitualTribute 필터 없음");
                if (!bitsOk) problems.Add("B-16: 엑스트라 덱 비트(0x40/0x2000/0x800000/0x4000000) 식이 다름");
                // 오버라이드 중복 정의(CS0111) 금지 — 메서드마다 정확히 1개
                var dupOk = OverrideCount(srcOn, "public override IList<ClientCard> OnSelectSum(") == 1
                            && OverrideCount(srcOn, "public override IList<ClientCard> OnSelectCard(") == 1
                            && OverrideCount(srcOn, "public override IList<ClientCard> OnSelectRitualTribute(") == 1;
                if (!dupOk) problems.Add("B-16: 선택 콜백 오버라이드가 중복 정의됨 (CS0111 위험)");

                // 3) 옵션 OFF → 0회 (회귀)
                ChkFreePlayProtectExtra.IsChecked = false;
                var srcOff = RuleCodeGen.Generate(CurrentProfile());
                var offOk = srcOff.IndexOf("IsExtraDeckMonster", StringComparison.Ordinal) < 0
                            && srcOff.IndexOf("FilterExtraRelease", StringComparison.Ordinal) < 0;
                if (!offOk) problems.Add("B-16: 옵션 OFF 인데 보호 코드가 생성됨");
                var diffLines = srcOn.Split('\n').Length - srcOff.Split('\n').Length;

                // 4) JSON 왕복 + 구형(키 없음) 마이그레이션
                ChkFreePlayProtectExtra.IsChecked = true;
                var json = JsonSerializer.Serialize(CurrentProfile(), WindBotProject.JsonOpts);
                var back = JsonSerializer.Deserialize<AiProfile>(json, WindBotProject.JsonOpts);
                RuleMigration.Normalize(back);
                var jsonOk = back != null && back.FreePlayProtectExtra && back.SchemaVersion >= 11;
                if (!jsonOk) problems.Add("B-16: JSON 왕복 실패");

                // 스키마 10 파일(키 없음) → ON 으로 보정, 스키마 11 에서 명시적 OFF 는 유지
                var legacy = JsonSerializer.Deserialize<AiProfile>("{\"schemaVersion\":10,\"engine\":\"x\"}", WindBotProject.JsonOpts);
                RuleMigration.Normalize(legacy);
                var off11 = JsonSerializer.Deserialize<AiProfile>("{\"schemaVersion\":11,\"engine\":\"x\",\"freePlayProtectExtra\":false}", WindBotProject.JsonOpts);
                RuleMigration.Normalize(off11);
                var migOk = legacy != null && legacy.FreePlayProtectExtra && legacy.SchemaVersion >= 11   // 2026-11-01: 스키마가 더 올라가도 통과
                            && off11 != null && !off11.FreePlayProtectExtra;
                if (!migOk) problems.Add("B-16: 마이그레이션(키 없음=ON / 스키마11 OFF 유지) 실패");

                B16Metrics = "chkBottom=" + Math.Round(chkBottom) + "/viewport=" + Math.Round(PnlSettings.ActualHeight) +
                             " helper=" + (helperOk ? "OK" : "NG") +
                             " sum=" + (sumOk ? "OK" : "NG") +
                             " card=" + (cardOk ? "OK" : "NG") +
                             " ritual=" + (ritualOk ? "OK" : "NG") +
                             " bits=" + (bitsOk ? "OK" : "NG") +
                             " noDup=" + (dupOk ? "OK" : "NG") +
                             " offLines=" + diffLines + "/" + (offOk ? "OK" : "NG") +
                             " json=" + (jsonOk ? "OK" : "NG") +
                             " mig=" + (migOk ? "OK" : "NG");
            }
            finally
            {
                ChkFreePlayProtectExtra.IsChecked = oldOn;

                UpdateFreePlaySetSpellUi();
                Tabs.SelectedIndex = oldTab;
                Relayout();
            }
            return problems;
        }

        /// <summary>
        /// 창을 띄우지 않고 B-17(선택 정책 "발동 중인 카드(체인)") UI·코드생성을 검사한다.
        /// 정책 목록 노출 → 규칙 1개를 임시 프로필에 넣어 생성(헬퍼/게이트/체인 판정) → 회귀(규칙 없음) → JSON 왕복.
        /// 프로필 객체를 복제해서 검사하므로 화면 상태는 바뀌지 않는다.
        /// </summary>
        public List<string> VerifyChainPickUi()
        {
            var problems = new List<string>();

            // 1) 정책 목록(② 탭 콤보가 바인딩하는 정적 목록)에 chainCard 가 있는지
            var policy = PickPolicies == null ? null : PickPolicies.FirstOrDefault(p => p.Id == "chainCard");
            var policyOk = policy != null && policy.Label == "발동 중인 카드";
            if (!policyOk) problems.Add("B-17: 선택 정책 목록에 chainCard(발동 중인 카드)가 없음");

            // 2) 규칙 1개를 넣은 임시 프로필로 생성 → 헬퍼/게이트/판정식 확인
            var json = JsonSerializer.Serialize(CurrentProfile(), WindBotProject.JsonOpts);
            var prof = JsonSerializer.Deserialize<AiProfile>(json, WindBotProject.JsonOpts);
            if (prof == null) { problems.Add("B-17: 프로필 복제 실패"); return problems; }
            RuleMigration.Normalize(prof);
            prof.Choices.Add(new ChoiceRule { Priority = 1, On = "SelectCard", Pick = "chainCard", WhenCard = 97268402 });
            var src = RuleCodeGen.Generate(prof);

            var helperOk = src.IndexOf("private IList<ClientCard> PickChainCard_1(IList<ClientCard> cards, int max)", StringComparison.Ordinal) >= 0;
            var chainOk = src.IndexOf("Duel.CurrentChain", StringComparison.Ordinal) >= 0
                          && src.IndexOf("if (lc.Controller == 0) continue;", StringComparison.Ordinal) >= 0
                          && src.IndexOf("if (c.Id != lc.Id || c.Controller != lc.Controller) continue;", StringComparison.Ordinal) >= 0;
            // 2026-10-30: 첫 인자는 allowedCards / ds<n>(무효 제외) / pool<n>(제외 카드) / rs<n>(내성 제외) 중 하나일 수 있다
            var gateOk = System.Text.RegularExpressions.Regex.IsMatch(src, @"PickChainCard_1\(\w+, 1\)\.Count > 0");
            // R19: SelectCard 모든 분기가 __matched + EnsureMinCount 로 감싸진다(WRONG=0 가드).
            // 이전 직접 반환 형태도 계속 허용한다.
            var callOk = System.Text.RegularExpressions.Regex.IsMatch(src, @"return PickChainCard_1\(\w+, max\);")
                         || (System.Text.RegularExpressions.Regex.IsMatch(src, @"IList<ClientCard> __matched = PickChainCard_1\(\w+, [^)]+\);")
                             && System.Text.RegularExpressions.Regex.IsMatch(src, @"return EnsureMinCount\(__matched, cards, min, max, "));
            var noStaticOk = src.IndexOf("private static IList<ClientCard> PickChainCard_", StringComparison.Ordinal) < 0;
            var fallbackOk = System.Text.RegularExpressions.Regex.IsMatch(src, @"return Pick\(\w+, max, 0, 0\);")
                             || System.Text.RegularExpressions.Regex.IsMatch(src, @"return EnsureMinCount\(Pick\(\w+, [^)]+, 0, 0\), cards, min, max, null\);");
            var dupOk = OverrideCount(src, "public override IList<ClientCard> OnSelectCard(") == 1;
            var whenCardOk = src.IndexOf("Card.IsCode(97268402)", StringComparison.Ordinal) >= 0;

            if (!helperOk) problems.Add("B-17: PickChainCard_1 헬퍼가 생성되지 않음");
            if (!chainOk) problems.Add("B-17: 체인 판정(Duel.CurrentChain / Controller==0 / Id 비교)이 생성되지 않음");
            if (!gateOk) problems.Add("B-17: 후보 없음 폴백 게이트(.Count > 0)가 없음");
            if (!callOk) problems.Add("B-17: 규칙이 PickChainCard_1 을 호출하지 않음");
            if (!noStaticOk) problems.Add("B-17: 헬퍼가 static 으로 생성됨 (Duel 접근 불가)");
            if (!fallbackOk) problems.Add("B-17: 남은 규칙 폴백(목록 순서)이 없음");
            if (!dupOk) problems.Add("B-17: OnSelectCard 오버라이드가 중복 정의됨 (CS0111 위험)");
            if (!whenCardOk) problems.Add("B-17: whenCard(97268402) 게이트가 생성되지 않음");

            // 3) 회귀: chainCard 규칙이 없으면 체인 선택 코드 0회
            //    (라이브 프로필처럼 이미 chainCard 규칙이 있으면 이 검사는 해당 없음 = OK)
            var baseSrc = RuleCodeGen.Generate(CurrentProfile());
            var baseHasChainRule = CurrentProfile().Choices != null
                                   && CurrentProfile().Choices.Any(c => c != null && c.Pick == "chainCard");
            var offOk = baseHasChainRule || baseSrc.IndexOf("PickChainCard_", StringComparison.Ordinal) < 0;
            if (!offOk) problems.Add("B-17: 규칙이 없는데 PickChainCard 코드가 생성됨");

            // 4) JSON 왕복: pick 문자열이 그대로 유지되는지
            var rt = JsonSerializer.Deserialize<AiProfile>(JsonSerializer.Serialize(prof, WindBotProject.JsonOpts), WindBotProject.JsonOpts);
            var jsonOk = rt != null && rt.Choices.Any(c => c != null && c.Pick == "chainCard" && c.WhenCard == 97268402);
            if (!jsonOk) problems.Add("B-17: JSON 왕복에서 pick=chainCard 가 유지되지 않음");

            B17Metrics = "policy=" + (policyOk ? "OK" : "NG") +
                         " helper=" + (helperOk ? "OK" : "NG") +
                         " chain=" + (chainOk ? "OK" : "NG") +
                         " gate=" + (gateOk ? "OK" : "NG") +
                         " call=" + (callOk ? "OK" : "NG") +
                         " instance=" + (noStaticOk ? "OK" : "NG") +
                         " fallback=" + (fallbackOk ? "OK" : "NG") +
                         " noDup=" + (dupOk ? "OK" : "NG") +
                         " whenCard=" + (whenCardOk ? "OK" : "NG") +
                         " off=" + (baseHasChainRule ? "skip" : (offOk ? "OK" : "NG")) +
                         " json=" + (jsonOk ? "OK" : "NG");
            return problems;
        }

        /// <summary>
        /// 창을 띄우지 않고 B-18(자유 플레이 제물 여력 가드) 코드생성을 검사한다.
        /// 옵션 ON/OFF/① 행동 Summon 우선 세 경우만 프로필 복제로 확인하므로 화면 상태는 바뀌지 않는다.
        /// </summary>
        public List<string> VerifyTributeFodderUi()
        {
            var problems = new List<string>();

            // 1) 옵션 ON → 자유 플레이 Summon 실행기 1줄 가드 + 헬퍼 1회
            var json = JsonSerializer.Serialize(CurrentProfile(), WindBotProject.JsonOpts);
            var prof = JsonSerializer.Deserialize<AiProfile>(json, WindBotProject.JsonOpts);
            if (prof == null) { problems.Add("B-18: 프로필 복제 실패"); return problems; }
            RuleMigration.Normalize(prof);
            prof.FreePlay = true;
            prof.FreePlayProtectExtra = true;
            prof.Actions = new List<ActionRule>();
            var srcOn = RuleCodeGen.Generate(prof);

            var helperOk = srcOn.IndexOf("private static bool NeedsTributeFodder(ClientField f, ClientCard c)", StringComparison.Ordinal) >= 0;
            var helperOnce = OverrideCount(srcOn, "private static bool NeedsTributeFodder(") == 1;
            var guardOk = OverrideCount(srcOn, "ExecutorType.Summon, () => ") == 1
                          && srcOn.IndexOf("NeedsTributeFodder(Bot, Card)", StringComparison.Ordinal) >= 0
                          && srcOn.IndexOf("자유 플레이: 제물 여력 없으면 소환 시도 안 함", StringComparison.Ordinal) >= 0;
            // 필요 제물 수: 레벨 5~6 = 1, 7+ = 2
            var levelOk = srcOn.IndexOf("int need = c.Level >= 7 ? 2 : (c.Level >= 5 ? 1 : 0);", StringComparison.Ordinal) >= 0;
            // 엑스트라 덱 몬스터는 제물 여력으로 세지 않는다 (IsExtraDeckMonster 재사용 = 중복 정의 없음)
            var reuseOk = srcOn.IndexOf("if (m == null || IsExtraDeckMonster(m)) continue;", StringComparison.Ordinal) >= 0
                          && OverrideCount(srcOn, "bool IsExtraDeckMonster(") == 1;
            if (!helperOk) problems.Add("B-18: ON 인데 NeedsTributeFodder 헬퍼 없음");
            if (!helperOnce) problems.Add("B-18: NeedsTributeFodder 가 중복 정의됨 (CS0111 위험)");
            if (!guardOk) problems.Add("B-18: ON 인데 자유 플레이 Summon 실행기에 가드가 없음");
            if (!levelOk) problems.Add("B-18: 필요 제물 수 식(레벨 5~6=1 / 7+=2)이 다름");
            if (!reuseOk) problems.Add("B-18: 엑스트라 덱 몬스터 제외가 없거나 IsExtraDeckMonster 가 중복 정의됨");


            // B-46: 제물 여력 가드 예외 카드 (무제물 일반소환) — 헬퍼 1개 + OR 완화
            prof.FreePlayTributeGuardExcept = new List<int> { 100458017 };
            var srcEx = RuleCodeGen.Generate(prof);
            var b46Helper = srcEx.IndexOf("private static bool IsTributeGuardExempt(ClientCard c)", StringComparison.Ordinal) >= 0
                            && OverrideCount(srcEx, "private static bool IsTributeGuardExempt(") == 1;
            var b46Or = srcEx.IndexOf("(!NeedsTributeFodder(Bot, Card) || IsTributeGuardExempt(Card))", StringComparison.Ordinal) >= 0;
            var b46Code = srcEx.IndexOf("c.IsCode(100458017)", StringComparison.Ordinal) >= 0;
            prof.FreePlayTributeGuardExcept = new List<int>();
            var srcNoEx = RuleCodeGen.Generate(prof);
            var b46Off = srcNoEx.IndexOf("IsTributeGuardExempt", StringComparison.Ordinal) < 0;
            if (!b46Helper) problems.Add("B-46: 예외 목록이 있는데 IsTributeGuardExempt 헬퍼가 없음");
            if (!b46Or) problems.Add("B-46: 가드가 OR 로 완화되지 않음");
            if (!b46Code) problems.Add("B-46: 예외 카드 ID 가 헬퍼에 없음");
            if (!b46Off) problems.Add("B-46: 예외 목록이 비었는데 헬퍼가 생성됨");
            // 2) 옵션 OFF → 0회 (회귀)
            prof.FreePlayProtectExtra = false;
            var srcOff = RuleCodeGen.Generate(prof);
            var offOk = srcOff.IndexOf("NeedsTributeFodder", StringComparison.Ordinal) < 0;
            if (!offOk) problems.Add("B-18: 옵션 OFF 인데 제물 여력 가드가 생성됨");
            var diffLines = srcOn.Split('\n').Length - srcOff.Split('\n').Length;

            // 3) ① 행동으로 Summon 을 명시하면 자유 플레이 Summon 줄이 안 나가므로 가드도 붙지 않는다
            prof.FreePlayProtectExtra = true;
            prof.Actions.Add(new ActionRule { Priority = 1, Type = "Summon", Card = 100458018 });
            var srcAction = RuleCodeGen.Generate(prof);
            var actionOk = srcAction.IndexOf("NeedsTributeFodder", StringComparison.Ordinal) < 0
                           && srcAction.IndexOf("AddExecutor(ExecutorType.Summon, 100458018", StringComparison.Ordinal) >= 0;
            if (!actionOk) problems.Add("B-18: ① 행동 Summon 규칙까지 가드가 붙었거나 행동 규칙이 사라짐");

            B18Metrics = "helper=" + (helperOk ? "OK" : "NG") +
                         " once=" + (helperOnce ? "OK" : "NG") +
                         " guard=" + (guardOk ? "OK" : "NG") +
                         " level=" + (levelOk ? "OK" : "NG") +
                         " reuse=" + (reuseOk ? "OK" : "NG") +
                         " off=0/" + (offOk ? "OK" : "NG") +
                         " onOffLines=" + diffLines +
                         " actionSummon=" + (actionOk ? "OK" : "NG") +
                         " b46=" + (b46Helper && b46Or && b46Code && b46Off ? "OK" : "NG");
            return problems;
        }

        /// <summary>생성 소스에서 특정 문자열(오버라이드 서명)의 개수</summary>
        private static int OverrideCount(string src, string needle)
        {
            var n = 0;
            var i = src.IndexOf(needle, StringComparison.Ordinal);
            while (i >= 0)
            {
                n++;
                i = src.IndexOf(needle, i + needle.Length, StringComparison.Ordinal);
            }
            return n;
        }

        // ================= 카드 선택 =================

        private int? PickCard(int initial = 0)
        {
            if (!CardDatabase.Instance.IsOpen)
            {
                MessageBox.Show("카드 DB 가 열려 있지 않습니다.", "카드 선택");
                return null;
            }
            var dlg = new CardPickerWindow(initial) { Owner = this };
            return dlg.ShowDialog() == true ? dlg.SelectedCardId : null;
        }

        /// <summary>같은 카드/행동으로 조건만 다른 규칙을 복제 (조건 분기)</summary>
        private void OnBranchAction(object sender, RoutedEventArgs e)
        {
            if (GridActions.SelectedItem is not ActionRule src)
            {
                MessageBox.Show("행동 규칙을 먼저 선택하세요.", "분기 복제");
                return;
            }

            var copy = new ActionRule
            {
                Type = src.Type,
                Card = src.Card,
                Priority = src.Priority + 1,
                Note = string.IsNullOrWhiteSpace(src.Note) ? "분기" : src.Note + " (분기)"
            };
            foreach (var c in src.Conditions)
                copy.Conditions.Add(new Condition { Kind = c.Kind, Op = c.Op, Value = c.Value, Count = c.Count, Card = c.Card, Side = c.Side, Join = c.Join, Not = c.Not, MonsterOnly = c.MonsterOnly, RaceId = c.RaceId, ThemeCode = c.ThemeCode });

            _actions.Add(copy);
            GridActions.SelectedIndex = _actions.Count - 1;
            Status("분기 규칙 추가 — 조건을 수정하세요 (우선순위로 검사 순서 결정)");
        }

        private void OnPickActionCard(object sender, RoutedEventArgs e)
        {
            if (GridActions.SelectedItem is not ActionRule a) { MessageBox.Show("행동 규칙을 먼저 선택하세요."); return; }
            if (PickCard(a.Card) is int v) { a.Card = v; GridActions.Items.Refresh(); }
        }

        private void OnPickConditionCard(object sender, RoutedEventArgs e)
        {
            if (GridConds.SelectedItem is not Condition c) { MessageBox.Show("조건 행을 먼저 선택하세요."); return; }
            if (PickCard(c.Card) is int v) { c.Card = v; GridConds.Items.Refresh(); }
        }

        /// <summary>
        /// 창을 띄우지 않고 B-20(조건 2종 — 엑몹존 특정 카드 / 필드 레벨 N 몬스터 M장) UI·코드생성을 검사한다.
        /// 조건 종류 노출 → 프로필 복제에 조건 2개를 넣어 생성(헬퍼/식/별칭) → 조건 없음 회귀 → JSON 왕복.
        /// 프로필 객체를 복제해서 검사하므로 화면 상태는 바뀌지 않는다.
        /// </summary>
        public List<string> VerifyB20Ui()
        {
            var problems = new List<string>();

            // 1) 조건 종류 목록(①~⑤ 조건 콤보가 바인딩하는 정적 목록)에 2종이 있는지
            var emzKind = ConditionKinds.FirstOrDefault(k => k.Id == "fieldCardInEmz");
            var cntKind = ConditionKinds.FirstOrDefault(k => k.Id == "fieldLevelCount");
            var kindOk = emzKind != null && emzKind.Label == "필드(엑몹존)에 특정 카드"
                         && emzKind.NeedsCard && emzKind.NeedsSide && !emzKind.NeedsValue
                         && cntKind != null && cntKind.Label == "필드에 레벨 N 몬스터 M장 이상"
                         && cntKind.NeedsValue && cntKind.NeedsSide;
            if (!kindOk) problems.Add("B-20: 조건 종류 목록에 fieldCardInEmz / fieldLevelCount 가 없거나 플래그가 다름");

            // 2) ① 행동 조건으로 2종을 넣어 생성 → 헬퍼/식 확인
            var json = JsonSerializer.Serialize(CurrentProfile(), WindBotProject.JsonOpts);
            var prof = JsonSerializer.Deserialize<AiProfile>(json, WindBotProject.JsonOpts);
            if (prof == null) { problems.Add("B-20: 프로필 복제 실패"); return problems; }
            RuleMigration.Normalize(prof);
            prof.Actions.Add(new ActionRule
            {
                Priority = 1, Type = "SpSummon", Card = 100458023, SummonZone = "main", SummonPosition = "defense",
                Conditions =
                {
                    new Condition { Kind = "fieldCardInEmz", Card = 100458022, Side = "me", Join = "and" },
                    new Condition { Kind = "fieldLevelCount", Value = 7, Count = 2, Side = "me", Join = "and" }
                }
            });
            var src = RuleCodeGen.Generate(prof);

            var emzHelperOk = src.IndexOf("private static bool FieldHasCardInEmz(ClientField f, int code)", StringComparison.Ordinal) >= 0
                              && src.IndexOf("int start = f.MonsterZone.Length - 2;", StringComparison.Ordinal) >= 0;
            var cntHelperOk = src.IndexOf("private static int CountLevels(ClientField f, int level, bool onlyMonster)", StringComparison.Ordinal) >= 0;
            var emzOnce = OverrideCount(src, "FieldHasCardInEmz(ClientField ") == 1;
            var cntOnce = OverrideCount(src, "CountLevels(ClientField ") == 1;
            var emzCallOk = src.IndexOf("FieldHasCardInEmz(Bot, 100458022)", StringComparison.Ordinal) >= 0;
            var cntCallOk = src.IndexOf("CountLevels(Bot, 7, true) >= 2", StringComparison.Ordinal) >= 0;
            var monoOk = src.IndexOf("(c.Data.Type & 0x1) == 0", StringComparison.Ordinal) >= 0;
            if (!emzHelperOk) problems.Add("B-20: FieldHasCardInEmz 헬퍼(EMZ = length-2)가 생성되지 않음");
            if (!cntHelperOk) problems.Add("B-20: CountLevels 헬퍼가 생성되지 않음");
            if (!emzOnce || !cntOnce) problems.Add("B-20: 헬퍼가 중복 정의됨 (CS0111 위험)");
            if (!emzCallOk) problems.Add("B-20: fieldCardInEmz 조건식이 다름");
            if (!cntCallOk) problems.Add("B-20: fieldLevelCount 조건식이 다름");
            if (!monoOk) problems.Add("B-20: CountLevels 몬스터 판정(Data.Type & 0x1)이 없음");

            // 3) Count 0 → 1장으로 취급 (하위 호환)
            prof.Actions[prof.Actions.Count - 1].Conditions[1].Count = 0;
            var srcZero = RuleCodeGen.Generate(prof);
            var zeroOk = srcZero.IndexOf("CountLevels(Bot, 7, true) >= 1", StringComparison.Ordinal) >= 0;
            if (!zeroOk) problems.Add("B-20: Count 0 일 때 1장으로 보정되지 않음");

            // 4) 회귀: 조건이 없으면 헬퍼 0회 (라이브 프로필에 조건이 있어도 오탐하지 않도록 빈 프로필로 검사)
            prof.Actions.RemoveAt(prof.Actions.Count - 1);
            var srcOff = RuleCodeGen.Generate(new AiProfile());
            var offOk = srcOff.IndexOf("FieldHasCardInEmz", StringComparison.Ordinal) < 0
                        && srcOff.IndexOf("CountLevels", StringComparison.Ordinal) < 0;
            if (!offOk) problems.Add("B-20: 조건이 없는데 EMZ/레벨 카운트 코드가 생성됨");

            // 5) JSON 왕복: count 가 유지되고, 키가 없으면 0
            var rt = JsonSerializer.Deserialize<AiProfile>(JsonSerializer.Serialize(prof, WindBotProject.JsonOpts), WindBotProject.JsonOpts);
            var rtCond = new Condition { Kind = "fieldLevelCount", Value = 7, Count = 2 };
            var rtCond2 = JsonSerializer.Deserialize<Condition>(
                JsonSerializer.Serialize(rtCond, WindBotProject.JsonOpts), WindBotProject.JsonOpts);
            var legacyCond = JsonSerializer.Deserialize<Condition>("{\"kind\":\"fieldLevelCount\",\"value\":7}", WindBotProject.JsonOpts);
            var jsonOk = rt != null && rtCond2 != null && rtCond2.Count == 2
                         && legacyCond != null && legacyCond.Count == 0;
            if (!jsonOk) problems.Add("B-20: JSON 왕복(count 유지 / 키 없음=0) 실패");

            B20Metrics = "kind=" + (kindOk ? "OK" : "NG") +
                         " emz=" + (emzHelperOk ? "OK" : "NG") +
                         " cnt=" + (cntHelperOk ? "OK" : "NG") +
                         " once=" + ((emzOnce && cntOnce) ? "OK" : "NG") +
                         " emzCall=" + (emzCallOk ? "OK" : "NG") +
                         " cntCall=" + (cntCallOk ? "OK" : "NG") +
                         " monster=" + (monoOk ? "OK" : "NG") +
                         " zero=" + (zeroOk ? "OK" : "NG") +
                         " off=" + (offOk ? "OK" : "NG") +
                         " json=" + (jsonOk ? "OK" : "NG");
            return problems;
        }

        /// <summary>
        /// 창을 띄우지 않고 B-21(복합 조건 "필드에 테마·종족 엑시즈 몬스터 있음" + SelectOption 디버그 로그)을 검사한다.
        /// 조건 종류 노출 → 프로필 복제로 생성(헬퍼/식/0=무관) → 조건 없음 회귀 → debugEffectLog ON/OFF 로그 → JSON 왕복.
        /// 프로필 객체를 복제해서 검사하므로 화면 상태는 바뀌지 않는다.
        /// </summary>
        public List<string> VerifyB21Ui()
        {
            var problems = new List<string>();

            // 1) 조건 종류 목록에 fieldHasThemeRaceXyz 가 있는지 (+ 테마·종족 플래그)
            var kind = ConditionKinds.FirstOrDefault(k => k.Id == "fieldHasThemeRaceXyz");
            var kindOk = kind != null && kind.Label == "필드에 테마·종족 엑시즈 몬스터 있음"
                         && kind.NeedsTheme && kind.NeedsRace && kind.NeedsSide && !kind.NeedsValue && !kind.NeedsCard;
            if (!kindOk) problems.Add("B-21: 조건 종류 목록에 fieldHasThemeRaceXyz 가 없거나 플래그(테마/종족/대상)가 다름");

            // 2) ① 행동 조건으로 생성 → 헬퍼 1회 + 식 + HasSetcode
            var json = JsonSerializer.Serialize(CurrentProfile(), WindBotProject.JsonOpts);
            var prof = JsonSerializer.Deserialize<AiProfile>(json, WindBotProject.JsonOpts);
            if (prof == null) { problems.Add("B-21: 프로필 복제 실패"); return problems; }
            RuleMigration.Normalize(prof);
            prof.Choices.Clear();
            prof.DebugEffectLog = false;
            prof.Actions.Add(new ActionRule
            {
                Priority = 1, Type = "SpSummon", Card = 100458024, SummonZone = "main", SummonPosition = "defense",
                Conditions =
                {
                    new Condition { Kind = "fieldHasThemeRaceXyz", Side = "me", Join = "and", ThemeCode = 484, RaceId = 0x2 }
                }
            });
            var src = RuleCodeGen.Generate(prof);

            var helperOk = src.IndexOf("private static bool FieldHasThemeRaceXyz(ClientField f, int theme, ulong race)", StringComparison.Ordinal) >= 0
                           && src.IndexOf("if ((c.Type & 0x800000) == 0) continue;", StringComparison.Ordinal) >= 0
                           // R17: iceygo ClientCard.Race(int) 양타깃 호환 캐스팅 (CS0019 수정)
                           && src.IndexOf("if (race != 0 && (((ulong)(uint)c.Race) & race) == 0) continue;", StringComparison.Ordinal) >= 0
                           && src.IndexOf("if (theme != 0 && !HasSetcode(c, theme)) continue;", StringComparison.Ordinal) >= 0;
            var onceOk = OverrideCount(src, "FieldHasThemeRaceXyz(ClientField ") == 1;
            var callOk = src.IndexOf("FieldHasThemeRaceXyz(Bot, 484, 2)", StringComparison.Ordinal) >= 0;
            var setcodeOk = OverrideCount(src, "HasSetcode(ClientCard c, int code)") == 1;
            if (!helperOk) problems.Add("B-21: FieldHasThemeRaceXyz 헬퍼(엑시즈/종족/테마 + 0=무관)가 생성되지 않음");
            if (!onceOk) problems.Add("B-21: 헬퍼가 중복 정의됨 (CS0111 위험)");
            if (!callOk) problems.Add("B-21: 조건식이 FieldHasThemeRaceXyz(Bot, 484, 2) 가 아님");
            if (!setcodeOk) problems.Add("B-21: HasSetcode 헬퍼가 없거나 중복 정의됨");

            // 3) theme=0 / race=0 → 해당 검사 생략 (0 이 무관값으로 전달된다)
            prof.Actions[prof.Actions.Count - 1].Conditions[0].ThemeCode = 0;
            var srcNoTheme = RuleCodeGen.Generate(prof);
            prof.Actions[prof.Actions.Count - 1].Conditions[0].ThemeCode = 484;
            prof.Actions[prof.Actions.Count - 1].Conditions[0].RaceId = 0;
            var srcNoRace = RuleCodeGen.Generate(prof);
            var zeroOk = srcNoTheme.IndexOf("FieldHasThemeRaceXyz(Bot, 0, 2)", StringComparison.Ordinal) >= 0
                         && srcNoRace.IndexOf("FieldHasThemeRaceXyz(Bot, 484, 0)", StringComparison.Ordinal) >= 0;
            if (!zeroOk) problems.Add("B-21: theme=0 / race=0 이 무관값(0)으로 전달되지 않음");

            // 4) 회귀: 조건이 없으면 헬퍼 0회
            prof.Actions.RemoveAt(prof.Actions.Count - 1);
            var srcOff = RuleCodeGen.Generate(prof);
            var offOk = srcOff.IndexOf("FieldHasThemeRaceXyz", StringComparison.Ordinal) < 0;
            if (!offOk) problems.Add("B-21: 조건이 없는데 FieldHasThemeRaceXyz 코드가 생성됨");

            // 5) SelectOption 디버그 로그: ON 이면 idx + 1회 로그, OFF 면 로그 0줄 (기존 생성 코드 유지)
            prof.DebugEffectLog = true;
            prof.Choices.Add(new ChoiceRule { Priority = 1, On = "SelectOption", OptionIndex = 1 });
            var srcLog = RuleCodeGen.Generate(prof);
            var logOk = srcLog.IndexOf("int idx = -1;", StringComparison.Ordinal) >= 0
                        && srcLog.IndexOf("LogLine(\"[AI-EDITOR] option card=\"", StringComparison.Ordinal) >= 0   // B-27: 콘솔+파일
                        && srcLog.IndexOf("return idx;", StringComparison.Ordinal) >= 0
                        && OverrideCount(srcLog, "public override int OnSelectOption(IList<long> options)") == 1;
            prof.DebugEffectLog = false;
            var srcNoLog = RuleCodeGen.Generate(prof);
            var noLogOk = srcNoLog.IndexOf("[AI-EDITOR] option card=", StringComparison.Ordinal) < 0
                          && srcNoLog.IndexOf("int idx = -1;", StringComparison.Ordinal) < 0
                          && srcNoLog.IndexOf("return Math.Min(1, options.Count - 1);", StringComparison.Ordinal) >= 0;
            if (!logOk) problems.Add("B-21: debugEffectLog ON 인데 OnSelectOption 선택 로그(idx/1회)가 생성되지 않음");
            if (!noLogOk) problems.Add("B-21: debugEffectLog OFF 인데 옵션 로그가 생성되거나 기존 생성 코드가 달라짐");

            // 6) 규칙이 없어 base 로 위임하는 경우도 1회 기록 (debugEffectLog ON + 선택 규칙 0개)
            // 2026-12-22 (P0-3): 현재 코드젠은 base 결과를 int b 로 받아 허용 범위(0 이상)로 보정한다.
            prof.Choices.Clear();
            prof.DebugEffectLog = true;
            var srcBaseLog = RuleCodeGen.Generate(prof);
            var baseLogOk = srcBaseLog.IndexOf("public override int OnSelectOption(IList<long> options)", StringComparison.Ordinal) >= 0
                            && srcBaseLog.IndexOf("int b = base.OnSelectOption(options);", StringComparison.Ordinal) >= 0
                            && srcBaseLog.IndexOf("[AI-EDITOR] option card=", StringComparison.Ordinal) >= 0;
            if (!baseLogOk) problems.Add("B-21: 선택 규칙이 없을 때 base 위임 경로가 로그되지 않음");

            // 7) JSON 왕복: themeCode / raceId 유지
            var rtCond = new Condition { Kind = "fieldHasThemeRaceXyz", Side = "me", ThemeCode = 484, RaceId = 2 };
            var rt = JsonSerializer.Deserialize<Condition>(
                JsonSerializer.Serialize(rtCond, WindBotProject.JsonOpts), WindBotProject.JsonOpts);
            var jsonOk = rt != null && rt.Kind == "fieldHasThemeRaceXyz" && rt.ThemeCode == 484 && rt.RaceId == 2
                         && ConditionKind.Find("fieldHasThemeRaceXyz").NeedsRace;
            if (!jsonOk) problems.Add("B-21: JSON 왕복(themeCode/raceId) 실패");

            B21Metrics = "kind=" + (kindOk ? "OK" : "NG") +
                         " helper=" + (helperOk ? "OK" : "NG") +
                         " once=" + (onceOk ? "OK" : "NG") +
                         " call=" + (callOk ? "OK" : "NG") +
                         " setcode=" + (setcodeOk ? "OK" : "NG") +
                         " zero=" + (zeroOk ? "OK" : "NG") +
                         " off=" + (offOk ? "OK" : "NG") +
                         " log=" + (logOk ? "OK" : "NG") +
                         " nolog=" + (noLogOk ? "OK" : "NG") +
                         " baselog=" + (baseLogOk ? "OK" : "NG") +
                         " json=" + (jsonOk ? "OK" : "NG");
            return problems;
        }

        /// <summary>B-24 자기검사 숫자 보고용</summary>
        public string B24Metrics { get; private set; } = "";

        /// <summary>
        /// 창을 띄우지 않고 B-24(프리릴리즈 → 정규 카드 ID 변환)를 검사한다.
        /// (1) 버튼·경고 텍스트·카드 상세 배지 배선 (2) 리플렉션 화이트리스트 변환 — 카드 ID 필드만 바뀌고
        /// Priority/Value/Count/ThemeCode/RaceId/ChainLimit/EffectDesc/OptionDesc 등 비-ID 필드는 그대로
        /// (3) 덱 변환 — 섹션/개행 보존 (4) 카탈로그가 준비됐으면 실제 cdb 쌍(101104012→92586237 등) 확인.
        /// 스텁 매핑을 쓰므로 카탈로그가 아직 없어도 (2)(3) 은 항상 검사된다. 화면·파일은 바뀌지 않는다.
        /// </summary>
        public List<string> VerifyB24Ui()
        {
            var problems = new List<string>();

            // 1) 컨트롤 배선
            var btnOk = BtnPreReleaseConvert != null
                        && Convert.ToString(BtnPreReleaseConvert.Content) == "프리릴리즈 변환";
            var warnOk = TxtPreReleaseWarn != null;
            if (!btnOk) problems.Add("B-24: [프리릴리즈 변환] 버튼이 없거나 문구가 다름");
            if (!warnOk) problems.Add("B-24: 프리릴리즈 경고 텍스트(TxtPreReleaseWarn)가 없음");
            UpdatePreReleaseWarning();
            var warnText = TxtPreReleaseWarn == null ? "" : TxtPreReleaseWarn.Text;

            var badgeText = "";
            var catalog = PreReleaseCatalog.Instance;
            try
            {
                // 카탈로그가 준비됐으면 실제 카드로 배지 문구까지 확인한다 (읽기 전용 조회)
                if (catalog.IsReady)
                {
                    CardPanel.ShowCard(92517928);          // 정규 카드
                    var regBadge = CardPanel.ReleaseBadgeText;
                    CardPanel.ShowCard(101104012);         // 프리릴리즈 → 정규 쌍
                    var preBadge = CardPanel.ReleaseBadgeText;
                    badgeText = regBadge + " / " + preBadge;
                }
                else
                {
                    CardPanel.ShowCard(0);                 // 카드 DB 조회 없이 배지 경로만 확인
                    badgeText = CardPanel.ReleaseBadgeText;
                }
            }
            catch { }
            var badgeOk = badgeText.Length > 0 &&
                          (!catalog.IsReady
                              || (badgeText.StartsWith("정규 / 프리릴리즈 → 정규 92586237", StringComparison.Ordinal)));
            if (!badgeOk) problems.Add("B-24: 카드 상세 배지(LblRelease) 문구가 다름: " + badgeText);

            // 2) 리플렉션 변환 — 스텁 매핑(101104012 → 92586237)으로 카드 ID 필드만 바뀌는지
            const int pre = 101104012;
            const int rel = 92586237;
            Func<int, int> stub = id => id == pre ? rel : 0;

            var prof = new AiProfile { Engine = "PreProbe" };
            var actCond = new Condition { Kind = "hasInHand", Card = pre, Value = pre, Count = pre, ThemeCode = pre, RaceId = pre, Side = "me" };
            var act = new ActionRule { Priority = pre, Type = "Summon", Card = pre };
            act.Conditions.Add(actCond);
            prof.Actions.Add(act);

            var choice = new ChoiceRule
            {
                Priority = pre, WhenMax = pre, WhenCard = pre, Card = pre,
                OptionDesc = pre, ExcludeCards = new List<int> { pre },
            };
            prof.Choices.Add(choice);

            prof.Forbids.Add(new ForbidRule { Priority = pre, ChainLimit = pre, Card = pre, EffectDesc = pre });
            prof.Triggers.Add(new FinishTrigger { Card = pre, Priority = pre, Group = pre });
            prof.OppTriggers.Add(new OppTrigger { Card = pre, ResponseCard = pre, Priority = pre });

            var set = new RouteSet { Name = "프로브", IsDefault = true };
            set.Conditions.Add(new Condition { Kind = "hasInHand", Card = pre });
            var step = new RouteStep { Order = pre, Card = pre };
            var opt = new RouteOption { Rank = pre, Card = pre };
            opt.Conditions.Add(new Condition { Kind = "fieldCardInEmz", Card = pre, Value = pre, Count = pre });
            step.Options.Add(opt);
            set.Steps.Add(step);
            prof.Routes.Add(set);

            prof.FreePlaySetSpellExclude.Add(pre);
            prof.AvoidColumnCard = pre;

            var deck = "#created by probe\r\n#main\r\n101104012\r\n101104012\r\n\r\n#extra\r\n92517928\r\n\r\n!side\r\n101104012\r\n";
            var plan = PreReleaseConverter.Build(prof, deck, stub);

            // 규칙에서 바뀌는 자리: 행동 1 + 행동조건 1 + 선택 3(WhenCard/Card/ExcludeCards) + 금지 1 +
            // 트리거 1 + 상대트리거 2 + 루트조건 1 + 단계(구형 Card) 1 + 순위 1 + 순위조건 1 + 세트제외 1 + 열회피 1 = 15
            var ruleOk = plan.RuleChangeCount == 15;
            if (!ruleOk) problems.Add("B-24: 규칙 변환 자리 수가 15가 아님(" + plan.RuleChangeCount + ") — 화이트리스트 확인");

            var deckOk = plan.DeckChangeCount == 3
                         && plan.NewDeckText != null
                         && OverrideCount(plan.NewDeckText!, rel.ToString()) == 3
                         && plan.NewDeckText!.Contains("#extra\r\n92517928", StringComparison.Ordinal)
                         && plan.NewDeckText!.Contains("!side\r\n92586237", StringComparison.Ordinal);
            if (!deckOk) problems.Add("B-24: 덱 변환이 3장/섹션 보존 조건을 만족하지 않음");

            var applied = PreReleaseConverter.Apply(prof, stub);

            // 카드 ID 필드: 변환됨
            var idsOk =
                prof.Actions[0].Card == rel && prof.Actions[0].Conditions[0].Card == rel &&
                prof.Choices[0].WhenCard == rel && prof.Choices[0].Card == rel &&
                prof.Choices[0].ExcludeCards[0] == rel &&
                prof.Forbids[0].Card == rel && prof.Triggers[0].Card == rel &&
                prof.OppTriggers[0].Card == rel && prof.OppTriggers[0].ResponseCard == rel &&
                set.Conditions[0].Card == rel && step.Card == rel && opt.Card == rel &&
                opt.Conditions[0].Card == rel &&
                prof.FreePlaySetSpellExclude[0] == rel && prof.AvoidColumnCard == rel;

            // 비-ID 필드: 절대 변환되면 안 됨
            var nonIdOk =
                prof.Actions[0].Priority == pre && actCond.Value == pre && actCond.Count == pre &&
                actCond.ThemeCode == pre && actCond.RaceId == pre &&
                prof.Choices[0].Priority == pre && prof.Choices[0].WhenMax == pre &&
                prof.Choices[0].OptionDesc == pre &&
                prof.Forbids[0].ChainLimit == pre && prof.Forbids[0].EffectDesc == pre &&
                prof.Triggers[0].Priority == pre && prof.Triggers[0].Group == pre &&
                step.Order == pre && opt.Rank == pre &&
                opt.Conditions[0].Value == pre && opt.Conditions[0].Count == pre;

            if (!idsOk) problems.Add("B-24: 카드 ID 필드가 변환되지 않음(화이트리스트 누락)");
            if (!nonIdOk) problems.Add("B-24: 비-ID 필드(Priority/Value/Count/ThemeCode/RaceId/ChainLimit/EffectDesc/OptionDesc)가 변환됨");
            if (applied != 15) problems.Add("B-24: Apply 변환 수가 15가 아님(" + applied + ")");

            // 3) 변환 결과가 JSON 왕복·코드생성을 통과하는지 (파일에 쓰기 전 단계)
            var jsonOk = false;
            try
            {
                var round = JsonSerializer.Deserialize<AiProfile>(
                    JsonSerializer.Serialize(prof, WindBotProject.JsonOpts), WindBotProject.JsonOpts);
                jsonOk = round != null && round.Actions[0].Card == rel && round.Actions[0].Priority == pre
                         && round.Choices[0].WhenCard == rel && round.Choices[0].OptionDesc == pre
                         && round.Routes[0].Steps[0].Options[0].Card == rel;
            }
            catch { }
            if (!jsonOk) problems.Add("B-24: 변환 결과 JSON 왕복 실패(카드/비-ID 필드)");

            var genOk = false;
            try
            {
                var src = RuleCodeGen.Generate(prof);
                genOk = src.Length > 0 && src.IndexOf(rel.ToString(), StringComparison.Ordinal) >= 0
                        && src.IndexOf(pre.ToString(), StringComparison.Ordinal) >= 0;   // Priority 는 그대로 남는다
            }
            catch { }
            if (!genOk) problems.Add("B-24: 변환 결과로 코드생성이 실패하거나 ID 가 반영되지 않음");

            // 4) 미리보기 창(XAML) 생성 — 표시하지 않고 레이아웃만 (템플릿/리소스 오류 조기 발견)
            var previewOk = false;
            try
            {
                var w = new PreReleasePreviewWindow(plan);
                if (w.Content is FrameworkElement fe)
                {
                    fe.Measure(new Size(940, 600));
                    fe.Arrange(new Rect(0, 0, 940, 600));
                    fe.UpdateLayout();
                }
                previewOk = w.GridChangeCount >= plan.Changes.Count;
                w.Close();
            }
            catch (Exception ex) { problems.Add("B-24: 미리보기 창 생성 실패: " + ex.Message); }

            // 5) 실제 cdb 쌍 (카탈로그가 준비된 경우에만)
            var live = "skip";            if (catalog.IsReady)
            {
                var liveOk = catalog.Badge(101104012).StartsWith("프리릴리즈 → 정규 " + rel, StringComparison.Ordinal)
                             && catalog.IsPreRelease(101104012)
                             && catalog.OfficialId(101104012) == rel
                             && catalog.OfficialId(100273006) == 5130393
                             && catalog.Badge(92517928) == "정규"
                             && !catalog.IsPreRelease(92517928);
                live = liveOk ? "OK" : "NG";
                if (!liveOk)
                    problems.Add("B-24: 실제 cdb 매핑이 다름 (101104012→92586237 / 100273006→5130393 / 92517928=정규)");
            }

            B24Metrics = "btn=" + (btnOk ? "OK" : "NG") +
                         " warn=" + (warnOk ? "OK" : "NG") +
                         " badge=" + (badgeOk ? "OK" : "NG") +
                         " rule=" + (ruleOk ? "OK" : "NG") +
                         " deck=" + (deckOk ? "OK" : "NG") +
                         " ids=" + (idsOk ? "OK" : "NG") +
                         " nonId=" + (nonIdOk ? "OK" : "NG") +
                         " json=" + (jsonOk ? "OK" : "NG") +
                         " gen=" + (genOk ? "OK" : "NG") +
                         " preview=" + (previewOk ? "OK" : "NG") +
                         " applied=" + applied +
                         " live=" + live +
                         " catalog=" + (catalog.IsReady ? catalog.ConvertibleCount + "쌍" : "(미준비)") +
                         " badgeText=\"" + badgeText + "\"" +
                         " text=\"" + warnText + "\"";
            return problems;
        }

        private void OnPickChoiceCard(object sender, RoutedEventArgs e)
        {
            if (GridChoices.SelectedItem is not ChoiceRule c) { MessageBox.Show("선택 규칙 행을 먼저 선택하세요."); return; }
            if (PickCard(c.WhenCard) is int v) { c.WhenCard = v; GridChoices.Items.Refresh(); }
        }

        private void OnApplyCardFromDb(int id)
        {
            if (GridActions.SelectedItem is ActionRule a) { a.Card = id; GridActions.Items.Refresh(); Status($"행동 규칙 카드 = {id}"); return; }
            if (GridConds.SelectedItem is Condition c) { c.Card = id; GridConds.Items.Refresh(); Status($"조건 카드 = {id}"); return; }
            if (GridForbids.SelectedItem is ForbidRule f) { f.Card = id; GridForbids.Items.Refresh(); Status($"금지 규칙 카드 = {id}"); return; }
            if (GridChoices.SelectedItem is ChoiceRule ch) { ch.WhenCard = id; GridChoices.Items.Refresh(); Status($"선택 규칙 발동카드 = {id}"); return; }
            if (GridTriggers.SelectedItem is FinishTrigger tg) { tg.Card = id; GridTriggers.Items.Refresh(); Status($"트리거 카드 = {id}"); return; }
            if (GridOpps.SelectedItem is OppTrigger og) { og.Card = id; GridOpps.Items.Refresh(); Status($"상대 트리거 카드 = {id}"); return; }
            if (_selectedRouteOption is RouteOption ro) { ro.Card = id; Status($"루트 순위 카드 = {id}"); return; }
            MessageBox.Show("먼저 규칙 행을 하나 선택하세요.", "카드 채우기");
        }

        private void OnSyncEngineToDeck(object sender, RoutedEventArgs e)
        {
            if (ListDecks.SelectedItem is string file)
                TxtEngineName.Text = StripDeckName(file);
        }

        // ================= 덱 =================

        private static string StripDeckName(string file)
        {
            var n = file.EndsWith(".ydk", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
            if (n.StartsWith("AI_", StringComparison.OrdinalIgnoreCase)) n = n[3..];
            return n;
        }

        private void LoadDecks()
        {
            if (_project == null) return;
            var selected = ListDecks.SelectedItem as string;
            _allDecks = _project.ListDecks();
            ApplyDeckFilter();
            if (selected != null && _allDecks.Contains(selected)) ListDecks.SelectedItem = selected;
            Status($"덱 {_allDecks.Length}개");
        }

        private void ApplyDeckFilter()
        {
            var keyword = (TxtDeckFilter.Text ?? "").Trim();
            PhDeckFilter.Visibility = keyword.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

            var view = keyword.Length == 0
                ? _allDecks
                : _allDecks.Where(d => StripDeckName(d).IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0).ToArray();

            ListDecks.ItemsSource = view;
            LblDeckList.Text = keyword.Length == 0
                ? $"덱 목록 ({_allDecks.Length})"
                : $"덱 목록 — '{keyword}' {view.Length}건";
        }

        private void OnDeckFilterChanged(object sender, TextChangedEventArgs e) => ApplyDeckFilter();

        private void OnRefreshDecks(object sender, RoutedEventArgs e) => LoadDecks();

        private void OnDeckSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_project == null || ListDecks.SelectedItem is not string file) return;
            if (_deckChangeBusy) return;

            // P0-2: 미저장 규칙 편집이 있으면 덱 전환 전에 저장/버리기/취소를 묻는다.
            if (!ConfirmUnsavedBeforeSwitch("다른 덱으로 전환"))
            {
                _deckChangeBusy = true;
                try { ListDecks.SelectedItem = _lastDeckFile; }
                finally { _deckChangeBusy = false; }
                return;
            }

            _deckChangeBusy = true;
            _skipDirtyPromptOnce = true;
            try
            {
                _lastDeckFile = file;
                var name = file.EndsWith(".ydk", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
                TxtDeck.Text = _project.ReadDeck(name);
                var (m, x, s) = WindBotProject.CountDeck(TxtDeck.Text);
                TxtDeckInfo.Text = $"{file} — 메인 {m} / 엑스트라 {x} / 사이드 {s}";
                UpdateEmptyHints();

                var engine = StripDeckName(file);
                TxtEngineName.Text = engine;
                TryLoadProfile(engine);
                UpdatePreReleaseWarning();      // B-24
            }
            catch (Exception ex) { Status("덱 읽기 실패: " + ex.Message); }
            finally
            {
                _skipDirtyPromptOnce = false;
                _deckChangeBusy = false;
            }
        }

        private void OnDeckTextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshDeckCards();
            UpdateEmptyHints();     // 2026-11-07: 덱 미선택 안내 / 검색 워터마크
        }

        /// <summary>
        /// 2026-11-07: 빈 상태 안내 — 덱 텍스트가 비면 중앙 안내를, 검색어가 비면 검색 워터마크를 보여준다.
        /// (데스크톱 앱은 빈 화면이 "고장"처럼 보여서, 무엇을 하면 되는지 화면 안에 적어 둔다)
        /// </summary>
        private void UpdateEmptyHints()
        {
            if (PnlDeckEmpty != null)
                PnlDeckEmpty.Visibility = string.IsNullOrWhiteSpace(TxtDeck?.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (TxtDeckCardFilterHint != null)
                TxtDeckCardFilterHint.Visibility = string.IsNullOrEmpty(TxtDeckCardFilter?.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (TxtBotFilterHint != null)
                TxtBotFilterHint.Visibility = string.IsNullOrEmpty(TxtBotFilter?.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (TxtSettingsSearchHint != null)
                TxtSettingsSearchHint.Visibility = string.IsNullOrEmpty(TxtSettingsSearch?.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- 봇 목록 검색 (2026-11-07) ----

        private void OnBotFilterChanged(object sender, TextChangedEventArgs e)
        {
            UpdateEmptyHints();
            ApplyBotFilter();
        }

        private void ApplyBotFilter()
        {
            if (GridBots == null || _bots == null) return;
            var kw = (TxtBotFilter?.Text ?? "").Trim();
            var view = System.Windows.Data.CollectionViewSource.GetDefaultView(_bots);
            if (kw.Length == 0)
            {
                view.Filter = null;
            }
            else
            {
                view.Filter = o =>
                {
                    if (o is not BotEntry b) return false;
                    return (b.Name ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                        || (b.Deck ?? "").IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                        || b.Difficulty.ToString().Contains(kw);
                };
            }
            view.Refresh();
            if (LblBotCount != null)
            {
                var shown = 0;
                foreach (var _ in view) shown++;
                LblBotCount.Text = kw.Length == 0 ? (_bots.Count + "개") : (shown + " / " + _bots.Count + "개");
            }
        }

        private void OnSaveDeck(object sender, RoutedEventArgs e)
        {
            if (_project == null || ListDecks.SelectedItem is not string file)
            {
                MessageBox.Show("덱을 먼저 선택하세요.", "덱 저장");
                return;
            }
            try
            {
                var name = file.EndsWith(".ydk", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
                _project.WriteDeck(name, TxtDeck.Text);
                var (m, x, s) = WindBotProject.CountDeck(TxtDeck.Text);
                TxtDeckInfo.Text = $"{file} — 메인 {m} / 엑스트라 {x} / 사이드 {s}  (저장 {DateTime.Now:HH:mm:ss})";
                Status("덱 저장: " + file + "  (WindBot 재시작 필요)");
            }
            catch (Exception ex) { MessageBox.Show("덱 저장 실패: " + ex.Message, "오류"); }
        }

        private void OnNewDeck(object sender, RoutedEventArgs e)
        {
            if (_project == null) return;
            var name = (TxtNewDeck.Text ?? "").Trim();
            if (name.Length == 0) { MessageBox.Show("덱 이름을 입력하세요."); return; }
            var path = _project.DeckPath(name);
            if (File.Exists(path)) { MessageBox.Show("이미 존재합니다: " + Path.GetFileName(path)); return; }

            _project.WriteDeck(name, "#created by WindBot AI Editor\n#main\n\n#extra\n\n!side\n");
            LoadDecks();
            ListDecks.SelectedItem = Path.GetFileName(path);
            TxtEngineName.Text = StripDeckName(Path.GetFileName(path));
            TxtNewDeck.Text = "";
            Status("새 덱 생성: " + Path.GetFileName(path));
        }

        private void OnImportDeck(object sender, RoutedEventArgs e)
        {
            if (_project == null) return;
            var dlg = new OpenFileDialog
            {
                Title = "가져올 .ydk 파일 선택",
                Filter = "Yu-Gi-Oh 덱 (*.ydk)|*.ydk|모든 파일 (*.*)|*.*"
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                var dest = _project.DeckPath(Path.GetFileNameWithoutExtension(dlg.FileName));
                if (File.Exists(dest))
                {
                    if (MessageBox.Show("같은 이름의 덱이 있습니다. 덮어쓸까요?" + Environment.NewLine + Path.GetFileName(dest),
                            "가져오기", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                }
                Directory.CreateDirectory(_project.DecksDir);
                File.Copy(dlg.FileName, dest, true);
                LoadDecks();
                ListDecks.SelectedItem = Path.GetFileName(dest);
                TxtEngineName.Text = StripDeckName(Path.GetFileName(dest));
                Status("덱 가져옴: " + Path.GetFileName(dest));
            }
            catch (Exception ex) { MessageBox.Show("가져오기 실패: " + ex.Message, "오류"); }
        }

        private void OnDeleteDeck(object sender, RoutedEventArgs e)
        {
            if (_project == null || ListDecks.SelectedItem is not string file) return;
            if (MessageBox.Show("삭제할까요?" + Environment.NewLine + file, "확인", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            try
            {
                File.Delete(Path.Combine(_project.DecksDir, file));
                TxtDeck.Text = "";
                LoadDecks();
            }
            catch (Exception ex) { MessageBox.Show("삭제 실패: " + ex.Message); }
        }

        private void OnAddCardToDeck(object sender, RoutedEventArgs e)
        {
            if (_project == null || ListDecks.SelectedItem is not string file) return;
            var id = PickCard();
            if (id is not int cardId) return;

            var lines = (TxtDeck.Text ?? "").Replace("\r\n", "\n").Split('\n').ToList();
            int insertAt = lines.FindIndex(l => l.Trim().StartsWith("#extra", StringComparison.OrdinalIgnoreCase));
            if (insertAt < 0) insertAt = lines.FindIndex(l => WindBotProject.SectionOf(l) == "side");
            if (insertAt < 0) insertAt = lines.Count;

            lines.Insert(insertAt, cardId.ToString());
            TxtDeck.Text = string.Join("\r\n", lines);

            var name = file.EndsWith(".ydk", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
            _project.WriteDeck(name, TxtDeck.Text);
            var (m, x, s) = WindBotProject.CountDeck(TxtDeck.Text);
            TxtDeckInfo.Text = $"{file} — 메인 {m} / 엑스트라 {x} / 사이드 {s}  (추가됨)";
            Status($"덱에 카드 추가: {cardId} ({CardDatabase.Instance.NameOf(cardId)})");
        }

        private void OnConvertNamesToIds(object sender, RoutedEventArgs e)
        {
            if (!CardDatabase.Instance.IsOpen) { MessageBox.Show("카드 DB 가 없습니다."); return; }
            var lines = (TxtDeck.Text ?? "").Replace("\r\n", "\n").Split('\n');
            int converted = 0, failed = 0;
            var sb = new StringBuilder();
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || int.TryParse(line, out _))
                {
                    sb.AppendLine(raw);
                    continue;
                }
                var id = CardDatabase.Instance.FindIdByName(line);
                if (id > 0) { sb.AppendLine(id.ToString()); converted++; }
                else { sb.AppendLine(raw); failed++; }
            }
            TxtDeck.Text = sb.ToString();
            MessageBox.Show($"이름→ID 변환: {converted}건 성공, {failed}건 실패", "변환");
        }

        // ---- 덱 내 카드 검색 ----

        private List<DeckCardItem> _deckCardItems = new();

        private void OnDeckCardFilterChanged(object sender, TextChangedEventArgs e)
        {
            RefreshDeckCards();
            UpdateEmptyHints();
        }

        private void RefreshDeckCards()
        {
            if (ListDeckCards == null) return;
            _deckCardItems = ParseDeckCards(TxtDeck.Text ?? "");
            var kw = (TxtDeckCardFilter.Text ?? "").Trim();
            var view = kw.Length == 0
                ? _deckCardItems
                : _deckCardItems.Where(i => i.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                                            || i.Id.ToString().Contains(kw)).ToList();
            ListDeckCards.ItemsSource = view;
            if (LblDeckCardCount != null)
                LblDeckCardCount.Text = $"고유 {_deckCardItems.Count}종" + (kw.Length > 0 ? $" · 검색 {view.Count}건" : "");
        }

        private static List<DeckCardItem> ParseDeckCards(string text)
        {
            var map = new Dictionary<string, DeckCardItem>();
            var section = "main";
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                var sec = WindBotProject.SectionOf(line);
                if (sec != null) { section = sec; continue; }
                if (WindBotProject.IsCommentOrMarker(line)) continue;
                if (!int.TryParse(line, out var id)) continue;
                var key = section + ":" + id;
                if (!map.TryGetValue(key, out var item))
                {
                    item = new DeckCardItem { Id = id, Section = section, Name = CardDatabase.Instance.NameOf(id) };
                    map[key] = item;
                }
                item.Count++;
            }
            return map.Values.OrderByDescending(x => x.Count).ThenBy(x => x.Id).ToList();
        }

        private void OnRemoveDeckCard(object sender, RoutedEventArgs e) => RemoveOneDeckCard();

        private void OnDeckCardDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => RemoveOneDeckCard();

        private void RemoveOneDeckCard()
        {
            if (ListDeckCards.SelectedItem is not DeckCardItem item) return;
            var lines = (TxtDeck.Text ?? "").Replace("\r\n", "\n").Split('\n').ToList();
            var section = "main";
            var removedAt = -1;
            for (var i = 0; i < lines.Count; i++)
            {
                var t = lines[i].Trim();
                var sec = WindBotProject.SectionOf(t);
                if (sec != null) { section = sec; continue; }
                if (WindBotProject.IsCommentOrMarker(t)) continue;
                if (section == item.Section && t == item.Id.ToString()) { removedAt = i; break; }
            }
            if (removedAt < 0) return;

            lines.RemoveAt(removedAt);
            TxtDeck.Text = string.Join("\r\n", lines);
            RefreshDeckCards();
            Status($"덱에서 1장 제거: {item.Name} ({item.Id})");
        }

        // ================= 봇 =================

        private void LoadBots()
        {
            if (_project == null) return;
            _bots.Clear();
            if (_project.IsPortable && !File.Exists(_project.BotsJson))
            {
                // R16: 포터블 iceygo 런타임에는 bots.json 이 없다 (레거시 EDOPro 전용)
                ApplyBotFilter();
                return;
            }
            try
            {
                foreach (var b in _project.LoadBots()) _bots.Add(b);
            }
            catch (Exception ex) { Status("bots.json 로드 실패: " + ex.Message); }
            ApplyBotFilter();
        }

        private void OnAddBot(object sender, RoutedEventArgs e)
        {
            var deck = ListDecks.SelectedItem is string f ? StripDeckName(f) : "MyDeck";
            _bots.Add(new BotEntry { Name = "새 AI", Deck = deck, Difficulty = 1, MasterRules = new() { 5 } });
            GridBots.SelectedIndex = _bots.Count - 1;
        }

        private void OnAddBotFromDeck(object sender, RoutedEventArgs e)
        {
            if (ListDecks.SelectedItem is not string f) { MessageBox.Show("덱을 먼저 선택하세요."); return; }
            var deck = StripDeckName(f);
            if (_bots.Any(b => string.Equals(b.Deck, deck, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show("이미 등록된 덱입니다: " + deck);
                return;
            }
            _bots.Add(new BotEntry { Name = deck, Deck = deck, Difficulty = 1, MasterRules = new() { 5 } });
            GridBots.SelectedIndex = _bots.Count - 1;
            Status("봇 항목 추가: " + deck + " (저장 필요)");
        }

        private void OnRemoveBot(object sender, RoutedEventArgs e)
        {
            if (GridBots.SelectedItem is BotEntry b) _bots.Remove(b);
        }

        private void OnDuplicateBot(object sender, RoutedEventArgs e)
        {
            if (GridBots.SelectedItem is BotEntry b)
            {
                var copy = b.Clone();
                copy.Name = b.Name + " (사본)";
                _bots.Add(copy);
                GridBots.SelectedIndex = _bots.Count - 1;
            }
        }

        private void OnSaveBots(object sender, RoutedEventArgs e)
        {
            if (_project == null) return;
            GridBots.CommitEdit(DataGridEditingUnit.Row, true);
            try
            {
                BackupBots();
                _project.SaveBots(_bots);
                Status("bots.json 저장 완료");
                MessageBox.Show("저장했습니다." + Environment.NewLine + "EDOPro 로비에서 다시 열면 반영됩니다.", "저장");
            }
            catch (Exception ex) { MessageBox.Show("저장 실패: " + ex.Message, "오류"); }
        }

        private void BackupBots()
        {
            if (_project == null || !File.Exists(_project.BotsJson)) return;
            var dir = Path.Combine(_project.Root, "_backup");
            Directory.CreateDirectory(dir);
            File.Copy(_project.BotsJson, Path.Combine(dir, "bots_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".json"), true);
        }

        private void OnBackupBots(object sender, RoutedEventArgs e)
        {
            BackupBots();
            Status("bots.json 백업 완료");
        }

        // ================= 런타임 · 검증 · 배포 (R16 개편) =================

        private void OnValidate(object sender, RoutedEventArgs e)
        {
            if (_project == null) { MessageBox.Show("런타임/EDOPro 폴더를 먼저 여세요."); return; }
            ListIssues.ItemsSource = null;
            ListIssues.ItemsSource = _project.Validate();
            Status("검증 완료 (" + (_project.IsPortable ? "포터블 iceygo" : "레거시 EDOPro") + ") — 카드DB " +
                   CardDatabase.Instance.Paths.Count + "개 연결");
        }

        /// <summary>WindBot 실행 — 포터블(iceygo)은 Deck/Dialog/SideRules 인자, 레거시는 기존 동작 유지.</summary>
        private void OnRunWindBot(object sender, RoutedEventArgs e)
        {
            if (_project == null) return;
            try
            {
                var deck = ListDecks.SelectedItem is string f
                    ? StripDeckName(f)
                    : (TxtEngineName.Text ?? "").Trim();

                var args = "Name=WindBotAIEditor Host=127.0.0.1 Port=7911";
                if (!string.IsNullOrWhiteSpace(deck)) args = "Deck=" + deck + " " + args;
                var dialogName = CmbDialogFile.SelectedItem as string;
                if (!string.IsNullOrWhiteSpace(dialogName) && !string.Equals(dialogName, "default", StringComparison.OrdinalIgnoreCase))
                    args = "Dialog=" + dialogName + " " + args;

                if (_project.IsPortable)
                {
                    var exePath = _project.WindBotExe;
                    if (!File.Exists(exePath))
                    {
                        MessageBox.Show("포터블 WindBot.exe 를 찾지 못했습니다: " + exePath +
                                        Environment.NewLine + "[런타임 · 검증 · 배포] 탭에서 런타임 경로를 확인하세요.", "WindBot 실행");
                        return;
                    }
                    var sidePath = string.IsNullOrWhiteSpace(deck) ? "" : SideboardRulesService.RulesPathForDeck(_project.SidesDir, deck);
                    var hasSide = sidePath.Length > 0 && File.Exists(sidePath);
                    if (hasSide) args = "SideRules=" + sidePath + " " + args;
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exePath,
                        Arguments = args,
                        WorkingDirectory = _project.Root,
                        UseShellExecute = true
                    });
                    TxtRunHint.Text = "포터블 iceygo WindBot 실행 (Deck=" + (string.IsNullOrWhiteSpace(deck) ? "랜덤" : deck) +
                                      (hasSide ? " · SideRules=" + Path.GetFileName(sidePath) : " · 사이딩 없음(no-change)") + ")";
                    return;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = _project.WindBotExe,
                    Arguments = args,
                    WorkingDirectory = _project.Root,
                    UseShellExecute = true
                });
                TxtRunHint.Text = "WindBot 실행 (Deck=" + (string.IsNullOrWhiteSpace(deck) ? "랜덤" : deck) + ")";
            }
            catch (Exception ex) { MessageBox.Show("실행 실패: " + ex.Message); }
        }

        private void OnRunEDOPro(object sender, RoutedEventArgs e)
        {
            var root = FindEdoproRoot();
            var exe = string.IsNullOrWhiteSpace(root) ? "" : Path.Combine(root, "EDOPro.exe");
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) { MessageBox.Show("EDOPro.exe 를 찾지 못했습니다: " + exe); return; }
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    WorkingDirectory = root,
                    UseShellExecute = true
                });
                TxtRunHint.Text = "EDOPro 실행됨";
            }
            catch (Exception ex) { MessageBox.Show("실행 실패: " + ex.Message); }
        }

        private void Status(string msg) => TxtStatus.Text = msg;

        /// <summary>
        /// 2026-11-01: 그룹 배지 갱신 — 같은 **연속된** 그룹의 첫 행 `(n`, 마지막 행 `n)`, 가운데 `n`, 한 행뿐이면 `(n)`.
        /// 0(기본)은 `—`. 그룹은 "연속된 같은 번호" 단위다.
        /// </summary>
        public static void RefreshGroupBadges(System.Collections.IEnumerable? list)
        {
            if (list == null) return;
            var items = new List<Condition>();
            foreach (var it in list) { if (it is Condition c) items.Add(c); }
            if (items.Count == 0) return;

            // 첫 조건은 연결(and/or)이 무시된다 → 콤보 대신 `—` 표시
            for (int k = 0; k < items.Count; k++) items[k].JoinEnabled = k > 0;

            int i = 0;
            while (i < items.Count)
            {
                int j = i;
                while (j + 1 < items.Count && items[j + 1].Group == items[i].Group) j++;
                int g = items[i].Group;
                for (int k = i; k <= j; k++)
                {
                    if (g <= 0) { items[k].GroupBadge = "—"; continue; }
                    string core = g.ToString();
                    if (i == j) items[k].GroupBadge = "(" + core + ")";
                    else if (k == i) items[k].GroupBadge = "(" + core;
                    else if (k == j) items[k].GroupBadge = core + ")";
                    else items[k].GroupBadge = core;
                }
                i = j + 1;
            }
        }

        /// <summary>
        /// 2026-11-01: 조건 그리드를 선택/편집하면 **생성될 C# 식**을 상태줄에 보여준다.
        /// 그룹(괄호)이 의도대로 묶였는지 확인하는 가장 확실한 방법(예: `Duel.IsFirst && (A || B)`).
        /// </summary>
        /// <summary>
        /// 2026-11-02 (B-80): 조건 그리드를 선택/편집하면 **생성식 미리보기 바**(①②③ 공통, RuleTabs 아래 고정)에
        /// 지금 조건이 어떤 C# 식으로 생성되는지 보여준다. 그룹(괄호)까지 그대로 확인할 수 있다.
        /// </summary>
        private void OnCondGridPreview(object sender, EventArgs e)
        {
            try
            {
                var grid = sender as DataGrid;
                if (grid == null) return;
                var list = grid.ItemsSource as System.Collections.IEnumerable;
                var conds = new List<Condition>();
                if (list != null) { foreach (var it in list) { if (it is Condition c) conds.Add(c); } }
                if (list != null) RefreshGroupBadges(list);
                string area = CondAreaName(grid);
                if (conds.Count == 0) { ShowCondPreview("", 0, area); return; }
                string expr = RuleCodeGen.PreviewConditions(conds);
                ShowCondPreview(expr, conds.Count, area);   // 바에만 표시(상태줄 중복 제거)
                ShowCondPreview(expr, conds.Count, area);
            }
            catch { /* 미리보기는 실패해도 무해 */ }
        }

        private string _lastCondExpr = "";

        /// <summary>어느 탭의 조건인지(①②③) — 미리보기 접두.</summary>
        private string CondAreaName(DataGrid g)
        {
            if (object.ReferenceEquals(g, GridConds)) return "① 행동 조건";
            if (object.ReferenceEquals(g, GridChoiceConds)) return "② 선택 조건";
            if (object.ReferenceEquals(g, GridForbidConds)) return "③ 금지 조건";
            return "조건";
        }

        /// <summary>생성식 미리보기 바 갱신 (비어 있으면 안내 문구).</summary>
        private void ShowCondPreview(string expr, int count, string area)
        {
            _lastCondExpr = expr ?? "";
            try
            {
                if (TxtCondPreview == null) return;
                TxtCondPreview.Text = string.IsNullOrEmpty(_lastCondExpr)
                    ? "조건이 없습니다 (" + area + ") — 조건을 추가하거나 행을 선택하세요. 조건이 비면 생성식은 true 입니다"
                    : area + " · 조건 " + count + "개 · " + _lastCondExpr;
            }
            catch { /* 표시 실패는 무해 */ }
        }

        private void OnCopyCondExpr(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_lastCondExpr)) { Status("복사할 조건식이 없습니다 — 조건 행을 먼저 선택하세요"); return; }
            try
            {
                Clipboard.SetText(_lastCondExpr);
                Status("조건식 복사: " + _lastCondExpr);
            }
            catch (Exception ex) { Status("복사 실패: " + ex.Message); }
        }

        // ================= 봇 대사 (Dialogs/*.json) =================

        private sealed class DialogKeyItem
        {
            public string Key { get; init; } = "";
            public string Label { get; init; } = "";
            public override string ToString() => Label;
        }

        private static readonly (string Key, string Label)[] DialogKeyDefs =
        {
            ("welcome",           "환영 인사"),
            ("deckerror",         "덱 오류"),
            ("duelstart",         "듀얼 시작"),
            ("newturn",           "내 턴 시작"),
            ("endturn",           "턴 종료"),
            ("directattack",      "직접 공격"),
            ("attack",            "몬스터 공격"),
            ("ondirectattack",    "상대에게 직공 당할 때"),
            ("facedownmonstername","세트 몬스터 표기"),
            ("activate",          "카드 발동"),
            ("summon",            "소환"),
            ("setmonster",        "몬스터 세트"),
            ("chaining",          "체인"),
            ("surrender",         "항복"),
            ("custom",            "커스텀 (스크립트 연동)"),
        };

        private static readonly Dictionary<string, string[]> DialogDefaults = new()
        {
            ["welcome"] = new[] { "안녕하세요! AI와 듀얼을 시작합니다." },
            ["deckerror"] = new[] { "덱에 {0} 이(가) 너무 많은 것 같아요." },
            ["duelstart"] = new[] { "듀얼 시작!", "잘 부탁드립니다." },
            ["newturn"] = new[] { "제 턴입니다. 드로우!", "내 턴, 드로우!" },
            ["endturn"] = new[] { "턴을 종료합니다.", "제 턴은 여기까지." },
            ["directattack"] = new[] { "{0}, 직접 공격!", "{0}, 상대 라이프에 직접 공격!" },
            ["attack"] = new[] { "{0}으로 {1}을(를) 공격!", "{0}, 저 {1}을(를) 파괴해!" },
            ["ondirectattack"] = new[] { "크윽...", "{0} 정도는 두렵지 않아!" },
            ["facedownmonstername"] = new[] { "몬스터" },
            ["activate"] = new[] { "{0} 발동!", "{0}의 효과를 사용합니다." },
            ["summon"] = new[] { "{0} 소환!", "나와라, {0}!" },
            ["setmonster"] = new[] { "몬스터를 세트합니다.", "이 몬스터는 무엇일까요?" },
            ["chaining"] = new[] { "가만히 있지 않겠어! {0} 발동!", "체인! {0}!" },
            ["surrender"] = new[] { "항복합니다...", "제 패배입니다." },
            ["custom"] = new[] { "" },
        };

        private JsonObject? _dialog;
        private string? _dialogKey;

        /// <summary>대사 JSON 저장 옵션 (트리밍 환경에서도 동작하도록 리졸버를 명시)</summary>
        private static readonly JsonSerializerOptions DialogJsonOpts = new()
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
        };

        /// <summary>Dialogs 의 facedownmonstername 은 배열이 아니라 단일 문자열이다.</summary>
        private static JsonNode DefaultNode(string key)
        {
            if (key == "facedownmonstername")
                return JsonValue.Create(DialogDefaults[key].FirstOrDefault() ?? "몬스터")!;
            var arr = new JsonArray();
            foreach (var s in DialogDefaults[key]) arr.Add(s);
            return arr;
        }

        private string DialogDir => _project == null ? "" : Path.Combine(_project.Root, "Dialogs");

        private void RefreshDialogFiles(string? select = null)
        {
            if (CmbDialogFile == null) return;
            var names = new List<string>();
            try
            {
                if (Directory.Exists(DialogDir))
                    names.AddRange(Directory.GetFiles(DialogDir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f) ?? ""));
            }
            catch { }
            names.Sort(StringComparer.OrdinalIgnoreCase);

            var keep = select ?? CmbDialogFile.SelectedItem as string;
            CmbDialogFile.SelectionChanged -= OnDialogFileChanged;
            CmbDialogFile.ItemsSource = names;
            if (names.Count == 0) { CmbDialogFile.SelectedIndex = -1; _dialog = null; _dialogKey = null; ListDialogKeys.ItemsSource = null; TxtDialogLines.Text = ""; }
            else
            {
                var pick = keep != null && names.Contains(keep) ? keep : (names.Contains("default") ? "default" : names[0]);
                CmbDialogFile.SelectedItem = pick;
                LoadDialogFile(pick);
            }
            CmbDialogFile.SelectionChanged += OnDialogFileChanged;
            RefreshDialogChoices();
        }

        /// <summary>엔진 헤더의 [대사] 콤보 목록을 갱신한다.</summary>
        private void RefreshDialogChoices()
        {
            if (CmbDialog == null) return;
            var keep = (CmbDialog.SelectedValue as string) ?? _profile.DialogFile ?? "";
            var opts = new List<ChoiceOption> { new ChoiceOption { Id = "", Label = "(사용 안 함)" } };
            try
            {
                if (Directory.Exists(DialogDir))
                {
                    foreach (var f in Directory.GetFiles(DialogDir, "*.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        var n = Path.GetFileNameWithoutExtension(f) ?? "";
                        if (n.Length > 0) opts.Add(new ChoiceOption { Id = n, Label = n });
                    }
                }
            }
            catch { }
            CmbDialog.ItemsSource = opts;
            CmbDialog.SelectedValue = opts.Any(o => o.Id == keep) ? keep : "";
        }

        private void OnEditEngineDialog(object sender, RoutedEventArgs e)
        {
            if (_project == null) return;
            var id = (CmbDialog.SelectedValue as string) ?? "";
            if (string.IsNullOrWhiteSpace(id))
            {
                MessageBox.Show("먼저 이 엔진이 사용할 대사 파일을 선택하세요 (왼쪽 [대사] 콤보)." + Environment.NewLine +
                                "새 파일은 [봇 대사] 탭에서 만들 수 있습니다.", "대사 편집");
                return;
            }
            foreach (var item in Tabs.Items)
                if (item is TabItem ti && (ti.Header as string) == "봇 대사") Tabs.SelectedItem = ti;
            RefreshDialogFiles(id);
        }

        private void LoadDialogFile(string name)
        {
            if (_project == null || string.IsNullOrWhiteSpace(name)) return;
            Directory.CreateDirectory(DialogDir);
            var path = Path.Combine(DialogDir, name + ".json");
            JsonObject obj;
            try
            {
                obj = File.Exists(path)
                    ? (JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject())
                    : new JsonObject();
            }
            catch (Exception ex)
            {
                MessageBox.Show("대사 파일을 읽지 못했습니다: " + ex.Message, "봇 대사");
                return;
            }

            // 누락된 키는 기본값으로 채운다 (WindBot 은 배열이 null 이면 오류)
            foreach (var (key, _) in DialogKeyDefs)
            {
                if (obj.ContainsKey(key)) continue;
                obj[key] = DefaultNode(key);
            }

            _dialog = obj;
            TxtDialogPath.Text = "→ " + path;
            FillDialogKeys(name);
        }

        private void FillDialogKeys(string? fileName)
        {
            var items = DialogKeyDefs.Select(d => new DialogKeyItem { Key = d.Key, Label = d.Label }).ToList();
            _dialogKey = null;
            ListDialogKeys.ItemsSource = items;
            ListDialogKeys.SelectedIndex = 0;
            TxtDialogHelp.Text = "한 줄에 하나씩 = 대사 후보 (그중 하나가 랜덤으로 출력됩니다). {0} {1} 은 카드 이름으로 바뀝니다. " +
                                 "파일: " + (fileName ?? "") + ".json · 비워두면 그 상황에는 말하지 않습니다.";
        }

        private void OnDialogFileChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbDialogFile.SelectedItem is string name && _dialog != null && !string.Equals(name, _currentDialogName, StringComparison.OrdinalIgnoreCase))
                LoadDialogFile(name);
        }

        private string? _currentDialogName => Path.GetFileNameWithoutExtension(TxtDialogPath.Text.Replace("→ ", "").Trim());

        private void CommitDialogText()
        {
            if (_dialog == null || _dialogKey == null) return;
            var lines = (TxtDialogLines.Text ?? "").Replace("\r\n", "\n").Split('\n')
                        .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            if (_dialogKey == "facedownmonstername")
            {
                _dialog[_dialogKey] = JsonValue.Create(lines.Count > 0 ? lines[0] : "몬스터");
            }
            else
            {
                var arr = new JsonArray();
                if (lines.Count == 0) arr.Add("");
                else foreach (var l in lines) arr.Add(l);
                _dialog[_dialogKey] = arr;
            }
        }

        private void OnDialogKeyChanged(object sender, SelectionChangedEventArgs e)
        {
            CommitDialogText();
            if (_dialog == null || ListDialogKeys.SelectedItem is not DialogKeyItem item) { _dialogKey = null; return; }

            _dialogKey = item.Key;
            var node = _dialog[item.Key];
            if (node is JsonArray arr)
                TxtDialogLines.Text = string.Join(Environment.NewLine, arr.Select(x => x is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : ""));
            else if (node is JsonValue v && v.TryGetValue<string>(out var single))
                TxtDialogLines.Text = single;
            else
                TxtDialogLines.Text = "";
        }

        private void OnSaveDialog(object sender, RoutedEventArgs e)
        {
            if (_project == null) { MessageBox.Show("EDOPro 폴더를 먼저 여세요."); return; }
            if (_dialog == null || string.IsNullOrWhiteSpace(_currentDialogName))
            {
                MessageBox.Show("먼저 대사 파일을 선택하거나 [새 파일] 로 만드세요.", "봇 대사");
                return;
            }
            CommitDialogText();
            try
            {
                Directory.CreateDirectory(DialogDir);
                var path = Path.Combine(DialogDir, _currentDialogName + ".json");
                File.WriteAllText(path, _dialog.ToJsonString(DialogJsonOpts), new UTF8Encoding(false));
                Status("봇 대사 저장: " + path);
            }
            catch (Exception ex) { MessageBox.Show("저장 실패: " + ex.Message, "봇 대사"); }
        }

        private void OnRefreshDialogFiles(object sender, RoutedEventArgs e)
        {
            if (_project == null) return;
            var keep = _currentDialogName;
            if (_dialog != null && !string.IsNullOrWhiteSpace(keep)) OnSaveDialog(sender, e);
            RefreshDialogFiles(keep);
        }

        private void OnNewDialogFile(object sender, RoutedEventArgs e)
        {
            if (_project == null) { MessageBox.Show("EDOPro 폴더를 먼저 여세요."); return; }
            var name = PromptText("새 대사 파일", "파일 이름 (영문/숫자/밑줄):", "mybot");
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains(' '))
            {
                MessageBox.Show("파일 이름에는 공백이나 특수문자를 쓸 수 없습니다.", "봇 대사");
                return;
            }
            if (File.Exists(Path.Combine(DialogDir, name + ".json")))
            {
                MessageBox.Show("같은 이름의 파일이 이미 있습니다.", "봇 대사");
                return;
            }
            try
            {
                Directory.CreateDirectory(DialogDir);
                var obj = new JsonObject();
                foreach (var (key, _) in DialogKeyDefs)
                {
                    obj[key] = DefaultNode(key);
                }
                File.WriteAllText(Path.Combine(DialogDir, name + ".json"),
                    obj.ToJsonString(DialogJsonOpts), new UTF8Encoding(false));
                RefreshDialogFiles(name);
                Status("새 대사 파일: " + name + ".json");
            }
            catch (Exception ex) { MessageBox.Show("생성 실패: " + ex.Message, "봇 대사"); }
        }

        private void OnApplyDialogAsDefault(object sender, RoutedEventArgs e)
        {
            if (_project == null || _dialog == null || string.IsNullOrWhiteSpace(_currentDialogName)) return;
            if (string.Equals(_currentDialogName, "default", StringComparison.OrdinalIgnoreCase))
            {
                OnSaveDialog(sender, e);
                return;
            }
            if (MessageBox.Show("현재 대사를 default.json 으로 복사할까요?" + Environment.NewLine +
                                "EDOPro 가 실행하는 봇은 별도 설정이 없으면 default.json 을 사용합니다." + Environment.NewLine +
                                "(기존 default.json 은 default.json.bak 으로 백업)",
                                "default.json 에 적용", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            try
            {
                CommitDialogText();
                var def = Path.Combine(DialogDir, "default.json");
                if (File.Exists(def)) File.Copy(def, def + ".bak", true);
                File.WriteAllText(def, _dialog.ToJsonString(DialogJsonOpts), new UTF8Encoding(false));
                RefreshDialogFiles("default");
                Status("default.json 갱신 완료");
            }
            catch (Exception ex) { MessageBox.Show("적용 실패: " + ex.Message, "봇 대사"); }
        }

        /// <summary>간단한 텍스트 입력 대화상자</summary>
        private string? PromptText(string title, string label, string initial)
        {
            var win = new Window
            {
                Title = title,
                Width = 380,
                Height = 150,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = Background,
            };
            var sp = new StackPanel { Margin = new Thickness(12) };
            sp.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 6) });
            var box = new TextBox { Text = initial, Padding = new Thickness(4) };
            sp.Children.Add(box);
            var ok = new Button { Content = "확인", Width = 80, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true };
            ok.Click += (_, __) => { win.DialogResult = true; win.Close(); };
            sp.Children.Add(ok);
            win.Content = sp;
            return win.ShowDialog() == true ? box.Text : null;
        }
    }
}










































