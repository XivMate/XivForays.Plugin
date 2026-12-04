using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class LinkingRevision15Tests
{
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);

    private static Observation Notice(ObservationKind kind, long at, long ordinal) => new()
    {
        Kind = kind, VisitId = Visit, TerritoryId = 827, ObservedAtMs = at, NoticeMonoMs = at, NoticeOrdinal = ordinal
    };

    private static Observation Defeat(long at, long ordinal) =>
        Notice(ObservationKind.SelfDefeat, at, ordinal) with { DefeatBy = 1, EnemyTrackId = Track(ordinal) };

    private static Guid Track(long ordinal) => new((int)ordinal, 0, 0, new byte[8]);

    private static void Gain(ExpQueue queue, long at, long ordinal, int amount) =>
        queue.Notice(new PendingExp(at, at + FieldworkRows.ExpAfterDelayMs,
            Notice(ObservationKind.ElementalExp, at, ordinal), null, FieldworkRows.ExpGainRow,
            [0, amount, 10], null, null, 1));

    private static List<Observation> Finish(ExpQueue queue, long at) => queue.Sample(Visit,
        new GainSample(at, null, null, 100, 1000, 55, 55, false), at);

    [Fact]
    public void FiveKillWitnessKeepsTheMiddleExpAndDoesNotSpendAChainSlot()
    {
        var queue = new ExpQueue();
        var linker = new DropLinker { DefeatDone = queue.DefeatFinished };
        var records = new List<Observation>();
        int[] amounts = [39, 43, 12, 44, 45];
        int?[] chains = [null, 1, null, 2, 3];
        long ordinal = 0;
        var defeatOrdinals = new List<long>();

        for (var i = 0; i < amounts.Length; i++)
        {
            var at = 10_000 + 150 * i;
            var defeat = Defeat(at, ++ordinal);
            defeatOrdinals.Add(ordinal);
            linker.Defeat(defeat, null, (d, _, _, _) => d, records.Add, queue.DefeatNotice(defeat));
            if (chains[i] is { } chain)
                linker.Chain(Notice(ObservationKind.Chain, at, ++ordinal) with { ChainNumber = (uint)chain }, records.Add);
            Gain(queue, at, ++ordinal, amounts[i]);
        }

        var gains = Finish(queue, 15_000);
        Assert.Equal(amounts.Select(x => (int?)x), gains.Select(g => g.ExpAmount));
        Assert.Equal(defeatOrdinals.Select(x => (long?)x), gains.Select(g => g.ExpLinkProposedOrdinal));
        Assert.All(gains, g => Assert.Null(g.DefeatTrackId));
        var chainRows = records.Where(r => r.Kind == ObservationKind.Chain).ToArray();
        Assert.Equal(new uint?[] { 1, 2, 3 }, chainRows.Select(r => r.ChainNumber));
        Assert.Equal(new long?[] { defeatOrdinals[1], defeatOrdinals[3], defeatOrdinals[4] },
            chainRows.Select(r => r.ExpLinkProposedOrdinal));
        Assert.All(chainRows, r =>
        {
            Assert.Equal((byte)ExpLinkMethod.Open, r.ExpLinkMethod);
            Assert.Null(r.DefeatTrackId);
        });
    }

    [Fact]
    public void MiddleKillWithoutExpCannotTakeTheNextGain()
    {
        var queue = new ExpQueue();
        for (var i = 1; i <= 3; i++)
        {
            var defeat = Defeat(10_000 + 200 * i, 2 * i - 1);
            queue.DefeatFinished(queue.DefeatNotice(defeat), defeat);
            if (i != 2)
                Gain(queue, defeat.ObservedAtMs, 2 * i, i);
        }
        var gains = Finish(queue, 15_000);
        Assert.Equal(1, gains[0].ExpLinkProposedOrdinal);
        Assert.Null(gains[0].DefeatTrackId);
        Assert.Equal(5, gains[1].ExpLinkProposedOrdinal);
        Assert.Equal([5L, 3L, 1L], Assert.IsType<long[]>(gains[1].ExpLinkCandidateOrdinals));
        Assert.Null(gains[1].DefeatTrackId);
    }

    [Fact]
    public void InterleavedBlocksKeepBothExpReceiptsWithoutClaimingEitherDefeat()
    {
        var queue = new ExpQueue();
        var first = Defeat(10_000, 1);
        var second = Defeat(10_010, 2);
        queue.DefeatFinished(queue.DefeatNotice(first), first);
        queue.DefeatFinished(queue.DefeatNotice(second), second);
        Gain(queue, 10_020, 3, 12); // Credit for the first defeat arrives after the second defeat.
        Gain(queue, 10_030, 4, 15);

        var gains = Finish(queue, 14_000);
        Assert.Equal(new long?[] { 3, 4 }, gains.Select(g => g.NoticeOrdinal));
        Assert.Equal(new int?[] { 12, 15 }, gains.Select(g => g.ExpAmount));
        Assert.Equal(new long?[] { 2, null }, gains.Select(g => g.ExpLinkProposedOrdinal));
        Assert.All(gains, g =>
        {
            Assert.Equal((byte)ExpLinkMethod.Open, g.ExpLinkMethod);
            Assert.Null(g.DefeatTrackId);
        });
    }

    [Fact]
    public void FarPartyLootBetweenOwnBlocksKeepsItsReceiverChainAndStaysOpen()
    {
        var linker = new DropLinker();
        var records = new List<Observation>();
        linker.Defeat(Defeat(1000, 1), null, (d, _, _, _) => d, records.Add);
        linker.Loot(Notice(ObservationKind.Loot, 1100, 2) with { GameId = 20, Quantity = 5, ChainNumber = 4 },
            null, records.Add);
        linker.Defeat(Defeat(1300, 3), null, (d, _, _, _) => d, records.Add);
        var loot = Assert.Single(records, r => r.Kind == ObservationKind.Loot);
        Assert.Equal(5u, loot.Quantity);
        Assert.Equal(4u, loot.ChainNumber);
        Assert.Equal((byte)ExpLinkMethod.Open, loot.ExpLinkMethod);
        Assert.Equal([1L], Assert.IsType<long[]>(loot.ExpLinkCandidateOrdinals));
        Assert.Null(loot.DefeatTrackId);
    }

    [Fact]
    public void ChainEndKeepsEarlierNoticesAndClearsStaleDefeatsForTheNextChain()
    {
        var linker = new DropLinker();
        var records = new List<Observation>();
        var chain = new ChainEndDetector();
        var first = Notice(ObservationKind.Chain, 1050, 2);
        linker.Defeat(Defeat(1000, 1), null, (_, _, _, _) => null, records.Add);
        chain.Notice(first, 1, 1);
        linker.Chain(first, records.Add);
        linker.Defeat(Defeat(1900, 3), null, (d, _, _, _) => d, records.Add);
        var ended = Assert.IsType<Observation>(chain.Sample(first with { ObservedAtMs = 2050 }, 0, 1));
        linker.ClearChain(ended);
        linker.Chain(Notice(ObservationKind.Chain, 2100, 4), records.Add);
        linker.Defeat(Defeat(2200, 5), null, (d, _, _, _) => d, records.Add);
        linker.Chain(Notice(ObservationKind.Chain, 2250, 6), records.Add);
        linker.Tick(2500, (d, _, _, _) => d, records.Add);
        var chains = records.Where(r => r.Kind == ObservationKind.Chain).OrderBy(r => r.NoticeOrdinal).ToArray();
        Assert.Equal(new Guid?[] { Track(1), null, Track(5) }, chains.Select(r => r.DefeatTrackId));
    }

    [Fact]
    public void AGapInChainNoticeNumbersLeavesASoleCandidateOpen()
    {
        var linker = new DropLinker();
        var records = new List<Observation>();
        linker.Chain(Notice(ObservationKind.Chain, 1000, 1) with { ChainNumber = 1 }, records.Add);
        linker.Defeat(Defeat(1200, 2), null, (d, _, _, _) => d, records.Add);
        linker.Chain(Notice(ObservationKind.Chain, 1200, 3) with { ChainNumber = 3 }, records.Add);
        Assert.Equal((byte)ExpLinkMethod.Open, records[^1].ExpLinkMethod);
        Assert.Equal(2, records[^1].ExpLinkProposedOrdinal);
        Assert.Null(records[^1].DefeatTrackId);
    }

    [Fact]
    public void ChallengeAndUnknownGainDoNotSpendAKillSlot()
    {
        var queue = new ExpQueue();
        Gain(queue, 9000, 1, 50);
        var defeat = Defeat(10_000, 2);
        queue.DefeatFinished(queue.DefeatNotice(defeat), defeat);
        queue.NoteChallenge(Visit, 10_001);
        Gain(queue, 10_002, 3, 100);
        Gain(queue, 10_003, 4, 25);
        var gains = Finish(queue, 14_000);
        Assert.All(gains, g => Assert.Equal(ExpSource.Ambiguous, g.ExpSource));
        Assert.All(gains, g => Assert.Null(g.DefeatTrackId));
        Assert.Equal(new long?[] { null, 2, null }, gains.Select(r => r.ExpLinkProposedOrdinal));

        var evidence = new DefeatPairing<Observation>();
        evidence.Add(defeat, defeat);
        var window = evidence.At(Visit, 10_002);
        Assert.Equal(ExpLinkMethod.Open, window.PairLatest(takeSlot: false)?.Method);
        Assert.Equal(defeat, window.PairLatest()?.Defeat);
    }

    [Fact]
    public void DeathSignalSelectsThePacketEntityAndUsesTheKillerCategory()
    {
        var evidence = new ActorDeathEvidence();
        Assert.Null(ActorDeath.Parse(5, 21, 9));
        Assert.Null(ActorDeath.Parse(6, 0, 9));
        var packet = Assert.IsType<ActorDeath>(ActorDeath.Parse(6, 21, 9));
        evidence.Add(Visit, 1, 100, packet);
        var chosen = Assert.IsType<ActorDeath>(evidence.Resolve(Visit, 1, 1, 42, 106, 200, 2,
            _ => (true, 42, ObjectCategory.Party)).Death);
        var defeat = Defeat(106, 1) with { EnemyTrackId = null };
        var withKiller = DefeatMatch.ApplyActorKiller(defeat, chosen.Killer == 9 ? ObjectCategory.Party : ObjectCategory.None);
        var result = DefeatMatch.Fill(withKiller, EnemyMatch.ActorDeath, 1,
            () => withKiller with { EnemyTrackId = Track(chosen.Entity), EnemyMatch = (byte)EnemyMatch.ActorDeath });
        Assert.Equal(Track(21), result.EnemyTrackId);
        Assert.Equal((byte)ObjectCategory.Party, result.DefeatBy);
    }

    [Fact]
    public void MissingActorControlAddressLogsOnceAndLeavesNameOnlyMatchWeak()
    {
        var gate = new ActorDeathHookGuard();
        var warnings = 0;
        gate.Install(() => 0, _ => Assert.Fail("Unresolved address"), () => warnings++);
        gate.Install(() => 0, _ => Assert.Fail("Retried unavailable hook"), () => warnings++);
        Assert.False(gate.Installed);
        Assert.Equal(1, warnings);
        Assert.Equal(EnemyMatch.WeakNameOnly, DefeatMatch.Choose([new(0, true, true, null, 0)], true, 10)?.Match);
    }

    [Fact]
    public void BurstFlagsAreNullableAndIncludeNearbyChangesInTheSameVisit()
    {
        var burst = new BurstContext();
        var before = Notice(ObservationKind.Loot, 1000, 1) with { PlayerElementalLevel = 55, PlayerElementalSynced = true };
        burst.Observe(before, 1000, false, new PlayerContext { GroupSize = 1 });
        var after = before with { PlayerElementalLevel = 56, PlayerElementalSynced = false };
        burst.Observe(after, 1500, true, new PlayerContext { GroupSize = 2, Group = [[1, 2, 3, 0, 0, 0]] });
        var flagged = burst.Annotate(before);
        Assert.True(flagged.BurstLevelChanged);
        Assert.True(flagged.BurstUnsynced);
        Assert.True(flagged.BurstOwnKo);
        Assert.True(flagged.BurstIncompleteRoster);
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(burst.Annotate(before with { NoticeMonoMs = 2600 }),
            ObservationJson.Options));
        Assert.DoesNotContain(wire.RootElement.EnumerateObject(), p => p.Name.StartsWith("burst", StringComparison.Ordinal));
    }
}
