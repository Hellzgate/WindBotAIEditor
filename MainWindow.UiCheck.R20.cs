using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Data.Sqlite;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;
using Condition = WindBotAIEditor.Models.Condition;

namespace WindBotAIEditor
{
    /// <summary>
    /// R20 항목 3(Ctrl+Z/Y Undo·Redo) · 항목 9(FilterExtraRelease / 별칭 / myEffectDestructibleCount / RevealMinPicked + SelectYesNo optionDesc) ·
    /// 항목 5(SmartMonsterRepos SrHasPendingRepos) --uicheck 검증. 모두 검사 후 원상 복구한다.
    /// </summary>
    public partial class MainWindow
    {
        private string _r20Metrics = "";
        public string R20Metrics => _r20Metrics;
        private readonly List<string> _r20MetricList = new();
        private void AddR20Metric(string s) { _r20MetricList.Add(s); _r20Metrics = string.Join(" ", _r20MetricList); }

        private static string R20ProbeDir()
        {
            var root = Directory.Exists("D:\\")
                ? Path.Combine("D:\\", "rea-out", "_probe", "r20", "build", "w3a_verify", "uicheck_tmp")
                : Path.Combine(Path.GetTempPath(), "WindBotAIEditor_r20_uicheck");
            Directory.CreateDirectory(root);
            return root;
        }

        /// <summary>R20 undoRedo: 스냅샷 push/undo/redo · _savedUndoIndex IsDirty 토글 · 상한 50 트리밍 · 컬렉션 복원.</summary>
        public List<string> VerifyUndoRedoUi()
        {
            var problems = new List<string>();
            var oldProject = _project;
            var oldProfile = _profile;
            var oldDirty = _isDirty;
            var probeRoot = Path.Combine(R20ProbeDir(), "undo_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(probeRoot);
                _project = new WindBotProject(probeRoot);
                ApplyProfile(new AiProfile { Engine = "R20UndoProbe", Description = "base" });
                ClearDirty();
                ResetUndoStack();
                if (UndoStackCount != 1 || UndoIndex != 0 || IsDirty)
                    problems.Add("r20 undo: 초기 시드 실패 (count=" + UndoStackCount + ", idx=" + UndoIndex + ", dirty=" + IsDirty + ")");

                // ① 연속 3회 편집 → Ctrl+Z 3회 → IsDirty == false
                TxtEngineDesc.Text = "edit1";
                FlushUndoCapture();
                TxtEngineDesc.Text = "edit2";
                FlushUndoCapture();
                TxtEngineDesc.Text = "edit3";
                FlushUndoCapture();
                if (UndoStackCount != 4 || UndoIndex != 3) problems.Add("r20 undo: 3회 편집 후 스택 " + UndoStackCount + "/" + UndoIndex + " (4/3 기대)");
                if (!IsDirty) problems.Add("r20 undo: 편집 후 IsDirty=false");
                if (!TryUndo() || !TryUndo() || !TryUndo()) problems.Add("r20 undo: 3회 Undo 실패");
                if ((TxtEngineDesc.Text ?? "") != "base") problems.Add("r20 undo: 3회 Undo 후 값 '" + TxtEngineDesc.Text + "' (base 기대)");
                if (IsDirty) problems.Add("r20 undo: 저장 지점 복귀 후 IsDirty=true");
                if (CanUndo) problems.Add("r20 undo: 초기에서 CanUndo=true");

                // ② Ctrl+Y 1회 → IsDirty == true
                if (!TryRedo()) problems.Add("r20 undo: Redo 실패");
                if ((TxtEngineDesc.Text ?? "") != "edit1") problems.Add("r20 undo: Redo 값 '" + TxtEngineDesc.Text + "' (edit1 기대)");
                if (!IsDirty) problems.Add("r20 undo: Redo 후 IsDirty=false");

                // ③ 저장 후 Ctrl+Z → dirty true, 재 Ctrl+Y → dirty false
                if (!SaveProfileObject(CurrentProfile(), out var saveErr))
                    problems.Add("r20 undo: 저장 실패 — " + saveErr);
                else
                {
                    if (IsDirty) problems.Add("r20 undo: 저장 직후 IsDirty=true");
                    if (!TryUndo()) problems.Add("r20 undo: 저장 후 Undo 실패");
                    if (!IsDirty) problems.Add("r20 undo: 저장 후 Undo 인데 IsDirty=false");
                    if (!TryRedo()) problems.Add("r20 undo: 저장 지점 Redo 실패");
                    if (IsDirty) problems.Add("r20 undo: 저장 지점 Redo 후 IsDirty=true");
                }

                // Redo 꼬리 삭제 + 저장 지점 이후 분기 dirty 유지
                TryUndo();
                TxtEngineDesc.Text = "branch";
                FlushUndoCapture();
                if (CanRedo) problems.Add("r20 undo: 새 편집 후에도 redo 꼬리 잔존");
                if (!IsDirty) problems.Add("r20 undo: 저장 지점 이후 새 편집인데 IsDirty=false");

                // ④ 55회 연속 편집 → 상한 50
                ResetUndoStack();
                for (var i = 1; i <= 55; i++)
                {
                    TxtEngineDesc.Text = "bulk" + i;
                    FlushUndoCapture();
                }
                if (UndoStackCount != 50) problems.Add("r20 undo: 55회 편집 후 스택 " + UndoStackCount + " (50 기대)");
                if (UndoIndex != 49) problems.Add("r20 undo: 트리밍 후 인덱스 " + UndoIndex + " (49 기대)");
                if (!CanUndo) problems.Add("r20 undo: 트리밍 후 CanUndo=false");

                // ⑤ 컬렉션 변경(DataGrid 행) 스냅샷 복원
                ResetUndoStack();
                var before = _actions.Count;
                _actions.Add(new ActionRule { Type = "Summon" });
                FlushUndoCapture();
                if (_actions.Count != before + 1) problems.Add("r20 undo: 행 추가 미반영");
                if (!TryUndo()) problems.Add("r20 undo: 컬렉션 Undo 실패");
                if (_actions.Count != before) problems.Add("r20 undo: 컬렉션 Undo 후 행 수 " + _actions.Count + " (기대 " + before + ")");
                if (IsDirty) problems.Add("r20 undo: 컬렉션 Undo 후 IsDirty=true");

                AddR20Metric("undoRedo=OK(cap=" + UndoStackCount + ",max=50)");
            }
            catch (Exception ex)
            {
                problems.Add("r20 undo: 예외 " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    _suppressDirty = true;
                    _project = oldProject;
                    if (oldProfile != null) ApplyProfile(oldProfile);
                    _suppressDirty = false;
                    _undoCapturePending = false;
                    ResetUndoStack();
                    _isDirty = oldDirty;
                    UpdateProfilePath();
                }
                catch { }
            }
            return problems;
        }

        /// <summary>R20 editorDsl: 항목 9의 4종 + 항목 5 SmartMonsterRepos 코드젠 · 별칭 인덱스(datas.alias) 검증.</summary>
        public List<string> VerifyEditorDslR20Ui()
        {
            var problems = new List<string>();
            var cdbPaths = CardDatabase.Instance.Paths.ToList();
            var probeDir = Path.Combine(R20ProbeDir(), "alias_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var dbPath = Path.Combine(probeDir, "r20_alias_probe.cdb");
            try
            {
                Directory.CreateDirectory(probeDir);

                // 1) myEffectDestructibleCount: ConditionKind 노출 + 코드젠(legacy/iceygo) + destructibleImmuneCards 반영
                if (!ConditionKind.All.Any(k => k.Id == "myEffectDestructibleCount"))
                    problems.Add("r20 dsl: ConditionKind.All 에 myEffectDestructibleCount 없음");
                else if ((ConditionKind.Find("myEffectDestructibleCount").Label ?? "").IndexOf("효과로 파괴", StringComparison.Ordinal) < 0)
                    problems.Add("r20 dsl: myEffectDestructibleCount 라벨 이상");
                var pEff = new AiProfile { Engine = "probeR20EffDestr", DestructibleImmuneCards = new List<int> { 12345678 } };
                pEff.Choices.Add(new ChoiceRule
                {
                    On = "SelectOption", WhenCard = 40235813, OptionDesc = 42190307852290, OptionIndex = 1, Pick = "firstAvailable",
                    Conditions = new List<Condition> { new Condition { Kind = "myEffectDestructibleCount", Op = "==", Value = 0 } }
                });
                foreach (var target in new[] { BuildTarget.Legacy, BuildTarget.Iceygo })
                {
                    var src = RuleCodeGen.Generate(pEff, target);
                    var ok = src.IndexOf("CountMyEffectDestructible() == 0", StringComparison.Ordinal) >= 0
                             && src.IndexOf("private bool IsMyMonsterEffectDestructible(ClientCard m)", StringComparison.Ordinal) >= 0
                             && src.IndexOf("private int CountMyEffectDestructible()", StringComparison.Ordinal) >= 0
                             && src.IndexOf("Array.BinarySearch(AutoFullImmune, m.Id)", StringComparison.Ordinal) >= 0
                             && src.IndexOf("Array.BinarySearch(AutoDestroyImmune, m.Id)", StringComparison.Ordinal) >= 0
                             && src.IndexOf("Array.BinarySearch(AutoMonsterEffectImmune, m.Id)", StringComparison.Ordinal) >= 0
                             && src.IndexOf("IsDestructionImmune(m)", StringComparison.Ordinal) >= 0
                             && src.IndexOf("c.IsCode(12345678)", StringComparison.Ordinal) >= 0;
                    if (!ok) problems.Add("r20 dsl: myEffectDestructibleCount 생성 누락 (" + target + ")");
                }
                var pPlain = new AiProfile { Engine = "probeR20Plain" };
                var plainSrc = RuleCodeGen.Generate(pPlain);
                if (plainSrc.IndexOf("CountMyEffectDestructible", StringComparison.Ordinal) >= 0
                    || plainSrc.IndexOf("_unselectPicked", StringComparison.Ordinal) >= 0)
                    problems.Add("r20 dsl: 미사용 프로필에 신규 헬퍼가 방출됨(0-diff 위반)");

                // 2) FilterExtraRelease Controller == 0
                var pProtect = new AiProfile { Engine = "probeR20Protect", FreePlayProtectExtra = true };
                foreach (var target in new[] { BuildTarget.Legacy, BuildTarget.Iceygo })
                {
                    var src = RuleCodeGen.Generate(pProtect, target);
                    if (src.IndexOf("cards[i].Controller != 0 || !IsExtraDeckMonster(cards[i])", StringComparison.Ordinal) < 0)
                        problems.Add("r20 dsl: FilterExtraRelease Controller==0 라인 누락 (" + target + ")");
                    if (src.IndexOf("if (!IsExtraDeckMonster(cards[i])) keep.Add(cards[i]);", StringComparison.Ordinal) >= 0)
                        problems.Add("r20 dsl: FilterExtraRelease 구버전 라인 잔존 (" + target + ")");
                }

                // 3) SelectYesNo optionDesc (legacy raw64 / iceygo ConvertDesc64)
                var pYes = new AiProfile { Engine = "probeR20YesNo" };
                pYes.Choices.Add(new ChoiceRule
                {
                    On = "SelectYesNo", WhenCard = 9362643, YesNo = false, OptionDesc = 9817441566723
                });
                var yesLegacy = RuleCodeGen.Generate(pYes, BuildTarget.Legacy);
                if (yesLegacy.IndexOf("desc == 9817441566723", StringComparison.Ordinal) < 0)
                    problems.Add("r20 dsl: SelectYesNo optionDesc legacy 리터럴 누락");
                var converted = IceygoDesc.ConvertDesc64(9817441566723);
                var yesIce = RuleCodeGen.Generate(pYes, BuildTarget.Iceygo);
                if (yesIce.IndexOf("desc == " + converted, StringComparison.Ordinal) < 0)
                    problems.Add("r20 dsl: SelectYesNo optionDesc iceygo ConvertDesc64 리터럴 누락 (기대 " + converted + ")");

                // 4) RevealLimit + RevealMinPicked finish (카운터 · 리셋 · 증가)
                var pRev = new AiProfile { Engine = "probeR20Reveal" };
                pRev.Choices.Add(new ChoiceRule
                {
                    On = "SelectCard", Pick = "finish", WhenCard = 70088809, WhenHint = 526, WhenMax = 1,
                    RevealLimit = 1, RevealMinPicked = 1, Priority = 1
                });
                pRev.Choices.Add(new ChoiceRule
                {
                    On = "SelectCard", Pick = "codeMatch", Card = 93125329, WhenCard = 70088809, WhenHint = 526, WhenMax = 1, Priority = 2
                });
                foreach (var target in new[] { BuildTarget.Legacy, BuildTarget.Iceygo })
                {
                    var src = RuleCodeGen.Generate(pRev, target);
                    var ok = src.IndexOf("private int _unselectPicked = 0;", StringComparison.Ordinal) >= 0
                             && src.IndexOf("_unselectPicked >= 1", StringComparison.Ordinal) >= 0
                             && src.IndexOf("cards != null && cards.Count <= 1", StringComparison.Ordinal) >= 0
                             && src.IndexOf("min == 1 && !cancelable) _unselectPicked = 0;", StringComparison.Ordinal) >= 0
                             && src.IndexOf("_unselectPicked++;", StringComparison.Ordinal) >= 0;
                    if (!ok) problems.Add("r20 dsl: RevealMinPicked/RevealLimit 생성 누락 (" + target + ")");
                }

                // 5) SmartMonsterRepos: SmartMonsterReposFor/SrHasPendingRepos + GoToBattlePhase 가드
                var pSmart = new AiProfile
                {
                    Engine = "probeR20Smart", SmartRepos = true, ReposMinAttack = 1500,
                    ReposLethalOnlyCards = new List<int> { 9484285 }, ReposKeepDefenseCards = new List<int> { 1686814 }
                };
                foreach (var target in new[] { BuildTarget.Legacy, BuildTarget.Iceygo })
                {
                    var src = RuleCodeGen.Generate(pSmart, target);
                    var ok = src.IndexOf("private bool SmartMonsterReposFor(ClientCard target)", StringComparison.Ordinal) >= 0
                             && src.IndexOf("return SmartMonsterReposFor(Card);", StringComparison.Ordinal) >= 0
                             && src.IndexOf("private bool SrHasPendingRepos()", StringComparison.Ordinal) >= 0
                             && src.IndexOf("Enemy.GetMonsterCount() == 0 && !SrHasPendingRepos()", StringComparison.Ordinal) >= 0
                             && src.IndexOf("id == 9484285", StringComparison.Ordinal) >= 0
                             && src.IndexOf("id == 1686814", StringComparison.Ordinal) >= 0;
                    if (!ok) problems.Add("r20 dsl: SmartRepos SrHasPendingRepos 가드 생성 누락 (" + target + ")");
                }
                var smartOff = RuleCodeGen.Generate(pPlain);
                if (smartOff.IndexOf("SmartMonsterRepos", StringComparison.Ordinal) >= 0
                    || smartOff.IndexOf("SrHasPendingRepos", StringComparison.Ordinal) >= 0)
                    problems.Add("r20 dsl: smartRepos=false 프로필에 SmartRepos 가드 방출됨");

                // 6) datas.alias union-find + 24203749/24203750 별칭 선택지 매칭
                using (var conn = new SqliteConnection("Data Source=" + dbPath))
                {
                    conn.Open();
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "CREATE TABLE texts(id INTEGER PRIMARY KEY, name TEXT, desc TEXT);" +
                                           "CREATE TABLE datas(id INTEGER PRIMARY KEY, alias INTEGER, type INTEGER);" +
                                           "INSERT INTO texts(id,name,desc) VALUES(24203749,'The Great Gallant Bandit','');" +
                                           "INSERT INTO texts(id,name,desc) VALUES(24203750,'The Great Gallant Bandit','');" +
                                           "INSERT INTO texts(id,name,desc) VALUES(101402027,'천하독보의 대의적','');" +
                                           "INSERT INTO datas(id,alias,type) VALUES(24203749,0,1);" +
                                           "INSERT INTO datas(id,alias,type) VALUES(24203750,24203749,1);" +
                                           "INSERT INTO datas(id,alias,type) VALUES(101402027,24203749,1);";
                        cmd.ExecuteNonQuery();
                    }
                }
                CardDatabase.Instance.OpenMany(new[] { dbPath });
                if (!CardDatabase.Instance.IsOpen) problems.Add("r20 dsl: 합성 CDB 열기 실패");
                CardDatabase.Instance.InvalidateAliases();
                var aliases = CardDatabase.Instance.AliasesOf(24203750);
                if (!aliases.Contains(24203749) || !aliases.Contains(24203750))
                    problems.Add("r20 dsl: datas.alias 별칭 병합 실패 [" + string.Join(",", aliases) + "]");
                var pAlias = new AiProfile { Engine = "probeR20Alias" };
                pAlias.Choices.Add(new ChoiceRule
                {
                    On = "SelectCard", Pick = "firstAvailable", WhenCard = 24203750, WhenHint = 576, WhenMax = 1, Priority = 1
                });
                foreach (var target in new[] { BuildTarget.Legacy, BuildTarget.Iceygo })
                {
                    var src = RuleCodeGen.Generate(pAlias, target);
                    if (src.IndexOf("IsCode(24203749)", StringComparison.Ordinal) < 0
                        || src.IndexOf("IsCode(24203750)", StringComparison.Ordinal) < 0)
                        problems.Add("r20 dsl: 24203749/24203750 별칭 선택지 확장 누락 (" + target + ")");
                }

                AddR20Metric("editorDsl=OK(alias=" + aliases.Count + ",yes=" + converted + ")");
            }
            catch (Exception ex)
            {
                problems.Add("r20 dsl: 예외 " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                try
                {
                    if (cdbPaths.Count > 0) CardDatabase.Instance.OpenMany(cdbPaths);
                    else CardDatabase.Instance.Close();
                    CardDatabase.Instance.InvalidateAliases();
                }
                catch { }
            }
            return problems;
        }
    }
}
