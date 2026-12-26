using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

// Collector overlay "Pack watch": the maintainer's workflow of killing a pack, standing where every spawn point of
// the pack is in range, and waiting until all of them have respawned. Dependency-free so it can be unit tested.

/// <summary>Horizontal (x/z) geometry of the pack: enclosing circle, the common safe area and the way into it.</summary>
internal static class PackGeometry
{
    /// <summary>
    /// The minimum enclosing circle of the points (incremental Welzl, exact for the small sets used here). Points are
    /// x/z pairs. An empty set gives radius -1.
    /// </summary>
    public static (Vector2 Centre, float Radius) EnclosingCircle(IReadOnlyList<Vector2> points)
    {
        if (points.Count == 0)
            return (Vector2.Zero, -1f);
        var c = points[0];
        var r = 0f;
        for (var i = 1; i < points.Count; i++)
        {
            if (Inside(points[i], c, r))
                continue;
            c = points[i];
            r = 0f;
            for (var j = 0; j < i; j++)
            {
                if (Inside(points[j], c, r))
                    continue;
                c = (points[i] + points[j]) / 2f;
                r = Vector2.Distance(points[i], points[j]) / 2f;
                for (var k = 0; k < j; k++)
                {
                    if (Inside(points[k], c, r))
                        continue;
                    (c, r) = Circumcircle(points[i], points[j], points[k]);
                }
            }
        }

        return (c, r);
    }

    private static bool Inside(Vector2 p, Vector2 c, float r) => Vector2.Distance(p, c) <= r + 1e-3f;

    private static (Vector2, float) Circumcircle(Vector2 a, Vector2 b, Vector2 c)
    {
        var d = 2f * (a.X * (b.Y - c.Y) + b.X * (c.Y - a.Y) + c.X * (a.Y - b.Y));
        if (MathF.Abs(d) < 1e-6f)
        {
            // Collinear: the widest pair decides.
            var ab = Vector2.Distance(a, b);
            var ac = Vector2.Distance(a, c);
            var bc = Vector2.Distance(b, c);
            return ab >= ac && ab >= bc ? ((a + b) / 2f, ab / 2f) : ac >= bc ? ((a + c) / 2f, ac / 2f) : ((b + c) / 2f, bc / 2f);
        }

        var a2 = a.LengthSquared();
        var b2 = b.LengthSquared();
        var c2 = c.LengthSquared();
        var centre = new Vector2(
            (a2 * (b.Y - c.Y) + b2 * (c.Y - a.Y) + c2 * (a.Y - b.Y)) / d,
            (a2 * (c.X - b.X) + b2 * (a.X - c.X) + c2 * (b.X - a.X)) / d);
        return (centre, MathF.Max(Vector2.Distance(centre, a), MathF.Max(Vector2.Distance(centre, b), Vector2.Distance(centre, c))));
    }

    /// <summary>True when one spot is within the radius of every point (the circles intersect).</summary>
    public static bool Coverable(IReadOnlyList<Vector2> points, float radius) =>
        points.Count > 0 && EnclosingCircle(points).Radius <= radius;

    public static bool InAll(IReadOnlyList<Vector2> points, Vector2 at, float radius)
    {
        foreach (var p in points)
            if (Vector2.Distance(p, at) > radius + 1e-3f)
                return false;
        return true;
    }

    /// <summary>
    /// How far from <paramref name="inside"/> (a spot inside the safe area) the edge of the area is in a direction
    /// (unit vector): the nearest exit over all circles. The area is convex, so this traces its outline.
    /// </summary>
    public static float EdgeDistance(IReadOnlyList<Vector2> points, Vector2 inside, Vector2 direction, float radius)
    {
        var best = float.MaxValue;
        foreach (var p in points)
        {
            var w = p - inside;
            var along = Vector2.Dot(direction, w);
            var disc = radius * radius - w.LengthSquared() + along * along;
            var exit = disc <= 0 ? 0f : along + MathF.Sqrt(disc);
            best = MathF.Min(best, MathF.Max(0f, exit));
        }

        return best == float.MaxValue ? 0f : best;
    }

    /// <summary>Fills <paramref name="outline"/> with the safe area outline (as many points as the span holds).</summary>
    public static void Outline(IReadOnlyList<Vector2> points, Vector2 inside, float radius, Span<Vector2> outline)
    {
        for (var i = 0; i < outline.Length; i++)
        {
            var angle = i * MathF.Tau / outline.Length;
            var direction = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            outline[i] = inside + direction * EdgeDistance(points, inside, direction, radius);
        }
    }

    /// <summary>
    /// The walk from the player into the safe area, straight towards the best spot: 0 when already inside. The
    /// direction is the compass word of the walk.
    /// </summary>
    public static float MoveInto(IReadOnlyList<Vector2> points, Vector2 centre, float radius, Vector2 player)
    {
        if (InAll(points, player, radius))
            return 0f;
        var away = player - centre;
        var length = away.Length();
        if (length < 1e-3f)
            return 0f;
        var edge = EdgeDistance(points, centre, away / length, radius);
        return MathF.Max(0f, length - edge);
    }

    /// <summary>The two points furthest apart (indices), for the "cannot cover from one spot" advice.</summary>
    public static (int A, int B, float Distance) FarthestPair(IReadOnlyList<Vector2> points)
    {
        var best = (A: -1, B: -1, Distance: -1f);
        for (var i = 0; i < points.Count; i++)
        for (var j = i + 1; j < points.Count; j++)
        {
            var d = Vector2.Distance(points[i], points[j]);
            if (d > best.Distance)
                best = (i, j, d);
        }

        return best;
    }

    /// <summary>
    /// The outline of the intersection of the circles (radius <paramref name="radius"/> round each point): the area
    /// from where every point is within the radius. Convex, traced from the centre of the enclosing circle (which lies
    /// inside it whenever it is not empty). False and nothing written when the intersection is empty (or no points).
    /// Coincident points and circles that do not cut the area (nested) leave the outline unchanged.
    /// </summary>
    public static bool IntersectionOutline(IReadOnlyList<Vector2> points, float radius, Span<Vector2> outline, out Vector2 inside)
    {
        var (centre, mec) = EnclosingCircle(points);
        inside = centre;
        if (mec < 0 || mec > radius + 1e-3f)
            return false;
        Outline(points, centre, radius, outline);
        return true;
    }
}

/// <summary>Why a pack point left the waiting set.</summary>
internal enum PackOutcome : byte
{
    Pending,
    Respawned,

    /// <summary>The point was already Confirmed when killed: not waited for, counted as "already done".</summary>
    AlreadyDone,
    ConditionEnded,
    TimedOut
}

/// <summary>One killed spawn point of the pack.</summary>
internal sealed class PackPoint
{
    public required string Key { get; init; }
    /// <summary>Keep the death for late attribution and matching even after its countdown leaves the list.</summary>
    public OverlayDeath? Death { get; init; }
    public string Name { get; init; } = "";
    public uint BnpcId { get; init; }
    /// <summary>Where it respawns: the matched row, else the enemy's home, else the death spot (<see cref="SpawnAnchor"/>).</summary>
    public Vector3 Anchor { get; init; }

    public bool HeightKnown { get; init; } = true;
    public AnchorSource Source { get; init; }

    /// <summary>A walk-past row or the death spot: drawn as a hollow ring.</summary>
    public bool Approximate => Source is AnchorSource.RowApproximate or AnchorSource.DeathSpot;

    public string Condition { get; init; } = "";

    /// <summary>The point was already Confirmed when it was killed: its respawn adds nothing.</summary>
    public bool AlreadyDone { get; init; }

    public long DiedAtMs { get; init; }
    public PackOutcome Outcome { get; set; }
    public long ResolvedAtMs { get; set; }

    /// <summary>Its respawn would count as seen from where the player stands (refilled by <see cref="PackWatch.Status"/>).</summary>
    public bool InRange { get; set; }

    /// <summary>The enemy that came back here.</summary>
    public Guid? RespawnTrackId { get; set; }

    /// <summary>Its respawn was confirmed once. Kept, because a local confirmation leaves when the public file has it.</summary>
    public bool Confirmed { get; set; }

    /// <summary>The player was beyond the keep-within radius when it respawned.</summary>
    public bool OutOfRangeAtRespawn { get; set; }

    /// <summary>Why it was dropped ("day", "night", "weather over", "FATE over", "5 min"), "" while not dropped.</summary>
    public string DropReason { get; set; } = "";
}

/// <summary>The status of the pack for the window and the screen text.</summary>
internal readonly record struct PackStatus(
    string Line,
    string Detail,
    int Pending,
    bool HasSpot,
    Vector2 Spot,
    bool AllInRange,
    bool Done,
    bool InArea = false,
    bool Partial = false,
    Vector2 SecondSpot = default,
    string Tag = "",
    string SecondTag = "")
{
    // A struct can be zero-initialized even when its constructor requires text.
    public string Line { get => field ?? ""; init; } = Line;
    public string Detail { get => field ?? ""; init; } = Detail;
    public string Tag { get => field ?? ""; init; } = Tag;
    public string SecondTag { get => field ?? ""; init; } = SecondTag;
    public static PackStatus Empty => default;
}

/// <summary>
/// The set of recently killed spawn points waiting for their respawn. A point leaves the
/// waiting set when it respawns, when its condition ends, or after 5 minutes. A kill after the whole pack resolved
/// starts a new pack.
/// </summary>
internal sealed class PackWatch
{
    public const long KeepMs = 5 * 60 * 1000;

    /// <summary>A respawn without a local confirmation counts as missed only after this grace (the record can lag).</summary>
    public const long ConfirmGraceMs = 3000;

    public const int MaxPoints = 16;
    public const float DefaultRadius = 60f;

    /// <summary>In place of the seconds until the next one is back: the player doesn't want to be told times.</summary>
    public const int NotTold = -2;
    public const float MinRadius = 50f;
    public const float MaxRadius = 80f;

    /// <summary>
    /// Some enemies come back beside their last spot under the same layout id. Nine Lightning Sprites of the Southern
    /// Front, all killed and seen coming back on 24 December 2026: 0.4 to 8.9 yalms beside it.
    /// </summary>
    public const float BirthMarginYalms = 9f;

    /// <summary>
    /// Farthest a spot of one layout id moved between respawns in records of a month: 0 to 18 yalms, then nothing up to
    /// 22. Beyond it the id belongs to several places.
    /// </summary>
    public const float SameLayoutYalms = 20f;

    /// <summary>The plan is made again after this many yalms, or when the waiting points change.</summary>
    public const float ReplanYalms = 5f;

    /// <summary>How far a spot may be to count as in range: the chosen radius less the margin.</summary>
    public static float Reach(float radius) => radius - BirthMarginYalms;

    private readonly List<PackPoint> points = new();
    private readonly List<Vector2> scratch = new();
    private readonly List<PackPoint> scratchPoints = new();
    private readonly List<Vector2> areaXz = new();
    private readonly PackPlan plan = new();
    private readonly List<PackPoint> planned = new();
    private float plannedRadius;
    private Vector2 plannedFrom;

    public IReadOnlyList<PackPoint> Points => points;

    public void Clear() => points.Clear();

    public void KeepOwnAndParty()
    {
        for (var i = points.Count - 1; i >= 0; i--)
            if (points[i].Death is { OwnOrParty: false } death)
            {
                death.InPack = false; // a late party link can still bring this death back
                points.RemoveAt(i);
            }
    }

    public int PendingCount
    {
        get
        {
            var n = 0;
            foreach (var p in points)
                if (p.Outcome == PackOutcome.Pending)
                    n++;
            return n;
        }
    }

    /// <summary>A kill at a matched spawn point or an unmatched kill keyed by its track.</summary>
    public void Killed(PackPoint point)
    {
        if (PendingCount == 0)
            points.Clear(); // the previous pack is finished: a new one starts
        if (point.AlreadyDone && points.Count >= MaxPoints)
            return; // never displace a waiting point for a completed one
        points.RemoveAll(p => p.Key == point.Key);
        point.Outcome = point.AlreadyDone ? PackOutcome.AlreadyDone : PackOutcome.Pending;
        if (points.Count >= MaxPoints)
            points.RemoveAt(0);
        points.Add(point);
    }

    /// <summary>
    /// Prefer the row, then the same layout id, then the closest unmatched kill. One new track can fill only one spot.
    /// </summary>
    /// <param name="ownsLayout">No other enemy alive has this layout id, so it can only be the one that died.</param>
    /// <param name="born">It was seen coming into being, so it is no old neighbour that came into view.</param>
    public PackPoint? MatchRespawn(OverlayEnemy enemy, bool ownsLayout, bool born = false)
    {
        PackPoint? nearest = null;
        var best = float.MaxValue;
        var bestSameLayout = false;
        foreach (var p in points)
        {
            if (p.Outcome != PackOutcome.Pending || p.BnpcId != enemy.BnpcId || p.DiedAtMs >= enemy.FirstSeenAtMs ||
                p.Death?.TrackId == enemy.TrackId)
                continue;
            var distance = CoverageMatcher.DistanceXz(p.Anchor.X, p.Anchor.Z, enemy.Anchor.X, enemy.Anchor.Z);
            // The row can lie beside the home the dead one had.
            var home = p.Death?.Home ?? p.Anchor;
            var moved = MathF.Min(distance, CoverageMatcher.DistanceXz(home.X, home.Z, enemy.Anchor.X, enemy.Anchor.Z));
            if (moved > SameLayoutYalms)
                continue; // another place, also under the same row or layout id
            if (p.Key == enemy.Match.Point?.Key)
                return p;
            if (p.Death is not { } death)
                continue;
            var sameLayout = enemy.LayoutId != 0 && death.LayoutId == enemy.LayoutId && (born || ownsLayout);
            if (!sameLayout && (bestSameLayout || death.PointKey != null || distance > OverlayRates.MatchYalms))
                continue;
            if (sameLayout)
                distance = moved;
            if (sameLayout == bestSameLayout && distance >= best)
                continue;
            nearest = p;
            best = distance;
            bestSameLayout = sameLayout;
        }

        return nearest;
    }

    /// <summary>The coming back of this enemy was watched well enough to count, so its point is confirmed.</summary>
    public void Watched(Guid track)
    {
        foreach (var p in points)
            p.Confirmed |= p.RespawnTrackId == track;
    }

    /// <summary>The point's enemy is up again.</summary>
    public void Respawned(string key, long nowMs, float playerDistance, float radius, OverlayEnemy? enemy = null)
    {
        foreach (var p in points)
            if (p.Key == key && p.Outcome == PackOutcome.Pending)
            {
                p.Outcome = PackOutcome.Respawned;
                p.ResolvedAtMs = nowMs;
                p.OutOfRangeAtRespawn = playerDistance > radius;
                p.RespawnTrackId = enemy?.TrackId;
            }
    }

    /// <summary>Drops points whose condition ended or that waited 5 minutes.</summary>
    public void Expire(long nowMs, Func<PackPoint, bool> conditionHolds) => Expire(nowMs, conditionHolds, null);

    /// <summary>
    /// Drops points whose condition ended (at once, on the first tick it no longer holds) or that waited 5 minutes. A
    /// dropped point is never counted as missed. <paramref name="reason"/> words why its condition ended (default from
    /// the condition text alone).
    /// </summary>
    public void Expire(long nowMs, Func<PackPoint, bool> conditionHolds, Func<PackPoint, string>? reason)
    {
        foreach (var p in points)
        {
            if (p.Outcome != PackOutcome.Pending)
                continue;
            if (nowMs - p.DiedAtMs > KeepMs)
            {
                p.Outcome = PackOutcome.TimedOut;
                p.ResolvedAtMs = nowMs;
                p.DropReason = "5 min";
            }
            else if (!conditionHolds(p))
            {
                p.Outcome = PackOutcome.ConditionEnded;
                p.ResolvedAtMs = nowMs;
                p.DropReason = reason?.Invoke(p) ?? EndReason(p.Condition, null);
            }
        }
    }

    /// <summary>
    /// Why a condition no longer holds, in a word: a night enemy at day says "day", a day enemy at night "night", a
    /// weather enemy "weather over", a FATE enemy "FATE over". <paramref name="nightNow"/> null: not known.
    /// </summary>
    public static string EndReason(string condition, bool? nightNow)
    {
        if (!SpawnCondition.TryParse(condition, out var parsed))
            return "condition over";
        if (parsed.Night is { } wantNight && (nightNow == null ? parsed.Weathers == null : nightNow != wantNight))
            return wantNight ? "day" : "night";
        if (parsed.Weathers != null)
            return "weather over";
        return parsed.Fate ? "FATE over" : "condition over";
    }

    /// <summary>
    /// The status lines. <paramref name="confirmed"/> says whether a respawned point is Confirmed now (locally or in
    /// the coverage); <paramref name="nextSeconds"/> is the soonest estimated respawn of the waiting points (-1 unknown, <see cref="NotTold"/>: the player wants no times).
    /// </summary>
    public PackStatus Status(Vector3 player, float radius, long nowMs, Func<PackPoint, bool> confirmed, int nextSeconds)
    {
        areaXz.Clear();
        if (points.Count == 0)
            return PackStatus.Empty;
        scratch.Clear();
        scratchPoints.Clear();
        var inRange = 0;
        foreach (var p in points)
        {
            if (p.Outcome != PackOutcome.Pending)
                continue;
            scratch.Add(new Vector2(p.Anchor.X, p.Anchor.Z));
            scratchPoints.Add(p);
            p.InRange = DistanceTo(p, player) <= radius;
            if (p.InRange)
                inRange++;
        }

        var missed = new StringBuilder();
        var missedCount = 0;
        int respawned = 0, newlyConfirmed = 0, alreadyDone = 0, dropped = 0;
        foreach (var p in points)
        {
            switch (p.Outcome)
            {
                case PackOutcome.AlreadyDone:
                    alreadyDone++;
                    break;
                case PackOutcome.Respawned:
                    respawned++;
                    if (confirmed(p))
                        newlyConfirmed++;
                    else if (nowMs - p.ResolvedAtMs > ConfirmGraceMs)
                    {
                        missedCount++;
                        missed.Append(missed.Length == 0 ? "" : ", ").Append(NameOf(p));
                    }

                    break;
                case PackOutcome.ConditionEnded:
                case PackOutcome.TimedOut:
                    // Never missed: the point is out of the pack and named once in the dropped list.
                    dropped++;
                    break;
            }
        }

        var missedText = missedCount == 0 ? "" : missedCount.ToString(CultureInfo.InvariantCulture) + " missed: " + missed;
        if (dropped > 0)
            missedText += (missedText.Length > 0 ? " | " : "") + DroppedText();
        var pending = scratch.Count;
        var approximate = 0;
        var deathSpots = 0;
        foreach (var p in scratchPoints)
        {
            if (p.Approximate)
                approximate++;
            if (p.Source == AnchorSource.DeathSpot)
                deathSpots++;
        }

        if (approximate > 0)
            missedText += (missedText.Length > 0 ? " | " : "") + approximate.ToString(CultureInfo.InvariantCulture) +
                          (deathSpots == approximate ? " approximate (death spot)" : " approximate");
        var total = points.Count - alreadyDone;
        if (pending == 0)
        {
            if (total == 0)
                return PackStatus.Empty;
            var line = "All good: " + respawned.ToString(CultureInfo.InvariantCulture) + " of " + total.ToString(CultureInfo.InvariantCulture) +
                       " respawned, " + newlyConfirmed.ToString(CultureInfo.InvariantCulture) + " confirmed, " +
                       alreadyDone.ToString(CultureInfo.InvariantCulture) + " already done." +
                       (missedCount > 0 ? "" : respawned > newlyConfirmed ? " Checking." : " Move on.");
            return new PackStatus(line, missedText, 0, false, default, false, true);
        }

        var playerXz = new Vector2(player.X, player.Z);
        Plan(radius, playerXz);
        var centre = plan.FirstSpot;
        var wait = nextSeconds == NotTold ? "" : nextSeconds < 0 ? "next unknown" : nextSeconds == 0 ? "next due now" : "next in ~" + RespawnText.Clock(nextSeconds);
        if (plan.Stops > 1)
        {
            var inArea = true;
            for (var i = 0; i < scratch.Count; i++)
                if ((plan.First & 1 << i) != 0)
                {
                    areaXz.Add(scratch[i]);
                    inArea &= scratchPoints[i].InRange;
                }

            var tag = StopText(1, plan.First);
            var line = tag + Waiting(wait);
            if (!inArea)
            {
                line = tag + MoveText(areaXz, centre, radius, playerXz);
            }

            return new PackStatus(line, missedText, pending, true, centre, false, false, inArea, true, plan.SecondSpot, tag,
                StopText(2, plan.Second));
        }

        areaXz.AddRange(scratch);
        if (inRange < pending)
        {
            var line = "Pack watch: in range of " + inRange.ToString(CultureInfo.InvariantCulture) + "/" + pending.ToString(CultureInfo.InvariantCulture) +
                       MoveText(scratch, centre, radius, playerXz);
            return new PackStatus(line, missedText, pending, true, centre, false, false, Tag: "Best spot");
        }

        return new PackStatus("In range of all " + pending.ToString(CultureInfo.InvariantCulture) + Waiting(wait), missedText,
            pending, true, centre, true, false, true, Tag: "Best spot");
    }

    private static string Waiting(string wait) => wait.Length == 0 ? ", waiting" : ", waiting: " + wait;

    // The plan is flat, in range counts height: at the best spot no step helps with a point far above or below.
    private static string MoveText(IReadOnlyList<Vector2> area, Vector2 centre, float radius, Vector2 player)
    {
        var to = centre - player;
        return to.Length() < 1.5f ? ", the rest is too far above or below" :
            ", move " + MathF.Max(1f, MathF.Ceiling(PackGeometry.MoveInto(area, centre, radius, player))).ToString("0", CultureInfo.InvariantCulture) +
            " y " + Compass.Direction(to.X, to.Y);
    }

    /// <summary>Makes the plan again only when the waiting points or the radius changed, or the player moved a few yalms.</summary>
    private void Plan(float radius, Vector2 player)
    {
        var same = planned.Count == scratchPoints.Count && plannedRadius == radius;
        for (var i = 0; same && i < planned.Count; i++)
            same = ReferenceEquals(planned[i], scratchPoints[i]);
        if (same && Vector2.Distance(plannedFrom, player) < ReplanYalms)
            return;
        // Whoever waits at a stop stays until its points are back, unless a new kill changes the pack.
        var keep = 0;
        var standing = scratchPoints.TrueForAll(planned.Contains);
        for (var i = 0; standing && i < planned.Count; i++)
            if ((plan.First & 1 << i) != 0 && scratchPoints.IndexOf(planned[i]) is >= 0 and var now)
            {
                keep |= 1 << now;
                standing = planned[i].InRange;
            }

        plan.Make(scratch, radius, player, standing ? keep : 0);
        planned.Clear();
        planned.AddRange(scratchPoints);
        plannedRadius = radius;
        plannedFrom = player;
    }

    private string StopText(int stop, int points) => string.Create(CultureInfo.InvariantCulture,
        $"Stop {stop} of {plan.Stops}: {BitOperations.PopCount((uint)points)} of {scratch.Count}");

    /// <summary>"dropped: Ashkin (day), Val Keeper x2 (5 min)": each dropped name and reason once.</summary>
    private string DroppedText()
    {
        var text = new StringBuilder("dropped: ");
        var first = true;
        for (var i = 0; i < points.Count; i++)
        {
            var p = points[i];
            if (!IsDropped(p))
                continue;
            var seenBefore = false;
            for (var j = 0; j < i && !seenBefore; j++)
                seenBefore = SameDrop(points[j], p);
            if (seenBefore)
                continue;
            var count = 0;
            for (var j = i; j < points.Count; j++)
                if (SameDrop(points[j], p))
                    count++;
            text.Append(first ? "" : ", ").Append(NameOf(p));
            if (count > 1)
                text.Append(" x").Append(count.ToString(CultureInfo.InvariantCulture));
            text.Append(" (").Append(p.DropReason.Length > 0 ? p.DropReason : "condition over").Append(')');
            first = false;
        }

        return text.ToString();
    }

    private static bool IsDropped(PackPoint p) => p.Outcome is PackOutcome.ConditionEnded or PackOutcome.TimedOut;

    private static bool SameDrop(PackPoint a, PackPoint b) =>
        IsDropped(a) && IsDropped(b) && a.DropReason == b.DropReason && NameOf(a) == NameOf(b);

    /// <summary>3D distance when the point's height is trusted, else horizontal.</summary>
    public static float DistanceTo(PackPoint p, Vector3 player) =>
        p.HeightKnown ? Vector3.Distance(p.Anchor, player) : CoverageMatcher.DistanceXz(p.Anchor.X, p.Anchor.Z, player.X, player.Z);

    private static string NameOf(PackPoint p) => p.Name.Length > 0 ? p.Name : "Enemy " + p.BnpcId.ToString(CultureInfo.InvariantCulture);

    /// <summary>The waiting points as x/z pairs (refilled by <see cref="Status"/>).</summary>
    public IReadOnlyList<Vector2> PendingXz => scratch;

    /// <summary>
    /// The points whose circles make the one drawn area (refilled by <see cref="Status"/>): all waiting points, or when
    /// no spot covers all of them those of the first stop.
    /// </summary>
    public IReadOnlyList<Vector2> AreaXz => areaXz;
}

/// <summary>Where the off-screen pointer arrow goes: on a rectangle inset from the screen edge, along a direction.</summary>
internal static class ScreenEdge
{
    public static Vector2 Point(Vector2 size, Vector2 direction, float margin)
    {
        var centre = size / 2f;
        if (direction.LengthSquared() < 1e-6f)
            return centre with { Y = size.Y - margin };
        var d = Vector2.Normalize(direction);
        var halfW = MathF.Max(1f, centre.X - margin);
        var halfH = MathF.Max(1f, centre.Y - margin);
        var tx = MathF.Abs(d.X) < 1e-6f ? float.MaxValue : halfW / MathF.Abs(d.X);
        var ty = MathF.Abs(d.Y) < 1e-6f ? float.MaxValue : halfH / MathF.Abs(d.Y);
        return centre + d * MathF.Min(tx, ty);
    }
}
