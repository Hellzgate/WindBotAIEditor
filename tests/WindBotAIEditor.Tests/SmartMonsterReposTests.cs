using System.Collections.Generic;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;
using Xunit;

namespace WindBotAIEditor.Tests
{
    public sealed class SmartMonsterReposTests : IClassFixture<CdbFixture>
    {
        [Theory]
        [InlineData("SunGodTimeWizardExecutor")]
        [InlineData("DarkTimeWizardExecutor")]
        public void Canonical_SG_DTW_SmartRepos_Off_Is_OptIn_Zero_Diff(string stem)
        {
            var profile = CdbFixture.LoadProfile(stem);
            Assert.False(profile.SmartRepos);
            var src = RuleCodeGen.Generate(profile);
            Assert.DoesNotContain("SmartMonsterRepos", src);
            Assert.DoesNotContain("SrHasPendingRepos", src);
            Assert.Contains("AddExecutor(ExecutorType.GoToBattlePhase, () => Enemy.GetMonsterCount() == 0); // 자유 플레이", src);
        }

        [Theory]
        [InlineData(BuildTarget.Legacy)]
        [InlineData(BuildTarget.Iceygo)]
        public void Canonical_RM_SmartRepos_On_Has_Jackpot_Guard(BuildTarget target)
        {
            var profile = CdbFixture.LoadProfile("raisemoonExecutor");
            Assert.True(profile.SmartRepos);
            var src = RuleCodeGen.Generate(profile, target);
            Assert.Contains("private bool SmartMonsterReposFor(ClientCard target)", src);
            Assert.Contains("private bool SmartMonsterRepos()", src);
            Assert.Contains("private bool SrHasPendingRepos()", src);
            Assert.Contains("Enemy.GetMonsterCount() == 0 && !SrHasPendingRepos()", src);
            Assert.Contains("if (Duel.Turn <= 1 || Duel.Phase != DuelPhase.Main1) return false;", src);
        }

        [Theory]
        [InlineData(BuildTarget.Legacy)]
        [InlineData(BuildTarget.Iceygo)]
        public void Synthetic_SmartRepos_Emits_Main2_Guard_Keep_Lethal_And_MinAttack(BuildTarget target)
        {
            var p = new AiProfile
            {
                Engine = "ProbeSmart",
                FreePlay = true,
                SmartRepos = true,
                ReposMinAttack = 1700,
                ReposKeepDefenseCards = new List<int> { 101403073, 3129528 },
                ReposLethalOnlyCards = new List<int> { 9484285 },
                ReposAllowAtkToDef = false
            };
            p.Choices.Add(new ChoiceRule { On = "SelectCard", WhenHint = 500, Pick = "lowestLevel" });
            var src = RuleCodeGen.Generate(p, target);
            Assert.Contains("return id == 101403073 || id == 3129528;", src);
            Assert.Contains("return id == 9484285;", src);
            Assert.Contains("if (Duel.Turn <= 1 || Duel.Phase != DuelPhase.Main1) return false;", src);
            Assert.Contains("if (IsReposLethalOnly(target.Id)) return false;", src);
            Assert.Contains("if (target.Attack >= 1700 || target.Attack >= target.Defense)", src);
            Assert.Contains("if (target.Attack >= 1700 && target.Attack >= target.Defense && hasBeatable)", src);
            Assert.Contains("if (atkBoardSum + target.Attack + extraReposableDefSum >= Enemy.LifePoints)", src);
            Assert.Contains("AddExecutor(ExecutorType.GoToBattlePhase, () => Enemy.GetMonsterCount() == 0 && !SrHasPendingRepos()); // 자유 플레이", src);
            Assert.DoesNotContain("if (target.IsFaceup() && target.IsAttack() && target.Attack == 0) return true;", src);
        }

        [Fact]
        public void SmartRepos_AllowAtkToDef_Emits_Optional_AttackZero_Switch()
        {
            var p = new AiProfile { Engine = "ProbeSmartAtkDef", FreePlay = true, SmartRepos = true, ReposAllowAtkToDef = true };
            var src = RuleCodeGen.Generate(p);
            Assert.Contains("if (target.IsFaceup() && target.IsAttack() && target.Attack == 0) return true;", src);
        }

        [Fact]
        public void SmartRepos_Disabled_GoToBattlePhase_Has_No_PendingGuard()
        {
            var p = new AiProfile { Engine = "ProbePlainBattle", FreePlay = true, SmartRepos = false };
            var src = RuleCodeGen.Generate(p);
            Assert.Contains("AddExecutor(ExecutorType.GoToBattlePhase, () => Enemy.GetMonsterCount() == 0); // 자유 플레이", src);
            Assert.DoesNotContain("!SrHasPendingRepos()", src);
        }
    }
}
