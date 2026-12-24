using System;
using System.Collections.Generic;
using System.Numerics;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Where to stand for the waiting points of a pack: the fewest stops that reach all of them, then the stop that reaches
/// the most first, then the shortest way. Points are x/z pairs, at most <see cref="PackWatch.MaxPoints"/>.
/// </summary>
internal sealed class PackPlan
{
    private readonly List<int> sets = new();
    private readonly Dictionary<int, int> need = new();
    private readonly List<Vector2> scratch = new();
    private Vector2[] at = [];
    private float reach;

    /// <summary>0 without points.</summary>
    public int Stops { get; private set; }

    /// <summary>The points of the first stop, and those of the second that the first does not reach, as bits.</summary>
    public int First { get; private set; }
    public int Second { get; private set; }

    /// <summary>The middle of the points of a stop.</summary>
    public Vector2 FirstSpot { get; private set; }
    public Vector2 SecondSpot { get; private set; }

    /// <param name="keep">Points the first stop must reach when that costs no extra stop: the player is waiting there for them.</param>
    public void Make(IReadOnlyList<Vector2> points, float radius, Vector2 player, int keep = 0)
    {
        Stops = First = Second = 0;
        FirstSpot = SecondSpot = default;
        at = [.. points];
        reach = radius;
        need.Clear();
        FindSets();
        var all = (1 << at.Length) - 1;
        if (all == 0)
            return;
        Stops = Need(all);
        First = Choose(all, player, keep, true);
        FirstSpot = Middle(First);
        if (Stops < 2)
            return;
        Second = Choose(all & ~First, FirstSpot, 0, false);
        SecondSpot = Middle(Second);
    }

    /// <summary>
    /// Every largest set of points one spot reaches. Such a spot can always be moved to a point or to where two circles
    /// cross, so only those are tried.
    /// </summary>
    private void FindSets()
    {
        sets.Clear();
        for (var i = 0; i < at.Length; i++)
        {
            Try(at[i]);
            for (var j = i + 1; j < at.Length; j++)
            {
                var d = Vector2.Distance(at[i], at[j]);
                if (d > 2f * reach || d < 1e-4f)
                    continue;
                var mid = (at[i] + at[j]) / 2f;
                var h = MathF.Sqrt(MathF.Max(0f, reach * reach - d * d / 4f));
                var across = new Vector2(-(at[j].Y - at[i].Y), at[j].X - at[i].X) / d;
                Try(mid + across * h);
                Try(mid - across * h);
            }
        }

        void Try(Vector2 spot)
        {
            var set = 0;
            for (var i = 0; i < at.Length; i++)
                if (Vector2.Distance(at[i], spot) <= reach + 1e-2f)
                    set |= 1 << i;
            foreach (var other in sets)
                if ((set & ~other) == 0)
                    return;
            sets.RemoveAll(other => (other & ~set) == 0);
            sets.Add(set);
        }
    }

    /// <summary>The fewest stops that reach all of <paramref name="left"/>.</summary>
    private int Need(int left)
    {
        if (left == 0)
            return 0;
        if (need.TryGetValue(left, out var known))
            return known;
        var best = int.MaxValue;
        var lowest = left & -left;
        foreach (var set in sets)
            if ((set & lowest) != 0)
                best = Math.Min(best, 1 + Need(left & ~set));
        return need[left] = best;
    }

    private int Choose(int left, Vector2 from, int keep, bool lookAhead)
    {
        var stops = Need(left);
        int best = 0, bestCount = 0;
        var bestKeeps = false;
        var bestWay = float.MaxValue;
        foreach (var set in sets)
        {
            var part = set & left;
            if (part == 0 || Need(left & ~part) != stops - 1)
                continue;
            var keeps = (keep & ~part) == 0;
            var count = BitOperations.PopCount((uint)part);
            if (bestKeeps && !keeps || keeps == bestKeeps && count < bestCount)
                continue;
            var spot = Middle(part);
            var way = Vector2.Distance(from, spot);
            if (lookAhead && stops > 1)
                way += Vector2.Distance(spot, Middle(Choose(left & ~part, spot, 0, false)));
            if (keeps == bestKeeps && count == bestCount && way >= bestWay)
                continue;
            (best, bestCount, bestKeeps, bestWay) = (part, count, keeps, way);
        }

        return best;
    }

    private Vector2 Middle(int set)
    {
        scratch.Clear();
        for (var i = 0; i < at.Length; i++)
            if ((set & 1 << i) != 0)
                scratch.Add(at[i]);
        return PackGeometry.EnclosingCircle(scratch).Centre;
    }
}
