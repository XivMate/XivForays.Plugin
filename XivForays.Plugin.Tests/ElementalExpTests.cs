using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class ElementalExpTests
{
    private static readonly Guid Visit = Guid.NewGuid();

    private static Observation Context(uint territory = 827, long at = 10_000, uint? level = 55, bool? synced = false) => new()
    {
        Kind = ObservationKind.PlayerContext,
        ObservedAtMs = at,
        VisitId = Visit,
        TerritoryId = territory,
        PlayerElementalLevel = level,
        PlayerEffectiveElementalLevel = level,
        PlayerElementalSynced = synced
    };

    private static GainSample Sample(long at, uint? exp, uint? level, uint? needed = 100_000) =>
        new(at, null, null, exp, needed, level, level, false);

    private static PendingExp Pending(uint row, int[] parameters, Observation? context = null, PlayerContext? snapshot = null,
        uint? chain = 5, GainSample? after = null, bool afterTaken = true)
    {
        var c = context ?? Context();
        return new PendingExp(c.ObservedAtMs, c.ObservedAtMs + FieldworkRows.ExpAfterDelayMs, c, snapshot, row, parameters, chain, 400, 1)
        {
            AfterTaken = afterTaken,
            After = after
        };
    }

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

    [Fact]
    public void BuildCarriesNoticeSamplesChainAndSituationWithoutWorld()
    {
        var snapshot = new PlayerContext { CurrentWorldId = 77, GroupSize = 3, Group = [[19, 70, 1, 54, 54, 0], [24, 70, 4, 57, 57, 0]] };
        var pending = Pending(9051, [0, 900, 50], snapshot: snapshot, after: Sample(11_000, 5_900, 55));
        var record = ElementalExp.Build(pending, Sample(9_500, 5_000, 55), null);

        Assert.Equal(ObservationKind.ElementalExp, record.Kind);
        Assert.Equal(10_000, record.ObservedAtMs);
        Assert.Equal(9051u, record.NoticeRow);
        Assert.Equal([0, 900, 50], record.NoticeParams);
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
        var record = ElementalExp.Build(Pending(9061, [], after: Sample(11_000, 10, 55)), Sample(9_000, 10, 55), null);
        Assert.Null(record.NoticeParams);
        Assert.Null(record.ExpAmount);
        Assert.Null(record.ExpLevelFrom);
    }

    [Fact]
    public void DefeatLinksToTheLatestWithinTheWindowOfTheSameVisit()
    {
        var defeats = new ExpDefeats();
        var track = Guid.NewGuid();
        defeats.Upsert(ExpDefeat.Notice(new Observation { VisitId = Visit, ObservedAtMs = 5_000, DefeatBy = 1, Kind = ObservationKind.SelfDefeat }));
        defeats.Upsert(ExpDefeat.Finished(new Observation
        {
            VisitId = Visit, ObservedAtMs = 8_000, DefeatBy = 1, Kind = ObservationKind.SelfDefeat, EnemyTrackId = track, GameId = 7001,
            EnemyElementalLevel = 56, Form = 1
        }));
        defeats.Upsert(ExpDefeat.Notice(new Observation { VisitId = Guid.NewGuid(), ObservedAtMs = 9_000, DefeatBy = 1 }));
        defeats.Upsert(ExpDefeat.Notice(new Observation { VisitId = Visit, ObservedAtMs = 10_500, DefeatBy = 1 }));

        var link = defeats.Find(Visit, 10_000);
        Assert.NotNull(link);
        Assert.Equal(2_000u, link!.Value.AgeMs);

        var record = ElementalExp.Build(Pending(9051, [0, 100, 0], after: Sample(11_000, 100, 55)), Sample(9_000, 0, 55), link);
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
        defeats.Upsert(ExpDefeat.Notice(new Observation { VisitId = Visit, ObservedAtMs = 7_000, DefeatBy = 2 }));
        Assert.NotNull(defeats.Find(Visit, 7_000));
        Assert.NotNull(defeats.Find(Visit, 7_000 + FieldworkRows.ExpDefeatWindowMs));
        Assert.Null(defeats.Find(Visit, 7_001 + FieldworkRows.ExpDefeatWindowMs));
        Assert.Null(defeats.Find(Visit, 6_999));
    }

    [Fact]
    public void FinishedDefeatFillsTheNoticeAndIsNotUndone()
    {
        var defeats = new ExpDefeats();
        var notice = new Observation { VisitId = Visit, ObservedAtMs = 9_000, DefeatBy = 1 };
        defeats.Upsert(ExpDefeat.Notice(notice));
        Assert.False(defeats.Find(Visit, 9_500)!.Value.Defeat.Resolved);
        defeats.Upsert(ExpDefeat.Finished(notice with { GameId = 42 }));
        defeats.Upsert(ExpDefeat.Notice(notice));
        var found = defeats.Find(Visit, 9_500)!.Value.Defeat;
        Assert.True(found.Resolved);
        Assert.Equal(42u, found.GameId);
    }

    [Fact]
    public void ReadyWaitsForTheAfterReadAndAnUnresolvedDefeat()
    {
        var defeat = (new ExpDefeat(Visit, 9_800, 1, false), 200u);
        Assert.False(ElementalExp.Ready(Pending(9051, [0, 1, 0], afterTaken: false), null, 20_000));
        Assert.True(ElementalExp.Ready(Pending(9051, [0, 1, 0]), null, 11_000));
        Assert.False(ElementalExp.Ready(Pending(9051, [0, 1, 0]), defeat, 11_000));
        Assert.True(ElementalExp.Ready(Pending(9051, [0, 1, 0]), defeat, 9_800 + DropLinker.ResolveMs + ElementalExp.DefeatGraceMs));
        Assert.True(ElementalExp.Ready(Pending(9051, [0, 1, 0]), (defeat.Item1 with { Resolved = true }, 200u), 11_000));
    }

    [Fact]
    public void ZoneTopFlag()
    {
        var flags = ElementalExp.Build(Pending(9051, [0, 10, 0], Context(732, level: 20), after: Sample(11_000, 0, 20)),
            Sample(9_000, 0, 20), null).ExpFlags!.Value;
        Assert.Equal(FieldworkRows.ExpFlagZoneTop, flags & FieldworkRows.ExpFlagZoneTop);
        var below = ElementalExp.Build(Pending(9051, [0, 10, 0], Context(732, level: 19), after: Sample(11_000, 10, 19)),
            Sample(9_000, 0, 19), null).ExpFlags!.Value;
        Assert.Equal(0, below & FieldworkRows.ExpFlagZoneTop);
    }

    [Fact]
    public void CappedFlagWhenPrintedGainDidNotMoveMemory()
    {
        var flags = ElementalExp.Build(Pending(9051, [0, 500, 0], after: Sample(11_000, 3_000, 55)), Sample(9_000, 3_000, 55), null).ExpFlags!.Value;
        Assert.Equal(FieldworkRows.ExpFlagCapped, flags);
        var moved = ElementalExp.Build(Pending(9051, [0, 500, 0], after: Sample(11_000, 3_500, 55)), Sample(9_000, 3_000, 55), null).ExpFlags!.Value;
        Assert.Equal(0, moved);
    }

    [Fact]
    public void LevelChangedFlagAndNoCappedFlagOnLevelUp()
    {
        var flags = ElementalExp.Build(Pending(9051, [0, 500, 0], after: Sample(11_000, 3_000, 56)), Sample(9_000, 3_000, 55), null).ExpFlags!.Value;
        Assert.Equal(FieldworkRows.ExpFlagLevelChanged, flags);
    }

    [Fact]
    public void ChainMaxAndSyncedFlags()
    {
        var flags = ElementalExp.Build(Pending(9051, [0, 500, 0], Context(synced: true), chain: 30, after: Sample(11_000, 3_500, 55)),
            Sample(9_000, 3_000, 55), null).ExpFlags!.Value;
        Assert.Equal(FieldworkRows.ExpFlagChainMax | FieldworkRows.ExpFlagFateSynced, flags);
    }

    [Fact]
    public void PartySpreadFlagUsesForayLevelColumnAndOwnLevel()
    {
        var wide = new PlayerContext { Group = [[19, 70, 1, 46, 46, 0], [24, 70, 4, 0, 0, 0]] };
        var narrow = new PlayerContext { Group = [[19, 70, 1, 47, 47, 0]] };
        Assert.Equal(9, ElementalExp.PartySpread(wide, 55));
        Assert.Equal(8, ElementalExp.PartySpread(narrow, 55));
        Assert.Null(ElementalExp.PartySpread(new PlayerContext(), 55));
        var flags = ElementalExp.Build(Pending(9051, [0, 500, 0], snapshot: wide, after: Sample(11_000, 3_500, 55)), Sample(9_000, 3_000, 55), null)
            .ExpFlags!.Value;
        Assert.Equal(FieldworkRows.ExpFlagPartySpread, flags);
        var ok = ElementalExp.Build(Pending(9051, [0, 500, 0], snapshot: narrow, after: Sample(11_000, 3_500, 55)), Sample(9_000, 3_000, 55), null)
            .ExpFlags!.Value;
        Assert.Equal(0, ok);
    }

    [Fact]
    public void MissingReadFlag()
    {
        var noAfter = ElementalExp.Build(Pending(9051, [0, 500, 0]), Sample(9_000, 3_000, 55), null).ExpFlags!.Value;
        Assert.Equal(FieldworkRows.ExpFlagReadMissing, noAfter);
        var noBefore = ElementalExp.Build(Pending(9051, [0, 500, 0], after: Sample(11_000, 3_500, 55)), null, null);
        Assert.Equal(FieldworkRows.ExpFlagReadMissing, noBefore.ExpFlags);
        Assert.Null(noBefore.ExpBefore);
        var noExp = ElementalExp.Build(Pending(9051, [0, 500, 0], after: Sample(11_000, null, 55)), Sample(9_000, 3_000, 55), null).ExpFlags!.Value;
        Assert.Equal(FieldworkRows.ExpFlagReadMissing, noExp);
    }
}
