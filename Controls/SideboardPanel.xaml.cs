using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;

namespace WindBotAIEditor.Controls
{
    /// <summary>카드 ID → 카드명 (CDB 미연결 시 "(CDB 미연결)").</summary>
    public sealed class CardIdNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            try
            {
                var id = value == null ? 0 : System.Convert.ToInt32(value);
                if (id <= 0) return "";
                if (!CardDatabase.Instance.IsOpen) return "(CDB 미연결)";
                var nm = CardDatabase.Instance.NameOf(id);
                return nm.Length > 0 ? nm : "(미등록 ID)";
            }
            catch { return ""; }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>⑥ BO3 사이딩 서브탭 — Sides/&lt;DeckShort&gt;.json 편집·검증·원자적 저장.</summary>
    public partial class SideboardPanel : UserControl
    {
        private sealed class SideRuleView : INotifyPropertyChanged
        {
            public SideboardRule Rule { get; set; } = new SideboardRule();
            public int Index { get; set; }
            public string Display
            {
                get
                {
                    var id = string.IsNullOrWhiteSpace(Rule.Id) ? "(id 없음)" : Rule.Id;
                    return "#" + (Index + 1) + " " + id + "  ·  " + SummarizeWhen(Rule.When) + "  ·  " +
                           (Rule.Swaps == null || Rule.Swaps.Count == 0 ? "0장" : Rule.Swaps.Sum(s => s?.Count ?? 0) + "장");
                }
            }
            public event PropertyChangedEventHandler? PropertyChanged;
            public void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Display)));
        }

        private readonly ObservableCollection<SideRuleView> _views = new();
        private SideboardDocument _doc = new SideboardDocument();
        private SideRuleView? _selected;
        private bool _suppress;
        private string _currentPath = "";
        private WindBotProject? _project;
        private string _engine = "";
        private Func<string?>? _deckTextProvider;
        private Action<string>? _status;

        public bool HeadlessMode { get; set; }

        /// <summary>R20: 사용자 편집으로 사이드 문서가 바뀌었을 때 (MainWindow dirty 추적용).</summary>
        public event EventHandler? ProfileChanged;

        /// <summary>R21: [저장] 버튼으로 사이드 규칙 저장이 성공했을 때 (레거시 bots.json 자동 갱신 트리거).</summary>
        public event EventHandler? Saved;
        private void NotifyChanged()
        {
            try { ProfileChanged?.Invoke(this, EventArgs.Empty); } catch { }
        }

        public SideboardPanel()
        {
            InitializeComponent();
            ListSideRules.ItemsSource = _views;
        }

        // ===== 공개 속성 (MainWindow / --uicheck) =====

        public string CurrentPath => _currentPath;
        public SideboardDocument Document => _doc;
        public string ValidationText => TxtSideValidation?.Text ?? "";
        public double RulesListHeight => ListSideRules?.ActualHeight ?? 0;
        public double SwapsGridHeight => GridSideSwaps?.ActualHeight ?? 0;
        public int RuleCount => _doc?.Rules?.Count ?? 0;

        // ===== 컨텍스트 =====

        public void Bind(WindBotProject? project, string? engine, Func<string?>? deckTextProvider,
                         Action<string>? status = null, bool headless = false)
        {
            _project = project;
            _engine = engine ?? "";
            _deckTextProvider = deckTextProvider;
            _status = status;
            HeadlessMode = headless;
            _currentPath = "";
            if (project != null && !string.IsNullOrWhiteSpace(_engine))
                _currentPath = SideboardRulesService.RulesPathForDeck(project.SidesDir, _engine);
            ReloadFromDiskOrNew();
        }

        /// <summary>덱 텍스트만 바뀐 경우(덱 편집 등) — 같은 문서를 유지한 채 검증만 갱신.</summary>
        public void RefreshValidation()
        {
            ValidateNow();
        }

        public void ReloadFromDiskOrNew()
        {
            if (string.IsNullOrEmpty(_currentPath))
            {
                _doc = new SideboardDocument();
                RebuildViews(0);
                TxtSidePath.Text = "Sides\\<덱이름>.json — 덱을 열면 경로가 표시됩니다";
                SetValidationText("덱/런타임을 열면 사이딩 파일 경로가 결정됩니다", false);
                return;
            }
            var modeNote = _project != null && !_project.IsPortable ? "  ·  레거시 모드(iceygo 런타임에서만 사용)" : "";
            TxtSidePath.Text = _currentPath + modeNote;
            TxtSidePath.ToolTip = _currentPath;
            if (File.Exists(_currentPath))
            {
                if (SideboardRulesService.TryLoad(_currentPath, out var doc, out var err))
                {
                    _doc = doc;
                    RebuildViews(0);
                    ValidateNow();
                    Status("사이딩 규칙 불러옴: " + Path.GetFileName(_currentPath) + " (규칙 " + _doc.Rules.Count + "개)");
                }
                else
                {
                    _doc = new SideboardDocument();
                    RebuildViews(0);
                    SetValidationText("✘ 로드 실패: " + err, true);
                    Status("사이딩 로드 실패: " + err);
                }
            }
            else
            {
                _doc = new SideboardDocument();
                RebuildViews(0);
                ValidateNow();
                Status("새 사이딩 문서 (파일 없음 — 저장하면 생성): " + Path.GetFileName(_currentPath));
            }
        }

        private void RebuildViews(int selectIndex)
        {
            _suppress = true;
            try
            {
                _views.Clear();
                for (var i = 0; i < _doc.Rules.Count; i++)
                    _views.Add(new SideRuleView { Rule = _doc.Rules[i], Index = i });
                ChkSideEnabled.IsChecked = _doc.Enabled;
                if (_views.Count == 0)
                {
                    _selected = null;
                    ListSideRules.SelectedIndex = -1;
                    ClearEditor();
                }
                else
                {
                    if (selectIndex < 0 || selectIndex >= _views.Count) selectIndex = 0;
                    ListSideRules.SelectedIndex = selectIndex;
                    _selected = _views[selectIndex];
                    PopulateEditor(_selected);
                }
            }
            finally { _suppress = false; }
        }

        private void ClearEditor()
        {
            TxtSideRuleId.Text = "";
            TxtSideRuleIndex.Text = "규칙 없음 — [규칙 추가] 로 시작하세요";
            ChkSideG2.IsChecked = false; ChkSideG3.IsChecked = false;
            ChkSideWin.IsChecked = false; ChkSideLose.IsChecked = false; ChkSideDraw.IsChecked = false;
            ChkSideFirst.IsChecked = false; ChkSideSecond.IsChecked = false;
            TxtSideSignals.Text = "";
            TxtSideSignalsMin.Text = "";
            TxtSideOpponentName.Text = "";
            GridSideSwaps.ItemsSource = null;
        }

        private void PopulateEditor(SideRuleView view)
        {
            var rule = view.Rule;
            _suppress = true;
            try
            {
                TxtSideRuleId.Text = rule.Id ?? "";
                TxtSideRuleIndex.Text = "규칙 #" + (view.Index + 1) + " / " + _views.Count;
                var when = rule.When;
                ChkSideG2.IsChecked = when?.MatchGame != null && when.MatchGame.Contains(2);
                ChkSideG3.IsChecked = when?.MatchGame != null && when.MatchGame.Contains(3);
                ChkSideWin.IsChecked = HasResult(when, "Win");
                ChkSideLose.IsChecked = HasResult(when, "Lose");
                ChkSideDraw.IsChecked = HasResult(when, "Draw");
                ChkSideFirst.IsChecked = when?.PreviousWentFirst != null && when.PreviousWentFirst.Contains(true);
                ChkSideSecond.IsChecked = when?.PreviousWentFirst != null && when.PreviousWentFirst.Contains(false);
                TxtSideSignals.Text = when?.OpponentSignalsAny == null
                    ? ""
                    : string.Join(", ", when.OpponentSignalsAny.Select(x => x.ToString()).ToArray());
                TxtSideSignalsMin.Text = when?.OpponentSignalsMin.HasValue == true
                    ? when.OpponentSignalsMin.Value.ToString()
                    : "";
                TxtSideOpponentName.Text = when?.OpponentNameContains ?? "";
            }
            finally { _suppress = false; }
            rule.Swaps ??= new List<SideboardSwap>();
            GridSideSwaps.ItemsSource = rule.Swaps;
            GridSideSwaps.Items.Refresh();
        }

        private static bool HasResult(SideboardWhen? when, string value)
        {
            if (when?.PreviousResult == null) return false;
            return when.PreviousResult.Any(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase));
        }

        private void Status(string msg) { try { _status?.Invoke(msg); } catch { } }

        // ===== 이벤트 핸들러 =====

        private void OnRuleSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            CommitEdits();
            _selected = ListSideRules.SelectedItem as SideRuleView;
            if (_selected != null) PopulateEditor(_selected);
            else ClearEditor();
        }

        private void OnEnabledChanged(object sender, RoutedEventArgs e)
        {
            if (_suppress || _doc == null) return;
            _doc.Enabled = ChkSideEnabled.IsChecked == true;
            ValidateNow();
            NotifyChanged();
        }

        private void OnRuleFieldChanged(object sender, RoutedEventArgs e)
        {
            if (_suppress || _selected == null) return;
            ApplyEditorToRule(_selected.Rule, rebuildWhen: true);
            _selected.Raise();
            RefreshValidationSoon();
            NotifyChanged();
        }

        private void ApplyEditorToRule(SideboardRule rule, bool rebuildWhen)
        {
            rule.Id = (TxtSideRuleId.Text ?? "").Trim();
            if (!rebuildWhen) return;
            var when = rule.When ?? new SideboardWhen();
            when.MatchGame = CheckedList(ChkSideG2, 2, ChkSideG3, 3);
            var results = new List<string>();
            if (ChkSideWin.IsChecked == true) results.Add("Win");
            if (ChkSideLose.IsChecked == true) results.Add("Lose");
            if (ChkSideDraw.IsChecked == true) results.Add("Draw");
            when.PreviousResult = results.Count > 0 ? results : null;
            var firsts = new List<bool>();
            if (ChkSideFirst.IsChecked == true) firsts.Add(true);
            if (ChkSideSecond.IsChecked == true) firsts.Add(false);
            when.PreviousWentFirst = firsts.Count > 0 ? firsts : null;
            var signals = ParseIntList(TxtSideSignals.Text);
            when.OpponentSignalsAny = signals.Count > 0 ? signals : null;
            when.OpponentSignalsMin = ParseNullableInt(TxtSideSignalsMin.Text);
            var name = (TxtSideOpponentName.Text ?? "").Trim();
            when.OpponentNameContains = name.Length > 0 ? name : null;
            rule.When = when;
        }

        private static List<int>? CheckedList(CheckBox a, int av, CheckBox b, int bv)
        {
            var list = new List<int>();
            if (a.IsChecked == true) list.Add(av);
            if (b.IsChecked == true) list.Add(bv);
            return list.Count > 0 ? list : null;
        }

        private static List<int> ParseIntList(string? text)
        {
            var list = new List<int>();
            if (string.IsNullOrWhiteSpace(text)) return list;
            foreach (var part in text.Replace(';', ',').Replace(' ', ',').Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(part.Trim(), out var v) && v > 0 && !list.Contains(v)) list.Add(v);
            }
            return list;
        }

        private static int? ParseNullableInt(string? text)
        {
            var t = (text ?? "").Trim();
            if (t.Length == 0) return null;
            return int.TryParse(t, out var v) ? v : (int?)null;
        }

        private void OnSwapCellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            RefreshValidationSoon();
        }

        private void RefreshValidationSoon()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    GridSideSwaps.CommitEdit(DataGridEditingUnit.Row, true);
                    GridSideSwaps.Items.Refresh();
                    ValidateNow();
                    _selected?.Raise();
                    NotifyChanged();
                }
                catch { }
            }), DispatcherPriority.Background);
        }

        // ===== 툴바 =====

        private void OnLoadClick(object sender, RoutedEventArgs e)
        {
            CommitEdits();
            ReloadFromDiskOrNew();
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            var res = TrySave();
            if (res.Ok)
            {
                Status("사이딩 저장: " + res.Path + (res.BackupDir.Length > 0 ? "  (백업 " + Path.GetFileName(res.BackupDir) + ")" : ""));
                try { Saved?.Invoke(this, EventArgs.Empty); } catch { }
                if (!HeadlessMode)
                    MessageBox.Show("사이딩 규칙을 저장했습니다." + Environment.NewLine + res.Path, "⑥ BO3 사이딩");
            }
            else
            {
                Status("사이딩 저장 실패: " + res.Error);
                if (!HeadlessMode)
                    MessageBox.Show("저장하지 못했습니다:" + Environment.NewLine + res.Error, "⑥ BO3 사이딩", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnValidateClick(object sender, RoutedEventArgs e)
        {
            CommitEdits();
            ValidateNow();
            Status("사이딩 검증: " + (TxtSideValidation.Text ?? "").Replace(Environment.NewLine, " | "));
        }

        private void OnAddRule(object sender, RoutedEventArgs e)
        {
            CommitEdits();
            var n = _doc.Rules.Count + 1;
            var id = "rule-" + n;
            while (_doc.Rules.Any(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase))) { n++; id = "rule-" + n; }
            _doc.Rules.Add(new SideboardRule
            {
                Id = id,
                When = new SideboardWhen { MatchGame = new List<int> { 2, 3 }, OpponentSignalsMin = null },
                Swaps = new List<SideboardSwap>()
            });
            RebuildViews(_doc.Rules.Count - 1);
            ValidateNow();
            NotifyChanged();
            Status("사이딩 규칙 추가: " + id);
        }

        private void OnDuplicateRule(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;
            CommitEdits();
            var idx = _views.IndexOf(_selected);
            if (idx < 0) return;
            var copy = _selected.Rule.DeepClone();
            copy.Id = (string.IsNullOrWhiteSpace(copy.Id) ? "rule" : copy.Id) + "-copy";
            _doc.Rules.Insert(idx + 1, copy);
            RebuildViews(idx + 1);
            ValidateNow();
            NotifyChanged();
            Status("사이딩 규칙 복제: " + copy.Id);
        }

        private void OnDeleteRule(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;
            var idx = _views.IndexOf(_selected);
            if (idx < 0) return;
            _doc.Rules.RemoveAt(idx);
            RebuildViews(Math.Min(idx, _doc.Rules.Count - 1));
            ValidateNow();
            NotifyChanged();
            Status("사이딩 규칙 삭제 (" + _doc.Rules.Count + "개 남음)");
        }

        private void OnMoveUp(object sender, RoutedEventArgs e) => MoveRule(-1);
        private void OnMoveDown(object sender, RoutedEventArgs e) => MoveRule(+1);

        private void MoveRule(int delta)
        {
            if (_selected == null) return;
            CommitEdits();
            var idx = _views.IndexOf(_selected);
            var to = idx + delta;
            if (idx < 0 || to < 0 || to >= _doc.Rules.Count) return;
            var item = _doc.Rules[idx];
            _doc.Rules.RemoveAt(idx);
            _doc.Rules.Insert(to, item);
            RebuildViews(to);
            ValidateNow();
            NotifyChanged();
            Status("사이딩 규칙 순서 변경: #" + (to + 1));
        }

        private void OnAddSwap(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;
            CommitEdits();
            var rule = _selected.Rule;
            rule.Swaps ??= new List<SideboardSwap>();
            rule.Swaps.Add(new SideboardSwap { Out = 0, In = 0, Count = 1 });
            GridSideSwaps.ItemsSource = null;
            GridSideSwaps.ItemsSource = rule.Swaps;
            ValidateNow();
            NotifyChanged();
        }

        private void OnRemoveSwap(object sender, RoutedEventArgs e)
        {
            if (_selected == null) return;
            CommitEdits();
            var rule = _selected.Rule;
            if (rule.Swaps == null || rule.Swaps.Count == 0) return;
            var idx = GridSideSwaps.SelectedIndex;
            if (idx < 0 || idx >= rule.Swaps.Count) idx = rule.Swaps.Count - 1;
            rule.Swaps.RemoveAt(idx);
            GridSideSwaps.ItemsSource = null;
            GridSideSwaps.ItemsSource = rule.Swaps;
            ValidateNow();
            _selected.Raise();
            NotifyChanged();
        }

        // ===== 공개 메서드 (검증/저장/테스트) =====

        public bool CommitEdits()
        {
            try
            {
                GridSideSwaps.CommitEdit(DataGridEditingUnit.Row, true);
                return true;
            }
            catch { return false; }
        }

        public SideboardRulesService.ValidationResult ValidateNow(bool updateUi = true)
        {
            var deckText = "";
            try { deckText = _deckTextProvider?.Invoke() ?? ""; } catch { deckText = ""; }
            var vr = SideboardRulesService.ValidateAgainstDeck(_doc, deckText.Length > 0 ? deckText : null);
            if (updateUi)
            {
                var ok = vr.Ok;
                SetValidationText((ok ? "✔ " : "✘ ") + "4대 무결성: " + vr.ToDisplayText(), !ok);
            }
            return vr;
        }

        private void SetValidationText(string text, bool error)
        {
            if (TxtSideValidation == null) return;
            TxtSideValidation.Text = text;
            try
            {
                if (PnlSideValidation != null)
                    PnlSideValidation.SetResourceReference(Border.BorderBrushProperty, error ? "DangerBg" : "AccentBar");
            }
            catch { }
        }

        public SideboardRulesService.SaveResult TrySave()
        {
            CommitEdits();
            var deckText = "";
            try { deckText = _deckTextProvider?.Invoke() ?? ""; } catch { deckText = ""; }
            if (string.IsNullOrEmpty(_currentPath))
                return new SideboardRulesService.SaveResult { Ok = false, Error = "저장 경로가 없습니다 — 먼저 덱/런타임을 여세요" };
            var runtimeRoot = _project?.Root;
            var res = SideboardRulesService.SaveAtomic(_currentPath, _doc, runtimeRoot, deckText.Length > 0 ? deckText : null);
            if (res.Ok)
            {
                SetValidationText("✔ 4대 무결성: " + res.Validation.ToDisplayText() + "  ·  저장됨", false);
            }
            else
            {
                SetValidationText("✘ 저장 안 함: " + res.Error, true);
            }
            return res;
        }

        /// <summary>테스트/외부 주입 — 문서를 직접 설정한다 (경로/저장은 별도).</summary>
        public void ApplyDocument(SideboardDocument doc, int selectIndex = 0)
        {
            _doc = doc ?? new SideboardDocument();
            _doc.Rules ??= new List<SideboardRule>();
            RebuildViews(selectIndex);
            ValidateNow();
        }

        /// <summary>테스트용: 현재 경로/컨텍스트 설정 (파일 로드 없이).</summary>
        public void SetTargetForTest(string path, Func<string?>? deckTextProvider, string runtimeRoot)
        {
            _currentPath = path ?? "";
            _deckTextProvider = deckTextProvider;
            _project = string.IsNullOrWhiteSpace(runtimeRoot) ? null : new WindBotProject(runtimeRoot) { Target = BuildTarget.Iceygo };
            TxtSidePath.Text = _currentPath;
        }

        // ===== 요약 문자열 =====

        internal static string SummarizeWhen(SideboardWhen? when)
        {
            if (when == null) return "항상";
            var parts = new List<string>();
            if (when.MatchGame != null && when.MatchGame.Count > 0)
                parts.Add(string.Join("·", when.MatchGame.Select(g => "G" + g).ToArray()));
            if (when.PreviousResult != null && when.PreviousResult.Count > 0)
                parts.Add(string.Join("/", when.PreviousResult.Select(r =>
                    string.Equals(r, "Win", StringComparison.OrdinalIgnoreCase) ? "승" :
                    string.Equals(r, "Lose", StringComparison.OrdinalIgnoreCase) ? "패" :
                    string.Equals(r, "Draw", StringComparison.OrdinalIgnoreCase) ? "무" : r).ToArray()));
            if (when.PreviousWentFirst != null && when.PreviousWentFirst.Count > 0)
                parts.Add(string.Join("/", when.PreviousWentFirst.Select(f => f ? "선공" : "후공").ToArray()));
            if (when.OpponentSignalsAny != null && when.OpponentSignalsAny.Count > 0)
                parts.Add("신호≥" + (when.OpponentSignalsMin ?? 1));
            if (!string.IsNullOrWhiteSpace(when.OpponentNameContains))
                parts.Add("이름:" + when.OpponentNameContains);
            return parts.Count == 0 ? "항상" : string.Join(" | ", parts.ToArray());
        }

        /// <summary>--uicheck 레이아웃 측정용: 탭을 선택 상태로 만들고 레이아웃 강제.</summary>
        public void ForceMeasure()
        {
            UpdateLayout();
        }
    }
}
