using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class ElementalExpTests
{
    private static readonly Guid Visit = Guid.NewGuid();
    private static readonly Guid OtherVisit = Guid.NewGuid();

    private static Observation Context(uint territory = 827, long at = 10_000, uint? level = 55, bool? synced = false, Guid? visit = null) => new()
    {
        Kind = ObservationKind.PlayerContext,
        ObservedAtMs = at,
        VisitId = visit ?? Visit,
        TerritoryId = territory,
        PlayerElementalLevel = level,
        PlayerEffectiveElementalLevel = level,
        PlayerElementalSynced = synced
    };

    private static GainSample Sample(long at, uint? exp, uint? level, uint? needed = 100_000) =>
        new(at, null, null, exp, needed, level, level, false);

    private static PendingExp Pending(uint row, int[] parameters, Observation? context = null, PlayerContext? snapshot = null,
        uint? chain = 5, GainSample? before = null, GainSample? after = null, bool afterTaken = true)
    {
        var c = context ?? Context();
        return new PendingExp(c.ObservedAtMs, c.ObservedAtMs + FieldworkRows.ExpAfterDelayMs, c, snapshot, row, parameters, chain, 400, 1)
        {
            Before = before,
            AfterTaken = afterTaken,
            After = after
        };
    }

    private static int FlagsOf(PendingExp p, bool shared = false) => ElementalExp.Build(p, shared).ExpFlags!.Value;

    private static Observation Defeat(long at, byte by, Guid? visit = null) =>
        new() { Kind = ObservationKind.SelfDefeat, VisitId = visit ?? Visit, ObservedAtMs = at, DefeatBy = by, TerritoryId = 827 };

    // ---- rows and parameters ----

    [Theory]
    [InlineData(9051u)]
    [InlineData(9052u)]
    [InlineData(9053u)]
    [InlineData(9054u)]
    [InlineData(9061u)]
    public void ExpRowsAreKind25AndNeverInTheNoticeNet(uint row)
    {
        Assert.True(ElementalExpRows.IsExpRow(row));
        Assert.False(new NoticeNet().Accept(row, [0, 100, 20], 1_000));
    }

    [Fact]
    public void OtherRowsStillGoToTheNoticeNet()
    {
        Assert.False(ElementalExpRows.IsExpRow(9050));
        Assert.True(new NoticeNet().Accept(9050, [1], 1_000));
    }

    [Fact]
    public void GainParametersMapToAmountAndBonus()
    {
        var (amount, bonus, from, to) = ElementalExpRows.Parse(9051, [0, 1894, 120]);
        Assert.Equal(1894, amount);
        Assert.Equal(120, bonus);
        Assert.Null(from);
        Assert.Null(to);
    }

    [Fact]
    public void LevelUpParametersMapToFromAndTo()
    {
        var (amount, bonus, from, to) = ElementalExpRows.Parse(9053, [56, 55, 0]);
        Assert.Null(amount);
        Assert.Null(bonus);
        Assert.Equal(55, from);
        Assert.Equal(56, to);
    }

    [Fact]
    public void MissingParametersStayNull()
    {
        Assert.Equal((null, null, null, null), ElementalExpRows.Parse(9061, []));
        var (amount, bonus, _, _) = ElementalExpRows.Parse(9051, [0, 47]);
        Assert.Equal(47, amount);
        Assert.Null(bonus);
    }

    // ---- the record ----

    [Fact]
    public void BuildCarriesNoticeSamplesChainAndSituationWithoutWorld()
    {
        var snapshot = new PlayerContext { CurrentWorldId = 77, GroupSize = 3, Group = [[19, 70, 1, 54, 54, 0], [24, 70, 4, 57, 57, 0]] };
        var record = ElementalExp.Build(Pending(9051, [0, 900, 50], snapshot: snapshot, before: Sample(9_500, 5_000, 55),
            after: Sample(11_000, 5_900, 55)));

        Assert.Equal(ObservationKind.ElementalExp, record.Kind);
        Assert.Equal(10_000, record.ObservedAtMs);
        Assert.Equal(9051u, record.NoticeRow);
        Assert.Equal([0, 900, 50], record.NoticeParams!);
        Assert.Equal(900, record.ExpAmount);
        Assert.Equal(50, record.ExpBonusPercent);
        Assert.Equal(5_000u, record.ExpBefore);
        Assert.Equal(5_900u, record.ExpAfter);
        Assert.Equal(100_000u, record.ExpNeededBefore);
        Assert.Equal(55u, record.ExpLevelBefore);
        Assert.Equal(55u, record.ExpLevelAfter);
        Assert.Equal(5u, record.ChainNumber);
        Assert.Equal(400u, record.ChainAgeMs);
        Assert.Equal((byte)1, record.GroupSize);
        Assert.Null(record.Situation!.CurrentWorldId);
        Assert.Equal(3, record.Situation.GroupSize);
        Assert.Equal(55u, record.PlayerElementalLevel);
        Assert.Null(record.DefeatTrackId);
        Assert.Null(record.GameId);
        Assert.Equal(0, record.ExpFlags);
    }

    [Fact]
    public void FarBelowRowHasNoParamsOrTypedFields()
    {
        var record = ElementalExp.Build(Pending(9061, [], before: Sample(9_000, 10, 55), after: Sample(11_000, 10, 55)));
        Assert.Null(record.NoticeParams);
        Assert.Null(record.ExpAmount);
        Assert.Null(record.ExpLevelFrom);
    }

    // ---- defeat link ----

    [Fact]
    public void DefeatLinksToTheLatestWithinTheWindowOfTheSameVisit()
    {
        var defeats = new ExpDefeats();
        var track = Guid.NewGuid();
        defeats.Notice(Defeat(5_000, 1));
        var key = defeats.Notice(Defeat(8_000, 1)).Seq;
        defeats.Finished(key, Defeat(8_000, 1) with { EnemyTrackId = track, GameId = 7001, EnemyElementalLevel = 56, Form = 1 });
        defeats.Notice(Defeat(9_000, 1, OtherVisit));
        defeats.Notice(Defeat(10_500, 1));

        var link = defeats.Find(Visit, 10_000);
        Assert.NotNull(link);
        Assert.Equal(2_000u, link!.Value.AgeMs);

        var record = ElementalExp.Build(Pending(9051, [0, 100, 0], before: Sample(9_000, 0, 55), after: Sample(11_000, 100, 55)) with { Defeat = link });
        Assert.Equal(track, record.DefeatTrackId);
        Assert.Equal(2_000u, record.DefeatAgeMs);
        Assert.Equal((byte)1, record.DefeatBy);
        Assert.Equal(7001u, record.GameId);
        Assert.Equal((byte)56, record.EnemyElementalLevel);
        Assert.Equal((byte)1, record.Form);
    }

    [Fact]
    public void DefeatWindowBoundaryIsInclusive()
    {
        var defeats = new ExpDefeats();
        defeats.Notice(Defeat(7_000, 2));
        Assert.NotNull(defeats.Find(Visit, 7_000));
        Assert.NotNull(defeats.Find(Visit, 7_000 + FieldworkRows.ExpDefeatWindowMs));
        Assert.Null(defeats.Find(Visit, 7_001 + FieldworkRows.ExpDefeatWindowMs));
        Assert.Null(defeats.Find(Visit, 6_999));
    }

    [Fact]
    public void ReadyWaitsForTheAfterReadAndAnUnresolvedPinnedDefeat()
    {
        var pin = (new ExpDefeat(1, Visit, 9_800, 1, false), 200u);
        Assert.False(ElementalExp.Ready(Pending(9051, [0, 1, 0], afterTaken: false), 20_000));
        Assert.True(ElementalExp.Ready(Pending(9051, [0, 1, 0]), 11_000));
        Assert.False(ElementalExp.Ready(Pending(9051, [0, 1, 0]) with { Defeat = pin }, 11_000));
        Assert.True(ElementalExp.Ready(Pending(9051, [0, 1, 0]) with { Defeat = pin }, 9_800 + DropLinker.ResolveMs + ElementalExp.DefeatGraceMs));
        Assert.True(ElementalExp.Ready(Pending(9051, [0, 1, 0]) with { Defeat = (pin.Item1 with { Resolved = true }, 200u) }, 11_000));
    }

    // ---- flags ----

    [Fact]
    public void ZoneTopFlag()
    {
        var top = FlagsOf(Pending(9051, [0, 10, 0], Context(732, level: 20), before: Sample(9_000, 0, 20), after: Sample(11_000, 0, 20)));
        Assert.Equal(FieldworkRows.ExpFlagZoneTop, top & FieldworkRows.ExpFlagZoneTop);
        var below = FlagsOf(Pending(9051, [0, 10, 0], Context(732, level: 19), before: Sample(9_000, 0, 19), after: Sample(11_000, 10, 19)));
        Assert.Equal(0, below & FieldworkRows.ExpFlagZoneTop);
    }

    [Fact]
    public void CappedFlagWhenPrintedGainDidNotMoveMemory()
    {
        Assert.Equal(FieldworkRows.ExpFlagCapped,
            FlagsOf(Pending(9051, [0, 500, 0], before: Sample(9_000, 3_000, 55), after: Sample(11_000, 3_000, 55))));
        Assert.Equal(0, FlagsOf(Pending(9051, [0, 500, 0], before: Sample(9_000, 3_000, 55), after: Sample(11_000, 3_500, 55))));
    }

    [Fact]
    public void LevelChangedFlagAndNoCappedFlagOnLevelUp()
    {
        Assert.Equal(FieldworkRows.ExpFlagLevelChanged,
            FlagsOf(Pending(9051, [0, 500, 0], before: Sample(9_000, 3_000, 55), after: Sample(11_000, 3_000, 56))));
    }

    [Fact]
    public void ChainMaxAndSyncedFlags()
    {
        Assert.Equal(FieldworkRows.ExpFlagChainMax | FieldworkRows.ExpFlagFateSynced,
            FlagsOf(Pending(9051, [0, 500, 0], Context(synced: true), chain: 30, before: Sample(9_000, 3_000, 55), after: Sample(11_000, 3_500, 55))));
    }

    [Fact]
    public void PartySpreadFlagUsesForayLevelColumnAndOwnLevel()
    {
        var wide = new PlayerContext { Group = [[19, 70, 1, 46, 46, 0], [24, 70, 4, 0, 0, 0]] };
        var narrow = new PlayerContext { Group = [[19, 70, 1, 47, 47, 0]] };
        Assert.Equal(9, ElementalExp.PartySpread(wide, 55));
        Assert.Equal(8, ElementalExp.PartySpread(narrow, 55));
        Assert.Null(ElementalExp.PartySpread(new PlayerContext(), 55));
        Assert.Equal(FieldworkRows.ExpFlagPartySpread,
            FlagsOf(Pending(9051, [0, 500, 0], snapshot: wide, before: Sample(9_000, 3_000, 55), after: Sample(11_000, 3_500, 55))));
        Assert.Equal(0, FlagsOf(Pending(9051, [0, 500, 0], snapshot: narrow, before: Sample(9_000, 3_000, 55), after: Sample(11_000, 3_500, 55))));
    }

    [Fact]
    public void MissingReadFlag()
    {
        Assert.Equal(FieldworkRows.ExpFlagReadMissing, FlagsOf(Pending(9051, [0, 500, 0], before: Sample(9_000, 3_000, 55))));
        var noBefore = ElementalExp.Build(Pending(9051, [0, 500, 0], after: Sample(11_000, 3_500, 55)));
        Assert.Equal(FieldworkRows.ExpFlagReadMissing, noBefore.ExpFlags);
        Assert.Null(noBefore.ExpBefore);
        Assert.Equal(FieldworkRows.ExpFlagReadMissing,
            FlagsOf(Pending(9051, [0, 500, 0], before: Sample(9_000, 3_000, 55), after: Sample(11_000, null, 55))));
    }

    // ---- queue: normal flow ----

    [Fact]
    public void QueueFinishesFromTheSamplesOfItsOwnVisit()
    {
        var q = new ExpQueue();
        Assert.Empty(q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500));
        Assert.Empty(q.Notice(Pending(9051, [0, 200, 0], afterTaken: false)));
        Assert.Empty(q.Sample(Visit, Sample(10_500, 1_200, 55), 10_500));
        Assert.Empty(q.Sample(Visit, Sample(11_500, 1_200, 55), 11_500));
        var done = Assert.Single(q.Tick(Visit, 13_001, 13_001));
        Assert.Equal(1_000u, done.ExpBefore);
        Assert.Equal(1_200u, done.ExpAfter);
        Assert.Equal(0, done.ExpFlags);
        Assert.Equal(0, q.PendingCount);
    }

    // ---- review point 1: visit change ----

    [Fact]
    public void DepartedVisitFlushesWithFlag64AndNeverTakesTheNextVisitsSample()
    {
        var q = new ExpQueue();
        q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500);
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        // A sample of another visit (the next Eureka visit) is never this notice's after read.
        Assert.Empty(q.Sample(OtherVisit, Sample(20_000, 50, 40), 20_000));
        Assert.Equal(1, q.PendingCount);

        var flushed = Assert.Single(q.FlushOtherVisits(OtherVisit));
        Assert.Null(flushed.ExpAfter);
        Assert.Equal(1_000u, flushed.ExpBefore);
        Assert.Equal(FieldworkRows.ExpFlagReadMissing, flushed.ExpFlags!.Value & FieldworkRows.ExpFlagReadMissing);
        Assert.Equal(0, q.PendingCount);
    }

    [Fact]
    public void DepartedVisitKeepsAnAfterReadAlreadyTakenForItsOwnVisit()
    {
        var q = new ExpQueue();
        q.DefeatNotice(Defeat(9_900, 1));
        q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500);
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        // Due, but the pinned defeat is still being looked up, so it waits with its after read.
        Assert.Empty(q.Sample(Visit, Sample(11_100, 1_200, 55), 11_100));
        var flushed = Assert.Single(q.FlushOtherVisits(OtherVisit));
        Assert.Equal(1_200u, flushed.ExpAfter);
        Assert.Equal(0, flushed.ExpFlags!.Value & FieldworkRows.ExpFlagReadMissing);
    }

    [Fact]
    public void FreshNoticeOfTheCurrentVisitIsNotFlushedEarly()
    {
        var q = new ExpQueue();
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        Assert.Empty(q.FlushOtherVisits(Visit));
        Assert.Equal(1, q.PendingCount);
    }

    [Fact]
    public void BeforeSampleComesFromTheSameVisitOnly()
    {
        var q = new ExpQueue();
        q.Sample(OtherVisit, Sample(9_800, 77, 30), 9_800);
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        Assert.Empty(q.Sample(Visit, Sample(11_100, 1_200, 55), 11_100));
        var done = Assert.Single(q.Tick(Visit, 13_001, 13_001));
        Assert.Null(done.ExpBefore);
    }

    // ---- review point 2: pinned defeat ----

    [Fact]
    public void TwoDefeatsOfTheSameCategoryInOneMsStayTwoAndTheLaterIsPinned()
    {
        var q = new ExpQueue();
        q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500);
        var first = q.DefeatNotice(Defeat(9_900, 1));
        var second = q.DefeatNotice(Defeat(9_900, 1));
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        q.DefeatFinished(first, Defeat(9_900, 1) with { GameId = 111 });
        // The first defeat's record fills the first notice only; the pinned (second) one is still being looked up.
        Assert.Empty(q.Sample(Visit, Sample(11_100, 1_200, 55), 11_100));
        q.DefeatFinished(second, Defeat(9_900, 1) with { GameId = 222 });
        var done = Assert.Single(q.Tick(Visit, 13_001, 13_001));
        Assert.Equal(222u, done.GameId);
        Assert.Equal(100u, done.DefeatAgeMs);
    }

    [Fact]
    public void LaterDefeatDoesNotTakeOverThePinAndABurstDoesNotLoseIt()
    {
        var q = new ExpQueue();
        q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500);
        var pinned = q.DefeatNotice(Defeat(9_900, 1));
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        // A burst of later defeats (within the window of the notice time) pushes the pinned entry out of the list.
        for (var i = 0; i < 40; i++)
            q.DefeatNotice(Defeat(9_950, 2));
        q.DefeatFinished(pinned, Defeat(9_900, 1) with { GameId = 333, Form = 2 });
        Assert.Empty(q.Sample(Visit, Sample(11_100, 1_200, 55), 11_100));
        var done = Assert.Single(q.Tick(Visit, 13_001, 13_001));
        Assert.Equal(333u, done.GameId);
        Assert.Equal((byte)1, done.DefeatBy);
        Assert.Equal((byte)2, done.Form);
    }

    [Fact]
    public void UnresolvedPinnedDefeatTimesOutAndLeavesUnfilled()
    {
        var q = new ExpQueue();
        q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500);
        q.DefeatNotice(Defeat(9_900, 1));
        q.Notice(Pending(9052, [0, 200, 0], afterTaken: false));
        Assert.Empty(q.Sample(Visit, Sample(11_100, 1_200, 55), 11_100));
        var due = 9_900 + DropLinker.ResolveMs + ElementalExp.DefeatGraceMs;
        var done = Assert.Single(q.Sample(Visit, Sample(due, 1_200, 55), due));
        Assert.Equal((byte)1, done.DefeatBy);
        Assert.Null(done.GameId);
    }

    // ---- second review, point 1: reverse completion order through the drop linker ----

    [Fact]
    public void SameMsDefeatsFinishingInReverseOrderGiveThePinnedNoticeItsOwnEnemy()
    {
        var q = new ExpQueue();
        var linker = new DropLinker { DefeatDone = q.DefeatFinished };
        var emitted = new List<Observation>();
        q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500);
        var older = Defeat(9_900, 1);
        var newer = Defeat(9_900, 1);
        // Neither enemy is found at the notice; each is told apart by the key only.
        linker.Defeat(older, 11, (_, _, _, _) => null, emitted.Add, q.DefeatNotice(older));
        linker.Defeat(newer, 22, (_, _, _, _) => null, emitted.Add, q.DefeatNotice(newer));
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        // The NEWER defeat (name 22) resolves first, then the older one.
        linker.Tick(10_000, (d, name, _, _) => name == 22 ? d with { GameId = 222 } : null, emitted.Add);
        linker.Tick(10_100, (d, name, _, _) => name == 11 ? d with { GameId = 111 } : null, emitted.Add);
        Assert.Equal([222u, 111u], emitted.Select(o => o.GameId!.Value));
        Assert.Empty(q.Sample(Visit, Sample(11_100, 1_200, 55), 11_100));
        var done = Assert.Single(q.Tick(Visit, 13_001, 13_001));
        Assert.Equal(222u, done.GameId);
    }

    [Fact]
    public void LinkerHandsTheKeyBackWhenTheEnemyIsFoundAtOnceOrGivenUp()
    {
        var done = new List<(long Key, uint? GameId)>();
        var linker = new DropLinker { DefeatDone = (k, o) => done.Add((k, o.GameId)) };
        linker.Defeat(Defeat(1_000, 1), 5, (d, _, _, _) => d with { GameId = 5 }, _ => { }, 7);
        linker.Defeat(Defeat(1_100, 1), 6, (_, _, _, _) => null, _ => { }, 8);
        linker.Defeat(Defeat(1_200, 1), 9, (_, _, _, _) => null, _ => { });
        linker.Tick(1_100 + DropLinker.ResolveMs, (_, _, _, _) => null, _ => { });
        Assert.Equal([(7L, (uint?)5), (8L, null)], done.ToArray());
    }

    // ---- second review, point 2: visit-specific departure cleanup ----

    [Fact]
    public void DepartureFinishesOnlyTheDepartedVisitsDefeatsThenItsExp()
    {
        var q = new ExpQueue();
        var linker = new DropLinker { DefeatDone = q.DefeatFinished };
        var emitted = new List<Observation>();
        q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500);
        var old = Defeat(9_900, 1);
        linker.Defeat(old, 1, (_, _, _, _) => null, emitted.Add, q.DefeatNotice(old));
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        // A defeat in the NEW visit arrives before the first signal tick: the old one is finished by that call.
        var fresh = Defeat(30_000, 1, OtherVisit);
        linker.Defeat(fresh, 2, (_, _, _, _) => null, emitted.Add, q.DefeatNotice(fresh));
        Assert.Single(emitted);
        Assert.Equal(1, linker.PendingCount);

        // The visit-change cleanup: only other visits are finished, so the new visit's defeat keeps retrying.
        linker.FlushOtherVisits(OtherVisit, emitted.Add);
        Assert.Equal(1, linker.PendingCount);
        var exp = Assert.Single(q.FlushOtherVisits(OtherVisit));
        Assert.Equal((byte)1, exp.DefeatBy);
        Assert.Equal(100u, exp.DefeatAgeMs);
        linker.Tick(30_100, (d, _, _, _) => d with { GameId = 9 }, emitted.Add);
        Assert.Equal(9u, emitted.Last().GameId);
    }

    [Fact]
    public void DepartedVisitsUnresolvedDefeatReachesTheExpPinBeforeTheFlush()
    {
        var q = new ExpQueue();
        var linker = new DropLinker { DefeatDone = q.DefeatFinished };
        q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500);
        var old = Defeat(9_900, 1);
        linker.Defeat(old, 1, (_, _, _, _) => null, _ => { }, q.DefeatNotice(old));
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        q.Sample(Visit, Sample(11_100, 1_200, 55), 11_100);
        linker.FlushOtherVisits(OtherVisit, _ => { });
        var exp = Assert.Single(q.FlushOtherVisits(OtherVisit));
        // Given up (finished as it is) before the EXP flush: the link is there, resolved, with no enemy.
        Assert.Equal((byte)1, exp.DefeatBy);
        Assert.Null(exp.GameId);
        Assert.Equal(1_200u, exp.ExpAfter);
        Assert.Equal(0, exp.ExpFlags!.Value & FieldworkRows.ExpFlagReadMissing);
    }

    // ---- review point 5 and the P3 guard: any category ----

    [Fact]
    public void UnresolvedNonPartyKillFollowedByAnExpNoticeLinksToThatKill()
    {
        var q = new ExpQueue();
        q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500);
        q.DefeatNotice(Defeat(8_000, 1));
        var nonParty = q.DefeatNotice(Defeat(9_900, 3));
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        // The after read is ready before the non-party kill's enemy lookup finishes: the record waits for that kill.
        Assert.Empty(q.Sample(Visit, Sample(11_100, 1_200, 55), 11_100));
        q.DefeatFinished(nonParty, Defeat(9_900, 3) with { GameId = 444 });
        var done = Assert.Single(q.Tick(Visit, 13_001, 13_001));
        Assert.Equal((byte)3, done.DefeatBy);
        Assert.Equal(444u, done.GameId);
        Assert.Equal(100u, done.DefeatAgeMs);
    }

    // ---- review point 3: cap ----

    [Fact]
    public void FullPendingListEmitsTheOldestAtOnceWithFlag64()
    {
        var q = new ExpQueue();
        for (var i = 0; i < ExpQueue.MaxPending; i++)
            Assert.Empty(q.Notice(Pending(9051, [0, i, 0], Context(at: 10_000 + i), afterTaken: false)));
        var overflow = Assert.Single(q.Notice(Pending(9051, [0, 999, 0], Context(at: 10_100), afterTaken: false)));
        Assert.Equal(10_000, overflow.ObservedAtMs);
        Assert.Equal([0, 0, 0], overflow.NoticeParams!);
        Assert.Equal(FieldworkRows.ExpFlagReadMissing, overflow.ExpFlags!.Value & FieldworkRows.ExpFlagReadMissing);
        Assert.Equal(ExpQueue.MaxPending, q.PendingCount);
    }

    [Fact]
    public void AnEarlyFlushWithBothReadsHasNoFlag64()
    {
        // Third review: bit 64 only for a read really missing; an early flush that has both reads keeps them.
        var p = Pending(9051, [0, 500, 0], Context(at: 10_000), before: Sample(9_500, 3_000, 55), after: Sample(11_100, 3_500, 55))
            with { Early = true };
        Assert.Equal(0, ElementalExp.Build(p, false).ExpFlags!.Value & FieldworkRows.ExpFlagReadMissing);
    }

    // ---- review point 4: shared sample window ----

    [Fact]
    public void GainThenEqualLossInOneWindowIsSharedNotCapped()
    {
        var q = new ExpQueue();
        q.Sample(Visit, Sample(9_500, 3_000, 55), 9_500);
        q.Notice(Pending(9051, [0, 500, 0], Context(at: 10_000), afterTaken: false));
        q.Notice(Pending(9052, [0, 500, 0], Context(at: 10_300), afterTaken: false));
        Assert.Empty(q.Sample(Visit, Sample(11_100, 3_000, 55), 11_100));
        var second = Assert.Single(q.Sample(Visit, Sample(12_100, 3_000, 55), 12_100));
        var first = Assert.Single(q.Tick(Visit, 13_001, 13_001));
        foreach (var r in new[] { first, second })
        {
            Assert.Equal(FieldworkRows.ExpFlagSharedWindow, r.ExpFlags!.Value & FieldworkRows.ExpFlagSharedWindow);
            Assert.Equal(0, r.ExpFlags.Value & FieldworkRows.ExpFlagCapped);
        }
    }

    [Fact]
    public void OneLevelChangeInASharedWindowFlagsNeither()
    {
        var q = new ExpQueue();
        q.Sample(Visit, Sample(9_500, 99_000, 55), 9_500);
        q.Notice(Pending(9051, [0, 2_000, 0], Context(at: 10_000), afterTaken: false));
        q.Notice(Pending(9053, [56, 55, 0], Context(at: 10_000), afterTaken: false));
        var level = Assert.Single(q.Sample(Visit, Sample(11_100, 1_000, 56), 11_100));
        var gain = Assert.Single(q.Tick(Visit, 13_001, 13_001));
        Observation[] done = [level, gain];
        foreach (var r in done)
        {
            Assert.Equal(0, r.ExpFlags!.Value & FieldworkRows.ExpFlagLevelChanged);
            Assert.Equal(FieldworkRows.ExpFlagSharedWindow, r.ExpFlags.Value & FieldworkRows.ExpFlagSharedWindow);
        }
    }

    [Fact]
    public void NoticesInSeparateWindowsAreNotShared()
    {
        var q = new ExpQueue();
        q.Sample(Visit, Sample(9_500, 3_000, 55), 9_500);
        q.Notice(Pending(9051, [0, 500, 0], Context(at: 10_000), afterTaken: false));
        Assert.Empty(q.Sample(Visit, Sample(11_100, 3_500, 55), 11_100));
        q.Notice(Pending(9051, [0, 500, 0], Context(at: 11_500), afterTaken: false));
        Assert.Empty(q.Sample(Visit, Sample(12_600, 4_000, 56), 12_600));
        var first = Assert.Single(q.Tick(Visit, 13_001, 13_001));
        var second = Assert.Single(q.Tick(Visit, 14_501, 14_501));
        Assert.Equal(0, first.ExpFlags);
        Assert.Equal(FieldworkRows.ExpFlagLevelChanged, second.ExpFlags);
    }
}
