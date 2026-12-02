using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class LedgerLinkTests
{
    private const uint Director = 0x80040001;
    private static void Death(PacketLedger l, long s, long t, uint killer = 2) => l.Add(s, t, (uint)s, 6, killer, 0, 0, 0, 0, 0);
    private static void Chain(PacketLedger l, long s, long t, uint number = 1) => l.Add(s, t, 0, 12, number, 3000, 0, 0, 0, 0);
    private static void Exp(PacketLedger l, long s, long t, uint total = 10, uint amount = 10, uint next = 100) =>
        l.Add(s, t, 0, 109, Director, 0x80000010, total, next, amount, 20);
    private static void Kettle(PacketLedger l, long s, long t, uint bar, uint a5 = 1) =>
        l.Add(s, t, 0, 109, Director, 6, 0, bar, a5, 0);
    private static PacketLedger Ledger()
    {
        var l = new PacketLedger();
        l.NoteMemoryBaseline(new Guid(1, 0, 0, new byte[8]), 0, 0, 0);
        return l;
    }

    [Fact]
    public void SingleKillProvidesOwnRewardsAndInternalDeathEvidence()
    {
        var l = Ledger();
        Death(l, 1, 100); Chain(l, 2, 101); Exp(l, 3, 102); Kettle(l, 4, 103, 10);
        foreach (var s in new long[] { 2, 3, 4 })
        {
            var link = l.LinkOf(s)!;
            Assert.Equal(LinkVerdict.Linked, link.Verdict);
            Assert.Equal(1, link.OwnerDeathSeq);
            Assert.Equal(new long[] { 1 }, link.CandidateDeathSeqs);
        }
        var death = l.DeathOf(1)!;
        Assert.Equal(1u, death.Entity); Assert.Equal(2u, death.KillerEntity);
        Assert.DoesNotContain("Entity", JsonSerializer.Serialize(death));
        Assert.DoesNotContain("Entity", JsonSerializer.Serialize(l.LinkOf(2)));
        var rewards = l.RewardsOf(1);
        Assert.Equal(1u, rewards.Chain!.Number); Assert.Equal(3000u, rewards.Chain.SecondsX100);
        Assert.Equal(10u, rewards.Exp!.Amount); Assert.Equal(20u, rewards.Exp.Bonus);
        Assert.Equal(4, rewards.KettlePacketSeq);
        Assert.Null(l.DeathOf(99)); Assert.Null(l.RewardsOf(99).Chain);
        l.Settle(1_000_000);
        Assert.Equal(Balance.Balanced, l.BalanceOf(2));
    }

    [Theory]
    [InlineData(2u)]
    [InlineData(3u)]
    public void TwoDeathsBeforeRewardsAlwaysStayGrouped(uint secondKiller)
    {
        var l = Ledger();
        Death(l, 1, 100); Death(l, 2, 100, secondKiller);
        Chain(l, 3, 101); Chain(l, 4, 102, 2);
        Exp(l, 5, 103); Exp(l, 6, 104, 20);
        Kettle(l, 7, 105, 10); Kettle(l, 8, 106, 20);
        foreach (var s in Enumerable.Range(3, 6))
        {
            var link = l.LinkOf(s)!;
            Assert.Equal(LinkVerdict.GroupedSeveralDeaths, link.Verdict);
            Assert.Null(link.OwnerDeathSeq); Assert.Null(link.OwnerDeathEntity);
            Assert.Equal(new long[] { 1, 2 }, link.CandidateDeathSeqs);
        }
        Assert.Null(l.RewardsOf(1).Exp);
        var report = l.Settle(1_000_000);
        Assert.Equal(Balance.Balanced, Assert.Single(report.Groups).Balance);
        Assert.Equal(6, l.Stats.Grouped);
    }

    [Fact]
    public void InterleavedRewardsConsumeEachDeathOnlyForTheirOwnKind()
    {
        var l = Ledger();
        Death(l, 1, 100); Chain(l, 2, 101); Exp(l, 3, 102); Kettle(l, 4, 103, 10);
        Death(l, 5, 104); Chain(l, 6, 105, 2); Exp(l, 7, 106, 20);
        Assert.Equal(1, l.LinkOf(2)!.OwnerDeathSeq);
        Assert.Equal(5, l.LinkOf(6)!.OwnerDeathSeq);
        Assert.Equal(5, l.LinkOf(7)!.OwnerDeathSeq);
        // A second kettle can still use the second death, independently of its chain and EXP.
        Kettle(l, 8, 107, 20);
        Assert.Equal(5, l.LinkOf(8)!.OwnerDeathSeq);
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(1, 3)]
    [InlineData(2, 2)]
    public void FateEvidenceNeverInventsAnOwner(int deaths, int expected)
    {
        var l = Ledger();
        for (var i = 1; i <= deaths; i++) Death(l, i, 100);
        l.Add(3, 101, 0, 2353, 1, 5, 0, 0, 0, 0);
        Exp(l, 4, 102);
        Assert.Equal((LinkVerdict)expected, l.LinkOf(4)!.Verdict);
        Assert.Equal(new long[] { 3 }, l.LinkOf(4)!.FateSeqs);
        Assert.Null(l.LinkOf(4)!.OwnerDeathSeq);
        Assert.Single(l.Settle(1_000_000).Groups);
        Assert.Equal(deaths == 0 ? 1 : 0, l.Stats.FateAssociated);
    }

    [Theory]
    [InlineData(150_000, 1)]
    [InlineData(151_000, 5)]
    public void OwnershipWindowHasInclusiveUpperBoundary(long gap, int expected)
    {
        var l = Ledger(); Death(l, 1, 100); Exp(l, 2, 100 + gap);
        Assert.Equal((LinkVerdict)expected, l.LinkOf(2)!.Verdict);
    }

    [Fact]
    public void ChainAfterLootPairsByNumberAndExpUsesItsAmount()
    {
        var l = Ledger(); Death(l, 1, 100); Chain(l, 2, 101, 9); Exp(l, 3, 102, 50, 17);
        l.NoteLoot(1, 2, 103);
        l.AddNotice(10, 549, 110, [9]); l.AddNotice(11, 9051, 111, [999, 17]);
        Assert.Equal(2, l.PairChain(9, 110)!.PacketSeq);
        var pair = l.PairExp(17, 111)!;
        Assert.Equal(3, pair.PacketSeq); Assert.Equal(LinkVerdict.Linked, pair.Link!.Verdict);
        Assert.Null(l.PairExp(17, 111)); Assert.Null(l.PairChain(9, 110));
        Assert.Equal(0, l.Stats.UnmatchedNotices);
    }

    [Fact]
    public void NoticeBeforePacketStaysUnmatchedEvenWhenEarlierTickArrivesLater()
    {
        var l = Ledger();
        Assert.Null(l.PairExp(10, 200));
        Exp(l, 10, 100);
        Assert.Null(l.PairExp(10, 200));
        var report = l.Settle(1_000_000);
        Assert.Equal(1, report.UnmatchedNotices); Assert.Equal(1, report.UnmatchedPackets);
        Assert.Equal(9051u, Assert.Single(l.UnmatchedNotices).Row);
        Assert.Equal(1, l.Stats.UnmatchedPackets);
        Assert.Equal(1, l.Stats.UnmatchedNotices);
        Assert.Equal(0, l.Settle(2_000_000).SettledEntries);
        Assert.Equal(1, l.Stats.UnmatchedPackets);
    }

    [Fact]
    public void MissingPacketAndMissingNoticeAreCountedSeparately()
    {
        var l = Ledger();
        Assert.Null(l.PairExp(17, 100));
        Chain(l, 2, 101, 9);
        var report = l.Settle(1_000_000);
        Assert.Equal(1, report.UnmatchedNotices);
        Assert.Equal(1, report.UnmatchedPackets);
        Assert.Equal(17, l.Entries.Single(e => e.NoticeRow == 9051).Parameters[1]);
        Assert.Equal(new long[] { 2 }, l.UnmatchedPackets);
        l.Settle(2_000_000);
        Assert.Equal(1, l.Stats.UnmatchedNotices);
        Assert.Equal(1, l.Stats.UnmatchedPackets);
    }

    [Theory]
    [InlineData(60_000, true)]
    [InlineData(60_001, false)]
    [InlineData(-1, false)]
    public void DefeatPairingHasItsOwnWindow(long lag, bool paired)
    {
        var l = Ledger(); Death(l, 1, 100);
        var pair = l.PairDefeat(100 + lag);
        Assert.Equal(paired, pair != null);
        if (paired) Assert.Equal(1, pair!.PacketSeq);
        l.Settle(1_000_000);
        Assert.Equal(paired ? 0 : 1, l.Stats.DeathsWithoutNotice);
        Assert.Equal(0, l.Stats.UnmatchedPackets);
    }

    [Fact]
    public void EqualDiscriminatorsUseOldestSequenceAndFlagAmbiguity()
    {
        var l = Ledger(); Chain(l, 2, 100, 3); Chain(l, 1, 101, 3); Chain(l, 3, 102, 0);
        var a = l.PairChain(3, 110)!; var b = l.PairChain(3, 111)!;
        Assert.Equal(1, a.PacketSeq); Assert.True(a.PairingAmbiguous); Assert.True(a.Link!.PairingAmbiguous);
        Assert.Equal(2, b.PacketSeq); Assert.False(b.PairingAmbiguous);
        Assert.Null(l.PairChain(0, 112)); Assert.Null(l.LinkOf(3));
    }

    [Theory]
    [InlineData(500_000, true)]
    [InlineData(500_001, false)]
    public void RewardNoticeWindowIsInclusive(long lag, bool expected)
    {
        var l = Ledger(); Exp(l, 1, 100);
        Assert.Equal(expected, l.PairExp(10, 100 + lag) != null);
    }

    [Fact]
    public void CandidateListIsBoundedAndQueriesCannotMutateIt()
    {
        var l = Ledger();
        for (var i = 1; i <= 10; i++) Death(l, i, 100);
        Chain(l, 11, 101);
        Assert.Equal(Enumerable.Range(1, 8).Select(i => (long)i), l.LinkOf(11)!.CandidateDeathSeqs);
        l.LinkOf(11)!.CandidateDeathSeqs[0] = 999;
        Assert.Equal(1, l.LinkOf(11)!.CandidateDeathSeqs[0]);
    }

    [Fact]
    public void EverySettleCutInsideBurstProducesIdenticalFinalLinksAndBooks()
    {
        static PacketLedger Burst()
        {
            var l = Ledger(); Death(l, 1, 100); Death(l, 2, 200);
            Chain(l, 3, 300); Chain(l, 4, 400, 2); Exp(l, 5, 500); Exp(l, 6, 600, 20);
            Kettle(l, 7, 700, 10); Kettle(l, 8, 800, 20);
            return l;
        }
        var single = Burst(); single.Settle(2_000_000);
        for (var split = 0; split <= 8; split++)
        {
            var l = Burst();
            l.Settle(PacketLedger.SettleAgeUs + split * 100 + 1);
            l.Settle(2_000_000);
            for (var s = 3; s <= 8; s++)
            {
                Assert.Equal(single.LinkOf(s)!.Verdict, l.LinkOf(s)!.Verdict);
                Assert.Equal(single.LinkOf(s)!.CandidateDeathSeqs, l.LinkOf(s)!.CandidateDeathSeqs);
                Assert.Equal(single.BalanceOf(s), l.BalanceOf(s));
            }
            Assert.Equal(single.Stats.Grouped, l.Stats.Grouped);
            Assert.Equal(single.Stats.UnmatchedPackets, l.Stats.UnmatchedPackets);
        }
    }

    [Fact]
    public void SettlesBetweenArrivalsDoNotPrematurelyCloseAYoungBurst()
    {
        for (var split = 0; split <= 8; split++)
        {
            var l = Ledger();
            Action[] feed = [() => Death(l, 1, 100), () => Death(l, 2, 200),
                () => Chain(l, 3, 300), () => Chain(l, 4, 400, 2), () => Exp(l, 5, 500),
                () => Exp(l, 6, 600, 20), () => Kettle(l, 7, 700, 10), () => Kettle(l, 8, 800, 20)];
            for (var i = 0; i < feed.Length; i++)
            {
                if (i == split) Assert.Equal(0, l.Settle(i * 100).SettledEntries);
                feed[i]();
            }
            l.Settle(2_000_000);
            for (var s = 3; s <= 8; s++)
            {
                Assert.Equal(LinkVerdict.GroupedSeveralDeaths, l.LinkOf(s)!.Verdict);
                Assert.Equal(Balance.Balanced, l.BalanceOf(s));
            }
            Assert.Equal(0, l.Stats.LateEntries);
        }
    }

    [Fact]
    public void LateLevelNoticePublishesChangedBalanceWithoutAnotherReward()
    {
        var l = Ledger(); Death(l, 1, 100); Death(l, 2, 101);
        Exp(l, 3, 102); Exp(l, 4, 104, 20);
        l.Settle(1_000_000);
        l.AddNotice(5, 9054, 103, [1]);
        var report = l.Settle(1_000_001);
        Assert.Equal(Balance.NotCheckable, Assert.Single(report.Groups).Balance);
        Assert.Equal(Balance.NotCheckable, l.BalanceOf(3));
        Assert.Equal(1, l.Stats.LateEntries);
    }

    [Fact]
    public void StatsCountOpenFateAndMissingDefeatIndependently()
    {
        var l = Ledger(); Death(l, 1, 100);
        Chain(l, 2, 151_000);
        l.Add(3, 200_000, 0, 2357, 1, 7, 0, 0, 0, 0); Exp(l, 4, 200_001);
        l.PairExp(10, 200_002);
        l.Settle(2_000_000);
        Assert.Equal(1, l.Stats.Open); Assert.Equal(1, l.Stats.FateAssociated);
        Assert.Equal(1, l.Stats.UnmatchedPackets); Assert.Equal(0, l.Stats.UnmatchedNotices);
        Assert.Equal(1, l.Stats.DeathsWithoutNotice);
        var before = l.Stats;
        l.Reset("zone");
        Assert.Equal(before.UnmatchedPackets, l.Stats.UnmatchedPackets);
        Assert.Equal(before.FateAssociated, l.Stats.FateAssociated);
        Assert.Empty(l.Entries);
        Assert.Null(l.LinkOf(4));
    }

    [Fact]
    public void LateRewardFlagsPreviouslyCheckedGroupWithoutChangingLinksOrAmounts()
    {
        var l = Ledger(); Death(l, 1, 100); Death(l, 2, 101); Exp(l, 3, 102);
        l.Settle(1_000_000);
        Assert.Equal(Balance.Balanced, l.BalanceOf(3));
        Exp(l, 4, 103, 20);
        l.Settle(1_000_001);
        Assert.Equal(1, l.Stats.LateEntries);
        Assert.Equal(Balance.Imbalanced, l.BalanceOf(3)); Assert.Equal(Balance.Imbalanced, l.BalanceOf(4));
        Assert.Equal(LinkVerdict.GroupedSeveralDeaths, l.LinkOf(4)!.Verdict);
        Assert.Equal(1, l.Stats.Imbalanced);
        l.Settle(2_000_000); Assert.Equal(1, l.Stats.Imbalanced);
    }

    [Fact]
    public void LateFirstExpDoesNotChangePreviouslyCheckedLightTotal()
    {
        var l = Ledger(); Death(l, 1, 100); Kettle(l, 2, 101, 10);
        l.Settle(1_000_000);
        Exp(l, 3, 102);
        l.Settle(1_000_001);
        Assert.Equal(Balance.Balanced, l.BalanceOf(2));
        Assert.Equal(Balance.Balanced, l.BalanceOf(3));
        Assert.Equal(1, l.Stats.LateEntries);
        Assert.Equal(0, l.Stats.Imbalanced);
    }

    [Fact]
    public void LateExpChangesCheckedExpEvenIfLightWasNotCheckable()
    {
        var l = new PacketLedger(); Death(l, 1, 100); Death(l, 2, 101);
        Kettle(l, 3, 102, 10); Exp(l, 4, 103);
        l.Settle(1_000_000);
        Assert.Equal(Balance.NotCheckable, l.BalanceOf(4));
        Exp(l, 5, 104, 20);
        l.Settle(1_000_001);
        Assert.Equal(Balance.Imbalanced, l.BalanceOf(4));
        Assert.Equal(Balance.Imbalanced, l.BalanceOf(5));
    }

    [Fact]
    public void SharedCandidateListsConnectGroupsTransitively()
    {
        var l = Ledger(); Death(l, 1, 0); Death(l, 2, 100_000); Exp(l, 3, 110_000);
        Death(l, 4, 160_000); Exp(l, 5, 170_000, 20);
        Assert.Equal(new long[] { 1, 2 }, l.LinkOf(3)!.CandidateDeathSeqs);
        Assert.Equal(new long[] { 2, 4 }, l.LinkOf(5)!.CandidateDeathSeqs);
        var group = Assert.Single(l.Settle(1_000_000).Groups);
        Assert.Equal(new long[] { 3, 5 }, group.PacketSeqs);
        Assert.Equal(Balance.Balanced, group.Balance);
    }

    [Fact]
    public void KettleJumpOutsideGroupIsFlaggedWithoutCorrectingRawAmounts()
    {
        var l = Ledger(); Death(l, 1, 100); Death(l, 2, 101);
        Kettle(l, 3, 102, 10);
        Kettle(l, 4, 200_000, 20); // No death candidates, a separate book.
        Kettle(l, 5, 103, 30); // Reordered tick reconnects to the first group.
        l.Settle(1_000_000);
        Assert.Equal(Balance.Imbalanced, l.BalanceOf(3)); Assert.Equal(Balance.Imbalanced, l.BalanceOf(5));
        Assert.Equal(10, l.Entries.Single(e => e.Seq == 5).Kettle!.Amount);
        Assert.Equal(LinkVerdict.GroupedSeveralDeaths, l.LinkOf(5)!.Verdict);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LevelChangesMakeExpBookNotCheckable(bool noticeOnly)
    {
        var l = Ledger(); Death(l, 1, 100); Death(l, 2, 101); Exp(l, 3, 102, 90);
        if (noticeOnly) l.AddNotice(8, 9053, 103, [2]);
        Exp(l, 4, 104, 10, 10, noticeOnly ? 100u : 200u);
        var report = l.Settle(1_000_000);
        Assert.Equal(Balance.NotCheckable, Assert.Single(report.Groups).Exp);
        Assert.Equal(Balance.NotCheckable, l.BalanceOf(3));
    }

    [Fact]
    public void ForgeAndFullKettleMakeLightBookNotCheckable()
    {
        var l = Ledger(); Death(l, 1, 100); Death(l, 2, 101);
        Kettle(l, 3, 102, 10); Kettle(l, 4, 103, 5, 255); Kettle(l, 5, 104, 15);
        Assert.Null(l.LinkOf(4));
        Assert.Equal(Balance.NotCheckable, Assert.Single(l.Settle(1_000_000).Groups).Light);
        var full = Ledger();
        full.Add(1, 100, 0, 109, Director, 6, 9, 100, 1, 0);
        full.Settle(1_000_000); Assert.Equal(Balance.NotCheckable, full.BalanceOf(1));
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    public void InventoryAndLootComparePerItemOverBatch(int delta, int expected)
    {
        var l = Ledger(); Exp(l, 1, 100);
        l.NoteLoot(1, 1, 101); l.NoteLoot(1, 1, 102); l.NoteInventoryDelta(1, delta, 103);
        l.NoteLoot(2, 20, 104); // Missing inventory evidence for another item is not a mismatch.
        var report = l.Settle(1_000_000);
        Assert.Equal((Balance)expected, Assert.Single(report.Groups).Loot);
        Assert.Equal((Balance)expected, l.BalanceOf(1));
    }

    [Fact]
    public void ItemOnlyBatchIsReportedAndOneSidedEvidenceIsNotCheckable()
    {
        var l = Ledger(); l.NoteLoot(1, 2, 100);
        Assert.Equal(Balance.NotCheckable, Assert.Single(l.Settle(1_000_000).Groups).Loot);
        l.NoteLoot(1, 2, 1_000_001); l.NoteInventoryDelta(1, 1, 1_000_002);
        Assert.Equal(Balance.Imbalanced, Assert.Single(l.Settle(2_000_000).Groups).Loot);
    }

    [Fact]
    public void ForcedSettleFlushesYoungEntriesOnceAndReportsReasonAndLag()
    {
        var l = Ledger(); Death(l, 1, 100); Chain(l, 2, 101);
        Assert.Equal(0, l.Settle(200).SettledEntries);
        var r = l.Settle(1000, true, "zone");
        Assert.True(r.Forced); Assert.Equal("zone", r.ForceReason); Assert.Equal(2, r.SettledEntries);
        Assert.Equal(1, l.Stats.ForcedSettles); Assert.Equal(1, l.Stats.DeathsWithoutNotice);
        Assert.Equal(0, l.Settle(2000).SettledEntries);
        Assert.Equal(0, l.Stats.SettleLagMsLast);
    }

    [Fact]
    public void HardCapForcesSettleCountsOverflowAndExpiresOnlySettledHistory()
    {
        var l = Ledger();
        for (var i = 1; i <= PacketLedger.Capacity + 1; i++) Chain(l, i, i);
        Assert.Equal(PacketLedger.Capacity, l.Stats.LedgerSize);
        Assert.Equal(1, l.Stats.Overflow); Assert.Equal(1, l.Stats.ForcedSettles);
        Assert.Equal(PacketLedger.Capacity, l.Stats.UnmatchedPackets);
        l.Advance(31_000_000);
        Assert.Single(l.Entries); // Unsettled evidence cannot silently expire.
        l.Settle(31_000_000);
        Assert.Empty(l.Entries);
        Assert.Equal(PacketLedger.Capacity + 1, l.Stats.UnmatchedPackets);
        Assert.True(l.Stats.SettleLagMsMax >= 30_000);
    }

    [Fact]
    public void UnmatchedListsAreBoundedAndNumericGarbageNeverEscapes()
    {
        var l = Ledger();
        for (var i = 0; i < PacketLedger.Capacity + 10; i++) l.AddNotice(i + 1, 9051, i, [0, -1]);
        Assert.Equal(PacketLedger.Capacity, l.UnmatchedNotices.Length);
        Assert.Equal(PacketLedger.Capacity + 10, l.Stats.UnmatchedNotices);
        Assert.Null(Record.Exception(() =>
        {
            l.Add(long.MinValue, long.MinValue, 0, 6, uint.MaxValue, 0, 0, 0, 0, 0);
            l.Add(long.MaxValue, long.MaxValue, 0, 109, Director, 6, uint.MaxValue, uint.MaxValue, uint.MaxValue, uint.MaxValue);
            l.PairExp(int.MaxValue, long.MinValue); l.PairLight(true, long.MaxValue);
            l.Settle(long.MinValue); l.Settle(long.MaxValue, true, null); l.Reset(null!);
        }));
    }
}
