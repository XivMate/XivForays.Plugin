using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class PacketLedgerRegressionTests
{
    private const uint Director = 0x80040001;
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);
    private static void Death(PacketLedger ledger, long seq, long tick) =>
        ledger.Add(seq, tick, (uint)seq, 6, 99, 0, 0, 0, 0, 0);
    private static void Exp(PacketLedger ledger, long seq, long tick, uint total = 10, uint amount = 10, uint next = 100) =>
        ledger.Add(seq, tick, 0, 109, Director, 0x80000010, total, next, amount, 0);
    private static void Kettle(PacketLedger ledger, long seq, long tick, uint bar, uint a5 = 1, uint director = Director) =>
        ledger.Add(seq, tick, 0, 109, director, 6, 0, bar, a5, 0);

    [Fact]
    public void SameTickEarlierSequenceMustRederive()
    {
        var ledger = new PacketLedger();
        Death(ledger, 1, 100); Exp(ledger, 3, 100); Death(ledger, 2, 100);
        ledger.Settle(1_000_000);
        Assert.Equal(LinkVerdict.GroupedSeveralDeaths, ledger.LinkOf(3)!.Verdict);
        Assert.Equal(new long[] { 1, 2 }, ledger.LinkOf(3)!.CandidateDeathSeqs);
        Assert.Null(ledger.LinkOf(3)!.OwnerDeathSeq);
    }

    [Fact]
    public void SameTickPacketAfterNoticeMustRepairPairing()
    {
        var ledger = new PacketLedger();
        ledger.AddNotice(2, 9051, 100, [0, 10]); Exp(ledger, 1, 100);
        ledger.Settle(1_000_000);
        Assert.Equal(1, ledger.PairingOf(2)!.PacketSeq);
        Assert.Equal(0, ledger.Stats.UnmatchedNotices + ledger.Stats.UnmatchedPackets);
        Assert.Empty(ledger.UnmatchedNotices); Assert.Empty(ledger.UnmatchedPackets);
    }

    [Fact]
    public void ReorderedDeathRepairsOwnershipAndNoticeSnapshotsImmediately()
    {
        var ledger = new PacketLedger();
        Death(ledger, 1, 100); Exp(ledger, 5, 300);
        ledger.AddNotice(6, 9051, 400, [0, 10]);
        var emitted = ledger.PairExp(10, 400)!;
        Assert.Equal(1, emitted.Link!.OwnerDeathSeq);
        Death(ledger, 3, 200);
        Assert.Equal(LinkVerdict.GroupedSeveralDeaths, ledger.LinkOf(5)!.Verdict);
        Assert.Equal(new long[] { 1, 3 }, ledger.PairingOf(6)!.Link!.CandidateDeathSeqs);
        Assert.Equal(1, emitted.Link.OwnerDeathSeq);
        Exp(ledger, 7, 500, 20);
        Assert.Equal(LinkVerdict.GroupedSeveralDeaths, ledger.LinkOf(7)!.Verdict);
        ledger.Settle(1_000_000);
        Assert.Equal(0, ledger.Stats.Imbalanced);
        Assert.Equal(1, ledger.Stats.LateEntries);
    }

    [Fact]
    public void EarlierRewardRecomputesPerKindConsumption()
    {
        var ledger = new PacketLedger();
        Death(ledger, 1, 100); Exp(ledger, 3, 300, 20);
        Death(ledger, 4, 400); Exp(ledger, 5, 500, 30);
        Exp(ledger, 2, 200);
        Assert.Equal(1, ledger.LinkOf(2)!.OwnerDeathSeq);
        Assert.Equal(LinkVerdict.Open, ledger.LinkOf(3)!.Verdict);
        Assert.Equal(4, ledger.LinkOf(5)!.OwnerDeathSeq);
        ledger.Add(6, 600, 0, 12, 1, 3000, 0, 0, 0, 0);
        Assert.Equal(LinkVerdict.GroupedSeveralDeaths, ledger.LinkOf(6)!.Verdict);
        Assert.False(ledger.Disabled);
    }

    [Theory]
    [InlineData(6u, 2)]
    [InlineData(2353u, 3)]
    [InlineData(2357u, 3)]
    public void LateEvidenceAlarmsSettledGroupImmediatelyAndOnlyOnce(uint category, int expected)
    {
        var ledger = new PacketLedger();
        Death(ledger, 1, 100); Exp(ledger, 3, 300);
        ledger.AddNotice(4, 9051, 400, [0, 10]);
        ledger.Settle(1_000_000);
        ledger.Add(2, 200, 2, category, 42, 7, 0, 0, 0, 0);
        Assert.Equal((LinkVerdict)expected, ledger.LinkOf(3)!.Verdict);
        Assert.Equal((LinkVerdict)expected, ledger.PairingOf(4)!.Link!.Verdict);
        Assert.Equal(Balance.Imbalanced, ledger.BalanceOf(3));
        Assert.Equal(Balance.Imbalanced, ledger.BalanceOf(1));
        Assert.Equal(1, ledger.Stats.Imbalanced);
        Assert.Equal(1, ledger.Stats.LateEntries);
        ledger.Settle(1_000_001); ledger.Settle(2_000_000);
        Assert.Equal(1, ledger.Stats.Imbalanced);
        Assert.Equal(1, ledger.Stats.Grouped);
    }

    [Fact]
    public void ReorderedNoticePairingRepairsSettledUnmatchedCountersAndAudit()
    {
        var ledger = new PacketLedger();
        ledger.AddNotice(2, 9051, 200, [0, 10]);
        ledger.Settle(1_000_000);
        Exp(ledger, 1, 100);
        Assert.Equal(1, ledger.PairingOf(2)!.PacketSeq);
        var report = ledger.Settle(1_000_001);
        Assert.Equal(0, report.UnmatchedPackets + report.UnmatchedNotices);
        Assert.Equal(0, ledger.Stats.UnmatchedNotices + ledger.Stats.UnmatchedPackets);
        Assert.Empty(ledger.UnmatchedNotices); Assert.Empty(ledger.UnmatchedPackets);
    }

    [Fact]
    public void LateEqualPacketRevisesSettledPairingAndAlarmsWithoutRecallingSnapshot()
    {
        var ledger = new PacketLedger();
        Death(ledger, 1, 100); Exp(ledger, 3, 300, 20);
        ledger.AddNotice(4, 9051, 400, [0, 10]);
        var emitted = ledger.PairExp(10, 400)!;
        ledger.Settle(1_000_000);
        Exp(ledger, 2, 200);
        Assert.Equal(2, ledger.PairingOf(4)!.PacketSeq);
        Assert.True(ledger.PairingOf(4)!.PairingAmbiguous);
        Assert.Equal(3, emitted.PacketSeq);
        Assert.False(emitted.PairingAmbiguous);
        Assert.Equal(Balance.Imbalanced, ledger.BalanceOf(3));
        Assert.Equal(new long[] { 3 }, ledger.UnmatchedPackets);
        Assert.Equal(1, ledger.Stats.UnmatchedPackets);
        ledger.Settle(1_000_001);
        Assert.Equal(Balance.Imbalanced, ledger.BalanceOf(1));
        Assert.Equal(1, ledger.Stats.Imbalanced);
    }

    [Fact]
    public void GenuinelyLaterPacketCannotPairBackwardsAfterRederivation()
    {
        var ledger = new PacketLedger();
        ledger.AddNotice(2, 9051, 200, [0, 10]);
        Exp(ledger, 3, 300);
        Death(ledger, 1, 100);
        Assert.Null(ledger.PairingOf(2));
        var report = ledger.Settle(1_000_000);
        Assert.Equal(1, report.UnmatchedPackets);
        Assert.Equal(1, report.UnmatchedNotices);
    }

    [Fact]
    public void ReorderedKettleRebuildsBaselinesAndKeepsReturnedSnapshots()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Visit, 0, 0, 0);
        Kettle(ledger, 3, 300, 20);
        ledger.AddNotice(5, 9020, 310, []);
        var emitted = ledger.PairLight(false, 310)!;
        Kettle(ledger, 2, 200, 10);
        Kettle(ledger, 4, 400, 30);
        Assert.Equal(10, ledger.Entries.Single(e => e.Seq == 2).Kettle!.Amount);
        Assert.Equal(10, ledger.Entries.Single(e => e.Seq == 3).Kettle!.Amount);
        Assert.Equal(10, ledger.Entries.Single(e => e.Seq == 4).Kettle!.Amount);
        Assert.Equal(10, ((LightPairing)ledger.PairingOf(5)!).Amount.Amount);
        Assert.Equal(20, emitted.Amount.Amount);
        Assert.Equal(0, ledger.Entries.Single(e => e.Seq == 2).Kettle!.BaseBar);
    }

    [Fact]
    public void LateForgeRevisesSettledAmountAndRaisesAlarm()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Visit, 0, 0, 0);
        Death(ledger, 1, 100); Kettle(ledger, 3, 300, 20);
        ledger.Settle(1_000_000);
        Kettle(ledger, 2, 200, 5, 255);
        Assert.Equal(15, ledger.Entries.Single(e => e.Seq == 3).Kettle!.Amount);
        Assert.Equal(Balance.Imbalanced, ledger.BalanceOf(3));
        Assert.Equal(1, ledger.Stats.Imbalanced);
    }

    [Fact]
    public void RederivationUsesHistoricalMemoryAndSeparateDirectorBaselines()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Visit, 0, 1, 0);
        Kettle(ledger, 3, 300, 21);
        ledger.NoteMemoryBaseline(Visit, 0, 50, 400);
        Kettle(ledger, 2, 200, 11);
        Assert.Equal(10, ledger.Entries.Single(e => e.Seq == 2).Kettle!.Amount);
        Kettle(ledger, 4, 500, 60, director: Director + 1);
        Assert.Equal(10, ledger.Entries.Single(e => e.Seq == 4).Kettle!.Amount);
        Kettle(ledger, 5, 600, 31);
        Assert.Equal(10, ledger.Entries.Single(e => e.Seq == 5).Kettle!.Amount);
    }

    [Fact]
    public void NinthCandidateConnectsOneImbalancedBookWithoutExpandingUploadList()
    {
        var ledger = new PacketLedger();
        for (var i = 1; i <= 8; i++) Death(ledger, i, 0);
        Death(ledger, 9, 100_000); Exp(ledger, 10, 110_000); Exp(ledger, 11, 160_000, 30);
        Assert.Equal(8, ledger.LinkOf(10)!.CandidateDeathSeqs.Length);
        var group = Assert.Single(ledger.Settle(1_000_000).Groups);
        Assert.Equal(new long[] { 10, 11 }, group.PacketSeqs);
        Assert.Equal(Balance.Imbalanced, group.Balance);
        Assert.Equal(Balance.Imbalanced, ledger.BalanceOf(9));
        Assert.Equal(Balance.Imbalanced, ledger.BalanceOf(11));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ItemWindowsGiveSameResultForEverySettleCut(bool balanced, bool lootFirst)
    {
        static PacketLedger Feed(bool balanced, bool lootFirst)
        {
            var ledger = new PacketLedger();
            if (lootFirst) { ledger.NoteLoot(71, 2, 100); ledger.NoteInventoryDelta(71, balanced ? 2 : 3, 110); }
            else
            {
                ledger.NoteInventoryDelta(71, balanced ? 1 : 3, 100); ledger.NoteLoot(71, 2, 110);
                if (balanced) ledger.NoteInventoryDelta(71, 1, 120);
            }
            return ledger;
        }
        var once = Feed(balanced, lootFirst);
        var expected = Assert.Single(once.Settle(1_000_000).Groups).Loot;
        Assert.Equal(balanced ? Balance.Balanced : Balance.Imbalanced, expected);
        for (var cut = 99; cut <= 121; cut++)
        {
            var ledger = Feed(balanced, lootFirst);
            var first = ledger.Settle(PacketLedger.SettleAgeUs + cut);
            var last = ledger.Settle(1_000_000);
            var actual = last.Groups.LastOrDefault()?.Loot ?? first.Groups.Last().Loot;
            Assert.Equal(expected, actual);
            Assert.Equal(once.Stats.Imbalanced, ledger.Stats.Imbalanced);
        }
    }

    [Fact]
    public void ItemMismatchAffectsOnlyGroupsInItsWindowAndDeathCandidateQueries()
    {
        var ledger = new PacketLedger();
        Death(ledger, 10, 50); Exp(ledger, 11, 90);
        ledger.NoteInventoryDelta(71, 3, 100); ledger.NoteLoot(71, 2, 110);
        Death(ledger, 20, 2_000_000); Exp(ledger, 21, 2_000_100);
        ledger.Settle(3_000_000);
        Assert.Equal(Balance.Imbalanced, ledger.BalanceOf(10));
        Assert.Equal(Balance.Imbalanced, ledger.BalanceOfCandidates(new long[] { 10 }));
        Assert.Equal(Balance.Balanced, ledger.BalanceOf(20));
        Assert.Equal(Balance.Balanced, ledger.BalanceOfCandidates(new long[] { 20 }));
        Assert.Equal(Balance.Imbalanced, ledger.BalanceOfCandidates(new long[] { 10, 20, 99 }));
        Assert.Null(ledger.BalanceOfCandidates(new long[] { 20, 99 }));
        Assert.Null(ledger.BalanceOfCandidates([]));
        Assert.Equal(1, ledger.Stats.Imbalanced);
    }

    [Fact]
    public void ItemAlarmIsNotCountedAgainWhenItsRewardSettlesLater()
    {
        var ledger = new PacketLedger();
        Death(ledger, 10, 50);
        ledger.NoteInventoryDelta(71, 3, 100); ledger.NoteLoot(71, 2, 110);
        Exp(ledger, 11, 120);
        ledger.Settle(750_115);
        ledger.Settle(1_000_000);
        Assert.Equal(1, ledger.Stats.Imbalanced);
        Assert.Equal(Balance.Imbalanced, ledger.BalanceOf(10));
    }

    [Fact]
    public void RetentionCutCannotTurnPartialItemWindowIntoAnImbalance()
    {
        var ledger = new PacketLedger();
        ledger.NoteInventoryDelta(71, 1, 100); ledger.NoteLoot(71, 2, 110); ledger.NoteInventoryDelta(71, 1, 120);
        ledger.Settle(1_000_000);
        ledger.Advance(PacketLedger.KeepUs + 105);
        Assert.Equal(Balance.NotCheckable, Assert.Single(ledger.Settle(PacketLedger.KeepUs + 106).Groups).Loot);
        Assert.Equal(0, ledger.Stats.Imbalanced);
    }

    [Fact]
    public void RederivationKeepsBaselineFromExpiredPrefixAndThenContinuesIncrementally()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Visit, 0, 0, 0);
        Kettle(ledger, 1, 100, 10);
        Kettle(ledger, 2, 200, 40, director: Director + 1);
        ledger.Settle(1_000_000);
        ledger.Advance(31_000_000);
        Assert.Empty(ledger.Entries);
        Kettle(ledger, 4, 31_000_300, 30);
        Kettle(ledger, 3, 31_000_200, 20);
        Assert.Equal(10, ledger.Entries.Single(e => e.Seq == 4).Kettle!.Amount);
        Kettle(ledger, 5, 31_000_400, 50, director: Director + 1);
        Assert.Equal(10, ledger.Entries.Single(e => e.Seq == 5).Kettle!.Amount);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(4u)]
    [InlineData(7u)]
    [InlineData(77u)]
    [InlineData(256u)]
    public void UnclassifiedKettleUpdatesStateWithoutGainLinkOrUnmatchedAlarm(uint a5)
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Visit, 0, 0, 0);
        Death(ledger, 1, 100); Kettle(ledger, 2, 110, 10, a5);
        var amount = ledger.Entries.Single(e => e.Seq == 2).Kettle!;
        Assert.Equal(AmountKind.Unknown, amount.Kind);
        Assert.Equal(KettleWhy.UnclassifiedA5, amount.Why);
        Assert.Equal(a5, amount.A5); Assert.Null(amount.Amount);
        Assert.Null(ledger.LinkOf(2));
        Assert.Equal(0, ledger.Settle(1_000_000).UnmatchedPackets);
        Assert.Equal(0, ledger.Stats.UnmatchedKettlePackets);
        Assert.Empty(ledger.UnmatchedPackets);
        Kettle(ledger, 3, 120, 20);
        Assert.Equal(1, ledger.LinkOf(3)!.OwnerDeathSeq);
        Assert.Equal(10, ledger.Entries.Single(e => e.Seq == 3).Kettle!.Amount);
        ledger.AddNotice(4, 9020, 130, []);
        Assert.Equal(3, ledger.PairLight(false, 130)!.PacketSeq);
    }

    [Theory]
    [InlineData(15u, 1)]
    [InlineData(14u, 2)]
    public void LevelUpUsesPreviousRequirementAndNextTotal(uint amount, int expected)
    {
        var ledger = new PacketLedger();
        Death(ledger, 1, 100); Death(ledger, 2, 101);
        Exp(ledger, 3, 102, 90, 10, 100);
        ledger.AddNotice(4, 9053, 103, [2, 1]);
        Exp(ledger, 5, 104, 5, amount, 200);
        var report = ledger.Settle(1_000_000);
        Assert.Equal((Balance)expected, Assert.Single(report.Groups).Exp);
        Assert.Equal((Balance)expected, ledger.BalanceOf(1));
        Assert.Equal((Balance)expected, ledger.BalanceOfCandidates(new long[] { 1, 2 }));
    }

    [Theory]
    [InlineData(15u)] [InlineData(215u)]
    public void TwoLevelJumpInSingleNoticeCannotUseSingleCrossingFormula(uint amount)
    {
        var ledger = new PacketLedger();
        Death(ledger, 1, 100); Death(ledger, 2, 101);
        Exp(ledger, 3, 102, 90, 10, 100);
        ledger.AddNotice(4, 9053, 103, [3, 1]);
        Exp(ledger, 5, 104, 5, amount, 300);
        Assert.Equal(Balance.NotCheckable, Assert.Single(ledger.Settle(1_000_000).Groups).Exp);
    }

    [Theory]
    [InlineData(100u, 0u, 9053u, 60, 59, 0u, 10u, 3)]
    [InlineData(100u, 0u, 9053u, 60, 59, 0u, 11u, 3)]
    [InlineData(0u, 200u, 9053u, 2, 1, 95u, 5u, 3)]
    [InlineData(0u, 200u, 9053u, 2, 1, 95u, 6u, 3)]
    [InlineData(100u, 0u, 9054u, 1, 2, 95u, 5u, 3)]
    [InlineData(0u, 200u, 9054u, 1, 2, 95u, 5u, 3)]
    [InlineData(100u, 200u, 9053u, 2, 1, 0u, 10u, 1)]
    public void CrossingBoundaryRejectsZeroRequirementsButAllowsZeroTotal(uint previousNext, uint next,
        uint row, int after, int before, uint total, uint amount, int expected)
    {
        var ledger = new PacketLedger();
        Death(ledger, 1, 100); Death(ledger, 2, 101);
        Exp(ledger, 3, 102, 90, 10, previousNext);
        ledger.AddNotice(4, row, 103, [after, before]);
        Exp(ledger, 5, 104, total, amount, next);
        Assert.Equal((Balance)expected, Assert.Single(ledger.Settle(1_000_000).Groups).Exp);
        Assert.Equal((Balance)expected, ledger.BalanceOf(1));
    }

    [Theory]
    [InlineData(5u)] [InlineData(6u)]
    public void ZeroRequirementsWithoutLevelNoticeAreNotCheckable(uint amount)
    {
        var ledger = new PacketLedger();
        Death(ledger, 1, 100); Death(ledger, 2, 101);
        Exp(ledger, 3, 102, 90, 10, 0); Exp(ledger, 4, 103, 95, amount, 0);
        Assert.Equal(Balance.NotCheckable, Assert.Single(ledger.Settle(1_000_000).Groups).Exp);
    }

    [Fact]
    public void SingleZeroRequirementPacketIsNotCheckable()
    {
        var ledger = new PacketLedger();
        Exp(ledger, 1, 100, 90, 10, 0);
        Assert.Equal(Balance.NotCheckable, Assert.Single(ledger.Settle(1_000_000).Groups).Exp);
    }

    [Theory]
    [InlineData(0u, 3)] [InlineData(100u, 1)]
    public void InitialCrossingRequiresUsableRequirementFromPrecedingBook(uint previousNext, int expected)
    {
        var ledger = new PacketLedger();
        Exp(ledger, 1, 0, 90, 10, previousNext);
        ledger.AddNotice(2, 9053, 200_000, [2, 1]);
        Death(ledger, 3, 200_001); Exp(ledger, 4, 200_002, 5, 15, 200);
        ledger.Settle(1_000_000);
        Assert.Equal((Balance)expected, ledger.BalanceOf(4));
    }

    [Theory]
    [InlineData(9053u, 1, 2)]
    [InlineData(9053u, 1, 1)]
    [InlineData(9054u, 1, 3)]
    [InlineData(9054u, 2, 1)]
    public void UnsupportedLevelTransitionIsNotCheckable(uint row, int after, int before)
    {
        var ledger = new PacketLedger();
        Death(ledger, 1, 100); Death(ledger, 2, 101);
        Exp(ledger, 3, 102, 90, 10, 100);
        ledger.AddNotice(4, row, 103, [after, before]);
        Exp(ledger, 5, 104, 5, 15, 200);
        Assert.Equal(Balance.NotCheckable, Assert.Single(ledger.Settle(1_000_000).Groups).Exp);
    }

    [Theory]
    [InlineData(9053u)] [InlineData(9054u)]
    public void MissingLevelParametersAreNotCheckable(uint row)
    {
        var ledger = new PacketLedger();
        Death(ledger, 1, 100); Death(ledger, 2, 101);
        Exp(ledger, 3, 102, 90, 10, 100);
        ledger.AddNotice(4, row, 103, [2]);
        Exp(ledger, 5, 104, 5, 15, 200);
        Assert.Equal(Balance.NotCheckable, Assert.Single(ledger.Settle(1_000_000).Groups).Exp);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void MissingOrAmbiguousCrossingEvidenceIsNotCheckable(int notices)
    {
        var ledger = new PacketLedger();
        Death(ledger, 1, 100); Death(ledger, 2, 101);
        Exp(ledger, 3, 102, 90, 10, 100);
        for (var i = 0; i < notices; i++) ledger.AddNotice(4 + i, 9053, 103, [2, 1]);
        Exp(ledger, 6, 104, 5, 15, 200);
        Assert.Equal(Balance.NotCheckable, Assert.Single(ledger.Settle(1_000_000).Groups).Exp);
    }

    [Fact]
    public void ImpossibleInitialExpBaselineNeedsExplainingEvidence()
    {
        var ledger = new PacketLedger();
        Death(ledger, 1, 100); Exp(ledger, 2, 101, 5, 10);
        Assert.Equal(Balance.NotCheckable, Assert.Single(ledger.Settle(1_000_000).Groups).Exp);
        Assert.Equal(Balance.NotCheckable, ledger.BalanceOf(1));
    }

    [Fact]
    public void InitialCrossingCanUsePrecedingRetainedExpAndLevelEvidence()
    {
        var ledger = new PacketLedger();
        Exp(ledger, 1, 0, 90, 10, 100);
        ledger.AddNotice(2, 9053, 200_000, [2, 1]);
        Death(ledger, 3, 200_001); Exp(ledger, 4, 200_002, 5, 15, 200);
        ledger.Settle(1_000_000);
        Assert.Equal(Balance.Balanced, ledger.BalanceOf(4));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForgeUnmatchedAccountingAgreesWithAuditAndKettleCount(bool paired)
    {
        var ledger = new PacketLedger();
        Kettle(ledger, 1, 100, 31, 255);
        if (paired) ledger.AddNotice(2, 3743, 110, []);
        var report = ledger.Settle(1_000_000);
        Assert.Equal(paired ? 0 : 1, report.UnmatchedPackets);
        Assert.Equal(paired ? 0 : 1, ledger.Stats.UnmatchedPackets);
        Assert.Equal(paired ? 0 : 1, ledger.Stats.UnmatchedKettlePackets);
        Assert.Equal(paired ? Array.Empty<long>() : new long[] { 1 }, ledger.UnmatchedPackets);
        Assert.Null(ledger.LinkOf(1));
        ledger.Settle(2_000_000);
        Assert.Equal(paired ? 0 : 1, ledger.Stats.UnmatchedPackets);
    }
}
