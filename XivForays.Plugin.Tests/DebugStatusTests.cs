using System;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class DebugStatusTests
{
    [Fact]
    public void LedgerIncludesAllSettleCountersWithNumericPathAndReason()
    {
        var stats = new LedgerStats(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13,
            PacketPath.Degraded, PacketPathWhy.Unpaired, 14, 15, 17) { ChainDiffs = 16 };
        Assert.Equal("Ledger: 10, path 2, why 3, unmatched notices 1, unmatched packets 2, quiet packets 17, imbalances 3, grouped 4, late entries 7, settle lag ms 8/9, forced settles 11, overflow 12, unmatched light notices 14, unmatched kettle packets 15, chainDiffs 16",
            DebugStatus.Ledger(stats));
    }

    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
    private static readonly UploadStatus EmptyUploads = new(Pending: 0, InFlight: 0, RetryBatches: 0, Accepted: 0,
        DroppedQueueFull: 0, DroppedBulkFull: 0, DroppedRefused: 0, DroppedTooLarge: 0, ConsecutiveFailures: 0,
        LastOutcome: null, LastAcceptedAt: null, NextAttemptInSeconds: 0);
    private static readonly DebugStatus.Recording Pagos = new(ForayZones.EurekaPagos,
        AnyContentEnabled: true, ContentEnabled: true, Ready: true);

    [Fact]
    public void BozjaSummaryCountsEachFinishedPickupOnceRegardlessOfQuantity()
    {
        var before = LootCounters.BozjaDrops();
        var record = new Observation
        {
            LootSource = (byte)LootSource.Enemy, Quantity = 5
        };
        LootCounters.BozjaRecord(record with { NoticeRow = BozjaPickups.ClusterRow }, false);
        LootCounters.BozjaRecord(record, true);
        LootCounters.BozjaRecord(record with { LootSource = (byte)LootSource.Skirmish }, false);
        LootCounters.BozjaRecord(record with { LootSource = null }, false);
        Assert.Equal(new DebugSummary.Drops(before.Clusters + 1, before.Fragments + 1, before.Other + 1),
            LootCounters.BozjaDrops());
    }

    [Fact]
    public void EmptySummaryIsShortAndHasNoBozjaLineOutsideBozja()
    {
        Assert.Equal(new[] { "Zone: Eureka Pagos", "Recording: on", "Last upload: nothing sent yet",
            "Records: 0 sent, 0 waiting, 0 dropped", "Last kill: none yet", "Last pickup: none yet", "Errors: none" },
            DebugSummary.Lines(763, true, true, true, false, EmptyUploads, default));
        var outside = DebugSummary.Lines(0, true, false, false, false, EmptyUploads, default).ToArray();
        Assert.Equal("Zone: not a recorded zone", outside[0]);
        Assert.DoesNotContain("Last kill: none yet", outside);
        Assert.DoesNotContain("Last pickup: none yet", outside);
    }

    private static readonly long NoticeTime = new DateTimeOffset(2026, 12, 1, 9, 3, 2,
        TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 1, 9, 3, 2))).ToUnixTimeMilliseconds();

    [Theory]
    [InlineData(1, "by you")]
    [InlineData(2, "by your party")]
    [InlineData(3, "by another player")]
    [InlineData(0, "killer not known")]
    [InlineData(null, "killer not known")]
    public void SummaryUsesFinalKillerCategory(int? category, string expected)
    {
        var debug = new DebugAttribution();
        var track = Guid.NewGuid();
        debug.RememberEnemy(Guid.Empty, track, "Wolf");
        debug.Note(new Observation
        {
            Kind = ObservationKind.SelfDefeat, ObservedAtMs = NoticeTime, EnemyTrackId = track, GameId = 101,
            EnemyMatch = (byte)EnemyMatch.ActorDeath, DefeatBy = (byte?)category, NoticeDefeatBy = 1
        });
        Assert.Equal($"Last kill: Wolf, {expected} (09:03:02)", debug.Snapshot().Kill);
    }

    [Fact]
    public void DeathScanCannotEraseMatchedKillerAndUnmatchedNoticeDoesNotBorrowTheName()
    {
        var debug = new DebugAttribution();
        var track = Guid.NewGuid();
        debug.RememberEnemy(Guid.Empty, track, "Wolf");
        var death = new Observation
        {
            Kind = ObservationKind.EnemyDied, ObservedAtMs = NoticeTime, EnemyTrackId = track, GameId = 101
        };
        debug.Note(death);
        Assert.Equal("Last kill: Wolf, killer not known (09:03:02)", debug.Snapshot().Kill);
        debug.Note(death with { Kind = ObservationKind.SelfDefeat, EnemyMatch = (byte)EnemyMatch.NameUnique, DefeatBy = 2 });
        debug.Note(death);
        Assert.Equal("Last kill: Wolf, by your party (09:03:02)", debug.Snapshot().Kill);
        debug.Note(new Observation
        {
            Kind = ObservationKind.SelfDefeat, ObservedAtMs = NoticeTime + 1000, EnemyMatch = (byte)EnemyMatch.None, DefeatBy = 1
        });
        Assert.Equal("Last kill: enemy not matched, by you (09:03:03)", debug.Snapshot().Kill);
    }

    [Fact]
    public void OlderDefeatRetryAndLaterScanKeepTheLatestNotice()
    {
        var debug = new DebugAttribution();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        debug.RememberEnemy(Guid.Empty, first, "Wolf");
        debug.RememberEnemy(Guid.Empty, second, "Bat");
        var notice = new Observation
        {
            Kind = ObservationKind.SelfDefeat, ObservedAtMs = NoticeTime, EnemyMatch = (byte)EnemyMatch.ActorDeath,
            EnemyTrackId = second, GameId = 102, DefeatBy = 3, NoticeOrdinal = 2
        };
        debug.Note(notice);
        debug.Note(notice with { EnemyTrackId = first, GameId = 101, DefeatBy = 1, NoticeOrdinal = 1 });
        var scan = new Observation { Kind = ObservationKind.EnemyDied, ObservedAtMs = NoticeTime + 500 };
        debug.Note(scan with { EnemyTrackId = first, GameId = 101 });
        debug.Note(scan with { EnemyTrackId = second, GameId = 102 });
        Assert.Equal("Last kill: Bat, by another player (09:03:02)", debug.Snapshot().Kill);
    }

    [Theory]
    [InlineData(920, 0, true, "source not known")]
    [InlineData(920, 1, true, "from Wolf")]
    [InlineData(975, 1, false, "source not known")]
    [InlineData(975, 2, false, "from a skirmish")]
    [InlineData(920, 3, false, "from a critical engagement")]
    [InlineData(763, null, true, "from Wolf")]
    [InlineData(763, null, false, "source not known")]
    public void SummaryUsesPickupSourceAndExactTrackInsteadOfLastKill(int zone, int? source, bool linked, string expected)
    {
        var debug = new DebugAttribution();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        debug.RememberEnemy(Guid.Empty, first, "Wolf");
        debug.RememberEnemy(Guid.Empty, second, "Bat");
        var death = new Observation
        {
            Kind = ObservationKind.EnemyDied, TerritoryId = (uint)zone, ObservedAtMs = NoticeTime, EnemyTrackId = first, GameId = 101
        };
        debug.Note(death);
        debug.Note(death with { EnemyTrackId = second, GameId = 102 });
        debug.Note(new Observation
        {
            Kind = ObservationKind.Loot, TerritoryId = (uint)zone, ObservedAtMs = NoticeTime + 2000,
            GameId = 201, Quantity = 3, NoticeRow = 1233, LootSource = (byte?)source, DefeatTrackId = linked ? first : null
        }, "Crystal");
        if (ForayZones.IsBozjaField((uint)zone))
            debug.Note(new Observation
            {
                Kind = ObservationKind.Loot, TerritoryId = (uint)zone, ObservedAtMs = NoticeTime + 3000,
                GameId = 202, Quantity = 5, LootSource = 0
            }, "Line only");
        var lines = DebugSummary.Lines((uint)zone, true, true, true, false, EmptyUploads, default, activity: debug.Snapshot());
        Assert.Contains("Last kill: Bat, killer not known (09:03:02)", lines);
        Assert.Contains($"Last pickup: 3 Crystal {expected} (09:03:04)", lines);
    }

    [Fact]
    public void NewVisitClearsBothLinesAndNamesAndIgnoresPreviousVisitFlush()
    {
        var debug = new DebugAttribution();
        var track = Guid.NewGuid();
        var visit = Guid.NewGuid();
        debug.StartVisit(visit);
        debug.RememberEnemy(visit, track, "Wolf");
        var death = new Observation
        {
            Kind = ObservationKind.EnemyDied, VisitId = visit, ObservedAtMs = NoticeTime, EnemyTrackId = track, GameId = 101
        };
        var loot = new Observation
        {
            Kind = ObservationKind.Loot, VisitId = visit, TerritoryId = 763, ObservedAtMs = NoticeTime,
            DefeatTrackId = track, Quantity = 1, GameId = 201
        };
        debug.Note(death);
        debug.Note(loot, "Crystal");
        var saved = debug.Snapshot();
        var next = Guid.NewGuid();
        debug.StartVisit(next);
        debug.Note(death);
        debug.Note(loot, "Crystal");
        Assert.Equal(default(DebugSummary.Activity), debug.Snapshot());
        Assert.Equal("Last pickup: 1 Crystal from Wolf (09:03:02)", saved.Pickup);
        debug.Note(loot with { VisitId = next }, "Crystal");
        Assert.Equal("Last pickup: 1 Crystal source not known (09:03:02)", debug.Snapshot().Pickup);
    }

    [Theory]
    [InlineData(false, true, true, false, "sharing off")]
    [InlineData(true, false, false, true, "zone not ticked")]
    [InlineData(true, true, false, false, "standby")]
    [InlineData(true, true, false, true, "another copy recording")]
    public void SummaryExplainsRecordingOff(bool sharing, bool ticked, bool ready, bool other, string reason)
    {
        var lines = DebugSummary.Lines(920, sharing, ticked, ready, other, EmptyUploads, default);
        Assert.Equal($"Recording: off ({reason})", lines.ElementAt(1));
    }

    [Theory]
    [InlineData(UploadOutcome.Retry, "server error")]
    [InlineData(UploadOutcome.Unreachable, "server did not respond or asked us to wait")]
    [InlineData(UploadOutcome.Drop, "server rejected the records")]
    [InlineData(UploadOutcome.EndpointMissing, "upload service unavailable")]
    [InlineData(UploadOutcome.Unauthorized, "server refused access")]
    [InlineData(UploadOutcome.TooLarge, "batch too large")]
    public void SummaryKeepsLastErrorAfterRecovery(object result, string reason)
    {
        var outcome = (UploadOutcome)result;
        var at = new DateTimeOffset(2026, 12, 1, 9, 3, 2, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 1, 9, 3, 2)));
        var uploads = EmptyUploads with
        {
            LastOutcome = outcome, LastFailure = new(at, DebugSummary.Problem.Upload, outcome),
            Accepted = 7, Pending = 3, InFlight = 2, DroppedQueueFull = 1, DroppedBulkFull = 2,
            DroppedRefused = 3, DroppedTooLarge = 1, DroppedInvalid = 1
        };
        string[] Summary() => DebugSummary.Lines(975, true, true, true, false, uploads, new(2, 3, 4)).ToArray();
        var lines = Summary();
        Assert.Equal("Zone: Zadnor", lines[0]);
        Assert.Equal($"Last upload: failed at 09:03:02 ({reason})", lines[2]);
        Assert.Equal("Records: 7 sent, 5 waiting, 8 dropped, 1 invalid", lines[3]);
        Assert.Equal("Bozja drops counted: 9 (clusters 2, fragments 3, other 4)", lines[4]);
        Assert.Equal("Last kill: none yet", lines[5]);
        Assert.Equal("Last pickup: none yet", lines[6]);
        Assert.Equal($"Errors: {reason} at 09:03:02", lines[^1]);
        uploads = uploads with { LastOutcome = UploadOutcome.Accepted, LastAcceptedAt = at.AddSeconds(5) };
        Assert.Equal("Last upload: OK at 09:03:07", Summary()[2]);
        Assert.Equal(lines[^1], Summary()[^1]);
        uploads = uploads with { QueueError = new(at.AddSeconds(6), DebugSummary.Problem.InvalidRecord) };
        Assert.Equal("Errors: could not encode a record at 09:03:08", Summary()[^1]);
        Assert.Equal("Errors: could not read an enemy pose at 09:03:09",
            DebugSummary.Lines(920, true, true, true, false, uploads, default,
                new(at.AddSeconds(7), DebugSummary.Problem.PoseRead)).Last());
    }

    [Fact]
    public void UploadingShowsCrowdsourceOffBeforePreviousResults()
    {
        var uploads = EmptyUploads with { LastOutcome = UploadOutcome.Unauthorized, NextAttemptInSeconds = 10 };
        Assert.Equal(new DebugStatus.Line("Not sending: Crowdsource is off", false),
            Lines(crowdsourceOn: false, uploads: uploads)[0]);
    }

    [Fact]
    public void UploadingWithoutAnAcceptedBatchIsHealthy()
    {
        Assert.Equal(new DebugStatus.Line("Uploading: nothing sent yet, no problems", true),
            Lines(uploads: EmptyUploads with { Pending = 5 })[0]);
    }

    [Theory]
    [InlineData(2, "2")]
    [InlineData(1000, "1,000")]
    [InlineData(-1, "0")]
    public void UploadingShowsTimeSinceLastAcceptedBatch(int elapsed, string shown)
    {
        var uploads = EmptyUploads with
        {
            Accepted = 4,
            LastOutcome = UploadOutcome.Accepted,
            LastAcceptedAt = Now.AddSeconds(-elapsed)
        };
        Assert.Equal(new DebugStatus.Line($"Uploading: OK, last sent {shown} s ago", true), Lines(uploads: uploads)[0]);
    }

    [Theory]
    [InlineData(UploadOutcome.Retry, 2, 8, "server error on the last upload, 2 failures in a row, waiting for next try in 8 s")]
    [InlineData(UploadOutcome.Unreachable, 1, 0, "the server did not respond or asked us to wait, 1 failure in a row")]
    [InlineData(UploadOutcome.Drop, 0, 0, "the server rejected the last batch")]
    [InlineData(UploadOutcome.EndpointMissing, 0, 300, "the server's upload route is missing, waiting for next try in 300 s")]
    [InlineData(UploadOutcome.Unauthorized, 0, 300, "the server refused the API key, waiting for next try in 300 s")]
    [InlineData(UploadOutcome.TooLarge, 0, 0, "the last batch was too large")]
    public void UploadingExplainsEveryFailure(object outcome, int failures, int retrySeconds, string reason)
    {
        var uploads = EmptyUploads with
        {
            Accepted = 4,
            LastAcceptedAt = Now.AddSeconds(-20),
            LastOutcome = (UploadOutcome)outcome,
            ConsecutiveFailures = failures,
            NextAttemptInSeconds = retrySeconds
        };
        Assert.Equal(new DebugStatus.Line($"Not sending: {reason}", false), Lines(uploads: uploads)[0]);
    }

    [Theory]
    [InlineData(false, 0u, false, false, false, "Crowdsource is off")]
    [InlineData(true, ForayZones.EurekaPagos, false, false, false, "no content ticked")]
    [InlineData(true, 0u, true, false, false, "not in a foray zone")]
    [InlineData(true, ForayZones.DelubrumReginaeSavage, true, false, false, "not in a foray zone")]
    [InlineData(true, ForayZones.EurekaPagos, true, false, false, "this zone is not ticked")]
    [InlineData(true, ForayZones.EurekaPagos, true, true, false, "waiting for the foray zone to be ready")]
    public void RecordingExplainsWhyItIsOff(bool crowdsourceOn, uint territory, bool anyContent, bool content,
        bool ready, string reason)
    {
        var recording = new DebugStatus.Recording(territory, anyContent, content, ready);
        Assert.Equal(new DebugStatus.Line($"Recording: off, {reason}", false), Lines(crowdsourceOn, recording)[1]);
    }

    [Theory]
    [InlineData(ForayZones.EurekaAnemos, "Eureka (Anemos)")]
    [InlineData(ForayZones.EurekaPagos, "Eureka (Pagos)")]
    [InlineData(ForayZones.EurekaPyros, "Eureka (Pyros)")]
    [InlineData(ForayZones.EurekaHydatos, "Eureka (Hydatos)")]
    [InlineData(ForayZones.BozjanSouthernFront, "Bozja (Bozjan Southern Front)")]
    [InlineData(ForayZones.Zadnor, "Bozja (Zadnor)")]
    [InlineData(ForayZones.DelubrumReginae, "Bozja (Delubrum Reginae)")]
    [InlineData(ForayZones.SouthHorn, "Occult Crescent (South Horn)")]
    [InlineData(ForayZones.NorthHorn, "Occult Crescent (North Horn)")]
    public void RecordingNamesTheContentAndZone(uint territory, string place)
    {
        var recording = Pagos with { TerritoryId = territory };
        Assert.Equal(new DebugStatus.Line($"Recording: on, in {place}", true), Lines(recording: recording)[1]);
    }

    [Theory]
    [InlineData(0, 0, 0, 0, "0", true)]
    [InlineData(1000, 36, 2, 1, "1,036", true)]
    [InlineData(4090, 5, 1, 1, "4,095", true)]
    [InlineData(4090, 6, 1, 1, "4,096", false)]
    [InlineData(4090, 6, 1, 0, "4,096", true)]
    public void WaitingCountsRetryRecordsOnceAndFlagsABacklogDuringFailures(int pending, int inFlight,
        int retryBatches, int failures, string total, bool ok)
    {
        var uploads = EmptyUploads with
        {
            Pending = pending, InFlight = inFlight, RetryBatches = retryBatches, ConsecutiveFailures = failures
        };
        Assert.Equal(new DebugStatus.Line($"Waiting to send: {total}", ok), Lines(uploads: uploads)[2]);
    }

    [Theory]
    [InlineData(0, 0, 0, 0, "none", true)]
    [InlineData(5, 0, 0, 0, "5 (5 from a full queue)", false)]
    [InlineData(0, 6, 0, 0, "6 (6 enemy samples from a full queue)", false)]
    [InlineData(0, 0, 7, 0, "7 (7 refused by the server)", false)]
    [InlineData(0, 0, 0, 8, "8 (8 too large to send)", false)]
    [InlineData(1000, 6, 7, 8, "1,021 (1,000 from a full queue, 6 enemy samples from a full queue, 7 refused by the server, 8 too large to send)", false)]
    public void LostRecordsShowsOnlyApplicableCauses(int queue, int enemies, int refused, int tooLarge,
        string expected, bool ok)
    {
        var uploads = EmptyUploads with
        {
            DroppedQueueFull = queue, DroppedBulkFull = enemies, DroppedRefused = refused, DroppedTooLarge = tooLarge
        };
        Assert.Equal(new DebugStatus.Line($"Lost records: {expected}", ok), Lines(uploads: uploads)[3]);
    }

    [Fact]
    public void InvalidRecordsCountTowardsLosses()
    {
        var uploads = EmptyUploads with { DroppedInvalid = 1, DroppedTooLarge = 2 };
        Assert.Equal(new DebugStatus.Line("Lost records: 3 (2 too large to send, 1 invalid)", false),
            Lines(uploads: uploads)[3]);
    }

    [Theory]
    [InlineData(0, 0, "none", true)]
    [InlineData(2, 0, "pose read failures: 2", false)]
    [InlineData(0, 3, "invalid pose values dropped: 3", false)]
    [InlineData(1001, 3, "pose read failures: 1,001, invalid pose values dropped: 3", false)]
    public void ProblemsShowsCaptureDiagnostics(int readFailures, int droppedNonFinite, string problems, bool ok)
    {
        Assert.Equal(new DebugStatus.Line($"Problems: {problems}", ok),
            Lines(readFailures: readFailures, droppedNonFinite: droppedNonFinite)[^1]);
    }

#if XIVFORAYS_DEV
    [Theory]
    [InlineData(true, true, true, true, 0L, "writing, 20,903 records, 0 dropped", true)]
    [InlineData(true, true, true, true, 1001L, "writing, 20,903 records, 1,001 dropped", false)]
    [InlineData(false, false, true, true, 0L, "off", false)]
    [InlineData(false, false, true, false, 0L, "off", true)]
    [InlineData(false, false, true, false, 5L, "off, 5 dropped", false)]
    [InlineData(true, true, false, true, 0L, "not writing", false)]
    [InlineData(true, false, true, true, 0L, "not writing", false)]
    [InlineData(true, false, true, false, 0L, "not writing", true)]
    public void RecorderUsesScopeAndFileState(bool enabled, bool observerInScope, bool hasFile, bool recordingInScope,
        long dropped, string state, bool ok)
    {
        var recording = recordingInScope ? Pagos : Pagos with { TerritoryId = 0, ContentEnabled = false, Ready = false };
        var recorder = new DebugStatus.Recorder(enabled, observerInScope, hasFile, 20_903, dropped);
        Assert.Equal(new DebugStatus.Line($"Recorder file: {state}", ok), Lines(recording: recording, recorder: recorder)[4]);
    }

    [Fact]
    public void ProblemsListsUnattachedObserverHooksAlongsidePoseFailures()
    {
        var lines = Lines(readFailures: 2, unattachedHooks: ["actor control", "inventory update"]);
        Assert.Equal(new DebugStatus.Line(
            "Problems: observer hooks not attached (actor control, inventory update), pose read failures: 2", false), lines[^1]);
    }
#else
    [Fact]
    public void ReleaseOmitsTheRecorderLine() => Assert.Equal(5, Lines().Length);
#endif

    private static DebugStatus.Line[] Lines(bool crowdsourceOn = true, DebugStatus.Recording? recording = null,
        UploadStatus? uploads = null, int readFailures = 0, int droppedNonFinite = 0
#if XIVFORAYS_DEV
        , DebugStatus.Recorder recorder = default, string[]? unattachedHooks = null
#endif
        ) => DebugStatus.Format(
#if XIVFORAYS_DEV
            recorder, unattachedHooks ?? [],
#endif
            crowdsourceOn, recording ?? Pagos, uploads ?? EmptyUploads, Now, readFailures, droppedNonFinite).ToArray();
}
