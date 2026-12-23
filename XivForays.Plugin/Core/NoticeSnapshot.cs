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
        foreach (var member in others)
            if (member is { } point && Vector3.DistanceSquared(origin, point) <= 30 * 30)
                near++;
        return record with
        {
            PlayerX = valid ? origin.X : null, PlayerY = valid ? origin.Y : null, PlayerZ = valid ? origin.Z : null,
            PartyTotal = rosterKnown ? (byte)(others.Length + 1) : null,
            PartyWithin30 = rosterKnown && valid ? near : null
        };
    }
}
