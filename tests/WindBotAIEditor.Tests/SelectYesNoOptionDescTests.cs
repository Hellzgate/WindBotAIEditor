using WindBotAIEditor.Models;
using WindBotAIEditor.Services;
using Xunit;

namespace WindBotAIEditor.Tests
{
    public sealed class SelectYesNoOptionDescTests
    {
        [Fact]
        public void Legacy_SelectYesNo_OptionDesc_Uses_Raw64_Literal()
        {
            var p = new AiProfile { Engine = "ProbeYesNoLegacy" };
            p.Choices.Add(new ChoiceRule { On = "SelectYesNo", WhenCard = 9362643, YesNo = false, OptionDesc = 9817441566723, Pick = "firstAvailable" });
            var src = RuleCodeGen.Generate(p, BuildTarget.Legacy);
            Assert.Contains("&& desc == 9817441566723) return false;", src);
            Assert.DoesNotContain("desc == 149802259", src);
        }

        [Fact]
        public void Iceygo_SelectYesNo_OptionDesc_Uses_ConvertDesc64_Int()
        {
            var p = new AiProfile { Engine = "ProbeYesNoIceygo" };
            p.Choices.Add(new ChoiceRule { On = "SelectYesNo", WhenCard = 9362643, YesNo = false, OptionDesc = 9817441566723, Pick = "firstAvailable" });
            var src = RuleCodeGen.Generate(p, BuildTarget.Iceygo);
            Assert.Equal(149802259, IceygoDesc.ConvertDesc64(9817441566723));
            Assert.Contains("&& desc == 149802259) return false;", src);
            Assert.DoesNotContain("desc == 9817441566723", src);
        }

        [Fact]
        public void Iceygo_SelectYesNo_OptionDesc_221_Accepts_Normalized_Minus1()
        {
            var p = new AiProfile { Engine = "ProbeYesNo221" };
            p.Choices.Add(new ChoiceRule { On = "SelectYesNo", WhenCard = 40235813, OptionDesc = 221, Pick = "firstAvailable" });
            var src = RuleCodeGen.Generate(p, BuildTarget.Iceygo);
            Assert.Contains("(desc == -1 || desc == 221)", src);
        }

        [Fact]
        public void SelectYesNo_Without_OptionDesc_Has_No_Desc_Gate()
        {
            var p = new AiProfile { Engine = "ProbeYesNoNone" };
            p.Choices.Add(new ChoiceRule { On = "SelectYesNo", WhenCard = 9362643, YesNo = true, Pick = "firstAvailable" });
            var src = RuleCodeGen.Generate(p);
            Assert.DoesNotContain("desc == ", src);
        }

        [Fact]
        public void Canonical_RM_YesNo_OptionDesc_Is_Emitted_In_Both_Targets()
        {
            var profile = CdbFixture.LoadProfile("raisemoonExecutor");
            var legacy = RuleCodeGen.Generate(profile, BuildTarget.Legacy);
            var iceygo = RuleCodeGen.Generate(profile, BuildTarget.Iceygo);
            Assert.Contains("desc == 9817441566723", legacy);
            Assert.Contains("desc == 149802259", iceygo);
        }
    }
}
