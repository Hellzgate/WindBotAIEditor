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
    /// </summary>
    /// <remarks>
    /// R22 패치 1 (2027-01-02) 재기준화 — 두 가지를 함께 반영했다.
    /// <list type="number">
    /// <item>환경 의존 헤더 정규화: 생성물의 <c>// 열린 CDB texts.desc 스캔: unique N · 공식 M …</c> 줄은 로컬 CDB 집합
    /// (<c>D:\edopro\repositories</c>) 이 바뀔 때마다 값이 달라져 **코드젠 회귀와 무관하게** 골든이 깨졌다
    /// (R22 패치 전 실측: 6/6 실패 — 코드 diff 0, 헤더 카운트만 25447/20316 → 25450/20319). 그래서 이 줄만 정규화하고
    /// 나머지 바이트는 그대로 해시한다.</item>
    /// <item>R22 코드젠 패치(OnSelectOption 미매치 <c>-1(pass)</c>) 반영.</item>
    /// </list>
    /// 골든 기준 아티팩트(정규화 사본 + MD5SUMS): <c>D:\rea-out\_probe\r22\build\golden_r22</c>
    /// (직전 기준 <c>D:\rea-out\_probe\r20\build\golden_w3a</c> 는 원본 그대로 보존).
    /// </remarks>
    public sealed class GoldenHashTests : IClassFixture<CdbFixture>
    {
        public static IEnumerable<object[]> GoldenCases()
        {
            yield return new object[] { "SunGodTimeWizardExecutor", "legacy", "476f65bdd86750500ac0323f970c3c424124e8ae388d5caca3e1b5bee5d705f4", 683163 };
            yield return new object[] { "SunGodTimeWizardExecutor", "iceygo", "cf40b7ca5b2789828b1d79962e6e479e26790160ae6350eab1a16326ba12239d", 701566 };
            yield return new object[] { "DarkTimeWizardExecutor", "legacy", "c617a75751c3c730025506b74a2977ffea5f13687a303403a0b2196998691936", 488833 };
            yield return new object[] { "DarkTimeWizardExecutor", "iceygo", "2e1df0b71782c4f9892715eaf1cb170302a6c0db3baab5a94bb8a4f8f9b714de", 508141 };
            yield return new object[] { "raisemoonExecutor", "legacy", "310080c80c06dea2c7bce338c8c28f1b8fcf73d4a0ab5652366e126ba4df792c", 251317 };
            yield return new object[] { "raisemoonExecutor", "iceygo", "4f4708a14d2c604e114d9031c7f1a44a61da6a0818cabc2f8dde433cb8ee8a88", 263471 };
        }

        /// <summary>로컬 CDB 집합에 따라 값이 바뀌는 헤더 줄 — 골든 비교 전에 고정 문자열로 치환한다(줄바꿈은 보존).</summary>
        private static readonly Regex EnvironmentHeader = new Regex(
            @"(?m)^(\s*// 열린 CDB texts\.desc 스캔:)[^\r\n]*", RegexOptions.Compiled);

        private static string NormalizeEnvironmentHeader(string src)
        {
            // "${1}" — "$1" 뒤에 숫자가 붙으면 PowerShell/C# 치환에서 변수로 오인될 수 있어 중괄호 표기 사용
            return EnvironmentHeader.Replace(src, "${1} <환경 의존 카운트 정규화>");
        }

        public static byte[] GoldenBytes(string stem, string target)
        {
            var profile = CdbFixture.LoadProfile(stem);
            var t = target == "iceygo" ? BuildTarget.Iceygo : BuildTarget.Legacy;
            return new UTF8Encoding(false).GetBytes(RuleCodeGen.Generate(profile, t));
        }

        /// <summary>골든 해시 비교용 바이트 — 환경 의존 헤더만 정규화한 뒤 UTF-8(BOM 없음) 인코딩.</summary>
        public static byte[] NormalizedGoldenBytes(string stem, string target)
        {
            var profile = CdbFixture.LoadProfile(stem);
            var t = target == "iceygo" ? BuildTarget.Iceygo : BuildTarget.Legacy;
            var src = NormalizeEnvironmentHeader(RuleCodeGen.Generate(profile, t));
            return new UTF8Encoding(false).GetBytes(src);
        }

        [Theory]
        [MemberData(nameof(GoldenCases))]
        public void Canonical_Generate_Matches_Golden_Sha256(string stem, string target, string expectedSha256, int expectedBytes)
        {
            var bytes = NormalizedGoldenBytes(stem, target);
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
