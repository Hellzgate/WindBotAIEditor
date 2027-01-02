using System.Linq;
using WindBotAIEditor.Services;
using Xunit;

namespace WindBotAIEditor.Tests
{
    /// <summary>
    /// MainWindow Undo/Redo 가 위임하는 Services.UndoHistory 순수 모델 검증
    /// (스냅샷 push/undo/redo · _savedIndex 기반 IsDirty 토글 · 상한 50 트리밍).
    /// </summary>
    public sealed class UndoStackTests
    {
        [Fact]
        public void Reset_Seeds_Initial_Snapshot_Not_Dirty()
        {
            var h = new UndoHistory();
            h.Reset("base");
            Assert.Equal(1, h.Count);
            Assert.Equal(0, h.Index);
            Assert.Equal(0, h.SavedIndex);
            Assert.False(h.CanUndo);
            Assert.False(h.CanRedo);
            Assert.False(h.IsDirty);
            Assert.Equal("base", h.Current);
        }

        [Fact]
        public void Capture_Pushes_Snapshots_And_UndoRedo_Toggles_Dirty()
        {
            var h = new UndoHistory();
            h.Reset("base");
            Assert.True(h.Capture("e1"));
            Assert.True(h.Capture("e2"));
            Assert.True(h.Capture("e3"));
            Assert.Equal(4, h.Count);
            Assert.Equal(3, h.Index);
            Assert.True(h.IsDirty);
            Assert.True(h.CanUndo);
            Assert.False(h.CanRedo);

            var steps = 0;
            while (h.TryPeekUndo(out var prev)) { h.MoveTo(prev); steps++; }
            Assert.Equal(3, steps);
            Assert.Equal(0, h.Index);
            Assert.False(h.IsDirty);          // 저장 지점(0) 복귀 → dirty false
            Assert.False(h.CanUndo);
            Assert.True(h.CanRedo);

            Assert.True(h.TryPeekRedo(out var next));
            h.MoveTo(next);
            Assert.Equal(1, h.Index);
            Assert.True(h.IsDirty);           // 저장 지점 벗어남 → dirty true
            Assert.Equal("e1", h.Current);
        }

        [Fact]
        public void Capture_Identical_Snapshot_Returns_False_And_Does_Not_Grow()
        {
            var h = new UndoHistory();
            h.Reset("same");
            Assert.False(h.Capture("same"));
            Assert.Equal(1, h.Count);
            Assert.Equal(0, h.Index);
        }

        [Fact]
        public void New_Edit_After_Undo_Trims_Redo_Tail_And_Keeps_Dirty()
        {
            var h = new UndoHistory();
            h.Reset("a");
            h.Capture("b");
            h.Capture("c");
            h.MoveTo(1);                      // b 로 Undo
            Assert.True(h.CanRedo);
            Assert.True(h.Capture("d"));      // 분기 편집 → redo 꼬리(c) 삭제
            Assert.Equal(3, h.Count);
            Assert.Equal(2, h.Index);
            Assert.False(h.CanRedo);
            Assert.True(h.IsDirty);
            Assert.Equal(new[] { "a", "b", "d" }, h.Snapshots.ToArray());
        }

        [Fact]
        public void RecordSaved_Moves_SavedIndex_Without_Clearing_Stack()
        {
            var h = new UndoHistory();
            h.Reset("base");
            h.Capture("edit1");
            Assert.True(h.IsDirty);
            h.RecordSaved("edit1");
            Assert.Equal(1, h.SavedIndex);
            Assert.False(h.IsDirty);
            Assert.Equal(2, h.Count);         // 저장 후에도 Undo 가능
            h.MoveTo(0);
            Assert.True(h.IsDirty);
            h.RecordSaved("base");            // 저장 지점을 과거로 이동해도 스택 유지
            Assert.Equal(0, h.SavedIndex);
            Assert.False(h.IsDirty);
            h.MoveTo(1);
            Assert.True(h.IsDirty);
            Assert.Equal("edit1", h.Current);
        }

        [Fact]
        public void RecordSaved_With_Mismatched_Snapshot_Appends_And_Saves_Tip()
        {
            var h = new UndoHistory();
            h.Reset("a");
            h.Capture("b");
            h.RecordSaved("b-formatted");     // 직렬화 문자열이 다르면 새 스냅샷으로 저장 지점 고정
            Assert.Equal(2, h.Index);
            Assert.Equal(2, h.SavedIndex);
            Assert.False(h.IsDirty);
            Assert.Equal("b-formatted", h.Current);
            Assert.Equal(3, h.Count);
        }

        [Fact]
        public void RecordSaved_When_Empty_Seeds_Stack()
        {
            var h = new UndoHistory();
            h.RecordSaved("seed");
            Assert.Equal(1, h.Count);
            Assert.Equal(0, h.Index);
            Assert.Equal(0, h.SavedIndex);
            Assert.False(h.IsDirty);
        }

        [Fact]
        public void MaxDepth_50_Trims_Oldest_And_Adjusts_SavedIndex()
        {
            var h = new UndoHistory();
            h.Reset("s0");
            for (var i = 1; i <= 55; i++) Assert.True(h.Capture("s" + i));
            Assert.Equal(50, h.Count);
            Assert.Equal(49, h.Index);
            Assert.Equal(50, h.MaxDepth);
            Assert.Equal("s6", h.Snapshots[0]);
            Assert.Equal("s55", h.Current);
            Assert.Equal(-1, h.SavedIndex);   // 저장 지점(s0)이 트리밍되어 제거됨
            Assert.True(h.IsDirty);
            Assert.True(h.CanUndo);
        }

        [Fact]
        public void MaxDepth_Trimming_Keeps_SavedIndex_Aligned_To_Snapshot()
        {
            var h = new UndoHistory(5);
            h.Reset("s0");
            h.Capture("s1");
            h.Capture("s2");
            h.Capture("s3");
            h.Capture("s4");                  // [s0..s4] count=5
            h.RecordSaved("s4");
            Assert.Equal(4, h.SavedIndex);
            Assert.False(h.IsDirty);
            h.Capture("s5");                  // s0 제거 → [s1..s5], saved 4→3 (s4)
            Assert.Equal(5, h.Count);
            Assert.Equal(3, h.SavedIndex);
            Assert.Equal(4, h.Index);
            Assert.True(h.IsDirty);
            h.Capture("s6");                  // s1 제거 → [s2..s6], saved 3→2 (s4)
            Assert.Equal(2, h.SavedIndex);
            Assert.Equal(4, h.Index);
            Assert.Equal("s4", h.SnapshotAt(h.SavedIndex));
            h.MoveTo(2);
            Assert.False(h.IsDirty);          // 저장 지점 스냅샷(s4)으로 복귀
            h.MoveTo(4);
            Assert.True(h.IsDirty);
        }

        [Fact]
        public void Save_Ahead_Of_Redo_Tail_Is_Cleared_When_Branch_Trims_Tail()
        {
            var h = new UndoHistory();
            h.Reset("a");
            h.Capture("b");
            h.Capture("c");
            h.MoveTo(2);
            h.RecordSaved("c");               // saved=2
            h.MoveTo(0);
            // 저장 지점(2)이 redo 꼬리(1,2)에 있음 — b 로 분기하면 saved 는 -1 로 무효화
            h.Capture("x");
            Assert.Equal(-1, h.SavedIndex);
            Assert.True(h.IsDirty);
            Assert.Equal(new[] { "a", "x" }, h.Snapshots.ToArray());
        }

        [Fact]
        public void Index_Bounds_And_Clear_Are_Safe()
        {
            var h = new UndoHistory();
            Assert.False(h.IsValidIndex(0));
            Assert.Null(h.SnapshotAt(0));
            Assert.False(h.MoveTo(0));
            Assert.False(h.TryPeekUndo(out _));
            Assert.False(h.TryPeekRedo(out _));
            h.Reset("a");
            Assert.False(h.MoveTo(1));
            Assert.False(h.MoveTo(-1));
            Assert.True(h.IsValidIndex(0));
            h.Clear();
            Assert.Equal(0, h.Count);
            Assert.Equal(-1, h.Index);
            Assert.Equal(-1, h.SavedIndex);
            Assert.False(h.CanUndo);
            Assert.False(h.CanRedo);
        }
    }
}
