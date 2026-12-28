using System;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Reduce other party members to counts before a notice can be held for matching.</summary>
internal static class NoticeSnapshot
{
    public static Observation Apply(Observation record, Vector3 origin, ReadOnlySpan<Vector3?> others, bool rosterKnown,
        ReadOnlySpan<(int Job, int Level)> who = default)
    {
        if (record.Kind is not (ObservationKind.Loot or ObservationKind.SelfDefeat))
            return record;
        var valid = float.IsFinite(origin.X) && float.IsFinite(origin.Y) && float.IsFinite(origin.Z);
        byte near = 0;
        var farthest = 0f;
        var allSeen = others.Length > 0;
        foreach (var member in others)
        {
            var distance = member is { } point ? Vector3.Distance(origin, point) : float.NaN;
            if (member is { } close && Vector3.DistanceSquared(origin, close) <= 30 * 30)
                near++;
            // A position that was never filled in cannot be a distance on a map.
            if (distance <= 10_000)
                farthest = MathF.Max(farthest, distance);
            else
                allSeen = false;
        }
        int?[][]? each = null;
        if (record.Kind == ObservationKind.SelfDefeat && rosterKnown && valid && others.Length > 0 && who.Length == others.Length)
        {
            each = new int?[others.Length][];
            for (var i = 0; i < others.Length; i++)
            {
                var away = others[i] is { } at ? Vector3.Distance(origin, at) : float.NaN;
                each[i] = [who[i].Job, who[i].Level, away <= 10_000 ? (int)MathF.Ceiling(away) : null];
            }
            // Sorted, so the party list's order is not sent; not in sight goes last.
            Array.Sort(each, static (a, b) => (a[0], a[1], a[2] ?? int.MaxValue).CompareTo((b[0], b[1], b[2] ?? int.MaxValue)));
        }
        return record with
        {
            PartyNear = each,
            PlayerX = valid ? origin.X : null, PlayerY = valid ? origin.Y : null, PlayerZ = valid ? origin.Z : null,
            PartyTotal = rosterKnown ? (byte)(others.Length + 1) : null,
            PartyWithin30 = rosterKnown && valid ? near : null,
            PartyFarthest = rosterKnown && valid && allSeen ? (int)MathF.Ceiling(farthest) : null
        };
    }
}
