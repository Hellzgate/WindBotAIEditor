using System.Collections.Generic;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;
using Xunit;

namespace WindBotAIEditor.Tests
{
    public sealed class ConditionCodeGenTests : IClassFixture<CdbFixture>
    {
        [Fact]
        public void ConditionExpression_Group_And_Or_Matches_Left_Grouped_Semantics()
        {
            var conds = new List<Condition>
            {
                new Condition { Kind = "enemyFieldEmpty", Op = "==", Value = 1 },
                new Condition { Kind = "enemyMonsterCount", Op = ">=", Value = 1, Group = 1, Join = "and" },
                new Condition { Kind = "myMonsterCount", Op = ">=", Value = 1, Group = 1, Join = "or" },
            };
            var expr = RuleCodeGen.PreviewConditions(conds);
            Assert.Equal("(Enemy.IsFieldEmpty() && (Enemy.GetMonsterCount() >= 1 || Bot.GetMonsterCount() >= 1))", expr);
        }

        [Fact]
        public void ConditionExpression_Not_Wraps_Whole_Expression()
        {
            var conds = new List<Condition>
            {
                new Condition { Kind = "enemyMonsterCount", Op = ">=", Value = 1, Not = true }
            };
            var expr = RuleCodeGen.PreviewConditions(conds);
            Assert.Equal("!(Enemy.GetMonsterCount() >= 1)", expr);
        }

        [Fact]
        public void MyEffectDestructibleCount_Kind_Is_Exposed_With_Label()
        {
            var k = ConditionKind.Find("myEffectDestructibleCount");
            Assert.Equal("myEffectDestructibleCount", k.Id);
            Assert.Contains("효과로 파괴", k.Label);
            Assert.True(k.NeedsValue);
        }

        [Theory]
        [InlineData(BuildTarget.Legacy)]
        [InlineData(BuildTarget.Iceygo)]
        public void MyEffectDestructibleCount_Emits_CSharp5_Helpers_And_Gate(BuildTarget target)
        {
            var p = new AiProfile { Engine = "ProbeEffDestr", DestructibleImmuneCards = new List<int> { 12345678 } };
            p.Choices.Add(new ChoiceRule
            {
                On = "SelectOption", WhenCard = 40235813, OptionDesc = 42190307852290, OptionIndex = 1, Pick = "firstAvailable",
                Conditions = new List<Condition> { new Condition { Kind = "myEffectDestructibleCount", Op = "==", Value = 0 } }
            });
            var src = RuleCodeGen.Generate(p, target);
            Assert.Contains("CountMyEffectDestructible() == 0", src);
            Assert.Contains("private bool IsMyMonsterEffectDestructible(ClientCard m)", src);
            Assert.Contains("private int CountMyEffectDestructible()", src);
            Assert.Contains("Array.BinarySearch(AutoFullImmune, m.Id)", src);
            Assert.Contains("Array.BinarySearch(AutoDestroyImmune, m.Id)", src);
            Assert.Contains("Array.BinarySearch(AutoMonsterEffectImmune, m.Id)", src);
            Assert.Contains("IsDestructionImmune(m)", src);
            Assert.Contains("c.IsCode(12345678)", src);
        }

        [Fact]
        public void MyEffectDestructibleCount_Unused_Profile_Emits_No_Helper()
        {
            var src = RuleCodeGen.Generate(new AiProfile { Engine = "Plain" });
            Assert.DoesNotContain("CountMyEffectDestructible", src);
            Assert.DoesNotContain("_unselectPicked", src);
        }
    }
}

