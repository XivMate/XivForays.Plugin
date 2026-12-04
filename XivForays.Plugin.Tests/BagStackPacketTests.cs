using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class BagStackPacketTests
{
    private const long Tick = 1_000_000;

    private sealed class Fixture
    {
        public PacketLedger Ledger { get; } = new();
        private readonly List<long> baselineAlarms = [];

        public void Seed(uint quantity, ushort slot = 0, uint item = 71, ushort container = 0)
        {
            var seq = -(baselineAlarms.Count + 1L);
            baselineAlarms.Add(seq);
            Ledger.NoteInventoryPacket(seq, 0, item, quantity, container, slot: slot);
        }

        public void Update(long seq, uint quantity, ushort slot = 0, uint item = 71, ushort container = 0,
            long tick = Tick) => Ledger.NoteInventoryPacket(seq, tick, item, quantity, container, slot: slot);

        public void Verify(long[] alarms, long[] quiet)
        {
            void Check()
            {
                Assert.False(Ledger.Disabled);
                Assert.Equal(baselineAlarms.Count + alarms.Length, Ledger.Stats.UnmatchedPackets);
                Assert.Equal(quiet.Length, Ledger.Stats.QuietPackets);
                Assert.Equal(baselineAlarms.Concat(alarms).Order(), Ledger.UnmatchedPackets.Order());
                Assert.Equal(quiet.Order(), Ledger.QuietPackets.Order());
            }
            Ledger.Settle(Tick + PacketLedger.PairUs + PacketLedger.SettleAgeUs + 100);
            Check();
            // Force a rederivation without changing slot or item evidence.
            Ledger.AddNotice(-10_000, 9053, Tick / 2, [2, 1]);
            Check();
            var repeated = Ledger.Settle(Tick + PacketLedger.PairUs + PacketLedger.SettleAgeUs + 101);
            Assert.Equal(0, repeated.UnmatchedPackets);
            Assert.Equal(0, repeated.QuietPackets);
            Check();
        }
    }

    [Theory]
    [InlineData(71, 70, 0)]
    [InlineData(19, 18, 1)]
    [InlineData(19, 18, 2)]
    [InlineData(19, 18, 3)]
    [InlineData(1, 0, 0)]
    public void SameItemDecreaseIsQuiet(int before, int after, int container)
    {
        var f = new Fixture();
        f.Seed((uint)before, container: (ushort)container);
        f.Update(1, (uint)after, container: (ushort)container);
        f.Verify([], [1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(19)]
    public void ItemZeroEmptiesAnObservedStack(int quantity)
    {
        var f = new Fixture();
        f.Seed(19);
        f.Update(1, (uint)quantity, item: 0);
        f.Verify([], [1]);
    }

    [Fact]
    public void RaiseNewSlotAndDifferentItemStayAlarms()
    {
        var f = new Fixture();
        f.Seed(19);
        f.Update(1, 20);
        f.Update(2, 1, slot: 1);
        f.Update(3, 1, item: 72);
        f.Verify([1, 2, 3], []);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DecreaseDoesNotHideLaterLootIncrease(bool lootNotice, bool anotherSlot)
    {
        var f = new Fixture();
        f.Seed(19);
        if (anotherSlot) f.Seed(10, slot: 1);
        f.Update(1, 18);
        f.Update(2, anotherSlot ? 11u : 19u, slot: anotherSlot ? (ushort)1 : (ushort)0, tick: Tick + 1);
        if (lootNotice) f.Ledger.NoteLoot(71, 1, Tick + 2);
        f.Verify(lootNotice ? [] : [2], [1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExactMoveUsesOneDecreaseOnce(bool upArrivesFirst)
    {
        var f = new Fixture();
        f.Seed(19);
        f.Seed(10, slot: 1);
        if (upArrivesFirst) f.Update(2, 11, slot: 1);
        f.Update(1, 18);
        if (!upArrivesFirst) f.Update(2, 11, slot: 1);
        f.Verify([], [1, 2]);
    }

    [Fact]
    public void ExactMoveCanFillAKnownEmptySlotInAnotherBag()
    {
        var f = new Fixture();
        f.Seed(19);
        f.Seed(0, item: 0, container: 3);
        f.Update(1, 0);
        f.Update(2, 19, container: 3);
        f.Verify([], [1, 2]);
    }

    [Fact]
    public void LargerIncreaseCannotUseSmallerDecrease()
    {
        var f = new Fixture();
        f.Seed(19);
        f.Seed(10, slot: 1);
        f.Update(1, 18);
        f.Update(2, 12, slot: 1);
        f.Verify([2], [1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OneDecreaseCannotExplainTwoIncreases(bool settleBetween)
    {
        var f = new Fixture();
        f.Seed(19);
        f.Seed(10, slot: 1);
        f.Seed(10, slot: 2);
        f.Update(1, 18);
        f.Update(2, 11, slot: 1);
        if (settleBetween) f.Ledger.Settle(Tick + PacketLedger.SettleAgeUs + 1);
        f.Update(3, 11, slot: 2);
        f.Verify([3], [1, 2]);
    }

    [Fact]
    public void LateDecreaseCorrectsAnAlreadySettledMoveIncrease()
    {
        var f = new Fixture();
        f.Seed(19);
        f.Seed(10, slot: 1);
        f.Update(1, 11, slot: 1);
        f.Ledger.Settle(Tick + PacketLedger.SettleAgeUs + 1);
        Assert.Contains(1L, f.Ledger.UnmatchedPackets);
        f.Update(2, 18, tick: Tick + 1);
        Assert.DoesNotContain(1L, f.Ledger.UnmatchedPackets);
        f.Verify([], [1, 2]);
    }

    [Fact]
    public void MoveReservationSurvivesEvidenceExpiryAndCannotBeReused()
    {
        var ledger = new PacketLedger();
        ledger.NoteInventoryPacket(-1, 0, 71, 19, 0, slot: 0);
        ledger.NoteInventoryPacket(-2, 0, 71, 10, 0, slot: 1);
        ledger.NoteInventoryPacket(-3, 0, 71, 10, 0, slot: 2);
        ledger.NoteInventoryPacket(1, Tick, 71, 18, 0, slot: 0);
        ledger.NoteInventoryPacket(2, Tick + 10, 71, 11, 0, slot: 1);
        ledger.Settle(2 * Tick);
        ledger.Advance(Tick + PacketLedger.KeepUs + 1);
        Assert.DoesNotContain(ledger.Entries, e => e.Seq == 1);
        Assert.Contains(ledger.Entries, e => e.Seq == 2);
        ledger.NoteInventoryPacket(3, Tick + 20, 71, 11, 0, slot: 2);
        ledger.Settle(Tick + PacketLedger.KeepUs + 2);
        Assert.False(ledger.Disabled);
        Assert.Equal(2, ledger.Stats.QuietPackets);
        Assert.Equal(4, ledger.Stats.UnmatchedPackets);
        Assert.Equal(new long[] { 1, 2 }, ledger.QuietPackets);
        Assert.Contains(3L, ledger.UnmatchedPackets);
    }

    [Theory]
    [InlineData(500_000, true)]
    [InlineData(500_001, false)]
    public void MoveMustBeWithinPairingWindow(long gap, bool quiet)
    {
        var f = new Fixture();
        f.Seed(19);
        f.Seed(10, slot: 1);
        f.Update(1, 18);
        f.Update(2, 11, slot: 1, tick: Tick + gap);
        f.Verify(quiet ? [] : [2], quiet ? [1, 2] : [1]);
    }

    [Fact]
    public void MoveCannotUseAnUnknownSlotOrDifferentItem()
    {
        var f = new Fixture();
        f.Seed(19);
        f.Seed(19, slot: 2, item: 72);
        f.Update(1, 0);
        f.Update(2, 19, slot: 1);
        f.Update(3, 19, slot: 2);
        f.Verify([2, 3], [1]);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(1000)]
    [InlineData(2000)]
    [InlineData(3200)]
    public void OtherContainersKeepDecreaseAlarms(int container)
    {
        var f = new Fixture();
        f.Seed(19, container: (ushort)container);
        f.Update(1, 18, container: (ushort)container);
        f.Verify([1], []);
    }

    [Fact]
    public void MissingSlotKeepsDecreaseAlarm()
    {
        var f = new Fixture();
        f.Seed(19);
        f.Ledger.NoteInventoryPacket(1, Tick, 71, 18, 0);
        f.Verify([1], []);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ScopeChangesClearSlotBaselines(int dimension)
    {
        var ledger = new PacketLedger();
        var visit = new Guid(1, 0, 0, new byte[8]);
        ledger.EnsureScope(visit, 795, 1);
        ledger.NoteInventoryPacket(1, 0, 71, 19, 0, slot: 0);
        ledger.EnsureScope(dimension == 0 ? new Guid(2, 0, 0, new byte[8]) : visit,
            dimension == 1 ? 827u : 795u, dimension == 2 ? 2 : 1);
        ledger.NoteInventoryPacket(2, Tick, 71, 18, 0, slot: 0);
        ledger.Settle(2 * Tick);
        Assert.False(ledger.Disabled);
        Assert.Equal(2, ledger.Stats.UnmatchedPackets);
        Assert.Equal(0, ledger.Stats.QuietPackets);
        Assert.Equal(new long[] { 1, 2 }, ledger.UnmatchedPackets);
    }

    [Fact]
    public void ArrivalOrderBaselineSurvivesTickReordering()
    {
        var f = new Fixture();
        f.Seed(19);
        f.Update(1, 18, tick: Tick + 2);
        f.Update(2, 19, tick: Tick + 1);
        var increase = Assert.Single(f.Ledger.Entries, e => e.Seq == 2);
        Assert.Equal(18u, increase.PreviousQuantity);
        f.Verify([2], [1]);
    }

    [Fact]
    public void SlotMapIsBoundedLikeInventoryPacketState()
    {
        var ledger = new PacketLedger();
        for (ushort slot = 0; slot <= PacketLedger.Capacity; slot++)
            ledger.NoteInventoryPacket(slot + 1, slot, 71, 19, 0, slot: slot);
        ledger.NoteInventoryPacket(10_000, Tick, 71, 18, 0, slot: 0);
        var entry = Assert.Single(ledger.Entries, e => e.Seq == 10_000);
        Assert.Null(entry.PreviousItem);
        Assert.Null(entry.PreviousQuantity);
        ledger.Settle(2 * Tick);
        Assert.False(ledger.Disabled);
        Assert.Contains(10_000L, ledger.UnmatchedPackets);
        Assert.Equal(0, ledger.Stats.QuietPackets);
    }

    [Fact]
    public void ReplayPassesSlotAndKeepsDecreasesQuietWithoutHidingLoot()
    {
        var result = LedgerReplay.ReplaySession("session-01", new[]
        {
            "seq=1 tick=0 hook=invu container=0 context=1 slot=0 item=71 qty=19",
            "seq=2 tick=1000000 hook=invu container=0 context=1 slot=0 item=71 qty=18",
            "seq=3 tick=1000001 hook=invu container=0 context=1 slot=0 item=71 qty=19",
            "seq=4 tick=1000002 hook=rec kind=9 src=logmessage game=71 qty=1 noticeOrdinal=1"
        });
        Assert.Equal(1, result.Stats.UnmatchedPackets);
        Assert.Equal(1, result.Stats.QuietPackets);
    }
    [Fact]
    public void StaleSlotBaselineIsNotTrusted()
    {
        var ledger = new PacketLedger();
        ledger.NoteInventoryPacket(1, 0, 71, 19, 0, slot: 0);
        ledger.NoteInventoryPacket(2, PacketLedger.KeepUs + 1, 71, 1, 0, slot: 0);
        var entry = Assert.Single(ledger.Entries, e => e.Seq == 2);
        Assert.Null(entry.PreviousQuantity);
        ledger.Settle(PacketLedger.KeepUs + 2_000_000);
        Assert.Contains(2L, ledger.UnmatchedPackets);
    }

}
