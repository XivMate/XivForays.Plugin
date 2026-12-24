#if XIVFORAYS_ROUTE
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

// A walk drawn on the game's own map (docs/ROUTE_ON_MAP.md). Compiled only with -p:RouteOnMap=true, never in a published
// build. Dependency-free, so the format, the passing and the map check can be unit tested.

/// <summary>One numbered stop. LineIndex is the vertex of the line at this stop: the line up to it fades with it.</summary>
internal readonly record struct RoutePoint(float X, float Z, string Number, string Text, int LineIndex);

/// <summary>A walk that passed every check of <see cref="RouteReader"/>. Never changed after it is built.</summary>
internal sealed record RoutePlan(string Name, uint Territory, uint Map, RoutePoint[] Points, Vector2[] Line);

/// <summary>The outcome of reading: the walks, or a plain message why not.</summary>
internal readonly record struct RouteRead(RoutePlan[] Plans, string Error);

/// <summary>On which open map a walk may be drawn.</summary>
internal static class RouteMaps
{
    /// <summary>North Horn below the lake. Same scale and offset as the map above it, so the same coordinates fit.</summary>
    public const uint NorthHornBelow = 1244;

    public static bool SameGround(uint a, uint b) =>
        a == b || a is OverlayZones.NorthHornMap or NorthHornBelow && b is OverlayZones.NorthHornMap or NorthHornBelow;

    /// <summary>The player is on the walk's ground.</summary>
    public static bool Here(RoutePlan plan, uint territory, uint client) =>
        territory != 0 && client != 0 && plan.Territory == territory && SameGround(plan.Map, client);

    /// <summary>The open map is the one the player is on (as for the overlay's marks), and the walk belongs on it.</summary>
    public static bool Shows(RoutePlan plan, uint territory, uint selected, uint current, uint client) =>
        selected == client && (current == 0 || selected == current) && Here(plan, territory, client);
}

/// <summary>
/// Reads one walk or a list of walks: {"v":1,"name":..,"territory":..,"map":..,"points":[{"x":..,"z":..,"n":..,"text":..}],
/// "line":[[x,z],..]}, world coordinates in yalms. Never throws on bad input: it answers with a message.
/// </summary>
internal static class RouteReader
{
    public const int MaxCharacters = 2_000_000;
    public const int MaxPlans = 60;
    public const int MaxPoints = 300;
    public const int MaxLine = 4000;
    public const int MaxName = 60;
    public const int MaxText = 90;

    /// <summary>Further out than any map reaches.</summary>
    public const float MaxCoordinate = 4096f;

    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 8 };

    public static RouteRead Read(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Fail("There is no route in it: it is empty.");
        if (text.Length > MaxCharacters)
            return Fail($"Too big: {text.Length:N0} characters, at most {MaxCharacters:N0}.");
        try
        {
            using var json = JsonDocument.Parse(text.Trim().TrimStart('\uFEFF'), Options);
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
                return new RouteRead([Plan(root, "The route")], "");
            if (root.ValueKind != JsonValueKind.Array)
                return Fail("This is not a route.");
            var count = root.GetArrayLength();
            if (count == 0)
                return Fail("The list of routes is empty.");
            if (count > MaxPlans)
                return Fail($"Too many routes: {count}, at most {MaxPlans}.");
            var plans = new List<RoutePlan>(count);
            foreach (var one in root.EnumerateArray())
                plans.Add(Plan(one, $"Route {plans.Count + 1}"));
            return new RouteRead(plans.ToArray(), "");
        }
        catch (RouteFormatException ex)
        {
            return Fail(ex.Message);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            return Fail("This is not a route: the text is damaged or cut off.");
        }
    }

    private static RouteRead Fail(string message) => new([], message);

    private static RoutePlan Plan(JsonElement e, string which)
    {
        if (e.ValueKind != JsonValueKind.Object)
            throw new RouteFormatException($"{which} is not a route.");
        if (!e.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != 1)
            throw new RouteFormatException($"{which} has another format version (this plugin reads version 1).");
        var name = Text(e, "name", MaxName);
        var territory = Id(e, "territory", which);
        var map = Id(e, "map", which);
        if (!ForayZones.IsForayTerritory(territory))
            throw new RouteFormatException($"{which} is for zone {territory}, which the plugin does not cover.");

        var line = Line(e, which);
        if (!e.TryGetProperty("points", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() is var count && count == 0)
            throw new RouteFormatException($"{which} has no points.");
        if (count > MaxPoints)
            throw new RouteFormatException($"{which} has too many points: {count}, at most {MaxPoints}.");
        var stops = new List<(Vector2 At, string Number, string Text)>(count);
        foreach (var p in list.EnumerateArray())
        {
            var here = $"{which}, point {stops.Count + 1}";
            if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("x", out var x) || !p.TryGetProperty("z", out var z))
                throw new RouteFormatException($"{here}: x or z is missing.");
            var number = stops.Count + 1;
            if (p.TryGetProperty("n", out var n) && (n.ValueKind != JsonValueKind.Number || !n.TryGetInt32(out number) || number is < 0 or > 9999))
                throw new RouteFormatException($"{here}: n is not a whole number from 0 to 9999.");
            stops.Add((At(x, z, here), number.ToString(CultureInfo.InvariantCulture), Text(p, "text", MaxText)));
        }

        // Without a line of its own the walk goes straight from number to number.
        if (line.Length == 0)
            line = stops.ConvertAll(s => s.At).ToArray();
        var points = new RoutePoint[stops.Count];
        var from = 0;
        var corners = new List<Vector2>(line);
        for (var i = 0; i < points.Length; i++)
        {
            from = Corner(corners, from, stops[i].At);
            points[i] = new RoutePoint(stops[i].At.X, stops[i].At.Y, stops[i].Number, stops[i].Text, from);
        }

        return new RoutePlan(name.Length > 0 ? name : which, territory, map, points, corners.ToArray());
    }

    private static Vector2[] Line(JsonElement e, string which)
    {
        if (!e.TryGetProperty("line", out var list) || list.ValueKind == JsonValueKind.Null)
            return [];
        if (list.ValueKind != JsonValueKind.Array)
            throw new RouteFormatException($"{which}: the line is not a list.");
        var count = list.GetArrayLength();
        if (count > MaxLine)
            throw new RouteFormatException($"{which} has too long a line: {count} corners, at most {MaxLine}.");
        var line = new Vector2[count];
        var i = 0;
        foreach (var at in list.EnumerateArray())
        {
            if (at.ValueKind != JsonValueKind.Array || at.GetArrayLength() != 2)
                throw new RouteFormatException($"{which}, corner {i + 1} of the line: two numbers are expected.");
            line[i] = At(at[0], at[1], $"{which}, corner {i + 1} of the line");
            i++;
        }

        return line;
    }

    /// <summary>
    /// The corner of the line that belongs to a stop, never before the stop in front of it; made where the line has none at
    /// that place. A walk that comes past the same place twice must not fade its second half early, so the first pass close
    /// to the stop wins, at its nearest place; else the first pass within the passing distance; else the nearest place.
    /// </summary>
    private static int Corner(List<Vector2> line, int from, Vector2 at)
    {
        if (from >= line.Count - 1)
            return from;
        var best = Nearest(line, from, at, 8f) ?? Nearest(line, from, at, RouteWalk.Near) ?? Nearest(line, from, at, float.MaxValue)!.Value;
        const float same = 0.01f;
        if (Vector2.DistanceSquared(best.At, line[best.Piece]) <= same)
            return best.Piece;
        if (Vector2.DistanceSquared(best.At, line[best.Piece + 1]) > same)
            line.Insert(best.Piece + 1, best.At);
        return best.Piece + 1;
    }

    private static (int Piece, Vector2 At)? Nearest(List<Vector2> line, int from, Vector2 stop, float reach)
    {
        (int, Vector2)? best = null;
        var limit = reach * reach; // Infinity for "anywhere".
        var bestDistance = float.PositiveInfinity;
        for (var i = from; i < line.Count - 1; i++)
        {
            var at = RouteWalk.Closest(stop, line[i], line[i + 1]);
            var distance = Vector2.DistanceSquared(at, stop);
            if (distance > limit)
            {
                if (best != null)
                    break;
                continue;
            }

            if (distance >= bestDistance)
                continue;
            best = (i, at);
            bestDistance = distance;
        }

        return best;
    }

    private static Vector2 At(JsonElement x, JsonElement z, string which)
    {
        if (x.ValueKind != JsonValueKind.Number || z.ValueKind != JsonValueKind.Number ||
            !x.TryGetSingle(out var a) || !z.TryGetSingle(out var b) || !(MathF.Abs(a) <= MaxCoordinate) || !(MathF.Abs(b) <= MaxCoordinate))
            throw new RouteFormatException($"{which}: the position is not on any map.");
        return new Vector2(a, b);
    }

    private static uint Id(JsonElement e, string key, string which) =>
        e.TryGetProperty(key, out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetUInt32(out var value) && value != 0
            ? value
            : throw new RouteFormatException($"{which}: the {key} number is missing.");

    /// <summary>One short line without control characters. Missing is "", never an error.</summary>
    private static string Text(JsonElement e, string key, int limit)
    {
        if (!e.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String)
            return "";
        var text = value.GetString()!;
        var kept = new StringBuilder(Math.Min(text.Length, limit));
        foreach (var rune in text.EnumerateRunes())
        {
            if (kept.Length + rune.Utf16SequenceLength > limit)
                break;
            kept.Append(Rune.IsControl(rune) ? " " : rune.ToString());
        }

        return kept.ToString().Trim();
    }

    private sealed class RouteFormatException(string message) : Exception(message);
}

/// <summary>
/// Which numbers are behind the player. A number is passed within <see cref="Near"/> yalms, in order. Coming near one of the
/// next few instead passes the ones left out, unless the way to the next number leads past it anyway.
/// </summary>
internal sealed class RouteWalk(RoutePlan plan)
{
    public const float Near = 30f;

    /// <summary>So many numbers may be left out at once.</summary>
    public const int MaxSkipped = 2;

    private readonly bool[] held = new bool[plan.Points.Length];
    private Vector2? last;

    public RoutePlan Plan => plan;

    /// <summary>Index of the next number; the number of points when the walk is done.</summary>
    public int Next { get; private set; }

    public bool Done => Next >= plan.Points.Length;

    /// <summary>The line up to this vertex is behind the player.</summary>
    public int LinePassed => Next == 0 ? 0 : plan.Points[Next - 1].LineIndex;

    /// <summary>Yalms to the next number at the last position, -1 when unknown or done.</summary>
    public float Distance => !Done && last is { } at ? Vector2.Distance(at, At(Next)) : -1f;

    /// <summary>A new position. True when a number was passed.</summary>
    public bool Moved(float x, float z)
    {
        if (!float.IsFinite(x) || !float.IsFinite(z))
            return false;
        var at = new Vector2(x, z);
        last = at;
        var end = Math.Min(plan.Points.Length - 1, Next + MaxSkipped);
        for (var i = Next; i <= end; i++)
            held[i] &= IsNear(at, i);
        for (var i = Next; i <= end; i++)
        {
            if (held[i] || !IsNear(at, i) || i > Next && OnTheWay(i))
                continue;
            Next = i + 1;
            Array.Clear(held);
            return true;
        }

        return false;
    }

    /// <summary>
    /// The next number by hand. After a step back the numbers the player stands at wait until the player has left them, or they
    /// would be passed again at once.
    /// </summary>
    public void Step(int by)
    {
        Next = Math.Clamp(Next + by, 0, plan.Points.Length);
        Array.Clear(held);
        if (by >= 0 || last is not { } at)
            return;
        for (var i = Next; i < plan.Points.Length && i <= Next + MaxSkipped; i++)
            held[i] = IsNear(at, i);
    }

    private Vector2 At(int i) => new(plan.Points[i].X, plan.Points[i].Z);

    private bool IsNear(Vector2 at, int i) => Vector2.DistanceSquared(at, At(i)) <= Near * Near;

    /// <summary>The stretch from the last passed number to the next one comes near this later number too.</summary>
    private bool OnTheWay(int later)
    {
        var target = At(later);
        var from = LinePassed;
        var to = plan.Points[Next].LineIndex;
        for (var i = from; i < to; i++)
            if (Vector2.DistanceSquared(target, Closest(target, plan.Line[i], plan.Line[i + 1])) <= Near * Near)
                return true;
        return IsNear(target, Next);
    }

    /// <summary>The place on the piece from a to b that is nearest to p.</summary>
    internal static Vector2 Closest(Vector2 p, Vector2 a, Vector2 b)
    {
        var way = b - a;
        var length = way.LengthSquared();
        var t = length > 0f ? Math.Clamp(Vector2.Dot(p - a, way) / length, 0f, 1f) : 0f;
        return a + way * t;
    }
}
#endif
