using System;
using System.Collections.Generic;
using System.Globalization;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static class DebugStatus
{
    internal readonly record struct Line(string Text, bool Ok);
    internal static string Ledger(LedgerStats stats) =>
        FormattableString.Invariant($"Ledger: {stats.LedgerSize}, path {(byte)stats.Path}, why {(byte)stats.Why}, unmatched notices {stats.UnmatchedNotices}, unmatched packets {stats.UnmatchedPackets}, quiet packets {stats.QuietPackets}, imbalances {stats.Imbalanced}, grouped {stats.Grouped}, late entries {stats.LateEntries}, settle lag ms {stats.SettleLagMsLast}/{stats.SettleLagMsMax}, forced settles {stats.ForcedSettles}, overflow {stats.Overflow}, unmatched light notices {stats.UnmatchedLightNotices}, unmatched kettle packets {stats.UnmatchedKettlePackets}, chainDiffs {stats.ChainDiffs}");
    internal readonly record struct LeaseStatus(LeaseState State, int Takeovers, bool OtherCopyOwns = true);
    internal readonly record struct Recording(uint TerritoryId, bool AnyContentEnabled, bool ContentEnabled, bool Ready);

#if XIVFORAYS_DEV
    internal readonly record struct Recorder(bool Enabled, bool InScope, bool HasFile, long Records, long Dropped);
#endif

    internal static IEnumerable<Line> Format(
#if XIVFORAYS_DEV
        Recorder recorder, IEnumerable<string> unattachedHooks,
#endif
        bool crowdsourceOn, Recording recording, UploadStatus uploads, DateTimeOffset now,
        int readFailures, int droppedNonFinite, LeaseStatus? lease = null)
    {
        yield return FormatUploading(crowdsourceOn, uploads, now);
        var recordingLine = FormatRecording(crowdsourceOn, recording);
        if (lease is { State: LeaseState.Standby, OtherCopyOwns: true })
            recordingLine = new Line("Recording: standby, another copy of XivForays is recording in this game", false);
        yield return recordingLine;
        if (lease is { } leaseStatus)
            yield return new Line(FormattableString.Invariant($"Recorder lease: {leaseStatus.State switch
            {
                LeaseState.Holder => "holder",
                LeaseState.Standby => leaseStatus.OtherCopyOwns ? "standby" : "released (not in a zone this copy records)",
                _ => "fail-open (lease unavailable, recording as normal)"
            }}, takeovers {leaseStatus.Takeovers}"), leaseStatus.State != LeaseState.Standby || !leaseStatus.OtherCopyOwns);

        // InFlight includes records awaiting retry and split batches. Flag a backlog of at least a quarter
        // of the main queue's capacity when uploads are experiencing consecutive failures.
        var waiting = uploads.Pending + uploads.InFlight;
        var stuck = uploads.ConsecutiveFailures > 0 && waiting >= UploadPolicy.MaxPending / 4;
        yield return new Line($"Waiting to send: {Count(waiting)}", !stuck);
        yield return FormatLosses(uploads);

#if XIVFORAYS_DEV
        yield return FormatRecorder(recorder, recordingLine.Ok);
#endif

        var problems = new List<string>();
#if XIVFORAYS_DEV
        var hooks = string.Join(", ", unattachedHooks);
        if (hooks.Length > 0)
            problems.Add($"observer hooks not attached ({hooks})");
#endif
        if (readFailures > 0)
            problems.Add($"pose read failures: {Count(readFailures)}");
        if (droppedNonFinite > 0)
            problems.Add($"invalid pose values dropped: {Count(droppedNonFinite)}");
        yield return problems.Count == 0
            ? new Line("Problems: none", true)
            : new Line($"Problems: {string.Join(", ", problems)}", false);
    }

    private static Line FormatUploading(bool crowdsourceOn, UploadStatus uploads, DateTimeOffset now)
    {
        if (!crowdsourceOn)
            return new Line("Not sending: Crowdsource is off", false);

        var failure = uploads.LastOutcome switch
        {
            UploadOutcome.Retry => "server error on the last upload",
            UploadOutcome.Unreachable => "the server did not respond or asked us to wait",
            UploadOutcome.Drop => "the server rejected the last batch",
            UploadOutcome.EndpointMissing => "the server's upload route is missing",
            UploadOutcome.Unauthorized => "the server refused the API key",
            UploadOutcome.TooLarge => "the last batch was too large",
            _ => null
        };
        var retry = uploads.NextAttemptInSeconds > 0
            ? $", waiting for next try in {Count(uploads.NextAttemptInSeconds)} s"
            : "";
        if (failure != null)
        {
            var failures = uploads.ConsecutiveFailures switch
            {
                0 => "",
                1 => ", 1 failure in a row",
                var count => $", {Count(count)} failures in a row"
            };
            return new Line($"Not sending: {failure}{failures}{retry}", false);
        }

        if (uploads.LastAcceptedAt is { } acceptedAt)
        {
            var elapsed = Math.Max(0, (long)(now - acceptedAt).TotalSeconds);
            return new Line($"Uploading: OK, last sent {Count(elapsed)} s ago", true);
        }

        return new Line("Uploading: nothing sent yet, no problems", true);
    }

    private static Line FormatRecording(bool crowdsourceOn, Recording recording)
    {
        if (!crowdsourceOn)
            return new Line("Recording: off, Crowdsource is off", false);
        if (!recording.AnyContentEnabled)
            return new Line("Recording: off, no content ticked", false);
        if (!ForayZones.IsForayTerritory(recording.TerritoryId))
            return new Line("Recording: off, not in a foray zone", false);
        if (!recording.ContentEnabled)
            return new Line("Recording: off, this zone is not ticked", false);
        if (!recording.Ready)
            return new Line("Recording: off, waiting for the foray zone to be ready", false);

        var place = recording.TerritoryId switch
        {
            ForayZones.EurekaAnemos => "Eureka (Anemos)",
            ForayZones.EurekaPagos => "Eureka (Pagos)",
            ForayZones.EurekaPyros => "Eureka (Pyros)",
            ForayZones.EurekaHydatos => "Eureka (Hydatos)",
            ForayZones.BozjanSouthernFront => "Bozja (Bozjan Southern Front)",
            ForayZones.Zadnor => "Bozja (Zadnor)",
            ForayZones.DelubrumReginae => "Bozja (Delubrum Reginae)",
            ForayZones.DelubrumReginaeSavage => "Bozja (Delubrum Reginae (Savage))",
            ForayZones.SouthHorn => "Occult Crescent (South Horn)",
            ForayZones.NorthHorn => "Occult Crescent (North Horn)",
            _ => "this foray zone"
        };
        return new Line($"Recording: on, in {place}", true);
    }

    private static Line FormatLosses(UploadStatus uploads)
    {
        var causes = new List<string>();
        if (uploads.DroppedQueueFull > 0)
            causes.Add($"{Count(uploads.DroppedQueueFull)} from a full queue");
        if (uploads.DroppedBulkFull > 0)
            causes.Add($"{Count(uploads.DroppedBulkFull)} enemy samples from a full queue");
        if (uploads.DroppedRefused > 0)
            causes.Add($"{Count(uploads.DroppedRefused)} refused by the server");
        if (uploads.DroppedTooLarge > 0)
            causes.Add($"{Count(uploads.DroppedTooLarge)} too large to send");
        if (uploads.DroppedInvalid > 0)
            causes.Add($"{Count(uploads.DroppedInvalid)} invalid");

        if (causes.Count == 0)
            return new Line("Lost records: none", true);

        var total = (long)uploads.DroppedQueueFull + uploads.DroppedBulkFull + uploads.DroppedRefused +
                    uploads.DroppedTooLarge + uploads.DroppedInvalid;
        return new Line($"Lost records: {Count(total)} ({string.Join(", ", causes)})", false);
    }

#if XIVFORAYS_DEV
    private static Line FormatRecorder(Recorder recorder, bool inScope)
    {
        if (inScope && recorder.Enabled && recorder.InScope && recorder.HasFile)
            return new Line($"Recorder file: writing, {Count(recorder.Records)} records, {Count(recorder.Dropped)} dropped",
                recorder.Dropped == 0);

        var state = recorder.Enabled ? "not writing" : "off";
        var dropped = recorder.Dropped > 0 ? $", {Count(recorder.Dropped)} dropped" : "";
        return new Line($"Recorder file: {state}{dropped}", !inScope && recorder.Dropped == 0);
    }
#endif

    private static string Count(long count) => count.ToString("N0", CultureInfo.InvariantCulture);
}

/// <summary>The observations upload queue as numbers (Debug tab). Nothing here is sent anywhere.</summary>
internal sealed record UploadStatus(int Pending, int InFlight, int RetryBatches, long Accepted, int DroppedQueueFull,
    int DroppedBulkFull, int DroppedRefused, int DroppedTooLarge, int ConsecutiveFailures, UploadOutcome? LastOutcome,
    DateTimeOffset? LastAcceptedAt, int NextAttemptInSeconds, int DroppedInvalid = 0,
    DebugSummary.Error? LastFailure = null, DebugSummary.Error? QueueError = null);
