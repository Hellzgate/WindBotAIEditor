using System;

namespace WindBotAIEditor.Models
{
    /// <summary>
    /// R17: 현재 런타임 <c>Executors\_src\*.rules.json</c> 원클릭 프로필 피커 항목.
    /// <c>CmbProjectProfiles</c> 바인딩용(DisplayMemberPath=DisplayName · ToolTip=ToolTipText).
    /// </summary>
    public sealed class ProfileEntry
    {
        /// <summary>표시 이름 — 파일명에서 <c>.rules.json</c> 을 뺀 클래스명 (예: SunGodTimeWizardExecutor).</summary>
        public string DisplayName { get; set; } = "";

        /// <summary>실제 파일 경로 (절대).</summary>
        public string FullPath { get; set; } = "";

        public string FileName { get; set; } = "";

        public long SizeBytes { get; set; }

        public DateTime LastWrite { get; set; }

        /// <summary>툴팁 — 파일명 · 크기 · 수정시각 · 전체 경로 · 포터블 번들 사본 안내.</summary>
        public string ToolTipText { get; set; } = "";

        public override string ToString() => DisplayName;
    }
}
