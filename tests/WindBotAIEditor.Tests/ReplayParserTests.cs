using System;
using System.IO;
using System.Linq;
using WindBotAIEditor.Services;
using Xunit;

namespace WindBotAIEditor.Tests
{
    public sealed class ReplayParserTests
    {
        [Fact]
        public void Sample_YrpX_Decompresses_And_Parses_With_Zero_Errors()
        {
            var path = CdbFixture.FixturePath("sample.yrpX");
            var replay = ReplayParser.Parse(path);
            Assert.True(replay.Compressed);
            Assert.True(replay.ExtendedHeader);
            Assert.Equal(68, replay.PacketCount);
            Assert.Equal(1, replay.TurnCount);
            Assert.False(replay.CorruptPacket);
            Assert.Equal("", replay.CorruptMessage);
            Assert.Equal(0, replay.TrailingBytes);
            Assert.True(replay.DecompressedBytes > 0);
            Assert.Equal(ReplayParser.REPLAY_YRPX, replay.Id); // 'yrpX'
            Assert.Contains("Hellzgate", replay.PlayerSummary);
            Assert.Equal(1, replay.Packets.Count(p => p.Message == ReplayMsg.NEW_TURN));
            Assert.Equal(1, replay.Packets.Count(p => p.Message == ReplayMsg.START));
            Assert.Contains(replay.Packets, p => p.Message == ReplayMsg.MOVE);
        }

        [Fact]
        public void Sample_Bytes_And_File_Parse_Are_Equal()
        {
            var path = CdbFixture.FixturePath("sample.yrpX");
            var fromFile = ReplayParser.Parse(path);
            var fromBytes = ReplayParser.Parse(File.ReadAllBytes(path));
            Assert.Equal(fromFile.PacketCount, fromBytes.PacketCount);
            Assert.Equal(fromFile.TurnCount, fromBytes.TurnCount);
            Assert.Equal(fromFile.PlayerSummary, fromBytes.PlayerSummary);
            Assert.Equal(fromFile.Flags, fromBytes.Flags);
        }

        [Fact]
        public void IsCompressed_Detects_Sample()
        {
            var path = CdbFixture.FixturePath("sample.yrpX");
            Assert.True(ReplayParser.IsCompressed(path));
        }

        [Fact]
        public void Truncated_Header_Throws_ReplayFormatException()
        {
            Assert.Throws<ReplayFormatException>(() => ReplayParser.Parse(new byte[10]));
        }

        [Fact]
        public void Unknown_Magic_Throws_ReplayFormatException()
        {
            var bytes = new byte[64];
            bytes[0] = 0x11;
            var ex = Assert.Throws<ReplayFormatException>(() => ReplayParser.Parse(bytes));
            Assert.Contains("리플레이 파일이 아닙니다", ex.Message);
        }

        [Fact]
        public void Corrupted_Compressed_Body_Throws_Fixed_Message()
        {
            var path = CdbFixture.FixturePath("sample.yrpX");
            var bytes = File.ReadAllBytes(path);
            // 헤더(32B) 이후 압축 본문을 절단 — 해제 실패 고정 메시지 확인
            Array.Resize(ref bytes, 96);
            var ex = Assert.Throws<ReplayFormatException>(() => ReplayParser.Parse(bytes));
            Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        }
    }
}

