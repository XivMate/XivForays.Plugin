using System;
using System.Collections.Generic;
using System.Globalization;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static class DebugSummary
{
    internal readonly record struct Drops(long Clusters, long Fragments, long Other);
    internal readonly record struct Activity(string? Kill, string? Pickup);
    internal enum Problem { Upload, QueueFull, InvalidRecord, PoseRead, InvalidPose }
    internal readonly record struct Error(DateTimeOffset At, Problem Problem, UploadOutcome? Outcome = null);

    private static string Time(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    internal static string KillLine(long atMs, string? enemy, byte? defeatBy)
    {
        var killer = defeatBy switch
        {
            (byte)ObjectCategory.Self => "by you",
            (byte)ObjectCategory.Party => "by your party",
            (byte)ObjectCategory.OtherPlayer => "by another player",
            _ => "killer not known"
        };
        return $"Last kill: {enemy ?? "enemy not matched"}, {killer} ({Time(DateTimeOffset.FromUnixTimeMilliseconds(atMs))})";
    }

    internal static string PickupLine(long atMs, uint? quantity, string? item, LootSource source, string? enemy)
    {
        var origin = source switch
        {
            LootSource.Skirmish => "from a skirmish",
            LootSource.CriticalEngagement => "from a critical engagement",
            LootSource.Coffer => "from a coffer",
            LootSource.ChallengeLog => "from the Challenge Log",
            LootSource.Fight => "from a fight's coffer",
            LootSource.Enemy when enemy != null => $"from {enemy}",
            _ => "source not known"
        };
        var amount = quantity is { } count ? $"{count} " : "";
        var name = string.IsNullOrWhiteSpace(item) ? "item not known" : item;
        return $"Last pickup: {amount}{name} {origin} ({Time(DateTimeOffset.FromUnixTimeMilliseconds(atMs))})";
    }

    private static string Reason(UploadOutcome? outcome) => outcome switch
    {
        UploadOutcome.Retry => "server error",
        UploadOutcome.Unreachable => "server did not respond or asked us to wait",
        UploadOutcome.Drop => "server rejected the records",
        UploadOutcome.EndpointMissing => "upload service unavailable",
        UploadOutcome.Unauthorized => "server refused access",
        UploadOutcome.TooLarge => "batch too large",
        _ => "upload failed"
    };

    private static string Describe(Error error) => error.Problem switch
    {
        Problem.QueueFull => "upload queue full",
        Problem.InvalidRecord => "could not encode a record",
        Problem.PoseRead => "could not read an enemy pose",
        Problem.InvalidPose => "invalid enemy pose",
        _ => Reason(error.Outcome)
    };

    /// <summary>Why nothing is recorded, or null while recording. The Debug tab and the home window say the same.</summary>
    private static string? Off(bool sharing, bool recordedZone, bool ticked, bool otherCopy, bool ready) =>
        !sharing ? "sharing off" : !recordedZone ? "standby" : !ticked ? "zone not ticked" :
        otherCopy ? "another copy recording" : !ready ? "standby" : null;

    internal static string? ZoneName(uint territory, bool ticked) => territory switch
        {
        ForayZones.EurekaAnemos => "Eureka Anemos",
        ForayZones.EurekaPagos => "Eureka Pagos",
        ForayZones.EurekaPyros => "Eureka Pyros",
        ForayZones.EurekaHydatos => "Eureka Hydatos",
        ForayZones.BozjanSouthernFront => "Bozjan Southern Front",
        ForayZones.Zadnor => "Zadnor",
        ForayZones.DelubrumReginae => "Delubrum Reginae",
        ForayZones.SouthHorn => "Occult Crescent South Horn",
        ForayZones.NorthHorn => "Occult Crescent North Horn",
        FieldworkRows.Kugane when ticked => "Kugane",
        ForayZones.RhalgrsReach when ticked => "Rhalgr's Reach",
        _ => null
    };

    /// <summary>The same reason as <see cref="Lines"/>, for a place where only that one is wanted.</summary>
    internal static string? RecordingOff(uint territory, bool sharing, bool ticked, bool ready, bool otherCopy) =>
        Off(sharing, ZoneName(territory, ticked) != null, ticked, otherCopy, ready);

    internal static IEnumerable<string> Lines(uint territory, bool sharing, bool ticked, bool ready, bool otherCopy,
        UploadStatus uploads, Drops drops, Error? poseError = null, Activity activity = default)
    {
        var zone = ZoneName(territory, ticked);
        yield return "Zone: " + (zone ?? "not a recorded zone");
        var off = Off(sharing, zone != null, ticked, otherCopy, ready);
        yield return off == null ? "Recording: on" : $"Recording: off ({off})";

        yield return uploads.LastFailure is { } failure && uploads.LastOutcome != UploadOutcome.Accepted
            ? $"Last upload: failed at {Time(failure.At)} ({Reason(failure.Outcome)})"
            : uploads.LastAcceptedAt is { } at ? $"Last upload: OK at {Time(at)}" : "Last upload: nothing sent yet";
        var dropped = (long)uploads.DroppedQueueFull + uploads.DroppedBulkFull + uploads.DroppedRefused +
                      uploads.DroppedTooLarge + uploads.DroppedInvalid;
        yield return $"Records: {uploads.Accepted} sent, {uploads.Pending + uploads.InFlight} waiting, {dropped} dropped" +
                     (uploads.DroppedInvalid > 0 ? $", {uploads.DroppedInvalid} invalid" : "");
        if (ForayZones.IsBozja(territory))
            yield return $"Bozja drops counted: {drops.Clusters + drops.Fragments + drops.Other} " +
                         $"(clusters {drops.Clusters}, fragments {drops.Fragments}, other {drops.Other})";
        if (ForayZones.IsForayTerritory(territory))
        {
            yield return activity.Kill ?? "Last kill: none yet";
            yield return activity.Pickup ?? "Last pickup: none yet";
        }

        var last = uploads.LastFailure;
        if (uploads.QueueError is { } queue && (last == null || queue.At > last.Value.At))
            last = queue;
        if (poseError is { } pose && (last == null || pose.At > last.Value.At))
            last = pose;
        yield return last is { } error ? $"Errors: {Describe(error)} at {Time(error.At)}" : "Errors: none";
    }
}
