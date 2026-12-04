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

    private static readonly Guid NextVisit = Guid.Parse("0b1c2d3e-4f50-4617-8293-a4b5c6d7e8f9");

    private static DeathSample S(int seconds, bool dead, uint? level = 12, uint? exp = 5000, int group = 3,
        int[]? statuses = null, Guid? visit = null, uint territory = 827) =>
        SampleOf(seconds, dead, level, exp, group, statuses ?? [], visit ?? Visit, territory);

    private static DeathSample SampleOf(int seconds, bool dead, uint? level, uint? exp, int group, int[] statuses,
        Guid visit, uint territory) => new(
        new Observation
        {
            ObservedAtMs = Ms(seconds),
            VisitId = visit,
            TerritoryId = territory,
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
    public void KoWithoutAnAliveReadInTheVisitIsNotCounted()
    {
        var tracker = new DeathTracker();
        Assert.Empty(Feed(tracker, S(0, true), S(2, false), S(4, false)));
    }

    // Review fix 1: leaving for a zone that is not recorded closes the open death with the old visit's context.
    [Fact]
    public void CloseOnVisitChangeFinishesAPendingKoWithTheOldContext()
    {
        var tracker = new DeathTracker();
        Assert.Empty(Feed(tracker, S(0, false), S(2, true, statuses: [148])));
        Assert.Null(tracker.Close(Visit, _ => true));

        var r = tracker.Close(NextVisit, _ => true);
        Assert.NotNull(r);
        Assert.Equal(Visit, r!.VisitId);
        Assert.Equal(827u, r.TerritoryId);
        Assert.Equal(Ms(2), r.KoAtMs);
        Assert.Null(r.ReviveAtMs);
        Assert.Equal((byte)1, r.RaiseSeen);
        Assert.Null(tracker.Holding);
        Assert.Null(tracker.Close(NextVisit, _ => true));
    }

    [Fact]
    public void CloseOnVisitChangeFinishesAPendingAfterRead()
    {
        var tracker = new DeathTracker();
        Assert.Empty(Feed(tracker, S(0, false, exp: 900), S(2, true), S(4, false, exp: 600)));
        var r = tracker.Close(NextVisit, _ => true);
        Assert.Equal(Ms(4), r!.ReviveAtMs);
        Assert.Equal(600u, r.DeathExpAfter);
        Assert.Equal(300, r.ExpLost);
    }

    [Fact]
    public void CloseWithoutAnOpenDeathGivesNothingAndForgetsTheOldVisit()
    {
        var tracker = new DeathTracker();
        Feed(tracker, S(0, false));
        Assert.Null(tracker.Close(NextVisit, _ => true));
        Assert.Null(tracker.Holding);
    }

    // Review fix 2: unticking the area clears the tracker; no record, and nothing joins across the gap.
    [Fact]
    public void UntickedAreaClearsTheTrackerWithoutARecord()
    {
        var tracker = new DeathTracker();
        Assert.Empty(Feed(tracker, S(0, false, exp: 5000), S(2, true)));
        Assert.Null(tracker.Close(Visit, territory => territory != 827));
        Assert.Null(tracker.Holding);
        Assert.Null(tracker.VisitEnded());

        // Ticked again in the same visit: the next dead read is not a KO (no alive read since), and the next death
        // has its own before values.
        Assert.Empty(Feed(tracker, S(10, true), S(12, false, exp: 3000), S(14, true), S(16, false, exp: 2900)));
        var r = Assert.Single(Feed(tracker, S(18, false, exp: 2900)));
        Assert.Equal(Ms(14), r.KoAtMs);
        Assert.Equal(3000u, r.DeathExpBefore);
        Assert.Equal(100, r.ExpLost);
    }

    [Fact]
    public void TickedAreaKeepsTheTracker()
    {
        var tracker = new DeathTracker();
        Feed(tracker, S(0, false), S(2, true));
        Assert.Null(tracker.Close(Visit, _ => true));
        Assert.True(tracker.Dying);
    }

    // Review fix 3: a KO still on when a new visit starts gives no second record.
    [Fact]
    public void KoStillOnInTheNextVisitGivesNoSecondRecord()
    {
        var tracker = new DeathTracker();
        Feed(tracker, S(0, false), S(2, true));
        Assert.NotNull(tracker.Close(NextVisit, _ => true));
        Assert.Empty(Feed(tracker, S(4, true, visit: NextVisit), S(6, true, visit: NextVisit),
            S(8, false, visit: NextVisit), S(10, false, visit: NextVisit)));
        Assert.Null(tracker.VisitEnded());
    }

    [Fact]
    public void AliveReadOfAnotherVisitDoesNotArm()
    {
        var tracker = new DeathTracker();
        Assert.Empty(Feed(tracker, S(0, false), S(2, true, visit: NextVisit), S(4, false, visit: NextVisit),
            S(6, false, visit: NextVisit)));
    }

    // Review fix 4: level and EXP from different reads never make a false loss.
    [Fact]
    public void MixedReadsGiveNoExpLost()
    {
        var tracker = new DeathTracker();
        var r = Assert.Single(Feed(tracker,
            S(0, false, level: 12, exp: 5000),
            S(2, true),
            S(4, false, level: 12, exp: null),
            S(6, false, level: null, exp: 4000)));
        Assert.Null(r.ExpLost);
        Assert.Equal(12u, r.DeathLevelAfter);
        Assert.Null(r.DeathExpAfter);
    }

    // Second review: both reads after the revive incomplete: the revive read is used (as documented), never the later one.
    [Fact]
    public void BothAfterReadsIncompleteUseTheReviveRead()
    {
        var tracker = new DeathTracker();
        var r = Assert.Single(Feed(tracker,
            S(0, false, level: 12, exp: 5000),
            S(2, true),
            S(4, false, level: null, exp: 4800),
            S(6, false, level: 12, exp: null)));
        Assert.Null(r.DeathLevelAfter);
        Assert.Equal(4800u, r.DeathExpAfter);
        Assert.Null(r.ExpLost);
    }

    [Fact]
    public void IncompleteAfterReadUsesTheWholeReviveRead()
    {
        var tracker = new DeathTracker();
        var r = Assert.Single(Feed(tracker,
            S(0, false, level: 12, exp: 5000),
            S(2, true),
            S(4, false, level: 12, exp: 4500),
            S(6, false, level: null, exp: 4000)));
        Assert.Equal(12u, r.DeathLevelAfter);
        Assert.Equal(4500u, r.DeathExpAfter);
        Assert.Equal(500, r.ExpLost);
    }

    [Fact]
    public void IncompleteBeforeReadGivesNoExpLost()
    {
        var tracker = new DeathTracker();
        var r = Assert.Single(Feed(tracker,
            S(0, false, level: 12, exp: 5000),
            S(2, false, level: 12, exp: null),
            S(4, true),
            S(6, false, exp: 4000),
            S(8, false, exp: 4000)));
        Assert.Null(r.DeathExpBefore);
        Assert.Null(r.ExpLost);
    }

    // Review fix 5: Lost Reraise (Bozja), and a raise status first visible on the revive read.
    [Fact]
    public void LostReraiseIsAReraiseNameAndAllowListed()
    {
        Assert.Contains("Lost Reraise", FieldworkRows.ReraiseStatusNames);
        foreach (var name in FieldworkRows.RaiseStatusNames.Concat(FieldworkRows.ReraiseStatusNames))
            Assert.True(ContextRules.IsAllowedStatusName(name));
    }

    [Fact]
    public void SpiritOfTheRememberedIsAllowListedAndReportsReraiseWithZeroExpLoss()
    {
        const string name = "Spirit of the Remembered";
        const int remembered = 73;
        Assert.Contains(name, FieldworkRows.ReraiseStatusNames);
        Assert.True(ContextRules.IsAllowedStatusName(name));

        var ko = S(2, true, statuses: [remembered]) with
        {
            Raise = DeathTracker.RaiseKind([remembered], RaiseIds, new HashSet<uint> { remembered })
        };
        var death = Assert.Single(Feed(new DeathTracker(), S(0, false), ko, S(4, false), S(6, false)));
        Assert.Equal((byte)2, death.RaiseSeen);
        Assert.Equal(0, death.ExpLost);
    }

    [Fact]
    public void RaiseFirstSeenOnTheReviveReadCounts()
    {
        var tracker = new DeathTracker();
        var r = Assert.Single(Feed(tracker,
            S(0, false), S(2, true), S(4, false, statuses: [1140]), S(6, false)));
        Assert.Equal((byte)2, r.RaiseSeen);
    }

    [Fact]
    public void RaiseOnTheAfterReadDoesNotCount()
    {
        var tracker = new DeathTracker();
        var r = Assert.Single(Feed(tracker,
            S(0, false), S(2, true), S(4, false), S(6, false, statuses: [148])));
        Assert.Equal((byte)0, r.RaiseSeen);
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
