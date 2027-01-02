using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;
using Xunit;

namespace WindBotAIEditor.Tests
{
    public sealed class ProfileLoaderTests : IClassFixture<CdbFixture>
    {
        [Theory]
        [InlineData("SunGodTimeWizardExecutor", "C49D2310AA886F8A03CEE54B029A13DE")]
        [InlineData("DarkTimeWizardExecutor", "32E7DF5DA7D083C2858259B9BC83D3C5")]
        [InlineData("raisemoonExecutor", "2AEAC9952071AC91BA9AFC763B908635")]
        public void Canonical_Fixture_Loads_Via_ProfileLoader(string stem, string expectedMd5)
        {
            var path = CdbFixture.FixturePath(stem + ".rules.json");
            using (var md5 = System.Security.Cryptography.MD5.Create())
            using (var fs = File.OpenRead(path))
            {
                var hash = System.Convert.ToHexString(md5.ComputeHash(fs));
                Assert.Equal(expectedMd5, hash);
            }
            Assert.True(ProfileLoader.Read(path, out var profile, out var error), error);
            Assert.NotNull(profile);
            Assert.False(string.IsNullOrWhiteSpace(profile!.Engine));
            Assert.Equal(AiProfile.CurrentSchemaVersion, profile.SchemaVersion);
        }

        [Fact]
        public void ProfileLoader_Missing_File_Fails()
        {
            var ok = ProfileLoader.Read(Path.Combine(CdbFixture.FixturesDir, "no-such-file.rules.json"), out var profile, out var error);
            Assert.False(ok);
            Assert.Null(profile);
            Assert.Contains("없습니다", error);
        }

        [Fact]
        public void ProfileLoader_Rejects_Analysis_Dump()
        {
            var ok = ProfileLoader.ReadText("{\"behaviors\": [], \"signalCounts\": {}}", out var profile, out var error);
            Assert.False(ok);
            Assert.Null(profile);
            Assert.Contains("분석 덤프", error);
        }

        [Fact]
        public void ProfileLoader_Rejects_Malformed_Json()
        {
            var ok = ProfileLoader.ReadText("{ not-json", out var profile, out var error);
            Assert.False(ok);
            Assert.Null(profile);
            Assert.False(string.IsNullOrWhiteSpace(error));
        }

        [Fact]
        public void ProfileLoader_Rejects_Blank_Engine()
        {
            var ok = ProfileLoader.ReadText("{\"engine\": \"   \", \"actions\": []}", out var profile, out var error);
            Assert.False(ok);
            Assert.Null(profile);
            Assert.Contains("engine", error);
        }
    }

    public sealed class ProfileJsonGuardTests
    {
        [Theory]
        [InlineData("{\"engine\":\"x\"}", true)]
        [InlineData("{\"actions\":[]}", true)]
        [InlineData("{\"choices\":[]}", true)]
        [InlineData("{\"freePlay\":true}", true)]
        [InlineData("{\"behaviors\":[]}", false)]
        [InlineData("{\"deckName\":\"x\"}", false)]
        [InlineData("{\"behaviors\":[],\"actions\":[]}", true)]
        [InlineData("[]", false)]
        [InlineData("", false)]
        [InlineData("not json", false)]
        public void IsEditorProfile_Classifies_Input(string text, bool expected)
        {
            var ok = ProfileJsonGuard.IsEditorProfile(text, out var error);
            Assert.Equal(expected, ok);
            if (!expected) Assert.False(string.IsNullOrWhiteSpace(error));
        }
    }

    public sealed class RuleMigrationRoundTripTests : IClassFixture<CdbFixture>
    {
        [Fact]
        public void Normalize_Then_Json_RoundTrip_Is_Lossless_And_Idempotent()
        {
            var p = new AiProfile
            {
                Engine = "RoundTrip",
                SchemaVersion = 10,
                DestructibleImmuneCards = new List<int> { 0, 123, 123, 456 },
                NoopBlockCards = new List<int> { 0, 777, 777 },
                SmartRepos = true,
                ReposMinAttack = 0,
                ReposKeepDefenseCards = new List<int> { 0, 101403073, 101403073, 3129528 },
                ReposLethalOnlyCards = new List<int> { 0, 9484285, 9484285 }
            };
            p.Actions.Add(new ActionRule
            {
                Type = "Activate", Card = 123,
                Conditions = new List<Condition> { new Condition { Kind = "evtSearch", Side = "enemy", Op = ">=", Value = 1 } }
            });
            RuleMigration.Normalize(p);
            Assert.Equal(AiProfile.CurrentSchemaVersion, p.SchemaVersion);
            Assert.Equal(new List<int> { 123, 456 }, p.DestructibleImmuneCards);
            Assert.Equal(new List<int> { 777 }, p.NoopBlockCards);
            Assert.Equal(1500, p.ReposMinAttack);
            Assert.Equal(new List<int> { 101403073, 3129528 }, p.ReposKeepDefenseCards);
            Assert.Equal(new List<int> { 9484285 }, p.ReposLethalOnlyCards);
            Assert.Equal("evtSearchEnemy", p.Actions[0].Conditions[0].Kind);
            Assert.Equal("enemy", p.Actions[0].Conditions[0].Side);

            var json1 = JsonSerializer.Serialize(p, WindBotProject.JsonOpts);
            var back = JsonSerializer.Deserialize<AiProfile>(json1, WindBotProject.JsonOpts);
            Assert.NotNull(back);
            RuleMigration.Normalize(back);
            var json2 = JsonSerializer.Serialize(back, WindBotProject.JsonOpts);
            Assert.Equal(json1, json2);
            Assert.Equal(p.ReposKeepDefenseCards, back!.ReposKeepDefenseCards);
            Assert.Equal(p.DestructibleImmuneCards, back.DestructibleImmuneCards);
            Assert.Equal("evtSearchEnemy", back.Actions[0].Conditions[0].Kind);
        }

        [Theory]
        [InlineData("SunGodTimeWizardExecutor")]
        [InlineData("DarkTimeWizardExecutor")]
        [InlineData("raisemoonExecutor")]
        public void Canonical_Profile_Json_RoundTrip_Reserializes_Identically(string stem)
        {
            var p = CdbFixture.LoadProfile(stem);
            var json1 = JsonSerializer.Serialize(p, WindBotProject.JsonOpts);
            var back = JsonSerializer.Deserialize<AiProfile>(json1, WindBotProject.JsonOpts);
            Assert.NotNull(back);
            RuleMigration.Normalize(back);
            back!.SchemaVersion = p.SchemaVersion;
            var json2 = JsonSerializer.Serialize(back, WindBotProject.JsonOpts);
            Assert.Equal(json1, json2);
        }
    }
}
