using System.Collections.Generic;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;
using Xunit;

namespace WindBotAIEditor.Tests
{
    /// <summary>
    /// R22 패치 1 회귀 테스트 — 차원 장벽(<c>83326048</c>) 선택 메커니즘.
    /// <para>P0-1: 생성된 <c>OnSelectOption</c> 이 규칙 미매치 시 <b>0 강제 보정을 하지 않고 -1</b> 을 반환해야
    /// 엔진 <c>GameAI.OnSelectOption</c> 의 <c>AI.SelectOption(m_option)</c>(preselected) / <c>0</c>(default) 폴백이 산다.</para>
    /// <para>P2: <c>c83326048.lua</c> 의 <c>!system</c> 상수(1057/1056/1063/1073/1074)에 VAL207/VAL208 오탐 금지.</para>
    /// </summary>
    public sealed class DimensionalBarrierOptionTests
    {
        private const int DimBarrier = 83326048;

        private static AiProfile BarrierProfile(bool debugEffectLog)
        {
            var p = new AiProfile { Engine = "ProbeDimBarrier", DebugEffectLog = debugEffectLog };
            // DTW/SG 정본과 동일한 형태: 상대 필드에 Tuner 가 있으면 Synchro(1063, index 2)
            p.Choices.Add(new ChoiceRule
            {
                On = "SelectOption",
                WhenCard = DimBarrier,
                OptionDesc = 1063,
                OptionIndex = 2,
                Pick = "firstAvailable",
                Priority = 1,
                Conditions = new List<Condition>
                {
                    new Condition { Kind = "fieldHasTunerLevel", Op = ">=", Value = 0, Side = "enemy" }
                }
            });
            // 차원 장벽의 사실상 기본값: Fusion(1056, index 1)
            p.Choices.Add(new ChoiceRule
            {
                On = "SelectOption",
                WhenCard = DimBarrier,
                OptionDesc = 1056,
                OptionIndex = 1,
                Pick = "firstAvailable",
                Priority = 3
            });
            return p;
        }

        [Fact]
        public void Debug_Unmatched_Returns_Minus_One_Not_Zero()
        {
            var src = RuleCodeGen.Generate(BarrierProfile(true), BuildTarget.Iceygo);
            // 미매치 → -1 그대로 (0 강제 보정 금지)
            Assert.Contains("idx = (b >= 0 && options != null && b < options.Count) ? b : -1;", src);
            Assert.DoesNotContain("b < options.Count) ? b : 0;", src);
            // 명시 규칙 각각은 종전대로 optionIndex 클램프 반환
            Assert.Contains("Math.Min(2, options.Count - 1)", src);
            Assert.Contains("Math.Min(1, options.Count - 1)", src);
            Assert.Contains("options.Contains(1063)", src);
            Assert.Contains("options.Contains(1056)", src);
            Assert.Contains("FieldHasTuner(Enemy, 0)", src);
        }

        [Fact]
        public void Debug_Log_Distinguishes_Pass_From_Index_Zero()
        {
            var src = RuleCodeGen.Generate(BarrierProfile(true), BuildTarget.Iceygo);
            // 텍스트 로그: 미매치는 "-1(pass)" 로 구분 (명시 index 0 과 혼동 금지)
            Assert.Contains("string optIdx = idx < 0 ? \"-1(pass)\" : idx.ToString();", src);
            Assert.Contains("] -> \" + optIdx + StateStr()", src);
            // JSONL 은 index 를 숫자로 유지(-1)
            Assert.Contains("\\\"index\\\":\" + idx.ToString()", src);
        }

        [Fact]
        public void Debug_No_OptionRules_Still_Generates_Pass_Fallback()
        {
            // 규칙 0개 + debugEffectLog ON → 로그만 남기고 엔진에 위임(-1)
            var p = new AiProfile { Engine = "ProbeDimBarrierLogOnly", DebugEffectLog = true };
            var src = RuleCodeGen.Generate(p, BuildTarget.Iceygo);
            Assert.Contains("public override int OnSelectOption(IList<int> options)", src);
            Assert.Contains("? b : -1;", src);
            Assert.Contains("-1(pass)", src);
            Assert.DoesNotContain("? b : 0;", src);
        }

        [Fact]
        public void No_Debug_Unmatched_Delegates_To_Base()
        {
            var src = RuleCodeGen.Generate(BarrierProfile(false), BuildTarget.Iceygo);
            Assert.Contains("return base.OnSelectOption(options);", src);
            Assert.DoesNotContain("? b : 0;", src);
            Assert.DoesNotContain("-1(pass)", src);   // 로그 모드가 아니므로 로그 문자열 미생성
        }

        [Theory]
        [InlineData(BuildTarget.Legacy)]
        [InlineData(BuildTarget.Iceygo)]
        public void Generated_OnSelectOption_Is_CSharp5_Safe(BuildTarget target)
        {
            var src = RuleCodeGen.Generate(BarrierProfile(true), target);
            Assert.DoesNotContain("$\"", src);
            Assert.DoesNotContain("?.", src);
            Assert.DoesNotContain("??=", src);
            Assert.DoesNotContain("nameof(", src);
            Assert.DoesNotContain("out var ", src);
        }

        // ---------------------------------------------------------------- RuleValidator (P2)

        [Fact]
        public void DimensionalBarrier_System_Constants_Do_Not_Warn_Val207_Or_Val208()
        {
            var p = new AiProfile { Engine = "ValDimBarrier" };
            var descs = new[] { 1057, 1056, 1063, 1073, 1074 };
            for (var i = 0; i < descs.Length; i++)
            {
                p.Choices.Add(new ChoiceRule
                {
                    On = "SelectOption",
                    WhenCard = DimBarrier,
                    OptionDesc = descs[i],
                    OptionIndex = i,
                    Pick = "firstAvailable",
                    Priority = i
                });
            }
            var report = RuleValidator.Validate(p);
            Assert.DoesNotContain(report.Issues, x => x.Code == "VAL207");
            Assert.DoesNotContain(report.Issues, x => x.Code == "VAL208");
        }

        [Fact]
        public void Coin_Heads_System_Desc_Is_Exempt_But_Card_Gate_Stays()
        {
            // strings.conf !system 60 = Heads (SG choices[81]/[124] 실사용)
            var p = new AiProfile { Engine = "ValCoin60" };
            p.Choices.Add(new ChoiceRule { On = "SelectOption", WhenCard = 40235813, OptionDesc = 60, OptionIndex = 0, Pick = "firstAvailable" });
            var report = RuleValidator.Validate(p);
            Assert.DoesNotContain(report.Issues, x => x.Code == "VAL207");
            Assert.DoesNotContain(report.Issues, x => x.Code == "VAL208");
            Assert.DoesNotContain(report.Issues, x => x.Code == "VAL206");
        }

        [Fact]
        public void Non_Whitelisted_Near_Miss_Still_Emits_Val207()
        {
            // 1064 는 !system 화이트리스트 밖 → 종전대로 형식 경고(오타 감지 보존)
            var p = new AiProfile { Engine = "ValNearMiss" };
            p.Choices.Add(new ChoiceRule { On = "SelectOption", OptionDesc = 1064, OptionIndex = 0, Pick = "firstAvailable" });
            var report = RuleValidator.Validate(p);
            Assert.Contains(report.Issues, x => x.Code == "VAL207");
        }

        [Fact]
        public void Card_Desc_With_Bad_Sid_Still_Emits_Val207()
        {
            long bad = (9362643L << 20) | 20;   // n >= 16 → 형식 오류
            var p = new AiProfile { Engine = "ValBadSid" };
            p.Choices.Add(new ChoiceRule { On = "SelectOption", WhenCard = 9362643, OptionDesc = bad, OptionIndex = 0, Pick = "firstAvailable" });
            var report = RuleValidator.Validate(p);
            Assert.Contains(report.Issues, x => x.Code == "VAL207");
        }

        [Fact]
        public void Card_Desc_CardId_Mismatch_Still_Emits_Val208()
        {
            long desc = (9362643L << 20) | 3;
            var p = new AiProfile { Engine = "ValCardIdMismatch" };
            p.Choices.Add(new ChoiceRule { On = "SelectOption", WhenCard = 1234, OptionDesc = desc, OptionIndex = 0, Pick = "firstAvailable" });
            var report = RuleValidator.Validate(p);
            Assert.Contains(report.Issues, x => x.Code == "VAL208");
            Assert.DoesNotContain(report.Issues, x => x.Code == "VAL207");
        }
    }
}
