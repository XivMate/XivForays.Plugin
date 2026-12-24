using System.Text.Json;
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

    // While the screen loads the end of a FATE is not seen, so its EXP must not go to the kill before it.
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void AnExpGainWhileTheScreenLoadsIsNeverPutDownToAKill(bool blind, int source)
    {
        var q = new ExpQueue();
        q.DefeatFinished(q.DefeatNotice(Defeat(10_000, 1)), Defeat(10_000, 1));
        q.Notice(Pending(9051, [0, 500, 0], Context(at: 10_050), afterTaken: false) with { Blind = blind });
        var sent = q.Sample(Visit, Sample(60_000, 1_000, 30), 60_000);
        Assert.Equal((ExpSource)source, Assert.Single(sent).ExpSource);
    }

    [Fact]
    public void RecordedBurstPairsNineChainNoticesAndTenKillGainsIndependently()
    {
        // Relative wall milliseconds from the original notice callbacks. Equal times follow callback order.
        (int Defeat, int Chain, int Exp)[] burst =
        [
            (0, -1, 0), (336, 336, 336), (851, 851, 851), (1540, 1540, 1540), (1660, 1660, 1660),
            (1807, 1807, 1807), (2130, 2130, 2131), (2328, 2328, 2328), (2458, 2458, 2458), (2590, 2590, 2590),
            (3003, -1, -1), (3669, -1, -1), (4061, -1, -1)
        ];
        const long start = 10_000;
        var q = new ExpQueue();
        var linker = new DropLinker { DefeatDone = q.DefeatFinished };
        var sent = new List<Observation>();
        var tracks = Enumerable.Range(1, burst.Length).Select(i => new Guid(i, 0, 0, new byte[8])).ToArray();
        void Exp(uint row, int at, int[] parameters) =>
            sent.AddRange(q.Notice(Pending(row, parameters, Context(at: start + at), afterTaken: false)));

        for (var i = 0; i < burst.Length; i++)
        {
            var (defeatAt, chainAt, expAt) = burst[i];
            var defeat = Defeat(start + defeatAt, 1) with { NoticeOrdinal = i + 1 };
            var track = tracks[i];
            linker.Defeat(defeat, null, (record, _, _, _) => record with { EnemyTrackId = track },
                sent.Add, q.DefeatNotice(defeat));
            if (chainAt >= 0)
                linker.Chain(Context(at: start + chainAt) with { Kind = ObservationKind.Chain, ChainNumber = (uint)i }, sent.Add);
            if (expAt >= 0)
                Exp(FieldworkRows.ExpGainRow, expAt, [0, 1_000 + i, 0]);
            if (i == 9)
            {
                q.NoteChallenge(Visit, start + 2590);
                Exp(FieldworkRows.ExpGainRow, 2590, [0, 10_000, 0]);
                Exp(FieldworkRows.LevelUpRow, 2590, [60, 59, 0]);
            }
        }

        sent.AddRange(q.Sample(Visit, Sample(start + 6000, 1_200, 60), start + 6000));
        var chains = sent.Where(o => o.Kind == ObservationKind.Chain).ToArray();
        Assert.Equal(9, chains.Length);
        for (var i = 0; i < chains.Length; i++)
        {
            Assert.Equal((uint)(i + 1), chains[i].ChainNumber);
            Assert.Equal(i + 2, chains[i].ExpLinkProposedOrdinal);
            Assert.Equal((byte)ExpLinkMethod.Open, chains[i].ExpLinkMethod);
            Assert.Null(chains[i].DefeatTrackId);
        }

        var exp = sent.Where(o => o.Kind == ObservationKind.ElementalExp).ToArray();
        Assert.Equal(12, exp.Length);
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(1_000 + i, exp[i].ExpAmount);
            Assert.Equal(i + 1, exp[i].ExpLinkProposedOrdinal);
            Assert.Equal(tracks[i], exp[i].ExpKillCandidateTrackId);
            Assert.Null(exp[i].DefeatTrackId);
            Assert.Equal((byte)ExpLinkMethod.Open, exp[i].ExpLinkMethod);
        }
        Assert.Equal(10_000, exp[10].ExpAmount);
        Assert.Equal(ExpSource.Ambiguous, exp[10].ExpSource);
        Assert.Equal((byte)ExpLinkMethod.Open, exp[10].ExpLinkMethod);
        Assert.Null(exp[10].ExpLinkProposedOrdinal);
        Assert.Equal(60, exp[11].ExpLevelTo);
        Assert.Null(exp[10].DefeatTrackId);
        Assert.Null(exp[11].DefeatTrackId);
        Assert.Null(exp[11].ExpLinkMethod);
    }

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
    public void ExpSkipsExpiredFutureAndOtherVisitDefeats()
    {
        var q = new ExpQueue();
        var track = Guid.NewGuid();
        q.DefeatNotice(Defeat(5_000, 1));
        var credited = Defeat(9_000, 1) with { EnemyTrackId = track, GameId = 7001, EnemyElementalLevel = 56, Form = 1 };
        q.DefeatFinished(q.DefeatNotice(credited), credited);
        q.DefeatNotice(Defeat(9_000, 1, OtherVisit));
        q.DefeatNotice(Defeat(10_500, 1));

        q.Notice(Pending(9051, [0, 100, 0], afterTaken: false));
        var record = Assert.Single(q.Sample(Visit, Sample(13_001, 100, 55), 13_001));
        Assert.Equal(track, record.ExpKillCandidateTrackId);
        Assert.Equal(1_000u, record.ExpKillCandidateAgeMs);
        Assert.Equal((byte)1, record.ExpKillCandidateBy);
        Assert.Null(record.DefeatTrackId);
        Assert.Null(record.GameId);
        Assert.Null(record.EnemyElementalLevel);
        Assert.Null(record.Form);
        Assert.Equal((byte)ExpLinkMethod.Open, record.ExpLinkMethod);
        Assert.Equal(1, record.ExpLinkCandidates);
        Assert.False(record.HasCleanDefeatLink);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(FieldworkRows.ExpDefeatWindowMs, true)]
    [InlineData(FieldworkRows.ExpDefeatWindowMs + 1, false)]
    public void DefeatWindowBoundaryIsInclusive(long age, bool linked)
    {
        var defeats = new DefeatPairing<Observation>();
        var defeat = Defeat(7_000, 2);
        defeats.Add(defeat, defeat);
        Assert.Equal(linked, defeats.At(Visit, 7_000 + age).PairLatest().HasValue);
    }

    [Fact]
    public void ReadyWaitsForTheAfterReadAndAnUnresolvedPinnedDefeat()
    {
        var defeat = new ExpDefeat(Defeat(9_800, 1));
        var pin = new DefeatLink<ExpDefeat>(defeat, 200u, ExpLinkMethod.SoleCandidate, 1);
        Assert.False(ElementalExp.Ready(Pending(9051, [0, 1, 0], afterTaken: false), 20_000));
        Assert.True(ElementalExp.Ready(Pending(9051, [0, 1, 0]), 11_000));
        Assert.False(ElementalExp.Ready(Pending(9051, [0, 1, 0]) with { Defeat = pin }, 11_000));
        Assert.True(ElementalExp.Ready(Pending(9051, [0, 1, 0]) with { Defeat = pin }, 9_800 + DropLinker.ResolveMs + ElementalExp.DefeatGraceMs));
        defeat.Finish(Defeat(9_800, 1));
        Assert.True(ElementalExp.Ready(Pending(9051, [0, 1, 0]) with { Defeat = pin }, 11_000));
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
    public void SameMillisecondDefeatsProposeTheNewestAndKeepSkippedEvidenceOpen()
    {
        var q = new ExpQueue();
        q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500);
        var first = q.DefeatNotice(Defeat(9_900, 1) with { NoticeOrdinal = 1 });
        var second = q.DefeatNotice(Defeat(9_900, 1) with { NoticeOrdinal = 2 });
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        q.Notice(Pending(9051, [0, 201, 0], afterTaken: false));
        q.DefeatFinished(first, Defeat(9_900, 1) with { GameId = 111 });
        Assert.Empty(q.Sample(Visit, Sample(11_100, 1_200, 55), 11_100));
        q.DefeatFinished(second, Defeat(9_900, 1) with { GameId = 222 });
        var done = q.Tick(Visit, 13_001, 13_001);
        Assert.All(done, o => Assert.Null(o.GameId));
        Assert.Equal(new byte?[] { 5, 5 }, done.Select(o => o.ExpLinkMethod));
        Assert.Equal(new int?[] { 2, 2 }, done.Select(o => o.ExpLinkCandidates));
        Assert.Equal(new long?[] { 2, null }, done.Select(o => o.ExpLinkProposedOrdinal));
        Assert.Equal([2L, 1L], Assert.IsType<long[]>(done[0].ExpLinkCandidateOrdinals));
        Assert.All(done, o => Assert.Null(o.DefeatAgeMs));
    }

    [Fact]
    public void LaterDefeatDoesNotTakeOverThePinAndABurstDoesNotLoseIt()
    {
        var q = new ExpQueue();
        q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500);
        var pinned = q.DefeatNotice(Defeat(9_900, 1) with { NoticeOrdinal = 1 });
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        // A burst of later defeats (within the window of the notice time) pushes the pinned entry out of the list.
        for (var i = 0; i < 40; i++)
            q.DefeatNotice(Defeat(9_950, 2));
        q.DefeatFinished(pinned, Defeat(9_900, 1) with { GameId = 333, Form = 2 });
        Assert.Empty(q.Sample(Visit, Sample(11_100, 1_200, 55), 11_100));
        var done = Assert.Single(q.Tick(Visit, 13_001, 13_001));
        Assert.Equal(1, done.ExpLinkProposedOrdinal);
        Assert.Equal(100u, done.ExpKillCandidateAgeMs);
        Assert.Equal((byte)1, done.ExpKillCandidateBy);
        Assert.Null(done.GameId);
    }

    [Fact]
    public void UnresolvedPinnedDefeatTimesOutAndLeavesUnfilled()
    {
        var q = new ExpQueue();
        q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500);
        q.DefeatNotice(Defeat(9_900, 1));
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        Assert.Empty(q.Sample(Visit, Sample(11_100, 1_200, 55), 11_100));
        var done = Assert.Single(q.Tick(Visit, 13_001, 13_001));
        Assert.Equal((byte)1, done.ExpKillCandidateBy);
        Assert.Null(done.DefeatBy);
        Assert.Null(done.GameId);
        Assert.False(done.HasCleanDefeatLink);
    }

    // ---- second review, point 1: reverse completion order through the drop linker ----

    [Fact]
    public void SameMsDefeatsFinishingInReverseOrderGiveThePinnedNoticeItsOwnEnemy()
    {
        var q = new ExpQueue();
        var linker = new DropLinker { DefeatDone = q.DefeatFinished };
        var emitted = new List<Observation>();
        q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500);
        var older = Defeat(9_900, 1) with { NoticeOrdinal = 1 };
        var newer = Defeat(9_900, 1) with { NoticeOrdinal = 2 };
        // Neither enemy is found at the notice; each is told apart by the key only.
        linker.Defeat(older, 11, (_, _, _, _) => null, emitted.Add, q.DefeatNotice(older));
        linker.Defeat(newer, 22, (_, _, _, _) => null, emitted.Add, q.DefeatNotice(newer));
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        // The NEWER defeat (name 22) resolves first, then the older one.
        var track = new Guid(22, 0, 0, new byte[8]);
        linker.Tick(10_000, (d, name, _, _) => name == 22 ? d with { GameId = 222, EnemyTrackId = track } : null, emitted.Add);
        linker.Tick(10_100, (d, name, _, _) => name == 11 ? d with { GameId = 111 } : null, emitted.Add);
        Assert.Equal([222u, 111u], emitted.Select(o => o.GameId!.Value));
        Assert.Empty(q.Sample(Visit, Sample(11_100, 1_200, 55), 11_100));
        var done = Assert.Single(q.Tick(Visit, 13_001, 13_001));
        Assert.Equal(track, done.ExpKillCandidateTrackId);
        Assert.Equal(2, done.ExpLinkProposedOrdinal);
        Assert.Null(done.GameId);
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
        Assert.Null(exp.DefeatBy);
        Assert.Null(exp.DefeatAgeMs);
        Assert.Equal((byte)ExpLinkMethod.Open, exp.ExpLinkMethod);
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
        // The visit ended before classification. Keep the candidate and the existing sample.
        Assert.Equal((byte)1, exp.ExpKillCandidateBy);
        Assert.Null(exp.DefeatBy);
        Assert.Equal((byte)ExpLinkMethod.Open, exp.ExpLinkMethod);
        Assert.Null(exp.GameId);
        Assert.Equal(1_200u, exp.ExpAfter);
        Assert.Equal(0, exp.ExpFlags!.Value & FieldworkRows.ExpFlagReadMissing);
    }

    // ---- review point 5 and the P3 guard: any category ----

    [Fact]
    public void UnresolvedNonPartyKillsStayOpenWithTheLatestProposal()
    {
        var q = new ExpQueue();
        q.Sample(Visit, Sample(9_500, 1_000, 55), 9_500);
        q.DefeatNotice(Defeat(6_999, 1));
        var other = Defeat(9_800, 3) with { NoticeOrdinal = 1 };
        q.DefeatFinished(q.DefeatNotice(other), other);
        var nonParty = q.DefeatNotice(Defeat(9_900, 3) with { NoticeOrdinal = 2 });
        q.Notice(Pending(9051, [0, 200, 0], afterTaken: false));
        // The after read is ready before the non-party kill's enemy lookup finishes: the record waits for that kill.
        Assert.Empty(q.Sample(Visit, Sample(11_100, 1_200, 55), 11_100));
        q.DefeatFinished(nonParty, Defeat(9_900, 3) with { GameId = 444 });
        var done = Assert.Single(q.Tick(Visit, 13_001, 13_001));
        Assert.Equal((byte)3, done.ExpKillCandidateBy);
        Assert.Null(done.GameId);
        Assert.Equal(100u, done.ExpKillCandidateAgeMs);
        Assert.Equal((byte)ExpLinkMethod.Open, done.ExpLinkMethod);
        Assert.Equal(2, done.ExpLinkProposedOrdinal);
        Assert.Equal(2, done.ExpLinkCandidates);
        Assert.False(done.HasCleanDefeatLink);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    public void TenOverlappingKillsDoNotTurnAmbiguousCreditIntoChecklistTicks(int gainCount)
    {
        var q = new ExpQueue();
        var linker = new DropLinker { DefeatDone = q.DefeatFinished };
        var emitted = new List<Observation>();
        var tracker = new ChecklistTracker();
        var defeats = Enumerable.Range(0, 10).Select(i => Defeat(10_000 + 100 * i, 1) with
        {
            EnemyTrackId = new Guid(i + 1, 0, 0, new byte[8]),
            EnemyElementalLevel = (byte)(58 + i % 3),
            NoticeOrdinal = i + 1
        }).ToArray();
        foreach (var defeat in defeats)
        {
            linker.Defeat(defeat, null, (record, _, _, _) => record, emitted.Add, q.DefeatNotice(defeat));
            Assert.Null(tracker.Note(defeat));
        }

        int[] offsets = [0, 30, 60, 200, 250, 1_000, 1_030, 1_060, 1_100, 1_130, 1_160];
        int[] bonuses = [0, 10, 13, 16, 19, 25, 28, 31, 34, 50, 0];
        for (var i = 0; i < gainCount; i++)
        {
            var context = Context(at: 10_950 + offsets[i], level: 59);
            if (i is >= 1 and <= 9)
                linker.Chain(context with { Kind = ObservationKind.Chain, ChainEvent = 1, ChainNumber = (uint)i }, emitted.Add);
            q.Notice(Pending(9051, [0, 100 + i, bonuses[i]], context, chain: (uint)Math.Min(i, 9), afterTaken: false));
        }

        var gains = q.Sample(Visit, Sample(16_000, 1_000, 59), 16_000);
        Assert.Equal(gainCount, gains.Count);
        Assert.Equal(10, gains[0].ExpLinkProposedOrdinal);
        Assert.Equal(10, gains[0].ExpLinkCandidates);
        Assert.Equal(10, gains[1].ExpLinkCandidates);
        Assert.Equal(Enumerable.Range(0, 10).Select(i => (uint?)Math.Min(i, 9)), gains.Take(10).Select(g => g.ChainNumber));
        for (var i = 0; i < 10; i++)
        {
            Assert.False(gains[i].HasCleanDefeatLink);
            Assert.Null(gains[i].DefeatTrackId);
            Assert.Null(tracker.Note(gains[i]));
        }
        if (gainCount == 11)
        {
            Assert.Null(gains[10].DefeatTrackId);
            Assert.False(gains[10].HasCleanDefeatLink);
            Assert.Equal(ExpSource.Unknown, gains[10].ExpSource);
            Assert.Null(tracker.Note(gains[10]));
        }

        var chains = emitted.Where(o => o.Kind == ObservationKind.Chain).ToArray();
        Assert.Equal(Enumerable.Range(1, 9).Select(i => (uint?)i), chains.Select(c => c.ChainNumber));
        Assert.Equal(10, chains[0].ExpLinkProposedOrdinal);
        Assert.All(chains, c => Assert.False(c.HasCleanDefeatLink));
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(new[] { gains[0], chains[0] }, ObservationJson.Options));
        Assert.Equal(5, wire.RootElement[0].GetProperty("expLinkMethod").GetByte());
        Assert.Equal(5, wire.RootElement[1].GetProperty("expLinkMethod").GetByte());
        Assert.All(wire.RootElement.EnumerateArray(), record =>
        {
            Assert.Equal(10, record.GetProperty("expLinkCandidates").GetInt32());
            Assert.False(record.TryGetProperty("hasCleanDefeatLink", out _));
        });
    }

    [Fact]
    public void CompetingOwnPartyAndOtherPlayerDefeatsStayOpen()
    {
        var q = new ExpQueue();
        byte[] categories = [1, 2, 3, 1];
        for (var i = 0; i < 4; i++)
        {
            var defeat = Defeat(9_800 + 10 * i, categories[i]) with { GameId = (uint)(21 + i), NoticeOrdinal = i + 1 };
            q.DefeatFinished(q.DefeatNotice(defeat), defeat);
        }
        for (var i = 0; i < 4; i++)
            q.Notice(Pending(9051, [0, 200 + i, 0], afterTaken: false));

        var gains = q.Sample(Visit, Sample(13_001, 1_200, 55), 13_001);
        Assert.All(gains, g => Assert.Equal((byte)ExpLinkMethod.Open, g.ExpLinkMethod));
        Assert.Equal(new long?[] { 4, null, null, null }, gains.Select(g => g.ExpLinkProposedOrdinal));
        Assert.Equal(new int?[] { 4, 4, 4, 4 }, gains.Select(g => g.ExpLinkCandidates));
    }

    [Fact]
    public void NonGainNoticesLeaveSoleCandidatesAndMissingDefeatsStayUnlinked()
    {
        var q = new ExpQueue();
        for (var i = 0; i < 2; i++)
        {
            var defeat = Defeat(10_000 + 100 * i, 2) with { NoticeOrdinal = i + 1 };
            q.DefeatFinished(q.DefeatNotice(defeat), defeat);
            var context = Context(at: defeat.ObservedAtMs);
            q.Notice(Pending(9052, [0, 100, 0], context, afterTaken: false));
            q.Notice(Pending(9051, [0, 0, 0], context, afterTaken: false));
            q.Notice(Pending(9051, [0, 200, 0], context, afterTaken: false));
        }
        for (var i = 0; i < 3; i++)
            q.Notice(Pending(9051, [0, 200, 0], Context(at: 10_200 + i), afterTaken: false));

        var gains = q.Sample(Visit, Sample(14_000, 1_200, 55), 14_000);
        Assert.Equal(9, gains.Count);
        Assert.All(gains, g => Assert.False(g.HasCleanDefeatLink));
        Assert.Equal(new long?[] { 1, 2, null, null, null },
            gains.Where(g => g.ExpAmount == 200).Select(g => g.ExpLinkProposedOrdinal));
        Assert.All(gains.Where(g => g.ExpAmount != 200), g =>
        {
            Assert.Null(g.DefeatAgeMs);
            Assert.Null(g.ExpLinkMethod);
            Assert.Null(g.ExpLinkCandidates);
        });
    }

    [Fact]
    public void DefeatQueueOverflowLeavesAffectedWindowsUnlinkedUntilTheLostDefeatExpires()
    {
        var defeats = new DefeatPairing<Observation>();
        for (var i = 0; i < 33; i++)
        {
            var defeat = Defeat(10_000 + i, 1);
            defeats.Add(defeat, defeat);
        }

        var incomplete = Assert.IsType<DefeatLink<Observation>>(defeats.At(Visit, 13_000).PairLatest());
        Assert.Equal(ExpLinkMethod.Open, incomplete.Method);
        Assert.False(incomplete.HasProposal);
        var pair = Assert.IsType<DefeatLink<Observation>>(defeats.At(Visit, 13_001).PairLatest());
        Assert.Null(pair.Defeat);
        Assert.True(pair.HasProposal);
        Assert.Equal(32, pair.Candidates);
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
