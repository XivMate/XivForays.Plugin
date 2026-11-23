using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class DeathTrackerTests
{
    private static readonly Guid Visit = Guid.Parse("7a0c2f4e-1b8d-4c1e-9f3a-5d6e7f809a1b");
    private const long Start = 1793940000000;
    private static readonly HashSet<uint> RaiseIds = [148];
    private static readonly HashSet<uint> ReraiseIds = [1140];

    private static long Ms(int seconds) => Start + seconds * 1000L;

    private static DeathSample S(int seconds, bool dead, uint? level = 12, uint? exp = 5000, int group = 3,
        params int[] statuses) => new(
        new Observation
        {
            ObservedAtMs = Ms(seconds),
            VisitId = Visit,
            TerritoryId = 827,
            MapId = 515,
            WeatherId = 7,
            PlayerElementalLevel = level
        },
        dead, dead ? 0 : 80, level, exp, group, statuses,
        DeathTracker.RaiseKind(statuses, RaiseIds, ReraiseIds));

    private static List<Observation> Feed(DeathTracker tracker, params DeathSample[] samples)
    {
        var records = new List<Observation>();
        foreach (var sample in samples)
            if (tracker.Observe(sample, sample.Context.ObservedAtMs) is { } record)
                records.Add(record);
        return records;
    }

    [Fact]
    public void RaisedDeathGivesOneRecordWithTimesAndNoLoss()
    {
        var tracker = new DeathTracker();
        var records = Feed(tracker,
            S(0, false, exp: 5000),
            S(2, true, exp: 5000),
            S(4, true, exp: 5000, statuses: [148]),
            S(6, false, exp: 5000),
            S(8, false, exp: 5000));

        var r = Assert.Single(records);
        Assert.Equal(ObservationKind.Death, r.Kind);
        Assert.Equal(Ms(2), r.KoAtMs);
        Assert.Equal(Ms(2), r.ObservedAtMs);
        Assert.Equal(Ms(6), r.ReviveAtMs);
        Assert.Equal((byte)1, r.RaiseSeen);
        Assert.Equal(12u, r.DeathLevelBefore);
        Assert.Equal(5000u, r.DeathExpBefore);
        Assert.Equal(12u, r.DeathLevelAfter);
        Assert.Equal(5000u, r.DeathExpAfter);
        Assert.Equal(0, r.ExpLost);
        Assert.Equal((byte)3, r.GroupSize);
        Assert.Equal(Visit, r.VisitId);
        Assert.Equal(827u, r.TerritoryId);
        Assert.Equal((byte)7, r.WeatherId);
    }

    [Fact]
    public void LossIsReadFromTheSampleAfterTheRevive()
    {
        var tracker = new DeathTracker();
        var records = Feed(tracker,
            S(0, false, exp: 5000),
            S(2, true, exp: 5000),
            S(700, false, exp: 5000),
            S(702, false, exp: 4200));

        var r = Assert.Single(records);
        Assert.Equal(Ms(700), r.ReviveAtMs);
        Assert.Equal(4200u, r.DeathExpAfter);
        Assert.Equal(800, r.ExpLost);
        Assert.Equal((byte)0, r.RaiseSeen);
    }

    [Fact]
    public void BeforeIsTheLastAliveSampleBeforeTheKo()
    {
        var tracker = new DeathTracker();
        var r = Assert.Single(Feed(tracker,
            S(0, false, exp: 1000),
            S(2, false, exp: 6000),
            S(4, true, exp: 6000),
            S(6, false, exp: 5500),
            S(8, false, exp: 5500)));
        Assert.Equal(6000u, r.DeathExpBefore);
        Assert.Equal(500, r.ExpLost);
    }

    [Fact]
    public void LevelDropGivesNullExpLost()
    {
        var tracker = new DeathTracker();
        var r = Assert.Single(Feed(tracker,
            S(0, false, level: 12, exp: 100),
            S(2, true, level: 12, exp: 100),
            S(4, false, level: 11, exp: 9000),
            S(6, false, level: 11, exp: 9000)));
        Assert.Equal(12u, r.DeathLevelBefore);
        Assert.Equal(11u, r.DeathLevelAfter);
        Assert.Null(r.ExpLost);
    }

    [Fact]
    public void ReraiseWinsOverRaise()
    {
        var tracker = new DeathTracker();
        var r = Assert.Single(Feed(tracker,
            S(0, false),
            S(2, true, statuses: [148]),
            S(4, true, statuses: [1140]),
            S(6, true, statuses: [148]),
            S(8, false),
            S(10, false)));
        Assert.Equal((byte)2, r.RaiseSeen);
    }

    [Fact]
    public void RaiseStatusBeforeTheKoDoesNotCount()
    {
        var tracker = new DeathTracker();
        var r = Assert.Single(Feed(tracker,
            S(0, false, statuses: [1140]),
            S(2, true),
            S(4, false),
            S(6, false)));
        Assert.Equal((byte)0, r.RaiseSeen);
    }

    [Fact]
    public void VisitEndWhileDeadGivesRecordWithoutRevive()
    {
        var tracker = new DeathTracker();
        Assert.Empty(Feed(tracker, S(0, false), S(2, true), S(4, true, statuses: [148])));

        var r = tracker.VisitEnded();
        Assert.NotNull(r);
        Assert.Equal(Ms(2), r!.KoAtMs);
        Assert.Null(r.ReviveAtMs);
        Assert.Null(r.DeathLevelAfter);
        Assert.Null(r.DeathExpAfter);
        Assert.Null(r.ExpLost);
        Assert.Equal((byte)1, r.RaiseSeen);
        Assert.Null(tracker.VisitEnded());
    }

    [Fact]
    public void VisitEndRightAfterReviveUsesTheReviveSample()
    {
        var tracker = new DeathTracker();
        Assert.Empty(Feed(tracker, S(0, false, exp: 900), S(2, true), S(4, false, exp: 700)));
        var r = tracker.VisitEnded();
        Assert.Equal(Ms(4), r!.ReviveAtMs);
        Assert.Equal(700u, r.DeathExpAfter);
        Assert.Equal(200, r.ExpLost);
    }

    [Fact]
    public void NoAliveSampleBeforeTheKoGivesNullBefore()
    {
        var tracker = new DeathTracker();
        var r = Assert.Single(Feed(tracker, S(0, true), S(2, false), S(4, false)));
        Assert.Null(r.DeathLevelBefore);
        Assert.Null(r.DeathExpBefore);
        Assert.Null(r.ExpLost);
    }

    [Fact]
    public void MissingAfterExpFallsBackToTheReviveSample()
    {
        var tracker = new DeathTracker();
        var r = Assert.Single(Feed(tracker,
            S(0, false, exp: 900), S(2, true), S(4, false, exp: 850), S(6, false, exp: null)));
        Assert.Equal(850u, r.DeathExpAfter);
        Assert.Equal(50, r.ExpLost);
    }

    [Fact]
    public void DeadAgainBeforeTheAfterSampleFinishesAndStartsANewDeath()
    {
        var tracker = new DeathTracker();
        var records = Feed(tracker,
            S(0, false, exp: 1000),
            S(2, true),
            S(4, false, exp: 900),
            S(6, true, exp: 900),
            S(8, false, exp: 900),
            S(10, false, exp: 900));
        Assert.Equal(2, records.Count);
        Assert.Equal(Ms(4), records[0].ReviveAtMs);
        Assert.Equal(100, records[0].ExpLost);
        Assert.Equal(Ms(6), records[1].KoAtMs);
        Assert.Equal(900u, records[1].DeathExpBefore);
        Assert.Equal(0, records[1].ExpLost);
    }

    [Fact]
    public void AliveSamplesGiveNothingAndOutsideEurekaExpIsNull()
    {
        var tracker = new DeathTracker();
        Assert.Empty(Feed(tracker, S(0, false), S(2, false), S(4, false)));
        var r = Assert.Single(Feed(tracker,
            S(6, false, level: null, exp: null), S(8, true, level: null, exp: null),
            S(10, false, level: null, exp: null), S(12, false, level: null, exp: null)));
        Assert.Null(r.ExpLost);
        Assert.Null(r.DeathLevelBefore);
    }

    [Fact]
    public void ExpLostRules()
    {
        Assert.Equal(300, DeathTracker.ExpLost(10, 1000, 10, 700));
        Assert.Equal(0, DeathTracker.ExpLost(10, 1000, 10, 1000));
        Assert.Equal(0, DeathTracker.ExpLost(10, 1000, 10, 1200));
        Assert.Null(DeathTracker.ExpLost(10, 1000, 9, 700));
        Assert.Null(DeathTracker.ExpLost(10, null, 10, 700));
    }

    [Fact]
    public void RecordCarriesNumbersOnly()
    {
        var tracker = new DeathTracker();
        var r = Assert.Single(Feed(tracker, S(0, false), S(2, true), S(4, false), S(6, false)));
        var json = JsonSerializer.Serialize(r);
        Assert.DoesNotContain("Name", json);
        Assert.DoesNotContain("World", json);
        Assert.DoesNotContain("ContentId", json);
    }
}
