using System;
using System.Collections.Concurrent;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Only keys for the current visit's local confirmations, bounded by CollectorSession.MaxConfirmations.
/// The scan shares a context between enemies, so the track and record kind matter as well as the time.</summary>
internal sealed class ConfirmationUploads
{
    internal readonly record struct Key(Guid Track, ObservationKind Kind, long ObservedAtMs);
    private readonly ConcurrentDictionary<Key, byte> waiting = new();

    public bool Pending => !waiting.IsEmpty;
    public void Watch(Key key) => waiting.TryAdd(key, 0);
    public void Forget(Key key) => waiting.TryRemove(key, out _);
    public void Clear() => waiting.Clear();

    // The upload worker never touches the session or its game-thread collections.
    public void Accepted(ObservationBatch batch)
    {
        if (!Pending)
            return;
        foreach (var record in batch.Observations)
            if (record.EnemyTrackId is { } track)
                Forget(new(track, record.Kind, record.ObservedAtMs));
    }

    public static string Line(uint territory, int count, bool pending, bool hasCoverage)
    {
        if (count == 0)
            return "";
        var prefix = $"{count} confirmed locally, ";
        if (pending)
            return prefix + "uploading";
        return prefix + (ForayZones.IsBozjaField(territory)
            ? "uploaded; no Bozja site map yet, so they stay Confirmed locally"
            : ForayZones.IsOccultCrescent(territory) && !hasCoverage
            ? "uploaded; no spawn map for this field yet, so they stay Confirmed locally"
            : "uploaded. Shows as Confirmed after the next coverage update");
    }
}
