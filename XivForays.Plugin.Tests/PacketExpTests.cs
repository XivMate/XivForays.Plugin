using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class PacketExpTests
{
    private static Observation Sampled() => new()
    {
        Kind = ObservationKind.ElementalExp, NoticeRow = 9051, ExpBefore = 100, ExpAfter = 999,
        ExpNeededBefore = 1000, ExpNeededAfter = 1000, ExpLevelBefore = 10, ExpLevelAfter = 11,
        ExpFlags = FieldworkRows.ExpFlagSharedWindow | FieldworkRows.ExpFlagReadMissing,
        PlayerElementalLevel = 10
    };

    private static Observation Notice(PacketLedger ledger, long seq, long tick, uint total, uint amount)
    {
        ledger.Add(seq, tick, 0, 109, 0x80040001, 0x80000010, total, 1000, amount, 20);
        ledger.AddNotice(seq + 1, 9051, tick + 10, [0, (int)amount, 20]);
        var pair = ledger.PairExp((int)amount, tick + 10);
        Assert.NotNull(pair);
        return PacketStamp.ForNotice(Sampled(), pair, ledger.PathState, ledger.Why, ledger,
            ledger.Entries.Single(e => e.Seq == seq));
    }

    [Fact]
    public void PlainGainUsesPacketAndKeepsSampledRecordForComparison()
    {
        var ledger = new PacketLedger();
        var sampled = Notice(ledger, 1, 100, 150, 50);
        var result = PacketExpRecords.Apply(sampled, ledger);
        Assert.Equal(100u, result.ExpBefore);
        Assert.Equal(150u, result.ExpAfter);
        Assert.Equal(1000u, result.ExpNeededAfter);
        Assert.Null(result.ExpNeededBefore);
        Assert.Equal(10u, result.ExpLevelBefore);
        Assert.Equal(10u, result.ExpLevelAfter);
        Assert.Null(result.PktExpBeforeWhy);
        Assert.Equal(0, result.ExpFlags);
        Assert.Equal(999u, sampled.ExpAfter);
    }

    [Fact]
    public void TwoGainsInBurstHaveIndependentTotals()
    {
        var ledger = new PacketLedger();
        var first = Notice(ledger, 1, 100, 150, 50);
        var second = Notice(ledger, 3, 130, 220, 70);
        var a = PacketExpRecords.Apply(first, ledger);
        var b = PacketExpRecords.Apply(second, ledger);
        Assert.Equal((100u, 150u), (a.ExpBefore, a.ExpAfter));
        Assert.Equal((150u, 220u), (b.ExpBefore, b.ExpAfter));
        Assert.Equal(0, a.ExpFlags.GetValueOrDefault() & 128);
        Assert.Equal(0, b.ExpFlags.GetValueOrDefault() & 128);
    }

    [Theory]
    [InlineData(9053u, 11, 10)]
    [InlineData(9054u, 9, 10)]
    public void EventLevelNoticeSuppressesBefore(uint row, int after, int before)
    {
        var ledger = new PacketLedger();
        var sampled = Notice(ledger, 1, 100, 20, 50);
        ledger.AddNotice(3, row, 120, [after, before, 0]);
        var result = PacketExpRecords.Apply(sampled, ledger);
        Assert.Null(result.ExpBefore);
        Assert.Equal((byte)1, result.PktExpBeforeWhy);
        Assert.Equal(20u, result.ExpAfter);
        Assert.Equal(before, result.ExpLevelFrom);
        Assert.Equal(after, result.ExpLevelTo);
        Assert.Equal((uint)before, result.ExpLevelBefore);
        Assert.Equal((uint)after, result.ExpLevelAfter);
        Assert.Equal(32 | 64, result.ExpFlags);
    }

    [Fact]
    public void LevelNoticeBelongsToLatestExpAndStopsAtDefeatOrWindowEnd()
    {
        var ledger = new PacketLedger();
        var first = Notice(ledger, 1, 100, 150, 50);
        var second = Notice(ledger, 3, 130, 220, 70);
        ledger.AddNotice(5, 9053, 150, [11, 10]);
        Assert.Null(PacketExpRecords.Apply(first, ledger).PktExpBeforeWhy);
        Assert.Equal((byte)1, PacketExpRecords.Apply(second, ledger).PktExpBeforeWhy);
        ledger = new PacketLedger();
        first = Notice(ledger, 1, 100, 150, 50);
        ledger.AddNotice(3, 557, 120, []);
        ledger.AddNotice(4, 9053, 130, [11, 10]);
        Assert.Null(PacketExpRecords.Apply(first, ledger).PktExpBeforeWhy);
        ledger = new PacketLedger();
        first = Notice(ledger, 1, 100, 150, 50);
        ledger.AddNotice(3, 9053, 500_111, [11, 10]);
        Assert.Null(PacketExpRecords.Apply(first, ledger).PktExpBeforeWhy);
    }

    [Fact]
    public void AmountLargerThanTotalDoesNotUnderflow()
    {
        var ledger = new PacketLedger();
        var result = PacketExpRecords.Apply(Notice(ledger, 1, 100, 20, 50), ledger);
        Assert.Null(result.ExpBefore);
        Assert.Equal((byte)2, result.PktExpBeforeWhy);
        Assert.Equal(20u, result.ExpAfter);
        Assert.Equal(64, result.ExpFlags);
    }

    [Fact]
    public void NoPacketKeepsSampleFallbackAndSharedFlag()
    {
        var ledger = new PacketLedger();
        ledger.AddNotice(1, 9051, 100, [0, 50]);
        var sampled = PacketStamp.ForNotice(Sampled(), ledger.PairExp(50, 100), ledger.PathState, ledger.Why, ledger);
        Assert.Equal(sampled with { PktExpBeforeWhy = 3 }, PacketExpRecords.Apply(sampled, ledger));
        Assert.Equal((byte)2, sampled.PacketPath);
    }

    [Fact]
    public void PathOffAfterNoticeKeepsSampleFallback()
    {
        var ledger = new PacketLedger();
        var sampled = Notice(ledger, 1, 100, 150, 50);
        ledger.Disable("hook");
        var result = PacketStamp.AtEmit(sampled, ledger.PathState, ledger.Why, null);
        result = PacketExpRecords.Apply(result, ledger);
        Assert.Equal(100u, result.ExpBefore);
        Assert.Equal(999u, result.ExpAfter);
        Assert.Equal((byte)3, result.PktExpBeforeWhy);
        Assert.Equal((byte)0, result.PacketPath);
        Assert.Equal(128 | 64, result.ExpFlags);
    }
}
