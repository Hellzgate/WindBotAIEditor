using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WindBotAIEditor.Services;

namespace WindBotAIEditor
{
    /// <summary>
    /// R16: 40 CDB 자동 내성 4종 분류기 결과 보기 — 4종 필터 + ID/이름 검색 + CDB 재스캔.
    /// CDB 미연결 시 안전 폴백(빈 목록 + 안내).
    /// </summary>
    public partial class AutoImmunityWindow : Window
    {
        public sealed class Row
        {
            public string Kind { get; set; } = "";
            public string KindLabel { get; set; } = "";
            public int Id { get; set; }
            public string Name { get; set; } = "";
        }

        private List<Row> _all = new();
        private CardDatabase.AutoImmunityScanResult? _result;

        public AutoImmunityWindow(CardDatabase.AutoImmunityScanResult? result = null)
        {
            InitializeComponent();
            _result = result;
            RebuildRows();
        }

        private void RebuildRows()
        {
            _all = new List<Row>();
            if (CardDatabase.Instance.IsOpen)
            {
                if (_result == null) _result = CardDatabase.Instance.ScanAutoImmunities();
            }
            if (_result == null)
            {
                TxtAutoSummary.Text = "CDB 미연결 — 자동 내성 스캔을 생략했습니다 (수동 내성 목록과 NoopBlockCards 는 정상 적용됩니다).";
                GridAuto.ItemsSource = _all;
                TxtAutoCount.Text = "0장";
                return;
            }
            var r = _result;
            foreach (var id in r.FullImmune) _all.Add(MakeRow("FullImmune", "완전 내성", id));
            foreach (var id in r.NonTargetImmune) _all.Add(MakeRow("NonTargetImmune", "비대상 내성", id));
            foreach (var id in r.MonsterEffectImmune) _all.Add(MakeRow("MonsterEffectImmune", "몬스터 효과 내성", id));
            foreach (var id in r.DestroyImmune) _all.Add(MakeRow("DestroyImmune", "파괴 내성", id));
            _all = _all.OrderBy(x => x.Id).ThenBy(x => x.Kind).ToList();
            TxtAutoSummary.Text = "완전 내성 " + r.FullImmune.Count + " · 비대상 " + r.NonTargetImmune.Count +
                                  " · 몬스터효과 " + r.MonsterEffectImmune.Count + " · 파괴 " + r.DestroyImmune.Count +
                                  " (공식 " + r.OfficialCards + " / 전체 " + r.ScannedCards + "장)";
            ApplyFilter();
        }

        private static Row MakeRow(string kind, string label, int id)
        {
            var name = "";
            try { name = CardDatabase.Instance.NameOf(id); } catch { }
            return new Row { Kind = kind, KindLabel = label, Id = id, Name = name };
        }

        private void OnFilterChanged(object sender, RoutedEventArgs e)
        {
            if (TxtAutoSearchHint != null)
                TxtAutoSearchHint.Visibility = string.IsNullOrEmpty(TxtAutoSearch?.Text) ? Visibility.Visible : Visibility.Collapsed;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            if (GridAuto == null || TxtAutoCount == null) return;
            if (_result == null) { GridAuto.ItemsSource = _all; TxtAutoCount.Text = "0장"; return; }
            var q = (TxtAutoSearch?.Text ?? "").Trim();
            var full = ChkCatFull?.IsChecked == true;
            var non = ChkCatNonTarget?.IsChecked == true;
            var mon = ChkCatMonster?.IsChecked == true;
            var des = ChkCatDestroy?.IsChecked == true;
            var rows = _all.Where(r =>
                ((r.Kind == "FullImmune" && full) ||
                 (r.Kind == "NonTargetImmune" && non) ||
                 (r.Kind == "MonsterEffectImmune" && mon) ||
                 (r.Kind == "DestroyImmune" && des)) &&
                (q.Length == 0 ||
                 r.Id.ToString().Contains(q) ||
                 (r.Name ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            GridAuto.ItemsSource = rows;
            TxtAutoCount.Text = "표시 " + rows.Count + " / 전체 " + _all.Count + "장";
        }

        private void OnRescan(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!CardDatabase.Instance.IsOpen)
                {
                    _result = null;
                    RebuildRows();
                    return;
                }
                CardDatabase.Instance.InvalidateAutoImmunity();
                _result = CardDatabase.Instance.ScanAutoImmunities();
                RebuildRows();
            }
            catch
            {
                _result = null;
                RebuildRows();
            }
        }

        private void OnClose(object sender, RoutedEventArgs e) => Close();
    }
}
