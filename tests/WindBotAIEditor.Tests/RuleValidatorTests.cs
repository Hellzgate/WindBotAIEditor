using System.Collections.Generic;
using System.Linq;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;
using Xunit;

namespace WindBotAIEditor.Tests
{
    public sealed class RuleValidatorTests : IClassFixture<CdbFixture>
    {
        [Theory]
        [InlineData("SunGodTimeWizardExecutor")]
        [InlineData("DarkTimeWizardExecutor")]
        [InlineData("raisemoonExecutor")]
        public void Canonical_Profiles_Validate_With_Zero_Errors(string stem)
        {
            var profile = CdbFixture.LoadProfile(stem);
            var report = RuleValidator.Validate(profile, BuildTarget.Legacy);
            Assert.Equal(0, report.ErrorCount);
            Assert.True(report.Ok);
        }

        [Fact]
        public void SelectOption_Without_OptionDesc_Emits_VAL206()
        {
            var p = new AiProfile { Engine = "Val206" };
            p.Choices.Add(new ChoiceRule { On = "SelectOption", WhenCard = 40235813, Pick = "firstAvailable", OptionIndex = 0 });
            var report = RuleValidator.Validate(p);
            Assert.Contains(report.Issues, i => i.Code == "VAL206" && i.Severity == "warn");
        }

        [Fact]
        public void SelectYesNo_With_OptionDesc_Is_Format_Validated_And_No_VAL206()
        {
            long valid = (9362643L << 20) | 3;
            var p = new AiProfile { Engine = "ValYesNo" };
            p.Choices.Add(new ChoiceRule { On = "SelectYesNo", WhenCard = 9362643, YesNo = false, OptionDesc = valid, Pick = "firstAvailable" });
            p.Choices.Add(new ChoiceRule { On = "SelectYesNo", WhenCard = 12345, YesNo = true, OptionDesc = 0, Pick = "firstAvailable", Priority = 200 });
            var report = RuleValidator.Validate(p);
            Assert.DoesNotContain(report.Issues, i => i.Code == "VAL206");
            Assert.DoesNotContain(report.Issues, i => i.Code == "VAL207");
            Assert.DoesNotContain(report.Issues, i => i.Code == "VAL208");
        }

        [Fact]
        public void SelectYesNo_With_Invalid_OptionDesc_Emits_VAL207()
        {
            long bad = (9362643L << 20) | 20;   // n >= 16 → 형식 오류
            var p = new AiProfile { Engine = "ValYesNoBad" };
            p.Choices.Add(new ChoiceRule { On = "SelectYesNo", WhenCard = 9362643, OptionDesc = bad });
            var report = RuleValidator.Validate(p);
            Assert.Contains(report.Issues, i => i.Code == "VAL207");
        }

        [Fact]
        public void Repos_Action_With_NonAny_SummonPosition_Emits_VAL305()
        {
            var p = new AiProfile { Engine = "Val305" };
            p.Actions.Add(new ActionRule { Type = "Repos", Card = 101403073, SummonPosition = "defense" });
            var report = RuleValidator.Validate(p);
            Assert.Contains(report.Issues, i => i.Code == "VAL305");
        }

        [Fact]
        public void Conflicting_PosActions_For_Same_Card_Emits_VAL306()
        {
            var p = new AiProfile { Engine = "Val306" };
            p.Actions.Add(new ActionRule { Type = "Summon", Card = 4881365, SummonPosition = "attack", Priority = 10 });
            p.Actions.Add(new ActionRule { Type = "Summon", Card = 4881365, SummonPosition = "defense", Priority = 20 });
            var report = RuleValidator.Validate(p);
            Assert.Contains(report.Issues, i => i.Code == "VAL306");
        }

        [Fact]
        public void SmartRepos_Keep_Lethal_Overlap_Emits_VAL307()
        {
            var p = new AiProfile
            {
                Engine = "Val307",
                SmartRepos = true,
                ReposKeepDefenseCards = new List<int> { 101403073, 4881365 },
                ReposLethalOnlyCards = new List<int> { 4881365 }
            };
            var report = RuleValidator.Validate(p);
            Assert.Contains(report.Issues, i => i.Code == "VAL307" && i.Message.Contains("4881365"));
        }

        [Fact]
        public void SmartRepos_NonPositive_MinAttack_Emits_VAL307()
        {
            var p = new AiProfile { Engine = "Val307b", SmartRepos = true, ReposMinAttack = 0 };
            var report = RuleValidator.Validate(p);
            Assert.Contains(report.Issues, i => i.Code == "VAL307" && i.Message.Contains("reposMinAttack"));
        }

        [Fact]
        public void ValidateJson_Rejects_Analysis_Dump()
        {
            var report = RuleValidator.ValidateJson("{\"behaviors\": [], \"deckName\": \"x\"}", out var parseError);
            Assert.Null(report);
            Assert.False(string.IsNullOrWhiteSpace(parseError));
        }
    }
}
