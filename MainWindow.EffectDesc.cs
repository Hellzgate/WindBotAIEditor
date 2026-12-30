using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using WindBotAIEditor.Services;

namespace WindBotAIEditor
{
    /// <summary>
    /// B-45: 효과번호(desc) 후보 카탈로그 — 5분 자동 갱신 + [효과번호 갱신] 버튼.
    /// 후보 = 카드 Lua(SetDescription) + duel-log 관측(activate … desc=).
    /// 2026-12-22 (P2-4): 초기/주기 EffectDescCatalog.Refresh 를 Task.Run 백그라운드에서 계산하고
    /// 결과 컬렉션 반영은 UI 스레드(Dispatcher)에서 한다 — UI 스레드의 대용량 Lua/로그 읽기 제거.
    /// </summary>
    public partial class MainWindow
    {
        private DispatcherTimer? _descTimer;
        private int _descRefreshBusy;   // 0 = idle, 1 = background refresh running

        private void StartEffectDescTimer()
        {
            try
            {
                EffectDescCatalog.Instance.LoadCache();
                if (_descTimer == null && !HeadlessMode)
                {
                    _descTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
                    _descTimer.Tick += delegate { RefreshEffectDescs(true); };
                    _descTimer.Start();
                }
                RefreshEffectDescs(true);
            }
            catch { /* 카탈로그 실패는 앱 동작에 영향 없음 */ }
        }

        private void OnRefreshEffectDescs(object sender, RoutedEventArgs e) => RefreshEffectDescs(false);

        private List<int> CollectEffectDescCardIds()
        {
            var ids = new List<int>();
            foreach (var a in _actions) if (a.Card > 0) ids.Add(a.Card);
            foreach (var c in _choices)
            {
                if (c.Card > 0) ids.Add(c.Card);
                if (c.WhenCard > 0) ids.Add(c.WhenCard);
            }
            foreach (var f in _forbids) if (f.Card > 0) ids.Add(f.Card);
            foreach (var t in _triggers) if (t.Card > 0) ids.Add(t.Card);
            foreach (var o in _opps)
            {
                if (o.Card > 0) ids.Add(o.Card);
                if (o.ResponseCard > 0) ids.Add(o.ResponseCard);
            }
            return ids;
        }

        private List<long> CollectUsedEffectDescValues()
        {
            var used = new List<long>();
            foreach (var a in _actions) if (a.EffectDesc >= 0) used.Add(a.EffectDesc);
            foreach (var f in _forbids) if (f.EffectDesc >= 0) used.Add(f.EffectDesc);
            return used;
        }

        private void RefreshEffectDescs(bool silent)
        {
            try
            {
                // UI 스레드에서 현재 규칙의 카드 ID/사용값 스냅샷만 뜬다 (컬렉션 열거는 UI 스레드에서 안전).
                var ids = CollectEffectDescCardIds();
                var used = CollectUsedEffectDescValues();
                var root = App.EdoproRoot ?? "";

                // HeadlessMode(--uicheck 등)는 결정적 검증을 위해 동기 실행 (DispatcherTimer 없음).
                if (HeadlessMode)
                {
                    ApplyEffectDescRefreshSync(root, ids, used, silent);
                    return;
                }

                if (Interlocked.Exchange(ref _descRefreshBusy, 1) == 1) return;   // 이미 갱신 중이면 중복 실행 생략

                Task.Run(() =>
                {
                    EffectDescCatalog? bg = null;
                    string? error = null;
                    try
                    {
                        // 별도 카탈로그 인스턴스에서 I/O·Lua 스캔을 수행한다(원본 ObservableCollection 은 UI 스레드에서만 수정).
                        bg = new EffectDescCatalog();
                        bg.LoadCache();
                        bg.Refresh(root, ids);
                    }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                    }

                    try
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try
                            {
                                if (bg != null) ApplyBackgroundEffectDesc(bg, used, silent);
                                else if (!silent) Status("효과번호 갱신 실패: " + error);
                            }
                            catch (Exception ex)
                            {
                                if (!silent) Status("효과번호 갱신 실패: " + ex.Message);
                            }
                            finally
                            {
                                Interlocked.Exchange(ref _descRefreshBusy, 0);
                            }
                        }));
                    }
                    catch
                    {
                        Interlocked.Exchange(ref _descRefreshBusy, 0);
                    }
                });
            }
            catch (Exception ex)
            {
                if (!silent) Status("효과번호 갱신 실패: " + ex.Message);
            }
        }

        /// <summary>HeadlessMode 동기 경로 — 기존 동작을 그대로 UI(호출) 스레드에서 수행.</summary>
        private void ApplyEffectDescRefreshSync(string root, List<int> ids, List<long> used, bool silent)
        {
            EffectDescCatalog.Instance.Refresh(root, ids);
            EffectDescCatalog.Instance.EnsureValues(used);
            RefreshDestructCandidates();
            if (!silent) Status("효과번호 후보: " + EffectDescCatalog.Instance.Status);
        }

        /// <summary>Task.Run 결과를 UI 스레드에서 원본 컬렉션에 반영한다 (항목 유지·라벨 갱신·누락 추가).</summary>
        private void ApplyBackgroundEffectDesc(EffectDescCatalog bg, List<long> used, bool silent)
        {
            var target = EffectDescCatalog.Instance.Items;
            if (target.Count == 0 || target[0].Value != -1)
                target.Insert(0, new EffectDescOption { Value = -1, Label = "—" });

            foreach (var src in bg.Items)
            {
                if (src.Value == -1) continue;
                var hit = false;
                foreach (var cur in target)
                {
                    if (cur.Value != src.Value) continue;
                    if (cur.Label != src.Label) cur.Label = src.Label;
                    hit = true;
                    break;
                }
                if (!hit) target.Add(new EffectDescOption { Value = src.Value, Label = src.Label });
            }

            // 규칙에 이미 쓰인 효과번호도 목록에 있게 (콤보가 빈칸으로 보이지 않도록)
            EffectDescCatalog.Instance.EnsureValues(used);
            RefreshDestructCandidates();   // 2026-11-01: 파괴 실패 후보(duel-log destruct-fail)도 같이 갱신
            if (!silent) Status("효과번호 후보: " + bg.Status);
        }
    }
}
