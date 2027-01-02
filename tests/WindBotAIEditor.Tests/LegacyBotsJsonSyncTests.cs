using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using WindBotAIEditor.Models;
using WindBotAIEditor.Services;
using Xunit;

namespace WindBotAIEditor.Tests
{
    /// <summary>
    /// R21: 레거시 bots.json 자동 갱신 서비스(LegacyBotsJsonSync) 단위 검증.
    /// 모든 테스트는 D:\rea-out\_probe\r21\tmp_tests (D: 없으면 임시폴더) 아래
    /// 고유 임시 폴더를 만들고 finally 에서 정리한다 — 실제 EDOPro/WindBot 폴더는 건드리지 않는다.
    /// </summary>
    public sealed class LegacyBotsJsonSyncTests
    {
        private const string ExistingTwoEntries =
            "[\r\n" +
            "  {\r\n" +
            "    \"name\": \"ABC-드래곤 버스터\",\r\n" +
            "    \"deck\": \"ABC\",\r\n" +
            "    \"difficulty\": 3,\r\n" +
            "    \"masterRules\": [\r\n" +
            "      5\r\n" +
            "    ]\r\n" +
            "  },\r\n" +
            "  {\r\n" +
            "    \"name\": \"푸른 눈의 백룡\",\r\n" +
            "    \"deck\": \"Blue-Eyes\",\r\n" +
            "    \"difficulty\": 2,\r\n" +
            "    \"masterRules\": [\r\n" +
            "      3,\r\n" +
            "      4,\r\n" +
            "      5\r\n" +
            "    ]\r\n" +
            "  }\r\n" +
            "]";

        private static string NewTempRoot()
        {
            var baseDir = Directory.Exists("D:\\")
                ? Path.Combine("D:\\", "rea-out", "_probe", "r21", "tmp_tests")
                : Path.Combine(Path.GetTempPath(), "WindBotAIEditor_r21_tests");
            var root = Path.Combine(baseDir, "t_" + Guid.NewGuid().ToString("N").Substring(0, 10));
            Directory.CreateDirectory(root);
            return root;
        }

        private static WindBotProject NewProject(string root, BuildTarget target = BuildTarget.Legacy)
        {
            Directory.CreateDirectory(Path.Combine(root, "Decks"));
            return new WindBotProject(root) { Target = target };
        }

        private static void WriteDeck(WindBotProject p, string rawFileName, string content = "#main\n")
        {
            File.WriteAllText(Path.Combine(p.Root, "Decks", rawFileName), content, new UTF8Encoding(false));
        }

        private static void WriteBots(WindBotProject p, string json)
        {
            File.WriteAllText(p.BotsJson, json, new UTF8Encoding(false));
        }

        private static void SafeDelete(string root)
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }

        [Fact]
        public void Null_Project_Is_NoOp()
        {
            var r = LegacyBotsJsonSync.Sync(null, "MyBot", "MyBot");
            Assert.Equal(LegacyBotsSyncOutcome.NoOp, r.Outcome);
            Assert.False(r.Changed);
        }

        [Fact]
        public void Portable_Project_Never_Creates_BotsJson()
        {
            var root = NewTempRoot();
            try
            {
                var p = NewProject(root, BuildTarget.Iceygo);
                WriteDeck(p, "AI_MyBot.ydk");
                var r = LegacyBotsJsonSync.Sync(p, "MyBot", "MyBot");
                Assert.Equal(LegacyBotsSyncOutcome.NoOp, r.Outcome);
                Assert.False(r.Changed);
                Assert.False(File.Exists(p.BotsJson));
                Assert.False(File.Exists(p.BotsJson + ".bak"));
            }
            finally { SafeDelete(root); }
        }

        [Fact]
        public void Portable_Project_Never_Modifies_Existing_BotsJson()
        {
            var root = NewTempRoot();
            try
            {
                var p = NewProject(root, BuildTarget.Iceygo);
                WriteDeck(p, "AI_MyBot.ydk");
                WriteBots(p, ExistingTwoEntries);
                var before = File.ReadAllBytes(p.BotsJson);
                File.SetLastWriteTimeUtc(p.BotsJson, new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
                var r = LegacyBotsJsonSync.Sync(p, "MyBot", "MyBot");
                Assert.Equal(LegacyBotsSyncOutcome.NoOp, r.Outcome);
                Assert.Equal(before, File.ReadAllBytes(p.BotsJson));
                Assert.False(File.Exists(p.BotsJson + ".bak"));
                Assert.Equal(new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc), File.GetLastWriteTimeUtc(p.BotsJson));
            }
            finally { SafeDelete(root); }
        }

        [Fact]
        public void Legacy_New_Bot_Adds_Entry_Preserves_Order_And_Unknown_Fields_And_Backup()
        {
            var root = NewTempRoot();
            try
            {
                var p = NewProject(root);
                WriteDeck(p, "AI_NewBot.ydk");
                var original =
                    "[\r\n" +
                    "  {\r\n" +
                    "    \"name\": \"커스텀 봇\",\r\n" +
                    "    \"deck\": \"ABC\",\r\n" +
                    "    \"difficulty\": 2,\r\n" +
                    "    \"masterRules\": [\r\n" +
                    "      4,\r\n" +
                    "      5\r\n" +
                    "    ],\r\n" +
                    "    \"flags\": [\r\n" +
                    "      \"a\",\r\n" +
                    "      \"b\"\r\n" +
                    "    ],\r\n" +
                    "    \"custom\": {\r\n" +
                    "      \"nested\": true,\r\n" +
                    "      \"n\": 7\r\n" +
                    "    },\r\n" +
                    "    \"futureField\": \"keep-me\"\r\n" +
                    "  },\r\n" +
                    "  {\r\n" +
                    "    \"name\": \"얼터가이스트\",\r\n" +
                    "    \"deck\": \"Altergeist\",\r\n" +
                    "    \"difficulty\": 3,\r\n" +
                    "    \"masterRules\": [\r\n" +
                    "      4,\r\n" +
                    "      5\r\n" +
                    "    ]\r\n" +
                    "  }\r\n" +
                    "]";
                WriteBots(p, original);

                var r = LegacyBotsJsonSync.Sync(p, "NewBot", "NewBot");

                Assert.True(r.Outcome == LegacyBotsSyncOutcome.Added, r.Outcome + " :: " + r.Message);
                Assert.True(r.Changed);
                Assert.Contains("레거시 bots.json 자동 갱신됨", r.Message);
                Assert.Equal("NewBot", r.Deck);
                Assert.Equal(p.BotsJson + ".bak", r.BackupPath);

                // 백업은 수정 전 원본 그대로
                Assert.True(File.Exists(p.BotsJson + ".bak"));
                Assert.Equal(original, File.ReadAllText(p.BotsJson + ".bak", Encoding.UTF8));
                Assert.False(File.Exists(p.BotsJson + ".tmp"));

                var updatedText = File.ReadAllText(p.BotsJson, Encoding.UTF8);
                using var doc = JsonDocument.Parse(updatedText);
                var arr = doc.RootElement;
                Assert.Equal(JsonValueKind.Array, arr.ValueKind);
                Assert.Equal(3, arr.GetArrayLength());

                // 기존 항목·순서·알 수 없는 추가 속성 100% 보존
                Assert.Equal("커스텀 봇", arr[0].GetProperty("name").GetString());
                Assert.Equal("ABC", arr[0].GetProperty("deck").GetString());
                Assert.Equal(2, arr[0].GetProperty("difficulty").GetInt32());
                Assert.Equal(new[] { 4, 5 }, arr[0].GetProperty("masterRules").EnumerateArray().Select(x => x.GetInt32()).ToArray());
                Assert.Equal(new[] { "a", "b" }, arr[0].GetProperty("flags").EnumerateArray().Select(x => x.GetString()).ToArray());
                Assert.True(arr[0].GetProperty("custom").GetProperty("nested").GetBoolean());
                Assert.Equal(7, arr[0].GetProperty("custom").GetProperty("n").GetInt32());
                Assert.Equal("keep-me", arr[0].GetProperty("futureField").GetString());
                Assert.Equal("Altergeist", arr[1].GetProperty("deck").GetString());

                // 신규 항목은 기존 스키마와 동일한 형식 + 기본값 Difficulty 3 / masterRules [5]
                var added = arr[2];
                Assert.Equal("NewBot", added.GetProperty("name").GetString());
                Assert.Equal("NewBot", added.GetProperty("deck").GetString());
                Assert.Equal(3, added.GetProperty("difficulty").GetInt32());
                Assert.Equal(new[] { 5 }, added.GetProperty("masterRules").EnumerateArray().Select(x => x.GetInt32()).ToArray());
                Assert.False(string.IsNullOrWhiteSpace(updatedText));

                // 기존 로더로도 정상 역직렬화된다 (스키마 호환)
                var loaded = p.LoadBots();
                Assert.Equal(3, loaded.Count);
                Assert.Equal("NewBot", loaded[2].Deck);
                Assert.Equal(3, loaded[2].Difficulty);
                Assert.Equal(new List<int> { 5 }, loaded[2].MasterRules);
            }
            finally { SafeDelete(root); }
        }

        [Fact]
        public void Legacy_Existing_Deck_Match_Is_CaseInsensitive_Preserves_Custom_Fields_And_Is_Idempotent()
        {
            var root = NewTempRoot();
            try
            {
                var p = NewProject(root);
                WriteDeck(p, "AI_raisemoon.ydk");
                var original =
                    "[\r\n" +
                    "  {\r\n" +
                    "    \"name\": \"내 커스텀 레이즈문\",\r\n" +
                    "    \"deck\": \"raisemoon\",\r\n" +
                    "    \"difficulty\": 1,\r\n" +
                    "    \"masterRules\": [\r\n" +
                    "      4,\r\n" +
                    "      5\r\n" +
                    "    ],\r\n" +
                    "    \"flags\": [\r\n" +
                    "      \"custom\"\r\n" +
                    "    ],\r\n" +
                    "    \"unknownExtra\": 123\r\n" +
                    "  }\r\n" +
                    "]";
                WriteBots(p, original);
                var before = File.ReadAllBytes(p.BotsJson);

                var r1 = LegacyBotsJsonSync.Sync(p, "RaiseMoon", "SomeOtherName");
                Assert.Equal(LegacyBotsSyncOutcome.Unchanged, r1.Outcome);
                Assert.False(r1.Changed);
                Assert.Equal(before, File.ReadAllBytes(p.BotsJson));
                Assert.False(File.Exists(p.BotsJson + ".bak"));

                var r2 = LegacyBotsJsonSync.Sync(p, "AI_raisemoon.ydk", "raisemoon");
                Assert.Equal(LegacyBotsSyncOutcome.Unchanged, r2.Outcome);
                Assert.Equal(before, File.ReadAllBytes(p.BotsJson));
                Assert.Equal(original, File.ReadAllText(p.BotsJson, Encoding.UTF8));
            }
            finally { SafeDelete(root); }
        }

        [Fact]
        public void Legacy_Existing_Name_Match_Is_NoOp()
        {
            var root = NewTempRoot();
            try
            {
                var p = NewProject(root);
                WriteDeck(p, "AI_MyBot.ydk");
                var original =
                    "[\r\n" +
                    "  {\r\n" +
                    "    \"name\": \"MyBot\",\r\n" +
                    "    \"deck\": \"OtherDeck\",\r\n" +
                    "    \"difficulty\": 0,\r\n" +
                    "    \"masterRules\": [\r\n" +
                    "      3\r\n" +
                    "    ]\r\n" +
                    "  }\r\n" +
                    "]";
                WriteBots(p, original);
                var r = LegacyBotsJsonSync.Sync(p, "MyBot", "mybot");
                Assert.Equal(LegacyBotsSyncOutcome.Unchanged, r.Outcome);
                Assert.Equal(original, File.ReadAllText(p.BotsJson, Encoding.UTF8));
                Assert.False(File.Exists(p.BotsJson + ".bak"));
            }
            finally { SafeDelete(root); }
        }

        [Fact]
        public void Second_Save_Is_Idempotent_NoOp_Does_Not_Rewrite_Or_Touch_Backup()
        {
            var root = NewTempRoot();
            try
            {
                var p = NewProject(root);
                WriteDeck(p, "AI_MyBot.ydk");
                WriteBots(p, ExistingTwoEntries);

                var first = LegacyBotsJsonSync.Sync(p, "MyBot", "MyBot");
                Assert.Equal(LegacyBotsSyncOutcome.Added, first.Outcome);
                var afterFirst = File.ReadAllBytes(p.BotsJson);
                var backupAfterFirst = File.ReadAllBytes(p.BotsJson + ".bak");
                File.SetLastWriteTimeUtc(p.BotsJson, new DateTime(2021, 5, 6, 7, 8, 9, DateTimeKind.Utc));

                var second = LegacyBotsJsonSync.Sync(p, "MyBot", "MyBot");
                Assert.Equal(LegacyBotsSyncOutcome.Unchanged, second.Outcome);
                Assert.False(second.Changed);
                Assert.Equal(afterFirst, File.ReadAllBytes(p.BotsJson));
                Assert.Equal(backupAfterFirst, File.ReadAllBytes(p.BotsJson + ".bak"));
                Assert.Equal(new DateTime(2021, 5, 6, 7, 8, 9, DateTimeKind.Utc), File.GetLastWriteTimeUtc(p.BotsJson));
            }
            finally { SafeDelete(root); }
        }

        [Fact]
        public void Backup_Is_Single_Rolling_File_No_Timestamp_Proliferation()
        {
            var root = NewTempRoot();
            try
            {
                var p = NewProject(root);
                WriteDeck(p, "AI_Alpha.ydk");
                WriteDeck(p, "AI_Beta.ydk");
                WriteBots(p, ExistingTwoEntries);
                var original = File.ReadAllBytes(p.BotsJson);

                Assert.Equal(LegacyBotsSyncOutcome.Added, LegacyBotsJsonSync.Sync(p, "Alpha", "Alpha").Outcome);
                var afterAlpha = File.ReadAllBytes(p.BotsJson);
                Assert.Equal(original, File.ReadAllBytes(p.BotsJson + ".bak"));

                Assert.Equal(LegacyBotsSyncOutcome.Added, LegacyBotsJsonSync.Sync(p, "Beta", "Beta").Outcome);
                Assert.Equal(afterAlpha, File.ReadAllBytes(p.BotsJson + ".bak"));

                var rootFiles = Directory.GetFiles(p.Root).Select(Path.GetFileName).OrderBy(x => x).ToArray();
                Assert.Equal(new[] { "bots.json", "bots.json.bak" }, rootFiles);
                Assert.Empty(Directory.GetFiles(p.Root, "bots.json.bak-*"));
                Assert.Empty(Directory.GetFiles(p.Root, "*.tmp"));
                Assert.Equal(4, p.LoadBots().Count);
            }
            finally { SafeDelete(root); }
        }

        [Fact]
        public void Empty_Or_Invalid_Deck_Name_Is_Safe_NoOp()
        {
            var root = NewTempRoot();
            try
            {
                var p = NewProject(root);
                WriteDeck(p, "AI_MyBot.ydk");
                WriteBots(p, ExistingTwoEntries);
                var before = File.ReadAllBytes(p.BotsJson);

                foreach (var bad in new string?[] { null, "", "   ", "AI_", "AI_.ydk", "../MyBot", "..\\MyBot", "My/Bot", "bad:name" })
                {
                    var r = LegacyBotsJsonSync.Sync(p, bad, "MyBot");
                    Assert.Equal(LegacyBotsSyncOutcome.NoOp, r.Outcome);
                    Assert.False(r.Changed);
                }
                Assert.Equal(before, File.ReadAllBytes(p.BotsJson));
                Assert.False(File.Exists(p.BotsJson + ".bak"));
            }
            finally { SafeDelete(root); }
        }

        [Fact]
        public void NonBot_Or_Missing_Deck_Is_Safe_NoOp()
        {
            var root = NewTempRoot();
            try
            {
                var p = NewProject(root);
                // AI_ 접두사가 없는 일반 덱 파일만 존재 → 레거시 봇 덱 감지 대상이 아니다
                WriteDeck(p, "MyPlayerDeck.ydk");
                WriteBots(p, ExistingTwoEntries);
                var before = File.ReadAllBytes(p.BotsJson);

                var r1 = LegacyBotsJsonSync.Sync(p, "MyPlayerDeck", "MyPlayerDeck");
                Assert.Equal(LegacyBotsSyncOutcome.NoOp, r1.Outcome);
                var r2 = LegacyBotsJsonSync.Sync(p, "DoesNotExist", "DoesNotExist");
                Assert.Equal(LegacyBotsSyncOutcome.NoOp, r2.Outcome);

                Assert.Equal(before, File.ReadAllBytes(p.BotsJson));
                Assert.False(File.Exists(p.BotsJson + ".bak"));
                Assert.Equal(2, p.LoadBots().Count);
            }
            finally { SafeDelete(root); }
        }

        [Fact]
        public void Missing_BotsJson_Is_NoOp_And_Is_Not_Created()
        {
            var root = NewTempRoot();
            try
            {
                var p = NewProject(root);
                WriteDeck(p, "AI_MyBot.ydk");
                Assert.False(File.Exists(p.BotsJson));
                var r = LegacyBotsJsonSync.Sync(p, "MyBot", "MyBot");
                Assert.Equal(LegacyBotsSyncOutcome.NoOp, r.Outcome);
                Assert.False(File.Exists(p.BotsJson));
                Assert.False(File.Exists(p.BotsJson + ".bak"));
            }
            finally { SafeDelete(root); }
        }

        [Theory]
        [InlineData("{ broken json")]
        [InlineData("{\"bots\": []}")]
        [InlineData("not json at all")]
        [InlineData("")]
        public void Corrupt_Or_NonArray_BotsJson_Is_Safe_NoWrite(string corrupt)
        {
            var root = NewTempRoot();
            try
            {
                var p = NewProject(root);
                WriteDeck(p, "AI_MyBot.ydk");
                WriteBots(p, corrupt);
                var before = File.ReadAllBytes(p.BotsJson);

                var r = LegacyBotsJsonSync.Sync(p, "MyBot", "MyBot");
                Assert.Equal(LegacyBotsSyncOutcome.InvalidBotsJson, r.Outcome);
                Assert.False(r.Changed);
                Assert.Equal(before, File.ReadAllBytes(p.BotsJson));
                Assert.False(File.Exists(p.BotsJson + ".bak"));
                Assert.False(File.Exists(p.BotsJson + ".tmp"));
            }
            finally { SafeDelete(root); }
        }

        [Fact]
        public void Empty_Array_And_AI_Prefixed_DeckName_Adds_Normalized_Entry()
        {
            var root = NewTempRoot();
            try
            {
                var p = NewProject(root);
                WriteDeck(p, "AI_NewBot.ydk");
                WriteBots(p, "[]");

                var r = LegacyBotsJsonSync.Sync(p, "AI_NewBot.ydk", "NewBot");
                Assert.Equal(LegacyBotsSyncOutcome.Added, r.Outcome);
                Assert.Equal("NewBot", r.Deck);
                Assert.Equal("[]", File.ReadAllText(p.BotsJson + ".bak", Encoding.UTF8));

                var loaded = p.LoadBots();
                Assert.Single(loaded);
                Assert.Equal("NewBot", loaded[0].Name);
                Assert.Equal("NewBot", loaded[0].Deck);
                Assert.Equal(3, loaded[0].Difficulty);
                Assert.Equal(new List<int> { 5 }, loaded[0].MasterRules);
            }
            finally { SafeDelete(root); }
        }

        [Fact]
        public void NormalizeDeckName_Handles_Prefix_Suffix_And_Invalid_Input()
        {
            Assert.Equal("MyBot", LegacyBotsJsonSync.NormalizeDeckName("MyBot"));
            Assert.Equal("MyBot", LegacyBotsJsonSync.NormalizeDeckName("AI_MyBot.ydk"));
            Assert.Equal("MyBot", LegacyBotsJsonSync.NormalizeDeckName("ai_MyBot.YDK"));
            Assert.Equal("Blue-Eyes", LegacyBotsJsonSync.NormalizeDeckName("AI_Blue-Eyes.ydk"));
            Assert.Null(LegacyBotsJsonSync.NormalizeDeckName(null));
            Assert.Null(LegacyBotsJsonSync.NormalizeDeckName("  "));
            Assert.Null(LegacyBotsJsonSync.NormalizeDeckName("AI_"));
            Assert.Null(LegacyBotsJsonSync.NormalizeDeckName("../x"));
            Assert.Null(LegacyBotsJsonSync.NormalizeDeckName("a/b"));
        }
    }
}
