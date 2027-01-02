using System.Linq;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;
using Xunit;

namespace WindBotAIEditor.Tests
{
    public sealed class CardDatabaseAliasTests : IClassFixture<CdbFixture>
    {
        [Fact]
        public void Alias_24203750_And_24203749_Resolve_To_Same_Group()
        {
            CdbFixture.EnsureCdb();
            var a = CardDatabase.Instance.AliasesOf(24203750);
            var b = CardDatabase.Instance.AliasesOf(24203749);
            Assert.Contains(24203749, a);
            Assert.Contains(24203750, a);
            Assert.Contains(24203750, b);
            Assert.Contains(24203749, b);
            Assert.True(a.Count <= 8);
        }

        [Fact]
        public void Canonical_SG_CodeGen_Expands_24203749_Alias_With_24203750()
        {
            var profile = CdbFixture.LoadProfile("SunGodTimeWizardExecutor");
            var src = RuleCodeGen.Generate(profile, BuildTarget.Iceygo);
            Assert.Contains("Card.IsCode(24203749) || Card.IsCode(24203750)", src);
            Assert.Contains("InChain(24203749) || InChain(24203750)", src);
        }

        [Fact]
        public void SameNameAliases_Off_Does_Not_Expand_To_Partner_Id()
        {
            var profile = CdbFixture.LoadProfile("SunGodTimeWizardExecutor");
            profile.SameNameAliases = false;
            var src = RuleCodeGen.Generate(profile, BuildTarget.Legacy);
            Assert.DoesNotContain("Card.IsCode(24203749) || Card.IsCode(24203750)", src);
        }

        [Fact]
        public void Cdb_Loads_From_Fixed_Root_With_Aliases()
        {
            CdbFixture.EnsureCdb();
            Assert.True(CardDatabase.Instance.IsOpen);
            Assert.True(CardDatabase.Instance.HasAliasIndex);
            Assert.True(CardDatabase.Instance.AliasGroupCount > 0);
        }
    }
}
