using System;
using System.IO;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;
using Xunit;

namespace WindBotAIEditor.Tests
{
    /// <summary>정본 3종 × 2타깃 골든 해시 + CDB 고정 로드 픽스처 (xUnit IClassFixture).</summary>
    public sealed class CdbFixture : IDisposable
    {
        public const string CdbRoot = @"D:\edopro\repositories";
        public static string FixturesDir => Path.Combine(AppContext.BaseDirectory, "fixtures");

        public CdbFixture()
        {
            if (!Directory.Exists(FixturesDir))
                throw new DirectoryNotFoundException("테스트 픽스처 폴더가 없습니다: " + FixturesDir);
            EnsureCdb();
        }

        public static int EnsureCdb()
        {
            if (CardDatabase.Instance.IsOpen) return CardDatabase.Instance.Paths.Count;
            var src = RuntimeLocator.ResolveCdbSources(null, CdbRoot);
            if (!src.IsOpen)
                throw new InvalidOperationException("고정 CDB 경로에서 cdb 를 찾지 못했습니다: " + CdbRoot);
            CardDatabase.Instance.OpenMany(src.Files);
            return CardDatabase.Instance.Paths.Count;
        }

        public static AiProfile LoadProfile(string stem)
        {
            EnsureCdb();
            var path = Path.Combine(FixturesDir, stem + ".rules.json");
            Assert.True(ProfileLoader.Read(path, out var profile, out var error), "정본 규칙 로드 실패: " + error);
            Assert.NotNull(profile);
            return profile!;
        }

        public static string FixturePath(string name) => Path.Combine(FixturesDir, name);

        // 프로세스 전역 CardDatabase 는 테스트 프로세스 종료 시까지 열어 둔다 (다음 클래스 재오픈 비용/결정성).
        public void Dispose() { }
    }
}
