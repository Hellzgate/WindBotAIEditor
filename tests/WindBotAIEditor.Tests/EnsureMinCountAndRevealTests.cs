using System.Collections.Generic;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;
using Xunit;

namespace WindBotAIEditor.Tests
{
    public sealed class EnsureMinCountAndRevealTests : IClassFixture<CdbFixture>
    {
        [Theory]
        [InlineData(BuildTarget.Legacy)]
        [InlineData(BuildTarget.Iceygo)]
        public void EnsureMinCount_Emits_Padding_Guard_And_Fallback_Wrap(BuildTarget target)
        {
            var p = new AiProfile { Engine = "ProbeEnsure" };
            p.Choices.Add(new ChoiceRule { On = "SelectCard", WhenHint = 500, Pick = "lowestLevel" });
            var src = RuleCodeGen.Generate(p, target);
            Assert.Contains("private IList<ClientCard> EnsureMinCount(IList<ClientCard> picked, IList<ClientCard> pool, int min, int max, int[] excludeIds)", src);
            Assert.Contains("int effMin = (min < 0) ? 0 : (min > effMax ? effMax : min);", src);
            Assert.Contains("// 1차 패딩: excludeIds 제외 후보로 min 충족", src);
            Assert.Contains("// 2차 패딩(최후 안전망): excludeIds 무시하고 전체 pool 에서 min 강제 충족", src);
            Assert.Contains("private bool IsInIntArray(int id, int[] arr)", src);
            Assert.Contains("IList<ClientCard> __matched = Pick(", src);
            Assert.Contains("EnsureMinCount(__matched, cards, min, max,", src);
            Assert.Contains("return EnsureMinCount(Pick(", src);
        }

        [Fact]
        public void EnsureMinCount_Empty_Picked_With_Min0_Preserves_Empty_List()
        {
            // EnsureMinCount 의 effMin=0 경로: picked 가 빈 목록이면 패딩 루프(res.Count < 0) 미실행 → 빈 목록 그대로 반환.
            var p = new AiProfile { Engine = "ProbeFinish" };
            p.Choices.Add(new ChoiceRule { On = "SelectCard", WhenHint = 526, WhenCard = 70088809, Pick = "finish", RevealLimit = 1, RevealMinPicked = 1, WhenMax = 0 });
            p.Choices.Add(new ChoiceRule { On = "SelectCard", WhenHint = 500, Pick = "lowestLevel", Priority = 50 });
            var src = RuleCodeGen.Generate(p);
            Assert.Contains("if ((min == 0 && cards != null && cards.Count <= 1 && _unselectPicked >= 1", src);
            Assert.Contains("return new List<ClientCard>();", src);
            Assert.Contains("if (picked != null)", src);
            Assert.Contains("if (res.Count < effMin)", src);
        }

        [Theory]
        [InlineData(BuildTarget.Legacy)]
        [InlineData(BuildTarget.Iceygo)]
        public void RevealMinPicked_Emits_Counter_Reset_Increment_And_Finish_Condition(BuildTarget target)
        {
            var p = new AiProfile { Engine = "ProbeReveal" };
            p.Choices.Add(new ChoiceRule { On = "SelectCard", WhenHint = 526, WhenCard = 70088809, Pick = "finish", RevealLimit = 1, RevealMinPicked = 1, WhenMax = 0 });
            p.Choices.Add(new ChoiceRule { On = "SelectCard", WhenHint = 500, Pick = "lowestLevel", Priority = 50 });
            var src = RuleCodeGen.Generate(p, target);
            Assert.Contains("private int _unselectPicked = 0;", src);
            Assert.Contains("if (hint == 526 && min > 0 && min == 1 && !cancelable) _unselectPicked = 0;", src);
            Assert.Contains("_unselectPicked >= 1", src);
            Assert.Contains("cards != null && cards.Count <= 1", src);
            Assert.Contains("if (__ret != null && __ret.Count > 0) _unselectPicked++;", src);
            Assert.Contains("if (__fallback != null && __fallback.Count > 0) _unselectPicked++;", src);
        }

        [Fact]
        public void RevealMinPicked_Multiple_Threshold_Is_Emitted()
        {
            var p = new AiProfile { Engine = "ProbeReveal3" };
            p.Choices.Add(new ChoiceRule { On = "SelectCard", WhenHint = 526, Pick = "finish", RevealLimit = 3, RevealMinPicked = 3, WhenMax = 0 });
            var src = RuleCodeGen.Generate(p);
            Assert.Contains("cards != null && cards.Count <= 3 && _unselectPicked >= 3", src);
        }

        [Fact]
        public void RevealMinPicked_Unused_Does_Not_Emit_Counter()
        {
            var p = new AiProfile { Engine = "ProbeNoReveal" };
            p.Choices.Add(new ChoiceRule { On = "SelectCard", WhenHint = 526, Pick = "finish", RevealLimit = 1, WhenMax = 0 });
            var src = RuleCodeGen.Generate(p);
            Assert.DoesNotContain("_unselectPicked", src);
            Assert.Contains("cards != null && cards.Count <= 1", src);
        }
    }
}

