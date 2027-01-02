using WindBotAIEditor.Models;
using WindBotAIEditor.Services;
using Xunit;

namespace WindBotAIEditor.Tests
{
    public sealed class FilterExtraReleaseTests
    {
        [Theory]
        [InlineData(BuildTarget.Legacy)]
        [InlineData(BuildTarget.Iceygo)]
        public void FilterExtraRelease_Excludes_Only_Own_ExtraDeck_Monsters(BuildTarget target)
        {
            var p = new AiProfile { Engine = "ProbeProtect", FreePlay = true, FreePlayProtectExtra = true };
            var src = RuleCodeGen.Generate(p, target);
            Assert.Contains("private IList<ClientCard> FilterExtraRelease(IList<ClientCard> cards, int min)", src);
            Assert.Contains("if (cards[i].Controller != 0 || !IsExtraDeckMonster(cards[i])) keep.Add(cards[i]);", src);
            // 기존 폴백 유지: 후보 부족 시 원본 cards 반환
            Assert.Contains("if (keep.Count == 0 || keep.Count < min)", src);
            Assert.Contains("return cards;", src);
        }

        [Fact]
        public void AllExtraDeckMonsters_Still_Checks_Own_Controller_Only()
        {
            var p = new AiProfile { Engine = "ProbeProtect2", FreePlay = true, FreePlayProtectExtra = true };
            var src = RuleCodeGen.Generate(p);
            Assert.Contains("if (cards[i].Controller != 0 || !IsExtraDeckMonster(cards[i])) return false;", src);
        }

        [Fact]
        public void Protect_Extra_Disabled_Does_Not_Emit_FilterExtraRelease()
        {
            var p = new AiProfile { Engine = "ProbeNoProtect", FreePlay = true, FreePlayProtectExtra = false };
            var src = RuleCodeGen.Generate(p);
            Assert.DoesNotContain("FilterExtraRelease(IList<ClientCard> cards, int min)", src);
        }
    }
}

