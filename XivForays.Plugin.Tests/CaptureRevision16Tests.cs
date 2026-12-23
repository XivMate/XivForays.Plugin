using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class CaptureRevision16Tests
{
    private static Observation Notice(ObservationKind kind, long at, long ordinal) => new()
    {
        Kind = kind, TerritoryId = 827, ObservedAtMs = at, NoticeMonoMs = at, NoticeOrdinal = ordinal
    };

    private static Observation Defeat(long at, int ordinal, ObjectCategory by = ObjectCategory.Self) =>
        Notice(ObservationKind.SelfDefeat, at, ordinal) with
        {
            DefeatBy = (byte)by, EnemyTrackId = new Guid(ordinal, 0, 0, new byte[8]), EnemyElementalLevel = 20
        };

    private static void Gain(ExpQueue queue, long at, long ordinal, int amount) =>
        queue.Notice(new PendingExp(at, at + 1000, Notice(ObservationKind.ElementalExp, at, ordinal),
            null, FieldworkRows.ExpGainRow, [0, amount, 0], null, null, 1));

    private static List<Observation> Finish(ExpQueue queue) =>
        queue.Sample(Guid.Empty, new GainSample(7000, null, null, 100, 1000, 20, 20, false), 7000);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void UnresolvedCreditPreservesEveryCandidate(bool otherFirst, bool bothOther)
    {
        var pairing = new DefeatPairing<Observation>();
        var first = Defeat(1000, 1, otherFirst || bothOther ? ObjectCategory.OtherPlayer : ObjectCategory.Self);
        var second = Defeat(1010, 2, otherFirst ? ObjectCategory.Self : ObjectCategory.OtherPlayer);
        pairing.Add(first, first);
        pairing.Add(second, second);
        foreach (var at in new[] { 1030L, 1040L })
        {
            var pair = Assert.IsType<DefeatLink<Observation>>(pairing.At(Guid.Empty, at).PairLatest());
            Assert.Equal(ExpLinkMethod.Open, pair.Method);
            Assert.Equal([1L, 2L], pair.CandidateOrdinals!.Order());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwnAndOutsiderAwardsStayOpenInEitherReceiptOrder(bool outsiderAwardFirst)
    {
        var queue = new ExpQueue();
        var own = Defeat(1000, 1);
        var outsider = Defeat(1010, 2, ObjectCategory.OtherPlayer);
        queue.DefeatFinished(queue.DefeatNotice(own), own);
        queue.DefeatFinished(queue.DefeatNotice(outsider), outsider);
        var amounts = outsiderAwardFirst ? new[] { 20, 10 } : new[] { 10, 20 };
        Gain(queue, 1020, 3, amounts[0]);
        Gain(queue, 1030, 4, amounts[1]);
        var gains = Finish(queue);
        Assert.Equal(amounts.Select(amount => (int?)amount), gains.Select(gain => gain.ExpAmount));
        Assert.All(gains, gain =>
        {
            Assert.Equal((byte)ExpLinkMethod.Open, gain.ExpLinkMethod);
            Assert.Equal([1L, 2L], gain.ExpLinkCandidateOrdinals!.Order());
            Assert.Null(gain.DefeatTrackId);
        });
    }

    [Fact]
    public void MissedDefeatLeavesNearbyExpAndFirstObservedChainOpen()
    {
        var queue = new ExpQueue();
        var middle = Defeat(1000, 1);
        queue.DefeatFinished(queue.DefeatNotice(middle), middle);
        Gain(queue, 1400, 2, 12);
        var gain = Assert.Single(Finish(queue));
        Assert.Equal(1, gain.ExpLinkProposedOrdinal);
        Assert.Equal((byte)ExpLinkMethod.Open, gain.ExpLinkMethod);
        Assert.Null(gain.DefeatTrackId);

        var linker = new DropLinker();
        var records = new List<Observation>();
        linker.Defeat(middle, null, (d, _, _, _) => d, records.Add);
        linker.Chain(Notice(ObservationKind.Chain, 1400, 3) with { ChainNumber = 4 }, records.Add);
        Assert.Equal((byte)ExpLinkMethod.Open, records[^1].ExpLinkMethod);
        Assert.Null(records[^1].DefeatTrackId);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void CompetingGainsStayOpenAcrossChallengeWindow(bool awardFirst, bool missingCompletion, bool levelUp)
    {
        var queue = new ExpQueue();
        var defeat = Defeat(1000, 1);
        queue.DefeatFinished(queue.DefeatNotice(defeat), defeat);
        if (!missingCompletion)
            queue.NoteChallenge(Guid.Empty, 1010);
        Gain(queue, 1020, 2, awardFirst ? 100 : 20);
        if (levelUp)
            queue.Notice(new PendingExp(1025, 2025, Notice(ObservationKind.ElementalExp, 1025, 3),
                null, FieldworkRows.LevelUpRow, [21, 20], null, null, 1));
        Gain(queue, 1030, 4, awardFirst ? 20 : 100);
        var gains = Finish(queue).Where(r => r.NoticeRow == FieldworkRows.ExpGainRow).ToArray();
        Assert.Equal(2, gains.Length);
        foreach (var gain in gains)
        {
            Assert.Equal(ExpSource.Ambiguous, gain.ExpSource);
            Assert.Null(gain.DefeatTrackId);
        }
    }

    [Fact]
    public void DeathPacketDuplicateCannotMoveItsFirstTimestampIntoAnotherNotice()
    {
        var evidence = new ActorDeathEvidence();
        var packet = new ActorDeath(21, 9);
        evidence.Add(Guid.Empty, 1, 100, packet);
        evidence.Add(Guid.Empty, 1, 170, packet);
        Assert.Null(evidence.Resolve(Guid.Empty, 1, 2, 1, 170, 250, 1, _ => (true, 1, ObjectCategory.Self)).Death);
        Assert.Equal(packet, evidence.Resolve(Guid.Empty, 1, 1, 1, 100, 250, 1, _ => (true, 1, ObjectCategory.Self)).Death);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameNameNoticesCannotBothClaimOneCompatiblePacket(bool conflictingKiller)
    {
        var evidence = new ActorDeathEvidence();
        evidence.Note(Guid.Empty, 1, 1, 7, 100, 100);
        evidence.Add(Guid.Empty, 1, 105, new ActorDeath(21, 9));
        if (!conflictingKiller)
            evidence.Note(Guid.Empty, 1, 2, 7, 110, 110);
        var killer = conflictingKiller ? ObjectCategory.OtherPlayer : ObjectCategory.Self;
        var first = evidence.Resolve(Guid.Empty, 1, 1, 7, 100, 200, 1, _ => (true, 7, killer));
        Assert.True(first.Open);
        Assert.Null(first.Death);
        if (!conflictingKiller)
        {
            var second = evidence.Resolve(Guid.Empty, 1, 2, 7, 110, 200, 1, _ => (true, 7, killer));
            Assert.True(second.Open);
            Assert.Null(second.Death);
        }
    }

    [Fact]
    public void EarlyCompatiblePacketWaitsForAnotherSameNameDeath()
    {
        var evidence = new ActorDeathEvidence();
        evidence.Add(Guid.Empty, 1, 95, new ActorDeath(21, 9));
        evidence.Note(Guid.Empty, 1, 1, 7, 100, 100);
        Assert.Null(evidence.Resolve(Guid.Empty, 1, 1, 7, 100, 100, 1, _ => (true, 7, ObjectCategory.Self)).Death);
        evidence.Add(Guid.Empty, 1, 106, new ActorDeath(22, 9));
        var match = evidence.Resolve(Guid.Empty, 1, 1, 7, 100, 180, 1, _ => (true, 7, ObjectCategory.Self));
        Assert.True(match.Open);
        Assert.Equal(2, match.Candidates);
        Assert.Null(match.Death);
    }

    [Fact]
    public void ChainProposalUsesLateResolvedKillerCategory()
    {
        var linker = new DropLinker();
        var records = new List<Observation>();
        linker.Defeat(Defeat(1000, 1), 1, (_, _, _, _) => null, records.Add);
        linker.Defeat(Defeat(1010, 2, ObjectCategory.OtherPlayer), 2, (d, _, _, _) => d, records.Add);
        linker.Chain(Notice(ObservationKind.Chain, 1020, 3) with { ChainNumber = 1 }, records.Add);
        linker.Tick(1040, (d, _, _, _) => d with { DefeatBy = (byte)ObjectCategory.OtherPlayer }, records.Add);
        Assert.Equal(2, Assert.Single(records, r => r.Kind == ObservationKind.Chain).ExpLinkProposedOrdinal);
    }

    [Fact]
    public void NamedNoticeRejectsUnrelatedFreshCorpseAndChecklistRequiresIdentity()
    {
        Assert.Null(DefeatMatch.Choose([new(0, false, true, null, 1)], true, 1000));
        var tracker = new ChecklistTracker();
        var defeat = Defeat(1000, 1) with { EnemyMatch = (byte)EnemyMatch.FreshUnique };
        tracker.Note(defeat);
        Assert.Null(tracker.Note(Notice(ObservationKind.ElementalExp, 1100, 2) with
        {
            DefeatTrackId = defeat.EnemyTrackId, DefeatBy = defeat.DefeatBy, ExpSource = ExpSource.Kill,
            ExpLinkMethod = (byte)ExpLinkMethod.SoleCandidate, GroupSize = 1, ExpLevelBefore = 20
        }));
    }

    [Fact]
    public void ObservedTimerEndPreservesDefeatAfterSupportedExpiry()
    {
        var linker = new DropLinker();
        var chain = new ChainEndDetector();
        var records = new List<Observation>();
        chain.Notice(Notice(ObservationKind.Chain, 1000, 1), 2, 1);
        linker.Defeat(Defeat(2100, 2), null, (d, _, _, _) => d, records.Add);
        var ended = Assert.IsType<Observation>(chain.Sample(Notice(ObservationKind.Chain, 2300, 3), 0, 1));
        linker.ClearChain(ended, chain.LastTrace!.Value.SeenEndedMs);
        linker.Chain(Notice(ObservationKind.Chain, 2310, 4) with { ChainNumber = 1 }, records.Add);
        Assert.Equal(2, records[^1].ExpLinkProposedOrdinal);
    }

    [Fact]
    public void NumericChainRetainsItsTimerAndDeathWithoutChat()
    {
        var ledger = new PacketLedger();
        ledger.Add(1, 1000, 0x40000001, 6, 1, 0, 0, 0, 0, 0);
        ledger.Add(2, 1100, 1, 12, 1, 3000, 0, 0, 0, 0);
        ledger.AddNotice(3, 549, 1200, [1, 30]);
        var row = LogNotices.Chain(549, i => i == 0 ? 1 : 30)!.Value;
        var pair = ledger.PairChain((int)row.Number, 1200);
        Assert.Equal(1L, pair?.Link?.OwnerDeathSeq);
        Assert.Equal(30u, row.SecondsLeft);
        var chain = new ChainEndDetector();
        Assert.Null(chain.Notice(Notice(ObservationKind.Chain, 1000, 1), row.Number, row.SecondsLeft));
        Assert.Null(chain.Sample(Notice(ObservationKind.Chain, 1100, 2), 0, 0));
    }

    [Fact]
    public void UncertainRestartKeepsPreNoticeDefeatAsOpenProposal()
    {
        var linker = new DropLinker();
        var chain = new ChainEndDetector();
        var records = new List<Observation>();
        chain.Notice(Notice(ObservationKind.Chain, 1000, 1), 2, 10);
        linker.Defeat(Defeat(1100, 2), null, (d, _, _, _) => d, records.Add);
        var next = Notice(ObservationKind.Chain, 1120, 3) with { ChainNumber = 1 };
        var ended = Assert.IsType<Observation>(chain.Notice(next, 1, 10));
        var trace = chain.LastTrace!.Value;
        linker.ClearChain(ended, trace.SeenEndedMs, !trace.BoundarySupported);
        linker.Chain(next, records.Add);
        Assert.Equal(2, records[^1].ExpLinkProposedOrdinal);
        Assert.Equal((byte)ExpLinkMethod.Open, records[^1].ExpLinkMethod);
    }

    [Fact]
    public void UnrelatedFateFinishCannotClaimFarPartyLoot()
    {
        var linker = new DropLinker();
        var tracker = new FateRewardTracker();
        var records = new List<Observation>();
        linker.Defeat(Defeat(1000, 1), null, (d, _, _, _) => d, records.Add);
        tracker.NoteEnd(Notice(ObservationKind.FateEnded, 1010, 2) with { GameId = 30, Outcome = FateOutcome.Success },
            null, false, null, null, 1);
        linker.Loot(Notice(ObservationKind.Loot, 1020, 3) with { GameId = 40, Quantity = 1, ChainNumber = 2 },
            30, record =>
            {
                records.Add(record);
                if (FateRewardTracker.IsRewardLoot(record))
                    tracker.NoteLoot(record);
            });
        tracker.Tick(13_000, records.Add);
        var loot = Assert.Single(records, r => r.Kind == ObservationKind.Loot);
        Assert.Null(loot.FateRewardId);
        Assert.Equal(30u, loot.FateRewardCandidateId);
        Assert.Equal(2u, loot.ChainNumber);
        Assert.DoesNotContain(records, r => r.Kind == ObservationKind.FateReward);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlayerRewardWindowCreditsOnlySupportedReceipts(bool competingReceipt)
    {
        var tracker = new FateRewardTracker();
        var records = new List<Observation>();
        var loot = Notice(ObservationKind.Loot, 1020, 1) with
        {
            GameId = 40, Quantity = 2, ExpLinkMethod = (byte)ExpLinkMethod.Open, FateRewardCandidateId = 30
        };
        tracker.NoteLoot(loot);
        if (competingReceipt)
            tracker.NoteLoot(loot with { ObservedAtMs = 1040, NoticeOrdinal = 2 });
        tracker.NoteWindow(Notice(ObservationKind.FateReward, 1060, 3),
            new RewardWindowRead(30, true, true, 1, 0, 0, 0, 0, [new RewardItem(40, 2, 0)], []),
            null, null, null, 1);
        tracker.Tick(13_000, records.Add);
        var reward = Assert.Single(records);
        if (competingReceipt)
            Assert.Empty(reward.ReceivedItems!);
        else
            Assert.Equal([40, 2, 1], Assert.Single(reward.ReceivedItems!));
    }

    [Fact]
    public void RecordingScopeChangeDropsAllPendingLinkerState()
    {
        var linker = new DropLinker();
        var records = new List<Observation>();
        linker.FollowRecordingVersion(1);
        linker.Defeat(Defeat(1000, 1), null, (_, _, _, _) => null, records.Add);
        linker.Chain(Notice(ObservationKind.Chain, 1100, 2) with { ChainNumber = 1 }, records.Add);
        Assert.False(linker.FollowRecordingVersion(1));
        Assert.Equal(1, linker.PendingCount);

        Assert.True(linker.FollowRecordingVersion(3));
        linker.Tick(1200, (d, _, _, _) => d, records.Add);
        Assert.Empty(records);
        Assert.Equal(0, linker.PendingCount);
        Assert.False(linker.HasDefeatCandidate(Notice(ObservationKind.Loot, 1250, 3)));
    }

    [Fact]
    public void BurstMarkerEvictionFlagsIncompleteWindowWithoutDroppingReceipt()
    {
        var burst = new BurstContext();
        var receipt = Notice(ObservationKind.Loot, 1000, 1) with { Quantity = 2 };
        burst.Observe(receipt, 1000, null, null, levelNotice: true);
        for (var i = 0; i < 128; i++)
            burst.Observe(receipt, 2001 + i, true, null);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(burst.Annotate(receipt), ObservationJson.Options));
        Assert.Equal(2, json.RootElement.GetProperty("quantity").GetInt32());
        Assert.True(json.RootElement.TryGetProperty("burstIncompleteWindow", out var incomplete) && incomplete.GetBoolean());
    }

    [Fact]
    public void BurstRecordOverflowKeepsQuantityAndFlagsShortenedLookahead()
    {
        var burst = new BurstContext();
        var receipt = Notice(ObservationKind.Loot, 1000, 1) with { Quantity = 2 };
        for (var i = 0; i < BurstContext.RecordCapacity; i++)
            Assert.Null(burst.Hold(receipt with { NoticeOrdinal = i + 1 }, 1000));
        var oldest = Assert.IsType<Observation>(burst.Hold(receipt, 1050));
        Assert.Equal(2u, oldest.Quantity);
        Assert.True(oldest.BurstIncompleteWindow);
        Assert.Equal(BurstContext.RecordCapacity, burst.PendingCount);
    }
}
