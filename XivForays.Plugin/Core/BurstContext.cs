using System;
using System.Collections.Generic;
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
    private const long HistoryMs = 8000;
    private const int HistoryCapacity = 128;
    private readonly List<(Guid Visit, long At, BurstFlags Flags)> markers = [];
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

        markers.RemoveAll(m => now - m.At > HistoryMs);
        if (flags != BurstFlags.None)
        {
            if (markers.Count == HistoryCapacity)
                markers.RemoveAt(0);
            markers.Add((context.VisitId, now, flags));
        }
        return flags;
    }

    public Observation Annotate(Observation record)
    {
        var flags = BurstFlags.None;
        foreach (var marker in markers)
            if (marker.Visit == record.VisitId && Math.Abs(marker.At - record.NoticeMonoMs) <= WindowMs)
                flags |= marker.Flags;
        return record with
        {
            BurstLevelChanged = record.BurstLevelChanged ?? True(flags, BurstFlags.LevelChanged),
            BurstUnsynced = record.BurstUnsynced ?? True(flags, BurstFlags.Unsynced),
            BurstOwnKo = record.BurstOwnKo ?? True(flags, BurstFlags.OwnKo),
            BurstIncompleteRoster = record.BurstIncompleteRoster ?? True(flags, BurstFlags.IncompleteRoster)
        };
    }

    private static bool? True(BurstFlags flags, BurstFlags bit) => (flags & bit) != 0 ? true : null;

    private static bool Incomplete(PlayerContext roster)
    {
        if (roster.GroupSize < 1 || roster.Group.Length != roster.GroupSize - 1)
            return true;
        foreach (var member in roster.Group)
            if (member.Length < 6 || member[3] <= 0 || member[4] <= 0)
                return true;
        return false;
    }

    public void Clear()
    {
        previous = null;
        markers.Clear();
    }
}
