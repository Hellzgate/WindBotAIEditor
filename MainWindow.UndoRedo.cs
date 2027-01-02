using System;
using System.Collections.Generic;
using System.Text.Json;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;

namespace WindBotAIEditor
{
    /// <summary>
    /// R20 항목 3 / 11: MainWindow 에서 분리한 Undo/Redo 블록 (partial).
    /// 스택 상태 자체는 Services.UndoHistory(순수 모델)에 위임하고, WPF 프로필 적용/직렬화만 담당한다.
    /// </summary>
    public partial class MainWindow
    {
        // ===== R20 항목 3: JSON 스냅샷 기반 Undo/Redo (Ctrl+Z / Ctrl+Y · Ctrl+Shift+Z) =====
        private readonly UndoHistory _undoHistory = new UndoHistory(UndoMaxDepth);
        private bool _undoBusy;
        private bool _undoCapturePending;
        private const int UndoMaxDepth = 50;
        public bool CanUndo => _undoHistory.CanUndo;
        public bool CanRedo => _undoHistory.CanRedo;
        public int UndoStackCount => _undoHistory.Count;
        public int UndoIndex => _undoHistory.Index;

        // ===== R20 항목 3: Undo/Redo 구현 =====

        private string SerializeProfileForUndo()
            => JsonSerializer.Serialize(CurrentProfile(), WindBotProject.JsonOpts);

        /// <summary>로드/프로필 전환 직후 기준 스냅샷 1건으로 스택을 초기화한다 (dirty 아님).</summary>
        private void ResetUndoStack()
        {
            if (_undoBusy) return;
            _undoCapturePending = false;
            try { CommitGrids(); } catch { }
            try
            {
                var snap = SerializeProfileForUndo();
                _undoHistory.Reset(snap);
            }
            catch
            {
                _undoHistory.Clear();
            }
        }

        private void ScheduleUndoCapture()
        {
            if (_undoCapturePending) return;
            _undoCapturePending = true;
            if (HeadlessMode) return;   // 헤드리스 --uicheck 는 FlushUndoCapture() 로 동기 실행
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_undoCapturePending) FlushUndoCapture();
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        /// <summary>예약된 편집 캡처를 즉시 실행한다 (DataGrid 셀 편집은 CommitGrids 후 직렬화).</summary>
        public void FlushUndoCapture()
        {
            _undoCapturePending = false;
            CaptureUndoSnapshot();
        }

        private void CaptureUndoSnapshot()
        {
            if (_suppressDirty || _undoBusy) return;
            try { CommitGrids(); } catch { }
            string snap;
            try { snap = SerializeProfileForUndo(); }
            catch { return; }
            if (!_undoHistory.Capture(snap))
                return;   // 프로필 스냅샷은 그대로(사이드 패널 등 별도 문서 변경만 있는 경우)
            _isDirty = _undoHistory.IsDirty;
            UpdateProfilePath();
        }

        /// <summary>저장 성공 직후: 현재 스냅샷을 기준으로 savedIndex 만 갱신한다 (스택 유지 · Undo 가능).</summary>
        private void RecordSavedUndoState(AiProfile p)
        {
            if (_undoBusy) return;
            _undoCapturePending = false;
            string snap;
            try { snap = JsonSerializer.Serialize(p, WindBotProject.JsonOpts); }
            catch { return; }
            _undoHistory.RecordSaved(snap);
        }

        public bool TryUndo()
        {
            if (_undoBusy || !_undoHistory.CanUndo) return false;
            if (_undoCapturePending) FlushUndoCapture();
            if (!_undoHistory.TryPeekUndo(out var nextIdx)) return false;
            ApplyUndoIndex(nextIdx);
            return true;
        }

        public bool TryRedo()
        {
            if (_undoBusy) return false;
            if (_undoCapturePending) FlushUndoCapture();
            if (!_undoHistory.TryPeekRedo(out var nextIdx)) return false;
            ApplyUndoIndex(nextIdx);
            return true;
        }

        private void ApplyUndoIndex(int nextIdx)
        {
            if (!_undoHistory.IsValidIndex(nextIdx)) return;
            try { CommitGrids(); } catch { }
            _undoBusy = true;
            try
            {
                var snapJson = _undoHistory.SnapshotAt(nextIdx);
                if (snapJson == null) return;
                var snap = JsonSerializer.Deserialize<AiProfile>(snapJson, WindBotProject.JsonOpts);
                if (snap == null) return;
                ApplyProfile(snap);
                _undoHistory.MoveTo(nextIdx);
                _isDirty = _undoHistory.IsDirty;
                UpdateProfilePath();
            }
            finally
            {
                _undoBusy = false;
            }
        }
    }
}
