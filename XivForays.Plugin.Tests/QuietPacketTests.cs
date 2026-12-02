using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class QuietPacketTests
{
    private static void Carrier(PacketLedger ledger, long seq, long tick, uint row = 2173, uint item = 24122) =>
        ledger.Add(seq, tick, 0, 517, row, item, 0, 0, 0, 0);

    [Fact]
    public void FateCarrierAndTenEquippedUpdatesAreQuiet()
    {
        var ledger = new PacketLedger();
        Carrier(ledger, 1, 100);
        for (var i = 0; i < 10; i++) ledger.NoteInventoryPacket(2 + i, 101 + i, (uint)(71 + i), 1, 1000);
        var report = ledger.Settle(1_000_000);
        Assert.Equal(0, report.UnmatchedPackets);
        Assert.Equal(0, ledger.Stats.UnmatchedPackets);
        Assert.Equal(11, report.QuietPackets);
        Assert.Equal(11, ledger.Stats.QuietPackets);
        Assert.Equal(Enumerable.Range(1, 11).Select(i => (long)i), ledger.QuietPackets);
        Assert.Empty(ledger.UnmatchedPackets);
        Assert.Equal(0, ledger.Settle(2_000_000).QuietPackets);
        Assert.Equal(11, ledger.Stats.QuietPackets);
    }

    [Fact]
    public void ForgeBagAndCarrierWithNoticeAreQuiet()
    {
        var ledger = new PacketLedger();
        ledger.NoteInventoryPacket(1, 100, 24122, 1, 0);
        Carrier(ledger, 2, 101, 3743);
        ledger.AddNotice(3, 3743, 102, []);
        var report = ledger.Settle(1_000_000);
        Assert.Equal(0, report.UnmatchedPackets);
        Assert.Equal(0, ledger.Stats.UnmatchedPackets);
        Assert.Equal(2, report.QuietPackets);
        Assert.Equal(2, ledger.Stats.QuietPackets);
        Assert.Equal(new long[] { 1, 2 }, ledger.QuietPackets);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(999)]
    [InlineData(2001)]
    [InlineData(3199)]
    [InlineData(3600)]
    [InlineData(4000)]
    [InlineData(null)]
    public void UnexplainedOrUnknownInventoryContainerStaysAlarm(int? container)
    {
        var ledger = new PacketLedger();
        if (container is { } c) ledger.NoteInventoryPacket(1, 100, 71, 1, (ushort)c);
        else ledger.NoteInventoryPacket(1, 100, 71, 1);
        Assert.Equal(container is { } value ? (ushort?)value : null, Assert.Single(ledger.Entries).Container);
        var report = ledger.Settle(1_000_000);
        Assert.Equal(1, report.UnmatchedPackets);
        Assert.Equal(1, ledger.Stats.UnmatchedPackets);
        Assert.Equal(0, report.QuietPackets);
        Assert.Equal(0, ledger.Stats.QuietPackets);
        Assert.Equal(new long[] { 1 }, ledger.UnmatchedPackets);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(2000)]
    [InlineData(3200)]
    [InlineData(3201)]
    [InlineData(3300)]
    [InlineData(3400)]
    [InlineData(3500)]
    [InlineData(3599)]
    public void NoticeLessInventoryContainersAreQuiet(int container)
    {
        var ledger = new PacketLedger();
        ledger.NoteInventoryPacket(1, 100, 71, 1, (ushort)container);
        Assert.Equal((ushort)container, Assert.Single(ledger.Entries).Container);
        Assert.Equal(1, ledger.Settle(1_000_000).QuietPackets);
        Assert.Equal(0, ledger.Stats.UnmatchedPackets);
    }

    [Fact]
    public void DifferentItemCarrierDoesNotExplainBagUpdate()
    {
        var ledger = new PacketLedger();
        ledger.NoteInventoryPacket(1, 100, 71, 1, 0);
        Carrier(ledger, 2, 101, item: 72);
        ledger.Settle(1_000_000);
        Assert.Equal(1, ledger.Stats.UnmatchedPackets);
        Assert.Equal(new long[] { 1 }, ledger.UnmatchedPackets);
        Assert.Equal(new long[] { 2 }, ledger.QuietPackets);
    }

    [Theory]
    [InlineData(557)]
    [InlineData(549)]
    [InlineData(9051)]
    [InlineData(9020)]
    [InlineData(9021)]
    [InlineData(9022)]
    [InlineData(9023)]
    [InlineData(9024)]
    [InlineData(9025)]
    [InlineData(9026)]
    [InlineData(9027)]
    [InlineData(3743)]
    public void PairableCarrierRequiresSameRowNotice(int row)
    {
        var ledger = new PacketLedger();
        Carrier(ledger, 1, 100, (uint)row);
        ledger.AddNotice(2, row == 3743 ? 549u : 3743u, 101, [1]);
        ledger.Settle(1_000_000);
        Assert.Equal(1, ledger.Stats.UnmatchedPackets);
        Assert.Equal(0, ledger.Stats.QuietPackets);
        ledger.AddNotice(3, (uint)row, 102, [1, 1]);
        Assert.Equal(0, ledger.Stats.UnmatchedPackets);
        Assert.Equal(1, ledger.Stats.QuietPackets);
        Assert.Empty(ledger.UnmatchedPackets);
    }

    [Theory]
    [InlineData(-500001, false)]
    [InlineData(-500000, true)]
    [InlineData(0, true)]
    [InlineData(500000, true)]
    [InlineData(500001, false)]
    public void CarrierAndNoticeWindowsAreInclusiveInEitherDirection(long offset, bool quiet)
    {
        var bag = new PacketLedger();
        bag.NoteInventoryPacket(1, 1_000_000, 71, 1, 3);
        Carrier(bag, 2, 1_000_000 + offset, item: 71);
        bag.Settle(3_000_000);
        Assert.Equal(quiet ? 0 : 1, bag.Stats.UnmatchedPackets);
        Assert.Equal(quiet ? 2 : 1, bag.Stats.QuietPackets);

        var carrier = new PacketLedger();
        Carrier(carrier, 1, 1_000_000, 3743);
        carrier.AddNotice(2, 3743, 1_000_000 + offset, []);
        carrier.Settle(3_000_000);
        Assert.Equal(quiet ? 0 : 1, carrier.Stats.UnmatchedPackets);
        Assert.Equal(quiet ? 1 : 0, carrier.Stats.QuietPackets);
    }

    [Fact]
    public void UnnoticedAwardsRewardsAndDeathsKeepTheirExistingCounters()
    {
        var ledger = new PacketLedger();
        ledger.Add(1, 100, 1, 6, 0, 0, 0, 0, 0, 0);
        ledger.Add(2, 101, 0, 109, 0x80040001, 1, 71, 1, 0, 0);
        ledger.Add(3, 102, 0, 12, 1, 100, 0, 0, 0, 0);
        ledger.Add(4, 103, 0, 109, 0x80040001, 0x80000010, 10, 100, 10, 0);
        ledger.Add(5, 104, 0, 109, 0x80040001, 6, 0, 10, 1, 0);
        ledger.Add(6, 105, 0, 109, 0x80040001, 6, 0, 0, 255, 0);
        var report = ledger.Settle(1_000_000);
        Assert.Equal(5, report.UnmatchedPackets);
        Assert.Equal(0, report.QuietPackets);
        Assert.Equal(1, report.DeathsWithoutNotice);
        Assert.Equal(1, ledger.Stats.DeathsWithoutNotice);
        Assert.Equal(new long[] { 2, 3, 4, 5, 6 }, ledger.UnmatchedPackets);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LateExplainingEvidenceCorrectsSettledCountsAndAudits(bool reordered)
    {
        var ledger = new PacketLedger();
        ledger.NoteInventoryPacket(1, 200, 24122, 1, 0);
        Carrier(ledger, 2, 201, 3743);
        ledger.Settle(1_000_000);
        Assert.Equal(1, ledger.Stats.UnmatchedPackets);
        Assert.Equal(1, ledger.Stats.QuietPackets);
        ledger.AddNotice(3, 3743, reordered ? 199 : 202, []);
        Assert.False(ledger.Disabled);
        Assert.Equal(0, ledger.Stats.UnmatchedPackets);
        Assert.Equal(2, ledger.Stats.QuietPackets);
        Assert.Empty(ledger.UnmatchedPackets);
        Assert.Equal(new long[] { 1, 2 }, ledger.QuietPackets);
        ledger.NoteLoot(24122, 1, reordered ? 198 : 203);
        Assert.Equal(0, ledger.Stats.UnmatchedPackets);
        Assert.Equal(0, ledger.Stats.QuietPackets);
        Assert.Empty(ledger.QuietPackets);
        var report = ledger.Settle(2_000_000);
        Assert.Equal(0, report.UnmatchedPackets);
        Assert.Equal(0, report.QuietPackets);
        Assert.False(ledger.Disabled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CarrierArrivingAfterBagSettlementMovesAlarmToQuiet(bool reordered)
    {
        var ledger = new PacketLedger();
        ledger.NoteInventoryPacket(1, 200, 71, 1, 0);
        ledger.Settle(1_000_000);
        Assert.Equal(1, ledger.Stats.UnmatchedPackets);
        Carrier(ledger, 2, reordered ? 199 : 201, item: 71);
        Assert.Equal(0, ledger.Stats.UnmatchedPackets);
        Assert.Equal(1, ledger.Stats.QuietPackets);
        Assert.Empty(ledger.UnmatchedPackets);
        Assert.Equal(1, ledger.Settle(2_000_000).QuietPackets);
        Assert.Equal(2, ledger.Stats.QuietPackets);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LateLootMovesAlarmToMatched(bool reordered)
    {
        var ledger = new PacketLedger();
        ledger.NoteInventoryPacket(1, 200, 71, 1);
        ledger.Settle(1_000_000);
        ledger.NoteLoot(71, 1, reordered ? 199 : 201);
        Assert.Equal(0, ledger.Stats.UnmatchedPackets);
        Assert.Equal(0, ledger.Stats.QuietPackets);
        Assert.Empty(ledger.UnmatchedPackets);
        ledger.Settle(2_000_000);
        Assert.Equal(0, ledger.Stats.UnmatchedPackets);
    }

    [Fact]
    public void RederivationCanMoveQuietToAlarmWhenRetainedExplanationExpires()
    {
        var ledger = new PacketLedger();
        Carrier(ledger, 1, 100, item: 71);
        ledger.NoteInventoryPacket(2, 200, 71, 1, 0);
        ledger.Settle(1_000_000);
        ledger.Advance(PacketLedger.KeepUs + 101);
        Assert.Single(ledger.Entries);
        // Reordered evidence re-evaluates the bag, while preserving the expired carrier's session total.
        ledger.AddNotice(3, 9053, 150, [2, 1]);
        Assert.False(ledger.Disabled);
        Assert.Equal(1, ledger.Stats.UnmatchedPackets);
        Assert.Equal(1, ledger.Stats.QuietPackets);
        Assert.Equal(new long[] { 2 }, ledger.UnmatchedPackets);
        Assert.Equal(new long[] { 1 }, ledger.QuietPackets);
        ledger.Settle(PacketLedger.KeepUs + 102);
        Assert.Equal(1, ledger.Stats.UnmatchedPackets);
        Assert.Equal(1, ledger.Stats.QuietPackets);
    }

    [Theory]
    [InlineData(0, 2173)]
    [InlineData(1000, 2173)]
    [InlineData(4000, 2173)]
    [InlineData(0, 3743)]
    [InlineData(1000, 3743)]
    [InlineData(4000, 3743)]
    public void SameItemLootMatchesInventoryAndCarrierBeforeQuietClassification(int container, uint row)
    {
        var ledger = new PacketLedger();
        ledger.NoteInventoryPacket(1, 100, 71, 1, (ushort)container);
        Carrier(ledger, 2, 101, row, 71);
        ledger.NoteLoot(71, 1, 102);
        ledger.Settle(1_000_000);
        Assert.Equal(0, ledger.Stats.UnmatchedPackets);
        Assert.Equal(0, ledger.Stats.QuietPackets);
        Assert.Empty(ledger.UnmatchedPackets);
        Assert.Empty(ledger.QuietPackets);
    }

    [Fact]
    public void QuietEvidenceDoesNotChangeMixedBurstLinksAmountsOrBalances()
    {
        static PacketLedger Burst(bool quiet)
        {
            var ledger = new PacketLedger();
            ledger.NoteMemoryBaseline(new Guid(1, 0, 0, new byte[8]), 0, 10, 90);
            ledger.Add(1, 100, 1, 6, 0, 0, 0, 0, 0, 0);
            ledger.Add(2, 101, 0, 12, 1, 100, 0, 0, 0, 0);
            ledger.Add(3, 102, 0, 109, 0x80040001, 0x80000010, 10, 100, 10, 0);
            ledger.Add(4, 103, 0, 109, 0x80040001, 6, 0, 20, 1, 0);
            if (quiet)
            {
                Carrier(ledger, 5, 104);
                ledger.NoteInventoryPacket(6, 105, 72, 1, 1000);
            }
            ledger.AddNotice(7, 557, 110, []);
            ledger.AddNotice(8, 549, 111, [1]);
            ledger.AddNotice(9, 9051, 112, [0, 10]);
            ledger.AddNotice(10, 9020, 113, []);
            ledger.NoteInventoryDelta(71, 3, 114);
            ledger.NoteLoot(71, 3, 115);
            return ledger;
        }
        var baseline = Burst(false);
        var withQuiet = Burst(true);
        var expected = baseline.Settle(1_000_000);
        var actual = withQuiet.Settle(1_000_000);
        Assert.Equal(2, actual.QuietPackets);
        Assert.Equal(expected.UnmatchedPackets, actual.UnmatchedPackets);
        Assert.Equal(expected.UnmatchedNotices, actual.UnmatchedNotices);
        Assert.Equal(expected.DeathsWithoutNotice, actual.DeathsWithoutNotice);
        Assert.Equal(baseline.RewardsOf(1), withQuiet.RewardsOf(1));
        Assert.Equal(baseline.PairLight(false, 113)!.Amount, withQuiet.PairLight(false, 113)!.Amount);
        Assert.Equal(Assert.Single(expected.Groups).Balance, Assert.Single(actual.Groups).Balance);
        Assert.Equal(Assert.Single(expected.Groups).Loot, Assert.Single(actual.Groups).Loot);
        Assert.Equal(Assert.Single(expected.Groups).Light, Assert.Single(actual.Groups).Light);
        Assert.Equal(Assert.Single(expected.Groups).Exp, Assert.Single(actual.Groups).Exp);
        for (var seq = 1; seq <= 4; seq++)
        {
            Assert.Equal(baseline.BalanceOf(seq), withQuiet.BalanceOf(seq));
            if (seq == 1) continue;
            var a = baseline.LinkOf(seq)!;
            var b = withQuiet.LinkOf(seq)!;
            Assert.Equal(a.Verdict, b.Verdict);
            Assert.Equal(a.OwnerDeathSeq, b.OwnerDeathSeq);
            Assert.Equal(a.CandidateDeathSeqs, b.CandidateDeathSeqs);
            Assert.Equal(a.FateSeqs, b.FateSeqs);
            Assert.Equal(a.PairingAmbiguous, b.PairingAmbiguous);
        }
        Assert.Null(withQuiet.LinkOf(5));
        Assert.Null(withQuiet.LinkOf(6));
    }

    [Fact]
    public void AuditsAreIndependentlyCappedAndSessionTotalsSurviveResetAndExpiry()
    {
        var ledger = new PacketLedger();
        for (var i = 0; i <= PacketLedger.Capacity; i++)
            ledger.NoteInventoryPacket(1 + i, 100 + i, 71, 1, 1000);
        ledger.Settle(1_000_000);
        Assert.Equal(PacketLedger.Capacity + 1, ledger.Stats.QuietPackets);
        Assert.Equal(PacketLedger.Capacity, ledger.QuietPackets.Length);
        Assert.DoesNotContain(1L, ledger.QuietPackets);
        ledger.Reset("visit");
        for (var i = 0; i <= PacketLedger.Capacity; i++)
            ledger.NoteInventoryPacket(10_000 + i, 100 + i, 71, 1);
        ledger.Settle(1_000_000);
        ledger.Advance(PacketLedger.KeepUs + 1_000_000);
        Assert.Empty(ledger.Entries);
        Assert.Equal(PacketLedger.Capacity + 1, ledger.Stats.QuietPackets);
        Assert.Equal(PacketLedger.Capacity + 1, ledger.Stats.UnmatchedPackets);
        Assert.Equal(PacketLedger.Capacity, ledger.QuietPackets.Length);
        Assert.Equal(PacketLedger.Capacity, ledger.UnmatchedPackets.Length);
        ledger.Reset("visit");
        Assert.Equal(PacketLedger.Capacity + 1, ledger.Stats.QuietPackets);
        Assert.Equal(PacketLedger.Capacity, ledger.QuietPackets.Length);
    }

    [Fact]
    public void ReplayFeedsOnlyInventoryUpdatesAndAppendsQuietStatsColumn()
    {
        var result = LedgerReplay.ReplaySession("session-01", new[]
        {
            "seq=1 tick=100 hook=invu container=1000 item=71 qty=1",
            "seq=2 tick=101 hook=invu container=0 item=24122 qty=2",
            "seq=3 tick=102 hook=ac cat=517 a1=3743 a2=24122",
            "seq=4 tick=103 hook=lm row=3743 p=0",
            "seq=5 tick=104 hook=invs container=1000 item=72 qty=1",
            "seq=6 tick=105 hook=invu container=4000 item=73 qty=1"
        });
        Assert.Equal(3, result.Stats.QuietPackets);
        Assert.Equal(1, result.Stats.UnmatchedPackets);
        Assert.Equal(5, result.Stats.LedgerSize);
        Assert.Equal("quiet_packets", LedgerReplay.StatsHeader.Split('\t')[^1]);
        Assert.Equal("3", result.StatsTsv("session-01").Split('\t')[^1]);
        Assert.Equal(19, result.StatsTsv("session-01").Split('\t').Length);
        Assert.Equal(LedgerReplay.StatsHeader.Split('\t').Length, result.StatsTsv("session-01").Split('\t').Length);
        Assert.Single(result.Light);
        Assert.Single(result.Links);
    }
}
