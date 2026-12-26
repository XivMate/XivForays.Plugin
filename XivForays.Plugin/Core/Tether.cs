#if XIVFORAYS_ROUTE
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>How near an enemy in a fight is to giving up. Each step is also drawn thicker, so colour is not the only sign.</summary>
internal enum TetherState : byte
{
    Fine,
    Close,
    AboutToReset
}

/// <summary>One group's numbers, in yalms flat from the spawn place. <see cref="Shown"/> false: no line and no number.</summary>
internal readonly record struct TetherRule(float Limit, float CloseAt, float AboutAt, bool Shown);

/// <summary>
/// Where a pulled enemy gives up: the flat distance (x and z) from its spawn place. ONE table, per zone and enemy group.
/// The figures come from the logs and are checked (jobs 2330-B and 2330-O, outbox/2330-TETHER.md); change them here and
/// nowhere else. A group that is not shown is switched on by its last value.
/// </summary>
internal static class TetherLimits
{
    //                                                limit  close  about  shown
    private static readonly TetherRule Anemos       = new(100f,  70f,  75f, true);
    private static readonly TetherRule Eureka       = new(150f, 105f, 120f, true);
    private static readonly TetherRule FieldAndNight = new(150f, 105f, 120f, true);  // Bozja and Zadnor
    private static readonly TetherRule FourthLegion = new(200f, 140f, 160f, false);
    private static readonly TetherRule Horns        = new(150f, 105f, 120f, false);

    // Bozja and Zadnor by BNpc id, so the client language doesn't matter. The groups are those of the site's enemy list.
    // An id in neither list (sprites, star rank and the rest) is a group we don't know: not shown.
    private static readonly HashSet<uint> FieldAndNightIds =
    [
        // Southern Front: field, then night
        11797, 11798, 11800, 11802, 11803, 11831, 11832, 11833, 11834, 11837, 11838, 11842, 11843, 11844, 11855, 11856,
        11857, 11858, 11861, 11863, 11866, 11867, 11868, 11870, 11871, 11872,
        11816, 11817, 11841, 11850, 11865, 11874,
        // Zadnor: field, then night
        12914, 12915, 12917, 12919, 12921, 12933, 12934, 12935, 12936, 12939, 12944, 12945, 12946, 12954, 12955, 12956,
        12957, 12960, 12965, 12966, 12967, 12969, 12970, 12971,
        12925, 12928, 12943, 12949, 12964, 12973
    ];

    private static readonly HashSet<uint> FourthLegionIds =
    [
        11799, 11801, 11804, 11805, 11830, 11835, 11839, 11854, 11859, 11862,
        12916, 12918, 12922, 12923, 12932, 12937, 12940, 12941, 12953, 12958, 12961, 12962
    ];

    /// <summary>The rule of an enemy. Not shown for every zone that is not named here (raids, the overworld).</summary>
    public static TetherRule Of(uint territory, uint bnpcId) => territory switch
    {
        ForayZones.EurekaAnemos => Anemos,
        ForayZones.EurekaPagos or ForayZones.EurekaPyros or ForayZones.EurekaHydatos => Eureka,
        ForayZones.BozjanSouthernFront or ForayZones.Zadnor =>
            FieldAndNightIds.Contains(bnpcId) ? FieldAndNight : FourthLegionIds.Contains(bnpcId) ? FourthLegion : default,
        ForayZones.SouthHorn or ForayZones.NorthHorn => Horns,
        _ => default
    };
}

/// <summary>One line to draw.</summary>
internal readonly record struct TetherLine(Vector3 Enemy, Vector3 Spawn, float Distance, float Limit, TetherState State)
{
    /// <summary>Yalms left before it gives up.</summary>
    public float Left => Limit - Distance;
}

/// <summary>
/// The reset warning: a line from an enemy in a fight with the player or the party to its spawn place. Only places that are
/// known from the spawn list are used, never where an enemy was first seen. When an enemy lets go (its player falls, it
/// runs home) its target is no longer in the party, so the line is gone. No allocation per frame once warmed up.
/// </summary>
internal sealed class Tether
{
    public const int MaxLines = 5;
    private const int Over = 50;

    private readonly Dictionary<ulong, (Vector3 Spawn, bool HeightKnown, uint BnpcId, TetherRule Rule)> places = new();
    private readonly HashSet<ulong> party = new();
    private readonly TetherLine[] lines = new TetherLine[MaxLines];
    private readonly Dictionary<int, string[]> texts = new();
    private int count;
    private uint territory;

    public ReadOnlySpan<TetherLine> Lines => lines.AsSpan(0, count);

    /// <summary>The places are built again from here on. A raid or a map without a table entry has none.</summary>
    public void Reset(uint zone, uint mapId)
    {
        territory = ForayZones.IsRaid(zone, mapId) || !OverlayZones.IsSupportedFieldMap(zone, mapId) ? 0u : zone;
        places.Clear();
        party.Clear();
        count = 0;
    }

    public void InParty(ulong objectId)
    {
        if (objectId != 0)
            party.Add(objectId);
    }

    /// <summary>Keeps the spawn place of a live enemy, if the spawn list knows it surely.</summary>
    public void Know(ulong objectId, OverlayEnemy enemy)
    {
        if (objectId == 0 || enemy.FateId != 0 || enemy.Match.Point is not { CanGuide: true, Event: false } point ||
            enemy.Match.Kind is not (MatchKind.Layout or MatchKind.LayoutPosition or MatchKind.Position) ||
            point.Status is not (CoverageStatus.Confirmed or CoverageStatus.ToConfirm))
            return;
        var rule = TetherLimits.Of(territory, enemy.BnpcId);
        if (rule.Shown)
            places[objectId] = (new Vector3(point.X, point.Y, point.Z), point.HeightKnown, enemy.BnpcId, rule);
    }

    public void BeginFrame() => count = 0;

    /// <summary>One enemy of this frame. Kept when it is among the <see cref="MaxLines"/> with the fewest yalms left.</summary>
    public void Offer(ulong objectId, uint bnpcId, Vector3 position, ulong targetId, bool dead)
    {
        if (dead || targetId == 0 || !party.Contains(targetId) || !places.TryGetValue(objectId, out var place) ||
            place.BnpcId != bnpcId)
            return;
        var distance = CoverageMatcher.DistanceXz(position.X, position.Z, place.Spawn.X, place.Spawn.Z);
        var spawn = place.HeightKnown ? place.Spawn : place.Spawn with { Y = position.Y };
        var line = new TetherLine(position, spawn, distance, place.Rule.Limit, StateOf(distance, place.Rule));
        var at = count;
        while (at > 0 && lines[at - 1].Left > line.Left)
            at--;
        if (at >= MaxLines)
            return;
        for (var i = Math.Min(count, MaxLines - 1); i > at; i--)
            lines[i] = lines[i - 1];
        lines[at] = line;
        if (count < MaxLines)
            count++;
    }

    public static TetherState StateOf(float distance, TetherRule rule) =>
        distance >= rule.AboutAt ? TetherState.AboutToReset :
        distance >= rule.CloseAt ? TetherState.Close : TetherState.Fine;

    /// <summary>"62 / 150". The strings of a limit are made once.</summary>
    public string Text(float distance, float limit)
    {
        var most = (int)limit;
        if (!texts.TryGetValue(most, out var list))
        {
            texts[most] = list = new string[most + Over + 1];
            for (var i = 0; i < list.Length; i++)
                list[i] = i.ToString(CultureInfo.InvariantCulture) + " / " + most.ToString(CultureInfo.InvariantCulture);
        }

        return list[Math.Clamp((int)distance, 0, list.Length - 1)];
    }

    /// <summary>
    /// Where a number goes so that it covers none of the <paramref name="taken"/> ones: its own spot, else the nearest free
    /// one above or below, else beside. A box is (left, top, right, bottom).
    /// </summary>
    public static Vector4 Free(Vector4 wanted, ReadOnlySpan<Vector4> taken)
    {
        var height = wanted.W - wanted.Y + 2f;
        var width = wanted.Z - wanted.X + 4f;
        for (var column = 0; column <= 2 * MaxLines; column++)
        {
            var dx = ((column + 1) / 2) * (column % 2 == 1 ? width : -width);
            for (var step = 0; step <= 2 * MaxLines; step++)
            {
                var dy = ((step + 1) / 2) * (step % 2 == 1 ? -height : height);
                var box = new Vector4(wanted.X + dx, wanted.Y + dy, wanted.Z + dx, wanted.W + dy);
                if (!Overlaps(box, taken))
                    return box;
            }
        }

        return wanted;
    }

    private static bool Overlaps(Vector4 box, ReadOnlySpan<Vector4> taken)
    {
        foreach (var other in taken)
            if (box.X < other.Z && other.X < box.Z && box.Y < other.W && other.Y < box.W)
                return true;
        return false;
    }
}
#endif
