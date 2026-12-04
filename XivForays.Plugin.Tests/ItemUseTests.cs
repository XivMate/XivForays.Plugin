using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class ItemUseTests
{
    private const long Tick = 2_000_000;
    private const uint Item = 22306;

    private sealed class Fixture
    {
        public PacketLedger Ledger { get; } = new();
        private readonly List<long> baselineAlarms = [];
        private long newest = Tick;

        public void Seed(uint quantity, uint item = Item, ushort slot = 0, long tick = 0)
        {
            var seq = -(baselineAlarms.Count + 1L);
            baselineAlarms.Add(seq);
            Update(seq, quantity, item, slot, tick: tick);
        }

        public void Update(long seq = 1, uint quantity = 70, uint item = Item, ushort? slot = 0,
            ushort? container = 0, long tick = Tick)
        {
            newest = Math.Max(newest, tick);
            Ledger.NoteInventoryPacket(seq, tick, item, quantity, container, slot: slot);
        }

        public void Use(long tick = Tick, uint action = Item)
        {
            newest = Math.Max(newest, tick);
            Ledger.NoteItemUse(10_000, tick, action);
        }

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
            var settle = newest + PacketLedger.PairUs + PacketLedger.SettleAgeUs + 100;
            Ledger.Settle(settle);
            Check();
            // An earlier unrelated notice forces derivation to rebuild the retained journal.
            Ledger.AddNotice(-10_000, 9053, Tick / 2, [2, 1]);
            Check();
            var repeated = Ledger.Settle(settle + 1);
            Assert.Equal(0, repeated.UnmatchedPackets);
            Assert.Equal(0, repeated.QuietPackets);
            Check();
        }
    }

    [Theory]
    [InlineData(false, 70)]
    [InlineData(true, 70)]
    [InlineData(true, 71)]
    [InlineData(true, 0)]
    public void FirstStackReadingNeedsUseEvidenceRegardlessOfQuantity(bool use, uint quantity)
    {
        var f = new Fixture();
        // The earlier quantity 71 was never observed, so only the arriving value is recorded.
        f.Update(quantity: quantity);
        if (use) f.Use();
        Assert.Null(Assert.Single(f.Ledger.Entries).PreviousItem);
        f.Verify(use ? [] : [1], use ? [1] : []);
    }

    [Theory]
    [InlineData(-900_000, true)]
    [InlineData(900_000, true)]
    [InlineData(-1_000_000, true)]
    [InlineData(1_000_000, true)]
    [InlineData(-1_100_000, false)]
    [InlineData(1_100_000, false)]
    public void UseWindowIncludesEitherOrderAndExactlyOneSecond(long offset, bool quiet)
    {
        var f = new Fixture();
        if (offset < 0) f.Use(Tick + offset);
        f.Update();
        if (offset >= 0) f.Use(Tick + offset);
        f.Verify(quiet ? [] : [1], quiet ? [1] : []);
    }

    [Theory]
    [InlineData(22306, true)]
    [InlineData(1022306, true)]
    [InlineData(46003, false)]
    [InlineData(1046003, false)]
    [InlineData(0, false)]
    [InlineData(1000000, false)]
    public void OnlyTheSameNormalizedNonzeroItemExplainsPacket(uint action, bool quiet)
    {
        var f = new Fixture();
        f.Use(action: action);
        f.Update();
        f.Verify(quiet ? [] : [1], quiet ? [1] : []);
    }

    [Fact]
    public void PacketForAnotherItemStaysAlarm()
    {
        var f = new Fixture();
        f.Use();
        f.Update(item: 46003);
        f.Verify([1], []);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(19)]
    public void KnownStackRaiseByUsedAmountStaysAlarm(uint amount)
    {
        var f = new Fixture();
        f.Seed(70);
        f.Use();
        f.Update(quantity: 70 + amount, tick: Tick + 1);
        f.Verify([1], []);
    }

    [Fact]
    public void KnownStackRaiseAfterSameTickDecreaseAndUseStaysAlarm()
    {
        var f = new Fixture();
        f.Seed(71);
        f.Update(quantity: 70);
        f.Use();
        f.Update(2, 71);
        f.Verify([2], [1]);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(22306, 0)]
    [InlineData(46003, 71)]
    public void KnownEmptyOrDifferentItemSlotCannotUseItemUseEvidence(uint previousItem, uint previousQuantity)
    {
        var f = new Fixture();
        f.Seed(previousQuantity, previousItem);
        f.Use();
        f.Update();
        f.Verify([1], []);
    }

    [Theory]
    [InlineData(true, 70)]
    [InlineData(true, 72)]
    [InlineData(false, 72)]
    public void StaleBaselineNeedsUseEvidence(bool use, uint quantity)
    {
        var f = new Fixture();
        f.Seed(71);
        var tick = PacketLedger.KeepUs + 1;
        if (use) f.Use(tick);
        f.Update(quantity: quantity, tick: tick);
        var entry = Assert.Single(f.Ledger.Entries, e => e.Seq == 1);
        Assert.Null(entry.PreviousItem);
        Assert.Null(entry.PreviousQuantity);
        f.Verify(use ? [] : [1], use ? [1] : []);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AllBagContainersAcceptUseEvidence(ushort container)
    {
        var f = new Fixture();
        f.Use();
        f.Update(container: container);
        f.Verify([], [1]);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(1000)]
    [InlineData(2000)]
    [InlineData(3200)]
    [InlineData(null)]
    public void OtherOrUnknownContainersStayAlarms(int? container)
    {
        var f = new Fixture();
        f.Use();
        f.Update(container: (ushort?)container);
        f.Verify([1], []);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(22306, null)]
    [InlineData(0, 0)]
    public void EmptyItemOrMissingSlotStaysAlarm(uint item, int? slot)
    {
        var f = new Fixture();
        f.Use();
        f.Update(item: item, slot: (ushort?)slot);
        f.Verify([1], []);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void LootNoticeKeepsPacketOutOfBothLists(bool use, bool noticeAfterSettle)
    {
        var f = new Fixture();
        f.Update();
        if (use) f.Use();
        if (noticeAfterSettle) f.Ledger.Settle(Tick + PacketLedger.SettleAgeUs + 1);
        f.Ledger.NoteLoot((int)Item, 1, Tick + 1);
        f.Verify([], []);
    }

    [Fact]
    public void MoveKeepsDecreaseQuietAndIncreaseAlarmEvenWithUse()
    {
        var f = new Fixture();
        f.Seed(71);
        f.Seed(10, slot: 1);
        f.Use();
        f.Update(quantity: 70);
        f.Update(2, 11, slot: 1);
        f.Verify([2], [1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ScopeChangesClearItemUses(int dimension)
    {
        var f = new Fixture();
        var visit = new Guid(1, 0, 0, new byte[8]);
        f.Ledger.EnsureScope(visit, 795, 1);
        f.Use();
        f.Ledger.EnsureScope(dimension == 0 ? new Guid(2, 0, 0, new byte[8]) : visit,
            dimension == 1 ? 827u : 795u, dimension == 2 ? 2 : 1);
        f.Update();
        f.Verify([1], []);
    }

    [Fact]
    public void LateUseCorrectsAlreadySettledPacketWithoutDoubleCounting()
    {
        var f = new Fixture();
        f.Update();
        f.Ledger.Settle(Tick + PacketLedger.SettleAgeUs + 1);
        Assert.Equal(new long[] { 1 }, f.Ledger.UnmatchedPackets);
        f.Use(Tick + 900_000);
        Assert.Empty(f.Ledger.UnmatchedPackets);
        Assert.Equal(new long[] { 1 }, f.Ledger.QuietPackets);
        f.Verify([], [1]);
    }

    [Fact]
    public void UsesStayOutsideJournalAndAreCappedAt256()
    {
        var f = new Fixture();
        for (uint item = 1; item <= 257; item++) f.Use(action: item);
        Assert.Empty(f.Ledger.Entries);
        Assert.Equal(0, f.Ledger.Stats.LedgerSize);
        f.Update(item: 1);
        f.Update(2, item: 257, slot: 1);
        f.Verify([1], [2]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UsesExpireRelativeToNewestTickOrUse(bool advanceByUse)
    {
        var f = new Fixture();
        f.Use();
        if (advanceByUse) f.Use(Tick + PacketLedger.KeepUs + 1, 46003);
        else f.Ledger.Advance(Tick + PacketLedger.KeepUs + 1);
        // Reordered evidence must not bring an expired use back into scope.
        f.Use();
        f.Update();
        f.Verify([1], []);
    }

    [Fact]
    public void OffPathIgnoresUseEvidence()
    {
        var ledger = new PacketLedger();
        ledger.MarkGap("test");
        ledger.NoteItemUse(1, Tick, Item);
        Assert.Equal(PacketPath.Off, ledger.PathState);
        Assert.DoesNotContain(ledger.Entries, e => !e.Gap);
        Assert.Equal(0, ledger.Stats.QuietPackets);
    }

    [Theory]
    [InlineData(22306, 22306, 0)]
    [InlineData(46003, 1046003, 7_000)]
    public void ReplayMatchesOwnActionThroughExplicitPlayer(uint item, uint action, long delay)
    {
        var result = LedgerReplay.ReplaySession("session-01", new[]
        {
            $"seq=1 tick=2000000 hook=invu container=0 context=1 slot=0 item={item} qty=70",
            $"seq=2 tick={Tick + delay} hook=fx src=42 action={action}"
        }, player: 42);
        Assert.Equal(1, result.Stats.QuietPackets);
        Assert.Equal(0, result.Stats.UnmatchedPackets);
    }

    [Theory]
    [InlineData("src=43 action=22306")]
    [InlineData("action=22306")]
    [InlineData("src=42")]
    public void ReplayIgnoresOtherOrIncompleteActions(string fields)
    {
        var result = LedgerReplay.ReplaySession("session-01", new[]
        {
            "seq=1 tick=2000000 hook=invu container=0 context=1 slot=0 item=22306 qty=70",
            $"seq=2 tick=2000001 hook=fx {fields}"
        }, player: 42);
        Assert.Equal(0, result.Stats.QuietPackets);
        Assert.Equal(1, result.Stats.UnmatchedPackets);
    }

    [Fact]
    public void OneUseExcusesOnlyTheNearestUnseenPacket()
    {
        var f = new Fixture();
        f.Use(Tick);
        f.Update(1, 1, slot: 5, tick: Tick + 400_000);
        f.Update(2, 1, slot: 6, tick: Tick + 100_000);
        f.Verify(alarms: [1], quiet: [2]);
    }

    [Fact]
    public void TwoUsesExcuseTwoUnseenPackets()
    {
        var f = new Fixture();
        f.Use(Tick);
        f.Use(Tick + 50_000);
        f.Update(1, 1, slot: 5, tick: Tick + 100_000);
        f.Update(2, 1, slot: 6, tick: Tick + 150_000);
        f.Update(3, 1, slot: 7, tick: Tick + 200_000);
        f.Verify(alarms: [3], quiet: [1, 2]);
    }
}
