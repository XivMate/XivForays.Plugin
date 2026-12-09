using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

[Flags]
internal enum BurstFlags : byte
{
    None = 0,
    LevelChanged = 1,
    Unsynced = 2,
    OwnKo = 4,
    IncompleteRoster = 8
}

internal sealed class BurstContext
{
    public const long WindowMs = 1000;
    public const int RecordCapacity = 256;
    private const long HistoryMs = 8000;
    private const int HistoryCapacity = 128;
    private readonly List<(Guid Visit, long At, BurstFlags Flags)> markers = [];
    private readonly List<Observation> records = [];
    private readonly Dictionary<Guid, (long From, long Through)> lostMarkers = new();
    private (Guid Visit, uint? Level, bool? Synced, bool? Incomplete)? previous;

    public BurstFlags Observe(Observation context, long now, bool? dead, PlayerContext? roster, bool levelNotice = false)
    {
        var before = previous is { } sample && sample.Visit == context.VisitId ? sample : default;
        var level = context.PlayerElementalLevel;
        var synced = context.PlayerElementalSynced;
        var incomplete = roster == null ? before.Incomplete : Incomplete(roster);
        var flags = BurstFlags.None;
        if (levelNotice || before.Level != null && level != null && before.Level != level)
            flags |= BurstFlags.LevelChanged;
        if (before.Synced == true && synced == false)
            flags |= BurstFlags.Unsynced;
        if (dead == true)
            flags |= BurstFlags.OwnKo;
        if (incomplete == true)
            flags |= BurstFlags.IncompleteRoster;
        previous = (context.VisitId, level ?? before.Level, synced ?? before.Synced, incomplete);

        while (markers.Count > 0 && now - markers[0].At > HistoryMs)
            EvictMarker();
        foreach (var (visit, loss) in lostMarkers)
            if (now - loss.Through > HistoryMs + WindowMs)
                lostMarkers.Remove(visit);
        if (flags != BurstFlags.None)
        {
            if (markers.Count == HistoryCapacity)
                EvictMarker();
            markers.Add((context.VisitId, now, flags));
        }
        return flags;
    }

    public int PendingCount => records.Count;

    public Observation? Hold(Observation record, long now)
    {
        Observation? oldest = null;
        if (records.Count == RecordCapacity)
        {
            oldest = Annotate(records[0], now);
            records.RemoveAt(0);
        }
        records.Add(record);
        return oldest;
    }

    public void Drain(long now, Guid? currentVisit, Action<Observation> emit)
    {
        for (var i = 0; i < records.Count; i++)
        {
            var record = records[i];
            if (currentVisit is { } current ? record.VisitId == current : now - record.NoticeMonoMs <= WindowMs)
                continue;
            emit(Annotate(record, now));
            records.RemoveAt(i--);
        }
    }

    /// <summary>
    /// Sends the held records the predicate accepts now, in hold order, the way <see cref="Drain"/> does (job 1508P: loot
    /// that must be finalized against the ledger before the ledger leaves its scope).
    /// </summary>
    public void DrainWhere(Func<Observation, bool> accept, long now, Action<Observation> emit)
    {
        var taken = records.Where(accept).ToArray();
        records.RemoveAll(r => taken.Contains(r));
        foreach (var record in taken)
            emit(Annotate(record, now));
    }

    /// <summary>
    /// Replaces the held record of this visit and notice ordinal with <paramref name="change"/> of it. False when it is not
    /// held (it already left).
    /// </summary>
    public bool Revise(Guid visit, long ordinal, Func<Observation, Observation> change)
    {
        var at = records.FindIndex(r => r.VisitId == visit && r.NoticeOrdinal == ordinal);
        if (at < 0)
            return false;
        records[at] = change(records[at]);
        return true;
    }

    private void EvictMarker()
    {
        var marker = markers[0];
        markers.RemoveAt(0);
        if (lostMarkers.TryGetValue(marker.Visit, out var lost))
            lostMarkers[marker.Visit] = (lost.From, marker.At);
        else
        {
            if (lostMarkers.Count == HistoryCapacity)
                lostMarkers.Remove(lostMarkers.MinBy(e => e.Value.Through).Key);
            lostMarkers.Add(marker.Visit, (marker.At, marker.At));
        }
    }

    public Observation Annotate(Observation record, long? now = null)
    {
        var flags = BurstFlags.None;
        foreach (var marker in markers)
            if (marker.Visit == record.VisitId && Math.Abs(marker.At - record.NoticeMonoMs) <= WindowMs)
                flags |= marker.Flags;
        var incomplete = now is { } seen && seen - record.NoticeMonoMs <= WindowMs ||
                         lostMarkers.TryGetValue(record.VisitId, out var lost) &&
                         record.NoticeMonoMs >= lost.From - WindowMs && record.NoticeMonoMs <= lost.Through + WindowMs;
        return record with
        {
            BurstLevelChanged = record.BurstLevelChanged ?? True(flags, BurstFlags.LevelChanged),
            BurstUnsynced = record.BurstUnsynced ?? True(flags, BurstFlags.Unsynced),
            BurstOwnKo = record.BurstOwnKo ?? True(flags, BurstFlags.OwnKo),
            BurstIncompleteRoster = record.BurstIncompleteRoster ?? True(flags, BurstFlags.IncompleteRoster),
            BurstIncompleteWindow = incomplete ? true : record.BurstIncompleteWindow
        };
    }

    private static bool? True(BurstFlags flags, BurstFlags bit) => (flags & bit) != 0 ? true : null;

    private static bool Incomplete(PlayerContext roster)
    {
        if (roster.GroupSize < 1 || roster.Group.Length != roster.GroupSize - 1)
            return true;
        foreach (var member in roster.Group)
            if (member.Length < 6 || member[4] <= 0)
                return true;
        return false;
    }

    public void Clear()
    {
        previous = null;
        markers.Clear();
        records.Clear();
        lostMarkers.Clear();
    }
}
