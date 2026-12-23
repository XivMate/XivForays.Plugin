using System;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Reduce other party members to counts before a notice can be held for matching.</summary>
internal static class NoticeSnapshot
{
    public static Observation Apply(Observation record, Vector3 origin, ReadOnlySpan<Vector3?> others, bool rosterKnown)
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
        return record with
        {
            PlayerX = valid ? origin.X : null, PlayerY = valid ? origin.Y : null, PlayerZ = valid ? origin.Z : null,
            PartyTotal = rosterKnown ? (byte)(others.Length + 1) : null,
            PartyWithin30 = rosterKnown && valid ? near : null,
            PartyFarthest = rosterKnown && valid && allSeen ? (int)MathF.Ceiling(farthest) : null
        };
    }
}
