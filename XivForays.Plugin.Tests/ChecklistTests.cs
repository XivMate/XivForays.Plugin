using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class ChecklistTests
{
    private const int Level = 20;
    private const long At = 1_000_000;
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);
    private static readonly Guid OtherVisit = new(2, 0, 0, new byte[8]);
    private static readonly Guid Track = new(3, 0, 0, new byte[8]);

    [Fact]
    public void SaveGate_DragAndBurstPersistLatest()
    {
        var settings = new SaveGate();
        var counts = new SaveGate();
        var tracker = new ChecklistTracker();
        var state = new ChecklistState();
        var saves = new List<(int Value, int Count)>();
        var live = 0;
        void Save() => saves.Add((live, new ChecklistState(state.PersistedCounts()).Get(Level, 11)));

        for (var i = 1; i <= 120; i++)
        {
            live = i;
            if (settings.FinishEdit(true, false, false))
                Save();
            Assert.True(settings.Dirty);
            Assert.Empty(saves);
        }
        if (settings.FinishEdit(false, true, false))
            Save();
        Assert.Single(saves);
        for (var i = 1; i <= 20; i++)
        {
            var track = new Guid(i, 0, 0, new byte[8]);
            Assert.Null(tracker.Note(Defeat() with { EnemyTrackId = track }));
            var match = tracker.Note(Gain() with { DefeatTrackId = track })!.Value;
            if (state.Increment(match.Level, match.TaskId))
                counts.Mark();
            Assert.Equal(i, state.Get(Level, 11));
        }
        if (counts.Take())
            Save();
        live = 42;
        Assert.False(settings.FinishEdit(true, false, false));
        if (settings.Take()) // closed during the drag
            Save();
        Assert.False(counts.Take());
        Assert.False(settings.Take());
        Assert.False(settings.FinishEdit(false, false, false));
        Assert.Equal(new[] { (120, 0), (120, 20), (42, 20) }, saves);
        Assert.True(settings.FinishEdit(false, false, true)); // checkbox
        Assert.False(settings.Take());
    }

    [Fact]
    public void MarkStepsRoundTripForEveryLevelAndTask()
    {
        Assert.Equal(40, ChecklistTasks.MarkExperiment);
        Assert.NotEqual(32, ChecklistTasks.MarkExperiment);
        int[] taskIds = [10, 11, 12, 13, 14, 15, 16, 20, 21, 22, 23, 24, 25, 26, 40, 41, 42, 50];
        Assert.Equal(taskIds, ChecklistTasks.TaskIds.ToArray());
        for (var level = 1; level <= 60; level++)
        {
            foreach (var taskId in taskIds)
            {
                var step = ChecklistTasks.MarkStep(level, taskId);
                Assert.InRange(step, 0, 9999);
                Assert.Equal(level * 100 + taskId, step);
                Assert.True(ChecklistTasks.TryParseMarkStep(step, out var decodedLevel, out var decodedTask));
                Assert.Equal(level, decodedLevel);
                Assert.Equal(taskId, decodedTask);
            }
        }
    }

    [Theory]
    [InlineData(-110)]
    [InlineData(10)]
    [InlineData(117)]
    [InlineData(6099)]
    [InlineData(6110)]
    [InlineData(10000)]
    public void UnassignedMarkStepsAreRejected(int step) =>
        Assert.False(ChecklistTasks.TryParseMarkStep(step, out _, out _));

    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 20)]
    public void OwnKillsTickEverySupportedGap(int groupSize, int firstTask)
    {
        for (var gap = -1; gap <= 5; gap++)
        {
            var tracker = new ChecklistTracker();
            Assert.Null(tracker.Note(Defeat(enemyLevel: (byte)(Level + gap))));
            Assert.Equal((Level, firstTask + gap + 1), tracker.Note(Gain(groupSize: (byte)groupSize)));
        }
    }

    [Fact]
    public void ExpCanArriveFirstAndThePairedDefeatSuppliesTheEnemyLevel()
    {
        var tracker = new ChecklistTracker();
        Assert.Null(tracker.Note(Gain(groupSize: 2) with
        {
            EnemyElementalLevel = 22,
            PlayerElementalLevel = 21
        }));
        Assert.Equal((Level, 25), tracker.Note(Defeat(enemyLevel: 24)));
    }

    [Fact]
    public void ExpFallsBackToPlayerLevelWhenPriorSampleIsMissing()
    {
        var tracker = new ChecklistTracker();
        Assert.Null(tracker.Note(Defeat(enemyLevel: 22)));
        Assert.Equal((21, 12), tracker.Note(Gain() with { ExpLevelBefore = null, PlayerElementalLevel = 21 }));
    }

    [Theory]
    [InlineData(-2, 1)]
    [InlineData(6, 2)]
    [InlineData(0, 3)]
    public void UnsupportedGapOrGroupSizeDoesNotTick(int gap, int groupSize)
    {
        var tracker = new ChecklistTracker();
        Assert.Null(tracker.Note(Defeat(enemyLevel: (byte)(Level + gap))));
        Assert.Null(tracker.Note(Gain(groupSize: (byte)groupSize)));
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(1, 2)]
    [InlineData(1, 3)]
    public void BothRecordsMustBeOwnKills(int defeatBy, int expDefeatBy)
    {
        var tracker = new ChecklistTracker();
        Assert.Null(tracker.Note(Defeat() with { DefeatBy = (byte)defeatBy }));
        Assert.Null(tracker.Note(Gain() with { DefeatBy = (byte)expDefeatBy }));
    }

    [Theory]
    [InlineData(0)] // Unknown
    [InlineData(2)] // FateReward
    [InlineData(3)] // Ambiguous
    [InlineData(4)] // Challenge
    public void NonKillExpSourcesDoNotTick(int source)
    {
        var tracker = new ChecklistTracker();
        Assert.Null(tracker.Note(Defeat()));
        Assert.Null(tracker.Note(Gain() with { ExpSource = (ExpSource)source }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(3)]
    [InlineData(5)]
    public void UncleanLinkDoesNotTickOrReplaceCleanEvidence(int? method)
    {
        var tracker = new ChecklistTracker();
        Assert.Null(tracker.Note(Gain() with { ExpLinkMethod = (byte?)method }));
        Assert.Null(tracker.Note(Defeat()));
        Assert.Equal((Level, 11), tracker.Note(Gain() with { ExpLinkMethod = 2, ExpLinkCandidates = 2 }));
        Assert.Null(tracker.Note(Gain()));
    }

    [Fact]
    public void SameTrackTicksOnlyOnce()
    {
        var tracker = new ChecklistTracker();
        Assert.Null(tracker.Note(Defeat()));
        Assert.Equal((Level, 11), tracker.Note(Gain()));
        Assert.Null(tracker.Note(Gain()));
        Assert.Null(tracker.Note(Defeat()));
        Assert.Null(tracker.Note(Defeat() with { ObservedAtMs = At + 121_000 }));
        Assert.Null(tracker.Note(Gain() with { ObservedAtMs = At + 121_100 }));
    }

    [Fact]
    public void WeakSingleNameMatchDoesNotTickAnOtherwiseCleanExpLink()
    {
        var tracker = new ChecklistTracker();
        Assert.Null(tracker.Note(Defeat() with { EnemyMatch = (byte)EnemyMatch.WeakNameOnly }));
        Assert.Null(tracker.Note(Gain()));
        Assert.Equal((Level, 11), tracker.Note(Defeat() with { EnemyMatch = (byte)EnemyMatch.ActorDeath }));
    }

    [Fact]
    public void RecordsFromDifferentVisitsDoNotPair()
    {
        var tracker = new ChecklistTracker();
        Assert.Null(tracker.Note(Defeat()));
        Assert.Null(tracker.Note(Gain() with { VisitId = OtherVisit }));
        Assert.Equal((Level, 11), tracker.Note(Gain()));
    }

    [Fact]
    public void OneRecordOrMissingLinkEvidenceDoesNotTick()
    {
        Assert.Null(new ChecklistTracker().Note(Defeat()));
        Assert.Null(new ChecklistTracker().Note(Gain()));

        var missingDefeatLevel = new ChecklistTracker();
        Assert.Null(missingDefeatLevel.Note(Defeat() with { EnemyElementalLevel = null }));
        Assert.Null(missingDefeatLevel.Note(Gain() with { EnemyElementalLevel = Level }));

        var missingExpTrack = new ChecklistTracker();
        Assert.Null(missingExpTrack.Note(Gain() with { DefeatTrackId = null }));
        Assert.Null(missingExpTrack.Note(Defeat()));
    }

    [Fact]
    public void BothPendingMapsKeepOnlyTheNewest32Entries()
    {
        var tracker = new ChecklistTracker();
        for (var i = 1; i <= 100; i++)
        {
            Assert.Null(tracker.Note(Defeat() with { EnemyTrackId = NumberedTrack(i), ObservedAtMs = At + i }));
            Assert.Null(tracker.Note(Gain() with { DefeatTrackId = NumberedTrack(100 + i), ObservedAtMs = At + i }));
            Assert.InRange(tracker.PendingDefeats, 1, 32);
            Assert.InRange(tracker.PendingExp, 1, 32);
        }

        Assert.Equal(32, tracker.PendingDefeats);
        Assert.Equal(32, tracker.PendingExp);
        Assert.Null(tracker.Note(Gain() with { DefeatTrackId = NumberedTrack(1), ObservedAtMs = At + 101 }));
        Assert.Null(tracker.Note(Defeat() with { EnemyTrackId = NumberedTrack(101), ObservedAtMs = At + 101 }));
        Assert.Equal((Level, 11), tracker.Note(Gain() with { DefeatTrackId = NumberedTrack(100), ObservedAtMs = At + 102 }));
        Assert.Equal((Level, 11), tracker.Note(Defeat() with { EnemyTrackId = NumberedTrack(200), ObservedAtMs = At + 102 }));
    }

    [Fact]
    public void PendingEvidenceExpiresInBothMapsAndStaleArrivalsAreIgnored()
    {
        var tracker = new ChecklistTracker();
        var expTrack = NumberedTrack(100);
        Assert.Null(tracker.Note(Defeat()));
        Assert.Null(tracker.Note(Gain() with { DefeatTrackId = expTrack, ObservedAtMs = At }));

        var freshTime = At + 120_001;
        Assert.Null(tracker.Note(new Observation { ObservedAtMs = freshTime }));
        Assert.Equal(0, tracker.PendingDefeats);
        Assert.Equal(0, tracker.PendingExp);
        Assert.Null(tracker.Note(Gain() with { ObservedAtMs = freshTime }));
        Assert.Null(tracker.Note(Defeat() with { EnemyTrackId = expTrack, ObservedAtMs = freshTime }));
        Assert.Null(tracker.Note(Defeat()));
        Assert.Null(tracker.Note(Gain() with { DefeatTrackId = expTrack, ObservedAtMs = At }));
    }

    [Fact]
    public void PendingEvidenceAtExactly120SecondsCanStillPair()
    {
        var tracker = new ChecklistTracker();
        Assert.Null(tracker.Note(Defeat()));
        Assert.Equal((Level, 11), tracker.Note(Gain() with { ObservedAtMs = At + 120_000 }));
    }

    [Fact]
    public void CountsIncrementAndDecrementWithAFloorOfZero()
    {
        var state = new ChecklistState();
        Assert.True(state.Increment(Level, 40));
        Assert.True(state.Increment(Level, 40));
        Assert.Equal(2, state.Get(Level, 40));
        Assert.Equal("2 of 3", ChecklistState.CountText(state.Get(Level, 40), 40));
        Assert.True(state.Decrement(Level, 40));
        Assert.True(state.Decrement(Level, 40));
        Assert.False(state.Decrement(Level, 40));
        Assert.Equal(0, state.Get(Level, 40));
    }

    [Fact]
    public void DoneCountsRowsAtTheirThresholdAndResetClearsOnlyOneLevel()
    {
        var state = new ChecklistState();
        Assert.Equal(18, state.Total(Level));
        state.Increment(Level, 50);
        state.Increment(Level, 11);
        state.Increment(Level, 11);
        Assert.Equal(1, state.Done(Level));
        state.Increment(Level, 11);
        state.Increment(Level, 11);
        state.Increment(Level + 1, 50);
        Assert.Equal(2, state.Done(Level));
        Assert.Equal(1, state.Done(Level + 1));

        Assert.True(state.Reset(Level));
        Assert.Equal(0, state.Done(Level));
        Assert.Equal(0, state.Get(Level, 11));
        Assert.Equal(1, state.Done(Level + 1));
    }

    [Fact]
    public void LoadingCountsIgnoresBadKeysAndValues()
    {
        var state = new ChecklistState(new Dictionary<string, int>
        {
            ["1:10"] = 2,
            ["60:50"] = 1,
            ["20:40"] = -1,
            ["20:41"] = 0,
            ["0:10"] = 3,
            ["61:50"] = 3,
            ["20:27"] = 3,
            ["1:10:20"] = 5,
            ["01:10"] = 5,
            [" 1:10"] = 5,
            ["2147483648:10"] = 5,
            ["bad"] = 4
        });

        Assert.Equal(2, state.Get(1, 10));
        Assert.Equal(1, state.Get(60, 50));
        Assert.Equal(2, state.PersistedCounts().Count);
        Assert.Equal(0, state.Get(20, 40));
        Assert.Empty(new ChecklistState(null).PersistedCounts());
    }

    [Fact]
    public void CountedKillMemoryIsBoundedAndDropsTheOldestFirst()
    {
        var tracker = new ChecklistTracker();
        for (var i = 0; i < ChecklistTracker.CountedLimit + 5; i++)
        {
            var at = At + i * 1000L;
            var track = NumberedTrack(i + 100);
            Assert.Null(tracker.Note(Defeat() with { ObservedAtMs = at, EnemyTrackId = track }));
            Assert.NotNull(tracker.Note(Gain() with { ObservedAtMs = at + 100, DefeatTrackId = track }));
        }
        var latest = At + (ChecklistTracker.CountedLimit + 4) * 1000L;
        var newest = NumberedTrack(ChecklistTracker.CountedLimit + 104);
        Assert.Null(tracker.Note(Defeat() with { ObservedAtMs = latest + 200, EnemyTrackId = newest }));
        Assert.Null(tracker.Note(Gain() with { ObservedAtMs = latest + 300, DefeatTrackId = newest }));
        var oldest = NumberedTrack(100);
        Assert.Null(tracker.Note(Defeat() with { ObservedAtMs = latest + 400, EnemyTrackId = oldest }));
        Assert.NotNull(tracker.Note(Gain() with { ObservedAtMs = latest + 500, DefeatTrackId = oldest }));
    }

    private static Guid NumberedTrack(int number) => new(number, 0, 1, new byte[8]);

    // Job 1908Q: the 6 Dec run. Uploaded EXP records keep expLinkMethod 5 (open); the packet verdict carries the link.
    private static Observation PacketGain(Guid track, long at, byte verdict = (byte)LinkVerdict.Linked, byte path = 1) => Gain() with
    {
        ObservedAtMs = at, DefeatBy = null, DefeatTrackId = null, ExpLinkMethod = (byte)ExpLinkMethod.Open,
        PacketPath = path, PktVerdict = verdict, PktOwnerSeq = 7, PacketOwnerTrackId = track
    };

    [Fact]
    public void PacketLinkedExpTicksTheChecklistWhileTheOpenLinkMethodDoesNot()
    {
        var second = new Guid(4, 0, 0, new byte[8]);
        var tracker = new ChecklistTracker();
        // Kill of game 8176 (EXP 457), then kill of game 8174 (EXP 160), each paired with its own defeat record.
        Assert.Null(tracker.Note(Defeat()));
        Assert.Equal((Level, 11), tracker.Note(PacketGain(Track, At + 100)));
        Assert.Null(tracker.Note(Defeat() with { ObservedAtMs = At + 26_000, EnemyTrackId = second }));
        Assert.Equal((Level, 11), tracker.Note(PacketGain(second, At + 26_100)));
        // The same record on the old rule (packet path off) never ticks because its link method is open.
        var old = PacketGain(new Guid(5, 0, 0, new byte[8]), At + 50_000, path: 0) with { DefeatBy = 1, DefeatTrackId = Track };
        var fresh = new ChecklistTracker();
        Assert.Null(fresh.Note(Defeat()));
        Assert.Null(fresh.Note(old));
    }

    // Job 1914C: the checklist is fed early (EXP at the notice, defeat when resolved); the later held records must not count again.
    [Fact]
    public void EarlyFeedTicksOnceAndTheLaterHeldRecordsAreIgnored()
    {
        var tracker = new ChecklistTracker();
        var early = PacketGain(Track, At + 5);
        Assert.Null(tracker.Note(early));
        Assert.Equal((Level, 11), tracker.Note(Defeat()));
        Assert.Null(tracker.Note(Defeat()));
        Assert.Null(tracker.Note(PacketGain(Track, At + 3_100)));
    }

    [Theory]
    [InlineData((byte)LinkVerdict.Open)]
    [InlineData((byte)LinkVerdict.GroupedSeveralDeaths)]
    [InlineData((byte)LinkVerdict.GroupedDeathAndFate)]
    [InlineData((byte)LinkVerdict.FateAssociated)]
    public void OnlyALinkedPacketVerdictTicksTheChecklist(byte verdict)
    {
        var tracker = new ChecklistTracker();
        Assert.Null(tracker.Note(Defeat()));
        Assert.Null(tracker.Note(PacketGain(Track, At + 100, verdict)));
        Assert.Null(tracker.Note(PacketGain(Track, At + 200) with { ExpSource = ExpSource.FateReward }));
    }

    private static Observation Defeat(byte enemyLevel = Level) => new()
    {
        Kind = ObservationKind.SelfDefeat,
        ObservedAtMs = At,
        VisitId = Visit,
        DefeatBy = 1,
        EnemyMatch = (byte)EnemyMatch.ActorDeath,
        EnemyTrackId = Track,
        EnemyElementalLevel = enemyLevel
    };

    private static Observation Gain(byte groupSize = 1) => new()
    {
        Kind = ObservationKind.ElementalExp,
        ObservedAtMs = At + 100,
        VisitId = Visit,
        ExpSource = ExpSource.Kill,
        DefeatBy = 1,
        DefeatTrackId = Track,
        ExpLinkMethod = 1,
        ExpLinkCandidates = 1,
        ExpLevelBefore = Level,
        GroupSize = groupSize
    };
}
