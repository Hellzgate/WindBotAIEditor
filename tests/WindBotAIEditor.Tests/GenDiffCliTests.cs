using System;
using System.IO;
using System.Text;
using System.Text.Json;
using WindBotAIEditor.Cli;
using Xunit;

namespace WindBotAIEditor.Tests
{
    public sealed class GenDiffCliTests : IClassFixture<CdbFixture>
    {
        [Fact]
        public void CompareText_Identical_Reports_No_Diff()
        {
            var r = GenDiffCli.CompareText("a\nb\nc\n", "a\nb\nc\n");
            Assert.True(r.Identical);
            Assert.Equal(0, r.FirstDiffLine);
            Assert.Equal(0, r.Added);
            Assert.Equal(0, r.Removed);
            Assert.Equal("", r.DiffText);
        }

        [Fact]
        public void CompareText_Changed_Line_Reports_First_Line_And_Unified_Summary()
        {
            var r = GenDiffCli.CompareText("l1\nl2\nl3\n", "l1\nl2-changed\nl3\n");
            Assert.False(r.Identical);
            Assert.Equal(2, r.FirstDiffLine);
            Assert.Equal(1, r.Removed);
            Assert.Equal(1, r.Added);
            Assert.Contains("-l2", r.DiffText);
            Assert.Contains("+l2-changed", r.DiffText);
            Assert.Contains("@@ -2,1 +2,1 @@", r.DiffText);
        }

        [Fact]
        public void CompareText_Insertion_At_End_Reports_Added_Only()
        {
            var r = GenDiffCli.CompareText("a\nb\n", "a\nb\nc\n");
            Assert.False(r.Identical);
            Assert.Equal(3, r.FirstDiffLine);
            Assert.Equal(0, r.Removed);
            Assert.Equal(1, r.Added);
            Assert.Contains("+c", r.DiffText);
        }

        [Fact]
        public void CompareText_Deletion_Reports_Removed_Only()
        {
            var r = GenDiffCli.CompareText("a\nb\nc\n", "a\nc\n");
            Assert.False(r.Identical);
            Assert.Equal(2, r.FirstDiffLine);
            Assert.Equal(1, r.Removed);
            Assert.Equal(0, r.Added);
            Assert.Contains("-b", r.DiffText);
        }

        [Fact]
        public void StemOf_Strips_Rules_Json_Or_Plain_Json()
        {
            Assert.Equal("SunGodTimeWizardExecutor", GenDiffCli.StemOf(@"D:\x\SunGodTimeWizardExecutor.rules.json"));
            Assert.Equal("myProfile", GenDiffCli.StemOf(@"C:\x\myProfile.json"));
            Assert.Equal("abc", GenDiffCli.StemOf(@"abc"));
        }

        [Fact]
        public void TargetName_Maps_BuildTarget()
        {
            Assert.Equal("legacy", GenDiffCli.TargetName(WindBotAIEditor.Services.BuildTarget.Legacy));
            Assert.Equal("iceygo", GenDiffCli.TargetName(WindBotAIEditor.Services.BuildTarget.Iceygo));
        }

        [Fact]
        public void Run_No_Rules_Returns_Usage_Error_2()
        {
            Assert.Equal(2, GenDiffCli.Run(new[] { "--gen-diff" }));
            Assert.Equal(2, GenDiffCli.Run(new[] { "--gen-diff", "--unknown" }));
        }

        [Fact]
        public void Run_Compares_Generated_Source_Against_Golden_And_Detects_Mismatch()
        {
            var fixtureRules = CdbFixture.FixturePath("SunGodTimeWizardExecutor.rules.json");
            var tmpDir = Path.Combine("D:\\rea-out\\_probe\\r20\\build", "w3c_gendiff_test_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmpDir);
            try
            {
                var profile = CdbFixture.LoadProfile("SunGodTimeWizardExecutor");
                var src = WindBotAIEditor.Services.RuleCodeGen.Generate(profile, WindBotAIEditor.Services.BuildTarget.Legacy);
                var golden = Path.Combine(tmpDir, "golden.cs");
                File.WriteAllText(golden, src, new UTF8Encoding(false));

                var okCode = GenDiffCli.Run(new[]
                {
                    "--gen-diff", fixtureRules, "--golden", golden, "--target", "legacy",
                    "--cdb-root", CdbFixture.CdbRoot, "--json"
                });
                Assert.Equal(0, okCode);

                File.WriteAllText(golden, src + "\n// drift\n", new UTF8Encoding(false));
                var badCode = GenDiffCli.Run(new[]
                {
                    "--gen-diff", fixtureRules, "--golden", golden, "--target", "legacy",
                    "--cdb-root", CdbFixture.CdbRoot, "--json"
                });
                Assert.Equal(1, badCode);
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        [Fact]
        public void Run_Missing_Baseline_Dir_Returns_Usage_Error_2()
        {
            var fixtureRules = CdbFixture.FixturePath("SunGodTimeWizardExecutor.rules.json");
            var code = GenDiffCli.Run(new[] { "--gen-diff", fixtureRules, "--baseline-dir", @"D:\no-such-dir-w3c" });
            Assert.Equal(2, code);
        }
    }
}
