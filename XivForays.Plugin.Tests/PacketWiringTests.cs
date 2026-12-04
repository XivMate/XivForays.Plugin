using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class PacketWiringTests
{
    [Fact]
    public void RawAwardsAndInventoryCountAsUnmatchedWithoutInventingDeathLinks()
    {
        var ledger = new PacketLedger();
        ledger.Add(1, 100, 11, 6, 99, 0, 0, 0, 0, 0);
        ledger.Add(2, 101, 0, 109, 0x80040001, 1, 71, 2, 0, 0);
        ledger.Add(3, 102, 0, 517, 3743, 72, 3, 0, 0, 0);
        ledger.NoteInventoryPacket(4, 103, 73, 9);
        Assert.Equal(4, ledger.Stats.LedgerSize);
        var report = ledger.Settle(1_000_000);
        Assert.Equal(3, report.UnmatchedPackets);
        Assert.Equal(new long[] { 2, 3, 4 }, ledger.UnmatchedPackets);
        Assert.Null(ledger.LinkOf(2)); Assert.Null(ledger.LinkOf(3)); Assert.Null(ledger.LinkOf(4));
        Assert.Empty(report.Groups);
        Assert.Equal(0, ledger.Settle(2_000_000).UnmatchedPackets);
    }

    [Fact]
    public void LootNoticesCoverRawAwardsButReleaseWithoutInventoryIsNotCheckable()
    {
        var ledger = new PacketLedger();
        ledger.Add(1, 100, 0, 109, 0x80040001, 1, 71, 2, 0, 0);
        ledger.Add(2, 101, 0, 517, 1948, 71, 2, 0, 0, 0);
        ledger.NoteLoot(71, 2, 110);
        var report = ledger.Settle(1_000_000);
        Assert.Equal(0, report.UnmatchedPackets);
        Assert.Equal(Balance.NotCheckable, Assert.Single(report.Groups).Loot);
        Assert.Null(ledger.LinkOf(1)); Assert.Null(ledger.LinkOf(2));
    }

    [Fact]
    public void ObservedStacksProduceOnlyKnownDeltasAndResetDropsTheBaseline()
    {
        var state = new InventoryPacketState();
        Assert.Empty(state.Observe(1, 0, 2, 71, 10, true));
        Assert.Equal(new[] { (71, 3) }, state.Observe(1, 0, 2, 71, 13, true));
        Assert.Equal(new[] { (71, -13), (72, 2) }, state.Observe(1, 0, 2, 72, 2, true));
        Assert.Empty(state.Observe(1, 0, 3, 72, 10, false));
        Assert.Equal(new[] { (72, 1) }, state.Observe(1, 0, 3, 72, 11, true));
        state.Clear();
        Assert.Empty(state.Observe(1, 0, 2, 72, 5, true));
    }

    [Fact]
    public void InventoryPacketAndKnownDeltaBalanceLootWithoutDeathOwnership()
    {
        var ledger = new PacketLedger();
        ledger.NoteInventoryPacket(1, 100, 71, 13);
        ledger.NoteInventoryDelta(71, 3, 100);
        ledger.NoteLoot(71, 3, 110);
        var report = ledger.Settle(1_000_000);
        Assert.Equal(0, report.UnmatchedPackets);
        Assert.Equal(Balance.Balanced, Assert.Single(report.Groups).Loot);
    }

    [Fact]
    public void AutomaticResetsAndOverflowNotifyBeforeClearingHistory()
    {
        var ledger = new PacketLedger();
        var reports = new List<SettleReport>();
        var sizes = new List<int>();
        ledger.Settled += report => { reports.Add(report); sizes.Add(ledger.Entries.Length); };
        ledger.Add(1, 100, 0, 12, 1, 100, 0, 0, 0, 0);
        ledger.Reset("recording");
        Assert.Equal("recording", reports.Single().ForceReason);
        Assert.Equal(1, sizes.Single()); Assert.Empty(ledger.Entries);
        ledger.EnsureScope(new Guid(1, 0, 0, new byte[8]), 1, 1);
        ledger.Add(2, 200, 0, 12, 2, 100, 0, 0, 0, 0);
        ledger.EnsureScope(new Guid(2, 0, 0, new byte[8]), 2, 2);
        Assert.Equal("visit", reports.Last().ForceReason);
        for (var i = 1; i <= PacketLedger.Capacity + 1; i++)
            ledger.Add(100 + i, 1000 + i, 0, 517, 3743, 71, 1, 0, 0, 0);
        Assert.Equal("overflow", reports.Last().ForceReason);
        Assert.Equal(PacketLedger.Capacity, sizes.Last());
        Assert.Equal(1, reports.Last().Stats.Overflow);
        Assert.Equal(PacketLedger.Capacity, reports.Last().UnmatchedPackets);
        ledger.Reset("disposal");
        Assert.Equal("disposal", reports.Last().ForceReason);
    }

    [Fact]
    public void DisabledPathDoesNotAccumulateLootOrInventory()
    {
        var ledger = new PacketLedger(); ledger.Disable("hook");
        ledger.NoteLoot(71, 3, 100); ledger.NoteInventoryDelta(71, 3, 100);
        ledger.NoteInventoryPacket(1, 100, 71, 13);
        Assert.Empty(ledger.Entries);
    }
}
