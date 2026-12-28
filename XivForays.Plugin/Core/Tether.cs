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

/// <summary>
/// How the spawn place is known. <see cref="Seen"/>: the game names it (its layout) or it was seen there. <see cref="About"/>:
/// a walker, from the middle of its walk. <see cref="WorkedOut"/>: not seen, the only place it can have come from.
/// </summary>
internal enum TetherMark : byte
{
    Seen,
    About,
    WorkedOut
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
    private static readonly TetherRule Horn         = new(150f, 105f, 120f, true);   // South 3 and up, North 23 and up
    private static readonly TetherRule HornLow      = new(50f,  30f,  38f, true);   // South 1 and 2, and some North kinds

    // North Horn, Knowledge level 20 and 21: it goes by the enemy's own kind (BNpc base id), measured 28 Dec 2026
    // (outbox/2818-LEASH-NORTH.md). Level 22 and up is long. A kind that is not here has no line.
    private static readonly Dictionary<uint, TetherRule> NorthKinds = new()
    {
        [19976] = HornLow, // Crescent Cliffkite, 20
        [20035] = HornLow, // Crescent Rothound, 20
        [20080] = HornLow, // Crescent Rothound, 21
        [19977] = Horn,    // Crescent Urolith, 21
        [19978] = Horn     // Crescent Dhara, 21 (seen past 71)
        // 19980 Crescent Weapon, 20: not measured yet, add its one entry here.
    };

    // Horn places where enemies let go far sooner, cause unknown (28 Dec 2026): no line. x and z in the world.
    // South: any enemy at home in map X 31.0 to 34.4, Y 35.4 to 38. North: enemy 20009 near map 7.1, 18.3.
    private const float BoxWest = 474.5f, BoxEast = 644.4f, BoxNorth = 694.3f, BoxSouth = 824.2f;
    private const uint NorthEnemy = 20009;
    private const float NorthX = -719.3f, NorthZ = -159.8f, NorthYalms = 40f;

    /// <summary>Whether an enemy at home here lets go sooner than any limit says.</summary>
    public static bool TurnsBackSooner(uint territory, uint bnpcId, float x, float z) => territory switch
    {
        ForayZones.SouthHorn => x >= BoxWest && x <= BoxEast && z >= BoxNorth && z <= BoxSouth,
        ForayZones.NorthHorn => bnpcId == NorthEnemy && CoverageMatcher.DistanceXz(x, z, NorthX, NorthZ) <= NorthYalms,
        _ => false
    };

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

    /// <summary>
    /// The rule of an enemy. Not shown for every zone that is not named here (raids, the overworld). In the Horns it goes
    /// by the enemy's Knowledge level (none known means no line), in the North Horn below 22 by the kind.
    /// </summary>
    public static TetherRule Of(uint territory, uint bnpcId, byte level = 0) => territory switch
    {
        ForayZones.EurekaAnemos => Anemos,
        ForayZones.EurekaPagos or ForayZones.EurekaPyros or ForayZones.EurekaHydatos => Eureka,
        ForayZones.BozjanSouthernFront or ForayZones.Zadnor =>
            FieldAndNightIds.Contains(bnpcId) ? FieldAndNight : FourthLegionIds.Contains(bnpcId) ? FourthLegion : default,
        ForayZones.SouthHorn => level >= 3 ? Horn : level >= 1 ? HornLow : default,
        ForayZones.NorthHorn => level >= 22 ? Horn : NorthKinds.GetValueOrDefault(bnpcId),
        _ => default
    };
}

/// <summary>One line to draw.</summary>
internal readonly record struct TetherLine(Vector3 Enemy, Vector3 Spawn, float Distance, float Limit, TetherState State,
    TetherMark Mark = TetherMark.Seen)
{
    /// <summary>Yalms left before it gives up.</summary>
    public float Left => Limit - Distance;
}

/// <summary>
/// The reset warning: a line from an enemy in a fight with the player or the party to its spawn place. The place is, in
/// this order: the spawn list's row for the enemy's layout (the game's own name of a spawn spot, sure even when the pull
/// was not seen); in the Horns the home the game gave while the enemy was calm; else, marked as worked out, the only
/// listed place it can have come from. A place once found is kept for that enemy, also while it is out of view. A home
/// read in a fight is never used: it is where the enemy was dragged to. When an enemy lets go (its player falls, it
/// runs home) its target is no longer in the party, so the line is gone. No allocation per frame once warmed up.
/// </summary>
internal sealed class Tether
{
    public const int MaxLines = 5;
    private const int Over = 50;
    private const int MostPlaces = 4096;
    /// <summary>Homes this close together are one spot: the game gave them where enemies were dragged past.</summary>
    private const float SharedYalms = 1f;
    /// <summary>A calm enemy of the same kind this close to a place is standing on it.</summary>
    private const float StandingYalms = 5f;

    private readonly record struct Place(Vector3 Spawn, bool HeightKnown, uint BnpcId, uint LayoutId, TetherRule Rule,
        TetherMark Mark, string? Key);

    private readonly Dictionary<ulong, Place> places = new();
    private readonly HashSet<ulong> party = new();
    private readonly TetherLine[] lines = new TetherLine[MaxLines];
    private readonly Dictionary<(int, TetherMark), string[]> texts = new();
    private int count;
    private uint territory;

    public ReadOnlySpan<TetherLine> Lines => lines.AsSpan(0, count);

    /// <summary>The figures of the zone's list from our server; null: the table in the plugin.</summary>
    public LeashRules? Rules { get; set; }

    private TetherRule RuleOf(uint bnpcId, byte level) =>
        territory == 0 ? default : Rules?.Of(bnpcId, level) ?? TetherLimits.Of(territory, bnpcId, level);

    private bool Sooner(uint bnpcId, float x, float z) =>
        Rules?.TurnsBackSooner(bnpcId, x, z) ?? TetherLimits.TurnsBackSooner(territory, bnpcId, x, z);

    /// <summary>
    /// The party is read again from here on. The places stay while the zone does. A raid or a map without a table entry
    /// has none.
    /// </summary>
    public void Reset(uint zone, uint mapId)
    {
        var next = ForayZones.IsRaid(zone, mapId) || !OverlayZones.IsSupportedFieldMap(zone, mapId) ? 0u : zone;
        if (next != territory || places.Count > MostPlaces)
            places.Clear();
        territory = next;
        party.Clear();
        count = 0;
    }

    public void InParty(ulong objectId)
    {
        if (objectId != 0)
            party.Add(objectId);
    }

    /// <summary>
    /// Finds and keeps the spawn place of a live enemy. <paramref name="homeAllowed"/>: the list is loaded and the enemy is
    /// not one of events only, so in the Horns the game's home may stand in. <paramref name="file"/> and
    /// <paramref name="live"/> are the spawn list and the living enemies, for a place worked out.
    /// </summary>
    public void Know(ulong objectId, OverlayEnemy enemy, bool homeAllowed = false, CoverageSnapshot? file = null,
        IReadOnlyCollection<OverlayEnemy>? live = null)
    {
        if (objectId == 0)
            return;
        var had = places.TryGetValue(objectId, out var kept);
        // Another enemy took the object id.
        if (had && (kept.BnpcId != enemy.BnpcId || kept.LayoutId != enemy.LayoutId))
            had = !places.Remove(objectId);
        if (enemy.FateId != 0 || enemy.Match.Point is { Event: true })
        {
            places.Remove(objectId);
            return;
        }

        var rule = RuleOf(enemy.BnpcId, enemy.Level);
        var calmHome = enemy.HomeReadInFight ? null : enemy.Home;
        if (!rule.Shown || calmHome is { } at && Sooner(enemy.BnpcId, at.X, at.Z))
        {
            places.Remove(objectId); // the list's figures may have changed during the visit
            return;
        }

        if (had && kept.Rule != rule)
            places[objectId] = kept = kept with { Rule = rule };

        Place found;
        if (Listed(enemy) is { } point)
            found = new(new Vector3(point.X, point.Y, point.Z), point.HeightKnown, enemy.BnpcId, enemy.LayoutId, rule,
                point.WorkedOut || point.Status == CoverageStatus.WalkPast ? TetherMark.About : TetherMark.Seen, point.Key);
        else if (homeAllowed && ForayZones.IsOccultCrescent(territory) && calmHome is { } home &&
                 !SharedHome(enemy, home, live) && NearAKnownPlace(file, enemy.BnpcId, home, rule.Limit))
            found = new(home, true, enemy.BnpcId, enemy.LayoutId, rule, TetherMark.Seen, null);
        else if (had && kept.Mark != TetherMark.WorkedOut)
            return;
        else if (had)
        {
            // Another one of its kind stands on the place it was thought to come from: it is not from there.
            if (Stands(live, enemy, kept.Key, kept.Spawn))
                places.Remove(objectId);
            return;
        }
        else if (WorkedOut(enemy, file, live, rule.Limit) is { } only)
            found = new(new Vector3(only.X, only.Y, only.Z), only.HeightKnown, enemy.BnpcId, enemy.LayoutId, rule,
                TetherMark.WorkedOut, only.Key);
        else
            return;

        if (Sooner(enemy.BnpcId, found.Spawn.X, found.Spawn.Z))
            places.Remove(objectId);
        else
            places[objectId] = found;
    }

    // The row the enemy is matched to. A match by position leans on the anchor: not one read in a fight.
    private static CoveragePoint? Listed(OverlayEnemy enemy) =>
        enemy.Match is { Point: { CanGuide: true } point } &&
        (enemy.Match.Kind == MatchKind.Layout ||
         enemy.Match.Kind is MatchKind.LayoutPosition or MatchKind.Position && !enemy.HomeReadInFight) &&
        point.Status is CoverageStatus.Confirmed or CoverageStatus.ToConfirm or CoverageStatus.WalkPast
            ? point
            : null;

    private static bool SharedHome(OverlayEnemy enemy, Vector3 home, IReadOnlyCollection<OverlayEnemy>? live)
    {
        if (live == null)
            return false;
        foreach (var other in live)
            if (other.TrackId != enemy.TrackId && other.Home is { } at &&
                CoverageMatcher.DistanceXz(at.X, at.Z, home.X, home.Z) <= SharedYalms)
                return true;
        return false;
    }

    // True too when the list has no place of this kind at all: then there is nothing to hold the home against.
    private static bool NearAKnownPlace(CoverageSnapshot? file, uint bnpcId, Vector3 home, float yalms)
    {
        var rows = file?.WithBnpc(bnpcId) ?? [];
        foreach (var row in rows)
            if (CoverageMatcher.DistanceXz(row.X, row.Z, home.X, home.Z) <= yalms)
                return true;
        return rows.Length == 0;
    }

    private static bool Stands(IReadOnlyCollection<OverlayEnemy>? live, OverlayEnemy enemy, string? key, Vector3 spot)
    {
        if (live == null)
            return false;
        foreach (var other in live)
            if (other.TrackId != enemy.TrackId && other.BnpcId == enemy.BnpcId &&
                (other.Match.Point?.Key == key ||
                 !other.InCombat && CoverageMatcher.DistanceXz(other.Position.X, other.Position.Z, spot.X, spot.Z) <=
                 StandingYalms))
                return true;
        return false;
    }

    /// <summary>
    /// The only listed place a fighting enemy can have come from, or null: none or several. A layout the list knows holds
    /// it to that layout's spots, and a spot of another layout is never it. Height does not decide (listed heights are
    /// too rough: with them a wrong place was often the only one left).
    /// </summary>
    private static CoveragePoint? WorkedOut(OverlayEnemy enemy, CoverageSnapshot? file,
        IReadOnlyCollection<OverlayEnemy>? live, float limit)
    {
        if (!enemy.InCombat || file == null || file.OnlyInEvents(enemy.BnpcId) || file.NotShown(enemy.BnpcId))
            return null;
        var layout = file.WithLayout(enemy.LayoutId);
        CoveragePoint? only = null;
        foreach (var row in layout.Length > 0 ? layout : file.WithBnpc(enemy.BnpcId))
        {
            if (row.BnpcId != enemy.BnpcId || row.Event || !row.CanGuide ||
                layout.Length == 0 && enemy.LayoutId != 0 && row.LayoutId != 0 ||
                CoverageMatcher.DistanceXz(row.X, row.Z, enemy.Position.X, enemy.Position.Z) > limit ||
                Stands(live, enemy, row.Key, new Vector3(row.X, row.Y, row.Z)))
                continue;
            if (only != null)
                return null;
            only = row;
        }

        return only;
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
        var line = new TetherLine(position, spawn, distance, place.Rule.Limit, StateOf(distance, place.Rule), place.Mark);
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

    /// <summary>"62 / 150", a walker "~62 / 150", a place worked out "62 / 150 ?". The strings of a limit are made once.</summary>
    public string Text(float distance, float limit, TetherMark mark = TetherMark.Seen)
    {
        var most = (int)limit;
        if (!texts.TryGetValue((most, mark), out var list))
        {
            texts[(most, mark)] = list = new string[most + Over + 1];
            var before = mark == TetherMark.About ? "~" : "";
            var after = mark == TetherMark.WorkedOut ? " ?" : "";
            for (var i = 0; i < list.Length; i++)
                list[i] = before + i.ToString(CultureInfo.InvariantCulture) + " / " +
                          most.ToString(CultureInfo.InvariantCulture) + after;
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
