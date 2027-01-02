using System;
using System.Collections.Generic;

namespace WindBotAIEditor.Services
{
    /// <summary>
    /// R20 항목 3 / 11: JSON 스냅샷 Undo/Redo 스택의 순수 상태 모델 (WPF 무관 · xUnit 직접 검증).
    /// <para>MainWindow 의 _undoStack/_undoIndex/_savedUndoIndex 로직을 그대로 옮긴 것으로,
    /// Capture/RecordSaved 의 redo 꼬리 삭제 · 상한(MaxDepth) 트리밍 · savedIndex 보정 의미가 동일하다.</para>
    /// </summary>
    public sealed class UndoHistory
    {
        public const int DefaultMaxDepth = 50;

        private readonly List<string> _stack = new List<string>();
        private int _index = -1;
        private int _savedIndex = -1;

        public UndoHistory(int maxDepth = DefaultMaxDepth)
        {
            MaxDepth = maxDepth > 0 ? maxDepth : DefaultMaxDepth;
        }

        public int MaxDepth { get; }
        public int Count => _stack.Count;
        public int Index => _index;
        public int SavedIndex => _savedIndex;
        public bool CanUndo => _index > 0;
        public bool CanRedo => _index >= 0 && _index < _stack.Count - 1;
        /// <summary>현재 인덱스가 저장 지점(_savedIndex)과 다르면 true.</summary>
        public bool IsDirty => _index != _savedIndex;
        public string? Current => IsValidIndex(_index) ? _stack[_index] : null;
        public IReadOnlyList<string> Snapshots => _stack;

        public bool IsValidIndex(int index) => index >= 0 && index < _stack.Count;

        public string? SnapshotAt(int index) => IsValidIndex(index) ? _stack[index] : null;

        /// <summary>로드/프로필 전환 직후 기준 스냅샷 1건으로 초기화(저장 지점 = 0).</summary>
        public void Reset(string snapshot)
        {
            _stack.Clear();
            _stack.Add(snapshot);
            _index = 0;
            _savedIndex = 0;
        }

        /// <summary>초기화 실패/빈 상태 (-1/-1).</summary>
        public void Clear()
        {
            _stack.Clear();
            _index = -1;
            _savedIndex = -1;
        }

        /// <summary>
        /// 새 스냅샷 push. 직전 스냅샷과 같으면 false(변화 없음). redo 꼬리 삭제 + MaxDepth 상한 트리밍.
        /// 인덱스가 비어 있던(-1) 경우 savedIndex 는 건드리지 않는다(기존 MainWindow 동작 보존).
        /// </summary>
        public bool Capture(string snapshot)
        {
            if (IsValidIndex(_index) && string.Equals(_stack[_index], snapshot, StringComparison.Ordinal))
                return false;
            if (_index < 0)
            {
                _stack.Clear();
                _stack.Add(snapshot);
                _index = 0;
                return true;
            }
            if (_index < _stack.Count - 1)
            {
                if (_savedIndex > _index) _savedIndex = -1;   // 저장 지점이 redo 꼬리에서 잘림
                _stack.RemoveRange(_index + 1, _stack.Count - _index - 1);
            }
            _stack.Add(snapshot);
            TrimExcess();
            _index = _stack.Count - 1;
            return true;
        }

        /// <summary>저장 성공 직후: 현재/저장 스냅샷을 기준으로 savedIndex 만 갱신한다(스택 유지 · Undo 가능).</summary>
        public void RecordSaved(string snapshot)
        {
            if (IsValidIndex(_index) && string.Equals(_stack[_index], snapshot, StringComparison.Ordinal))
            {
                _savedIndex = _index;
                return;
            }
            if (_index < 0)
            {
                _stack.Clear();
                _stack.Add(snapshot);
                _index = 0;
                _savedIndex = 0;
                return;
            }
            if (_index < _stack.Count - 1)
            {
                if (_savedIndex > _index) _savedIndex = -1;
                _stack.RemoveRange(_index + 1, _stack.Count - _index - 1);
            }
            _stack.Add(snapshot);
            TrimExcess();
            _index = _stack.Count - 1;
            _savedIndex = _index;
        }

        public bool TryPeekUndo(out int nextIndex)
        {
            if (_index > 0) { nextIndex = _index - 1; return true; }
            nextIndex = _index;
            return false;
        }

        public bool TryPeekRedo(out int nextIndex)
        {
            if (_index >= 0 && _index < _stack.Count - 1) { nextIndex = _index + 1; return true; }
            nextIndex = _index;
            return false;
        }

        public bool MoveTo(int index)
        {
            if (!IsValidIndex(index)) return false;
            _index = index;
            return true;
        }

        private void TrimExcess()
        {
            var excess = _stack.Count - MaxDepth;
            if (excess <= 0) return;
            _stack.RemoveRange(0, excess);
            if (_savedIndex >= 0)
            {
                _savedIndex -= excess;
                if (_savedIndex < 0) _savedIndex = -1;
            }
        }
    }
}
