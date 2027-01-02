using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using WindBotAIEditor.Services;
using Xunit;

namespace WindBotAIEditor.Tests
{
    /// <summary>
    /// 정본 3종(SG/DTW/RM) × (legacy/iceygo) 6개 생성 C# 의 SHA-256 0-diff 골든 회귀 + C# 5 금지 문법 스캔.
    /// 골든 기준: D:\rea-out\_probe\r20\build\golden_w3a (MD5SUMS.txt / fixtures\golden_hashes.json).
    /// </summary>
    public sealed class GoldenHashTests : IClassFixture<CdbFixture>
    {
        public static IEnumerable<object[]> GoldenCases()
        {
            yield return new object[] { "SunGodTimeWizardExecutor", "legacy", "42654fd9eda15255ff73d6cfa7b74dffae9512691397245d90ceabe765db99c7", 683087 };
            yield return new object[] { "SunGodTimeWizardExecutor", "iceygo", "c6a2f7ce902d7de1bdd9ab56ccdb68b0f6c594aa461404c1f79ecd19d612b74c", 701490 };
            yield return new object[] { "DarkTimeWizardExecutor", "legacy", "80bc0217a728a6215955bd4f40739c9457b4c855e1765289fc821c8cc1e77423", 488772 };
            yield return new object[] { "DarkTimeWizardExecutor", "iceygo", "2d9fa42703b5a9c31c94b7540eb7aef3e769e30576e74986f7d5b01e660c35d5", 508080 };
            yield return new object[] { "raisemoonExecutor", "legacy", "1d2d056b17eb4b5338b6ea39b2d284c02bff0c3232b58a41fbb97f2635fdfb94", 251399 };
            yield return new object[] { "raisemoonExecutor", "iceygo", "9ca53f33596f5103e4e4bb0dec8d56a6a37153cdd8cb61309fc294b2d8269f8a", 263553 };
        }

        public static byte[] GoldenBytes(string stem, string target)
        {
            var profile = CdbFixture.LoadProfile(stem);
            var t = target == "iceygo" ? BuildTarget.Iceygo : BuildTarget.Legacy;
            return new UTF8Encoding(false).GetBytes(RuleCodeGen.Generate(profile, t));
        }

        [Theory]
        [MemberData(nameof(GoldenCases))]
        public void Canonical_Generate_Matches_Golden_Sha256(string stem, string target, string expectedSha256, int expectedBytes)
        {
            var bytes = GoldenBytes(stem, target);
            Assert.Equal(expectedBytes, bytes.Length);
            var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Assert.Equal(expectedSha256, actual);
        }

        [Theory]
        [MemberData(nameof(GoldenCases))]
        public void Canonical_Generate_Is_CSharp5_Safe(string stem, string target, string expectedSha256, int expectedBytes)
        {
            var src = Encoding.UTF8.GetString(GoldenBytes(stem, target));
            Assert.DoesNotContain("$\"", src);
            Assert.DoesNotContain("?.", src);
            Assert.DoesNotContain("??=", src);
            Assert.DoesNotContain("nameof(", src);
            Assert.DoesNotContain("out var ", src);
            // 식 본문 멤버 금지 (람다 `() =>` 는 C#3 정상 문법이므로 제외 — 멤버 선언 줄만 검사)
            Assert.False(Regex.IsMatch(src, @"(?m)^\s{8}(public|private|protected|internal)\s+[^;]*=>"),
                "C#5 금지: 식 본문 멤버(=>) 발견 (" + stem + "/" + target + ")");
            Assert.Contains("class " + RuleCodeGen.ClassName(stem) + " : DefaultExecutor", src);
            Assert.NotNull(expectedSha256);
            Assert.True(expectedBytes > 0);
        }
    }
}
