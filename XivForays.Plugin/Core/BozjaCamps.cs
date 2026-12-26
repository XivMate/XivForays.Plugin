using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Prepared on the map tick. Pan and zoom only change which markers are drawn.</summary>
internal sealed class BozjaCamps
{
    public const int Limit = 60;
    private const float Radius = 60f;
    private const float DefaultZoom = 0.25f;

    public static bool Grouped(uint territory, float zoom) =>
        ForayZones.IsLiveCatalogueField(territory) && zoom <= DefaultZoom;

    internal sealed class Camp
    {
        private const int MaxLines = 8;
        private readonly CoveragePoint[] lines = new CoveragePoint[MaxLines];
        private Vector2 sum;
        public Vector2 Seed { get; private set; }
        public Camp? NextInCell { get; private set; }
        public Vector2 Centre => sum / Count;
        public int Count { get; private set; }
        public CoverageStatus Status { get; private set; }
        public bool Greyed { get; private set; }
        public float Distance2 { get; private set; }
        public string Number { get; private set; } = "";

        /// <summary>The most important sign of its places, set by whoever draws them.</summary>
        public HudSign Sign { get; set; }

        /// <summary>The first places of the camp, as many as the hover names.</summary>
        public ReadOnlySpan<CoveragePoint> Lines => lines.AsSpan(0, Math.Min(Count, MaxLines));

        public void Reset(Vector2 seed, Camp? next)
        {
            Seed = seed;
            NextInCell = next;
            sum = Vector2.Zero;
            Count = 0;
            Status = CoverageStatus.Unknown;
            Greyed = true;
        }

        public void Add(MapPoint marker)
        {
            sum += new Vector2(marker.X, marker.Z);
            if (Count < MaxLines)
                lines[Count] = marker.Point!;
            Count++;
            // The status values run from Confirmed through To confirm and Walk-past to Never seen.
            if (marker.Status > Status)
                Status = marker.Status;
            Greyed &= marker.Greyed;
        }

        public void Finish(Vector2 player)
        {
            Distance2 = Vector2.DistanceSquared(Centre, player);
            Number = Count.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Name and level of each place, or the caller's own line for it.</summary>
        public string Tooltip(CollectorSession session, Func<CoveragePoint, string>? line = null)
        {
            var text = new StringBuilder();
            for (var i = 0; i < Math.Min(Count, MaxLines); i++)
            {
                var point = lines[i];
                if (i > 0)
                    text.AppendLine();
                if (line != null)
                {
                    text.Append(line(point));
                    continue;
                }

                var level = session.LevelText(point);
                text.Append(point.Name.Length == 0 ? "Enemy" : point.Name);
                if (level.Length > 0)
                    text.Append("  ").Append(level);
            }
            if (Count > MaxLines)
                text.AppendLine().Append("and ").Append(Count - MaxLines).Append(" more");
            return text.ToString();
        }
    }

    // One fixed seed per camp keeps a chain of sightings from joining distant camps.
    // The grid limits searches to the nine cells that could contain a seed within 60 y.
    private readonly Dictionary<(int X, int Z), Camp> grid = new();
    private readonly List<Camp> camps = new();
    private readonly List<int> priority = new();
    private readonly List<int> confirmed = new();
    private int count;

    /// <summary>All camps of the last tick.</summary>
    public IEnumerable<Camp> All
    {
        get
        {
            for (var i = 0; i < count; i++)
                yield return camps[i];
        }
    }

    public void Clear()
    {
        grid.Clear();
        priority.Clear();
        confirmed.Clear();
        count = 0;
    }

    public void Add(MapPoint marker)
    {
        var location = new Vector2(marker.X, marker.Z);
        var x = (int)MathF.Floor(location.X / Radius);
        var z = (int)MathF.Floor(location.Y / Radius);
        Camp? nearest = null;
        var best = Radius * Radius;
        for (var i = x - 1; i <= x + 1; i++)
        for (var j = z - 1; j <= z + 1; j++)
        {
            grid.TryGetValue((i, j), out var head);
            for (var camp = head; camp != null; camp = camp.NextInCell)
            {
                var d2 = Vector2.DistanceSquared(location, camp.Seed);
                if (d2 > best)
                    continue;
                best = d2;
                nearest = camp;
            }
        }

        if (nearest == null)
        {
            if (count == camps.Count)
                camps.Add(new Camp());
            nearest = camps[count++];
            grid.TryGetValue((x, z), out var previous);
            nearest.Reset(location, previous);
            grid[(x, z)] = nearest;
        }
        nearest.Add(marker);
    }

    private static readonly IComparer<Camp> Nearest = Comparer<Camp>.Create((a, b) =>
    {
        var order = a.Distance2.CompareTo(b.Distance2);
        if (order == 0)
            order = a.Seed.X.CompareTo(b.Seed.X);
        return order != 0 ? order : a.Seed.Y.CompareTo(b.Seed.Y);
    });

    public void Finish(Vector3 player, ReadOnlySpan<MapPoint> points, CollectorSession session)
    {
        var xz = new Vector2(player.X, player.Z);
        for (var i = 0; i < count; i++)
            camps[i].Finish(xz);
        camps.Sort(0, count, Nearest);
        for (var i = 0; i < points.Length; i++)
        {
            ref readonly var marker = ref points[i];
            if (marker.CampMember)
                continue;
            if (marker.Status == CoverageStatus.Confirmed && marker.Point is { } point &&
                !marker.Pending && !marker.Picked && !session.IsOccupied(point))
                confirmed.Add(i);
            else
                priority.Add(i);
        }
    }

    // Reserve space for local observations, pending rings and the picked point before optional catalogue detail.
    public int Select(MapView view, float margin, ReadOnlySpan<MapPoint> points, Span<int> singles,
        Span<Camp> groups, out int singleCount)
    {
        singleCount = SelectSingles(priority, view, margin, points, singles);
        var groupCount = Visible(view, margin, groups[..Math.Min(groups.Length, singles.Length - singleCount)]);
        singleCount += SelectSingles(confirmed, view, margin, points, singles[singleCount..(singles.Length - groupCount)]);
        return groupCount;
    }

    private static int SelectSingles(List<int> indices, MapView view, float margin, ReadOnlySpan<MapPoint> points,
        Span<int> output)
    {
        var used = 0;
        foreach (var i in indices)
        {
            if (used == output.Length)
                break;
            ref readonly var marker = ref points[i];
            if (view.Visible(view.ToScreen(marker.X, marker.Z), margin))
                output[used++] = i;
        }
        return used;
    }

    public int Visible(MapView view, float margin, Span<Camp> output)
    {
        var used = 0;
        for (var i = 0; i < count && used < Math.Min(Limit, output.Length); i++)
        {
            var camp = camps[i];
            if (view.Visible(view.ToScreen(camp.Centre.X, camp.Centre.Y), margin))
                output[used++] = camp;
        }
        return used;
    }
}
