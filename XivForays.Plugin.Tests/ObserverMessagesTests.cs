#if XIVFORAYS_DEV
using System.Text;
using Xunit;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivForays.Plugin.Tests;

[Collection("Capture key")]
public class ObserverMessagesTests
{
    private static void Add(ObserverMessages ring, long number, long tick, params byte[] bytes) =>
        ring.Add(number, 7, 100, tick, 5, 2, 9, 639, bytes.Length, ObserverMessages.Content.Kept, bytes);

    [Fact]
    public void ATriggerWritesOneSecondBeforeAndOneSecondAfterOnce()
    {
        var lines = new List<string>();
        var ring = new ObserverMessages(lines.Add);
        Add(ring, 1, 1_000_000, 1);
        Add(ring, 2, 2_500_000, 2);
        Add(ring, 3, 3_000_000, 0xAB, 0xCD);
        Assert.Empty(lines);
        ring.Trigger(3_100_000);
        ring.Trigger(3_100_000);
        Add(ring, 4, 4_100_000, 4);
        Add(ring, 5, 4_100_001, 5);
        Assert.Equal(["msg=2 ", "msg=3 ", "msg=4 "], lines.Select(l => l[l.IndexOf("msg=", StringComparison.Ordinal)..][..6]));
        Assert.Contains("hook=msg", lines[1]);
        Assert.Equal("after=100 tick=3000000 wall=5 hook=msg th=2 tgt=9 op=639 size=2 msg=3 grp=7 raw=ABCD", lines[1]);
        Assert.Equal(0, ring.Lost);
    }

    [Fact]
    public void AnHourOfPacksWritesEveryMessageOnceWithNoGap()
    {
        // A death every 0.3 s for an hour and 250 messages a second: more than the busiest camp seen (215).
        long lines = 0, characters = 0;
        var previous = 0L;
        var ring = new ObserverMessages(line =>
        {
            var at = line.IndexOf(" msg=", StringComparison.Ordinal) + 5;
            var number = long.Parse(line.AsSpan(at, line.IndexOf(' ', at) - at));
            Assert.Equal(previous + 1, number);
            previous = number;
            lines++;
            characters += line.Length;
        });
        var bytes = new byte[60];
        const int messages = 250 * 3600;
        for (var i = 1; i <= messages; i++)
        {
            Add(ring, i, i * 4000L, bytes);
            if (i % 75 == 0) ring.Trigger(i * 4000L);
        }
        Assert.Equal(messages, lines);
        Assert.Equal(0, ring.Lost);
        Assert.False(ring.Full);
        Assert.True(characters < ObserverMessages.SessionCap / 5);
    }

    [Fact]
    public void APartyOfThreeWithOneNearAndOneFarIsCountedRight()
    {
        var party = new BozjaParty(1, 3, [1u, 2u, 3u]);
        Assert.Equal((byte)3, party.Size);
        Assert.Equal((byte)1, party.ContainsKiller(1));
        Assert.Equal((byte)1, party.ContainsKiller(3));
        Assert.Equal((byte)0, party.ContainsKiller(4));
        var record = NoticeSnapshot.Apply(new XivMate.DataGathering.Forays.Dalamud.Models.Observation
            { Kind = XivMate.DataGathering.Forays.Dalamud.Models.ObservationKind.Loot },
            default, [new(20, 0, 0), new(900, 0, 0)], true);
        Assert.Equal((byte)3, record.PartyTotal);
        Assert.Equal((byte)1, record.PartyWithin30);
    }

    [Fact]
    public void ABusySecondStaysInFixedMemoryAndSaysWhatItLost()
    {
        var lines = new List<string>();
        var ring = new ObserverMessages(lines.Add);
        var bytes = new byte[ObserverMessages.ContentCap];
        for (var i = 0; i < ObserverMessages.Slots + 10; i++)
            Add(ring, i, i, BitConverter.GetBytes(i));
        Assert.Equal(10, ring.Lost);
        ring.Trigger(ObserverMessages.Slots + 10);
        Assert.Equal(ObserverMessages.Slots, lines.Count);
        Assert.EndsWith("raw=0A000000", lines[0]);
        Assert.EndsWith(Convert.ToHexString(BitConverter.GetBytes(ObserverMessages.Slots + 9)), lines[^1]);
        Assert.True(bytes.Length * 2000L <= ObserverMessages.PoolBytes);
    }

    [Fact]
    public void RawMessagesStopAtTheCapAndSaySo()
    {
        var lines = new List<string>();
        var ring = new ObserverMessages(lines.Add, 200);
        ring.Trigger(1);
        for (var i = 0; i < 10; i++)
            Add(ring, i, 2, 1, 2, 3);
        Assert.Equal(2, lines.Count);
        Assert.True(ring.Full);
    }

    [Theory]
    [InlineData("Li Wu", true)]
    [InlineData("Y'shtola Rhul", true)]
    [InlineData("こんにちは", true)]
    [InlineData("Éa Öb", true)]
    [InlineData("gg", false)]
    public void NamesAndChatAreRecognised(string text, bool expected)
    {
        byte[] bytes = [1, 0, 0, 0, .. Encoding.UTF8.GetBytes(text), 0, 0, 7];
        Assert.Equal(expected, ObserverPrivacy.HasText(bytes));
    }

    [Fact]
    public void ARewardControlMessageIsNotTakenForText()
    {
        var bytes = new byte[32];
        BitConverter.TryWriteBytes(bytes.AsSpan(0), (ushort)517);
        BitConverter.TryWriteBytes(bytes.AsSpan(4), 4576u);
        BitConverter.TryWriteBytes(bytes.AsSpan(12), 31135u);
        Assert.False(ObserverPrivacy.HasText(bytes));
    }

    [Fact]
    public void SpawnChatSocialAndScrambledMessagesAreNeverKept()
    {
        // 209 player spawn, 300 NPC spawn, 617 social, 638 invite, 231 and 160 print a chat line, 673 search comment.
        foreach (ushort opcode in new ushort[] { 209, 300, 301, 568, 788, 617, 638, 231, 160, 673, 580, 373 })
            Assert.False(ObserverPrivacy.MayKeep(opcode, ObserverPrivacy.GameVersion));
        Assert.True(ObserverPrivacy.MayKeep(639, ObserverPrivacy.GameVersion));
        Assert.True(ObserverPrivacy.MayKeep(846, ObserverPrivacy.GameVersion));
        Assert.False(ObserverPrivacy.MayKeep(639, "2027.01.01.0000.0000"));
        Assert.False(ObserverPrivacy.MayKeep(639, null));
    }

    [Fact]
    public void OnlyTheMessagesOwnRecordGivesASize()
    {
        byte[] Owner(long message, uint target, ulong length)
        {
            var bytes = new byte[ObserverSize.LookBack];
            BitConverter.TryWriteBytes(bytes.AsSpan(0x100 + 0x24), target);
            BitConverter.TryWriteBytes(bytes.AsSpan(0x100 + 0x30), length);
            BitConverter.TryWriteBytes(bytes.AsSpan(0x100 + 0x38), message);
            return bytes;
        }
        Assert.Equal(48, ObserverSize.FromOwner(Owner(0x5000, 9, 48), 0x5000, 9, 639));
        Assert.Equal(-1, ObserverSize.FromOwner(Owner(0x5001, 9, 48), 0x5000, 9, 639));
        Assert.Equal(-1, ObserverSize.FromOwner(Owner(0x5000, 8, 48), 0x5000, 9, 639));
        Assert.Equal(-1, ObserverSize.FromOwner(Owner(0x5000, 9, 40), 0x5000, 9, 639));
        Assert.Equal(-1, ObserverSize.FromOwner(Owner(0x5000, 9, 1 << 20), 0x5000, 9, 639));
        Assert.Equal(48, ObserverSize.Safe(639));
        Assert.Equal(ObserverSize.Smallest, ObserverSize.Safe(1));
    }

    [Fact]
    public void AFullFolderStopsWritingAndDeletesNothing()
    {
        using var folder = new ObserverTests.TestFolder();
        var old = folder.File("observer-20260228.log");
        File.WriteAllText(old, new string('x', 400));
        using var files = new ObserverFiles(folder.Path, "1", 1000, 700, deleteOldest: false);
        Assert.True(files.Write(new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), new string('1', 100)));
        Assert.False(files.Write(new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), new string('2', 300)));
        Assert.True(files.Full);
        Assert.True(File.Exists(old));
    }

    [Fact]
    public void TheFileNamesTheBuildAndCountsDroppedLines()
    {
        using var folder = new ObserverTests.TestFolder();
        using (var observer = new ObserverLog(folder.File("observer.log"), "1"))
        {
            observer.Enabled = true;
            observer.Enqueue("line");
        }
        var path = Directory.GetFiles(folder.Path).Single();
        using var gzip = new System.IO.Compression.GZipStream(File.OpenRead(path), System.IO.Compression.CompressionMode.Decompress);
        var text = new StreamReader(gzip).ReadToEnd().TrimEnd().Split('\n');
        Assert.Contains(" capture=" + ObserverLog.Build, text[0]);
        Assert.Contains("hook=stat when=close dropped=0", text[^1]);
    }
}
#endif
