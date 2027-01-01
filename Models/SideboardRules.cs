using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace WindBotAIEditor.Models
{
    /// <summary>
    /// R16: iceygo BO3 자동 사이딩 규칙 문서 — 실측 <c>Sideboard.cs</c> 스키마 v1 과 1:1.
    /// <para>⚠ JSON 키는 반드시 <c>schemaVersion / enabled / rules / id / when / swaps</c>,
    /// <c>when.{matchGame, previousResult, previousWentFirst, opponentSignalsAny, opponentSignalsMin, opponentNameContains}</c>,
    /// <c>swaps[].{out, in, count}</c> 를 사용한다. (minGame/lastResult/minSignalCount 금지)</para>
    /// <para>선택 필드는 null 이면 직렬화하지 않는다(기존 파일 무손실 왕복).</para>
    /// </summary>
    public sealed class SideboardDocument
    {
        public const int CurrentVersion = 1;

        public int SchemaVersion { get; set; } = CurrentVersion;
        public bool Enabled { get; set; } = true;
        public List<SideboardRule> Rules { get; set; } = new();

        [JsonIgnore]
        public bool IsSchemaSupported => SchemaVersion == CurrentVersion;

        public SideboardDocument DeepClone()
        {
            return new SideboardDocument
            {
                SchemaVersion = SchemaVersion,
                Enabled = Enabled,
                Rules = SideboardRulesServiceShim.CloneRules(Rules)
            };
        }
    }

    public sealed class SideboardRule
    {
        public string Id { get; set; } = "";
        public SideboardWhen? When { get; set; }
        public List<SideboardSwap> Swaps { get; set; } = new();

        public SideboardRule DeepClone()
        {
            var copy = new SideboardRule
            {
                Id = Id,
                When = When == null ? null : When.DeepClone(),
                Swaps = new List<SideboardSwap>()
            };
            if (Swaps != null)
                foreach (var s in Swaps)
                    if (s != null) copy.Swaps.Add(s.DeepClone());
            return copy;
        }
    }

    public sealed class SideboardWhen
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<int>? MatchGame { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? PreviousResult { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<bool>? PreviousWentFirst { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<int>? OpponentSignalsAny { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? OpponentSignalsMin { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? OpponentNameContains { get; set; }

        public SideboardWhen DeepClone()
        {
            return new SideboardWhen
            {
                MatchGame = MatchGame == null ? null : new List<int>(MatchGame),
                PreviousResult = PreviousResult == null ? null : new List<string>(PreviousResult),
                PreviousWentFirst = PreviousWentFirst == null ? null : new List<bool>(PreviousWentFirst),
                OpponentSignalsAny = OpponentSignalsAny == null ? null : new List<int>(OpponentSignalsAny),
                OpponentSignalsMin = OpponentSignalsMin,
                OpponentNameContains = OpponentNameContains
            };
        }
    }

    public sealed class SideboardSwap
    {
        [JsonPropertyName("out")]
        public int Out { get; set; }

        [JsonPropertyName("in")]
        public int In { get; set; }

        public int Count { get; set; } = 1;

        public SideboardSwap DeepClone()
        {
            return new SideboardSwap { Out = Out, In = In, Count = Count };
        }
    }
}

namespace WindBotAIEditor.Models
{
    /// <summary>DeepClone 보조 — Models 가 Services 를 직접 참조하지 않도록 한다.</summary>
    internal static class SideboardRulesServiceShim
    {
        public static List<SideboardRule> CloneRules(List<SideboardRule>? src)
        {
            var list = new List<SideboardRule>();
            if (src == null) return list;
            foreach (var r in src)
                if (r != null) list.Add(r.DeepClone());
            return list;
        }
    }
}
