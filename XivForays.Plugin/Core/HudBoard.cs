using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Configuration;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>One row of signs in the game.</summary>
/// <param name="At">Where the enemy stands, or the place on the ground.</param>
/// <param name="Up">How far above it the row hangs, in yalms.</param>
/// <param name="Key">Its row in the coverage file, or null.</param>
/// <param name="Rank">0 a flash, 1 a living enemy, 2 a place, 3 a clock that is known, 4 one that only counts up.</param>
internal readonly record struct HudMark(Vector3 At, float Up, string? Key, HudItem[] Row, byte Rank, float Distance2, ulong Enemy = 0)
{
    public bool Clock => Rank >= 3;
}

/// <summary>
/// Everything the signs need, prepared twice a second from what the plugin already holds. The game, the map and the list all ask
/// here, so they can't say different things. It reads and never sends.
/// </summary>
internal sealed class HudBoard
{
    /// <summary>A place without a row: the same kind of enemy this close by is taken for the one that came back.</summary>
    private const float SameSpotYalms = 3f;

    private readonly Dictionary<Guid, (HudClock Clock, bool Asked, int Seconds, HudWhen? When)> clocks = new();
    private readonly Dictionary<string, OverlayDeath> deadPlaces = new(StringComparer.Ordinal);
    private readonly List<OverlayDeath> dead = new();
    private readonly List<HudItem> row = new();
    private readonly HashSet<uint> weaknessAsked = new();
    private readonly Dictionary<uint, long> weaknessLearned = new();
    private CollectorSession session = new();
    private HudForecast? clocksFrom;

    public HudRules Rules { get; } = new();
    public HudForecast? Forecast { get; set; }

    /// <summary>What to draw in the game, the most important first.</summary>
    public List<HudMark> World { get; } = new();

    /// <summary>Why nothing is drawn, for the diagnostics.</summary>
    public string WorldReason { get; private set; } = "";

    /// <summary>The dead ones with a clock, one for each place, the newest death of it.</summary>
    public IReadOnlyList<OverlayDeath> Dead => dead;

    /// <summary>Turns a scan time into wall clock ms.</summary>
    public long UnixOffsetMs { get; set; }

    private long nowTick;

    public void Clear()
    {
        World.Clear();
        clocks.Clear();
        deadPlaces.Clear();
        dead.Clear();
        weaknessAsked.Clear();
        weaknessLearned.Clear();
    }

    /// <summary>Which deaths still have a clock. Before anything else on a tick.</summary>
    public void PrepareClocks(CollectorSession of, long now, long unixNow, string? pinnedKey = null)
    {
        session = of;
        nowTick = now;
        UnixOffsetMs = unixNow - now;
        Rules.NowMs = unixNow;
        Rules.Territory = of.Territory;
        if (!ReferenceEquals(clocksFrom, Forecast))
        {
            clocksFrom = Forecast;
            clocks.Clear();
        }

        dead.Clear();
        deadPlaces.Clear();
        if (clocks.Count > 0 && of.Deaths.Count == 0)
            clocks.Clear();
        // The newest first, so an older death of the same place is the one left out.
        for (var i = of.Deaths.Count - 1; i >= 0; i--)
        {
            var death = of.Deaths[i];
            if (death.FateBound || of.Hides(death) && (pinnedKey == null || death.PointKey != pinnedKey))
                continue;
            var clock = ClockOf(death);
            // A long wait outlives the ten minutes a death is kept for otherwise.
            death.KeepMs = Math.Max(death.KeepMs, clock.GoneAtMs - clock.DiedAtMs);
            if (AtDeath(death).Sign == HudSign.None || CameBack(of, death) || dead.Exists(d => SamePlace(d, death)))
                continue;
            dead.Add(death);
            if (death.PointKey != null)
                deadPlaces[death.PointKey] = death;
        }
    }

    private static bool SamePlace(OverlayDeath a, OverlayDeath b) =>
        a.PointKey != null || b.PointKey != null ? a.PointKey == b.PointKey
            : a.BnpcId == b.BnpcId && CoverageMatcher.DistanceXz(a.Anchor.X, a.Anchor.Z, b.Anchor.X, b.Anchor.Z) <= SameSpotYalms;

    // A place with a row ends its clock by itself (CollectorSession.Seen). Without one only the spot can tell.
    private static bool CameBack(CollectorSession session, OverlayDeath death)
    {
        if (death.PointKey != null)
            return false;
        foreach (var enemy in session.LiveValues)
        {
            if (enemy.BnpcId != death.BnpcId || enemy.FirstSeenAtMs <= death.DiedAtMs)
                continue;
            var away = CoverageMatcher.DistanceXz(enemy.Anchor.X, enemy.Anchor.Z, death.Anchor.X, death.Anchor.Z);
            // Places far apart can share a layout, so the layout alone says nothing.
            if (away <= SameSpotYalms || death.LayoutId != 0 && enemy.LayoutId == death.LayoutId && away <= PackWatch.SameLayoutYalms)
                return true;
        }
        return false;
    }

    private CoveragePoint? PointOf(OverlayDeath death) =>
        death.PointKey != null && session.Snapshot?.ByKey.TryGetValue(death.PointKey, out var point) == true ? point : null;

    /// <summary>When an enemy can be up, by the coverage file.</summary>
    private string ConditionOf(uint enemy, CoveragePoint? point) =>
        ForayZones.IsLiveCatalogueField(session.Territory) ? session.Snapshot?.WhenOf(enemy, point) ?? "" : point?.Condition ?? "";

    private HudClock ClockOf(OverlayDeath death)
    {
        var point = PointOf(death);
        var enemy = point?.BnpcId ?? death.BnpcId;
        var (seconds, when, asked) = Rules.Return(enemy, ConditionOf(enemy, point), session.Snapshot);
        if (clocks.TryGetValue(death.TrackId, out var known) && known.Asked == asked && known.Seconds == seconds && ReferenceEquals(known.When, when))
            return known.Clock;
        if (clocks.Count > 4 * CollectorSession.MaxDeaths)
            clocks.Clear();
        var clock = HudClock.Of(death.DiedAtMs + UnixOffsetMs, seconds, when, Forecast);
        clocks[death.TrackId] = (clock, asked, seconds, when);
        return clock;
    }

    /// <summary>The clock of a death as it may be shown now: a time we know only with the help on, a time we don't know with either.</summary>
    public HudClockView ViewOf(OverlayDeath death)
    {
        var clock = ClockOf(death);
        var view = clock.At(nowTick + UnixOffsetMs, death.MaxPlayerDistance, Forecast);
        return (view.Asks ? Rules.Settings.Times || Rules.Settings.RespawnAsked && clocks[death.TrackId].Asked : Rules.Settings.Times) ? view : default;
    }

    public static HudItem ItemOf(in HudClockView view) => new(view.Sign, view.Text, WordsOf(view), 0, view.Left);

    /// <summary>The one sign of a dead enemy: its clock. Something new that is asked of a dead one only stands where there is no clock.</summary>
    public HudItem AtDeath(OverlayDeath death)
    {
        if (ViewOf(death) is { Kind: not HudClockKind.None } view)
            return ItemOf(view);
        if (nowTick - death.DiedAtMs < HudClock.UpMs && death.MaxPlayerDistance <= HudClock.SeenYalms)
            foreach (var want in Rules.Entry(PointOf(death)?.BnpcId ?? death.BnpcId)?.Wants ?? [])
                if (want.Kind.WhenDead && Wanted(want.Kind) is { } asked)
                    return asked;
        return default;
    }

    private static string WordsOf(in HudClockView view) => view.Kind switch
    {
        HudClockKind.Up => char.ToUpperInvariant(view.Text[0]) + view.Text[1..] + ". Nobody knows when it respawns.",
        _ => char.ToUpperInvariant(view.Text[0]) + view.Text[1..] + "."
    };

    /// <summary>The seconds until the first of these respawns: -1 not known, <see cref="PackWatch.NotTold"/> with the help off.</summary>
    public int NextBack(IReadOnlyList<PackPoint> points, long now)
    {
        if (!Rules.Settings.Times)
            return PackWatch.NotTold;
        var next = -1;
        foreach (var point in points)
        {
            if (point.Outcome != PackOutcome.Pending)
                continue;
            var (seconds, when, _) = Rules.Return(point.BnpcId, point.Condition, session.Snapshot);
            var view = HudClock.Of(point.DiedAtMs + UnixOffsetMs, seconds, when, Forecast).At(now + UnixOffsetMs, 0, Forecast);
            if (view.Kind is not (HudClockKind.Down or HudClockKind.Due))
                continue;
            var left = RespawnText.Remaining(point.DiedAtMs, now, seconds);
            next = next < 0 ? left : Math.Min(next, left);
        }

        return next;
    }

    // ---- A living enemy ----

    /// <summary>What we know of the place of a living enemy, and the flash when it was just watched.</summary>
    public (bool Missing, bool Flash) PlaceOf(OverlayEnemy enemy, LiveFieldMarkers rows)
    {
        var point = enemy.Match.Point;
        OverlayConfirmation? local;
        var status = CoverageStatus.Unknown;
        if (point != null)
            status = session.StatusOf(point, out local);
        else if (!session.LiveOnlyNeedsData(enemy, out local))
            status = CoverageStatus.Confirmed;
        if (point != null && ForayZones.IsLiveCatalogueField(session.Territory) && rows.TryGetNeed(point, out var need))
            status = need;
        var made = session.LastConfirmation is { NoLayout: false } last && last.TrackId == enemy.TrackId ? last : local;
        var flash = made is { NoLayout: false } && nowTick - made.AtMs < OverlayRates.ConfirmFlashMs;
        if (flash)
            return (false, true);
        return (status != CoverageStatus.Confirmed &&
                !(point == null && Signs.NoPlaceToFind(session.Territory, enemy.Match.Kind, enemy.LayoutId, enemy.FateId != 0)), false);
    }

    private static HudSubject SubjectOf(CollectorSession session, OverlayEnemy enemy, bool placeMissing)
    {
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
        return new HudSubject(enemy.BnpcId, enemy.NameId, enemy.Foe, placeMissing, session.CanDrop(enemy.Level));
#else
        return new HudSubject(enemy.BnpcId, 0, false, placeMissing, session.CanDrop(enemy.Level));
#endif
    }

    /// <summary>Everything about a living enemy, the most important first.</summary>
    public IReadOnlyList<HudItem> AtEnemy(OverlayEnemy enemy, LiveFieldMarkers rows) =>
        Rules.All(SubjectOf(session, enemy, PlaceOf(enemy, rows).Missing));

    /// <summary>What to draw in the game. After <see cref="PrepareClocks"/>.</summary>
    public void PrepareWorld(LiveFieldMarkers rows, Vector3 player, OverlayFeatures features, SpawnConditions conditions, string? pinnedKey)
    {
        World.Clear();
        WorldReason = session.Live.Count == 0 && session.Deaths.Count == 0 ? "no observations" : "nothing missing here";
        if (!features.DrawsWorld)
            return;
        var settings = Rules.Settings;
        var range2 = features.DisplayYalms * features.DisplayYalms;
        var flashed = false;
        // A scan that stopped leaves its enemies behind: they aren't drawn where they stood.
        var scanning = session.ScanActive(nowTick);
        foreach (var enemy in session.LiveValues)
        {
            if (!scanning)
                break;
            var distance2 = Vector3.DistanceSquared(enemy.Position, player);
            var point = enemy.Match.Point;
            var picked = point != null && point.Key == pinnedKey;
            var (missing, flash) = PlaceOf(enemy, rows);
            var items = Rules.All(SubjectOf(session, enemy, missing));
            flash = JustLearned(enemy, items) || flash && settings.Places;
            if (!(distance2 <= range2) || session.Hides(enemy) && !picked)
                continue;
            if (flash && features.EnemyMarkers)
            {
                flashed |= session.LastConfirmation?.TrackId == enemy.TrackId;
                World.Add(new HudMark(enemy.Position, 2.5f, point?.Key, [Finished], 0, distance2));
                continue;
            }

            if (!features.EnemyMarkers || point != null && !conditions.Shows(features.WorldSpawnsNow, point, picked))
                continue;
            HudRules.Row(items, MathF.Sqrt(distance2), row);
            if (row.Count > 0)
#if XIVFORAYS_ROUTE
                World.Add(new HudMark(enemy.Position, 2.5f, point?.Key, row.ToArray(), 1, distance2, enemy.ObjectId));
#else
                World.Add(new HudMark(enemy.Position, 2.5f, point?.Key, row.ToArray(), 1, distance2));
#endif
        }

        // A place can be proven without its enemy being in the scan of the same moment.
        if (!flashed && features.EnemyMarkers && settings.Places && session.LastConfirmation is { NoLayout: false } last && nowTick - last.AtMs < OverlayRates.ConfirmFlashMs &&
            !session.Live.ContainsKey(last.TrackId) && Vector3.DistanceSquared(last.Anchor, player) is var gap && gap <= range2)
            World.Add(new HudMark(last.Anchor, 3f, last.Key, [Finished], 0, gap));

        foreach (var death in dead)
        {
            var distance2 = Vector3.DistanceSquared(death.Anchor, player);
            if (!(distance2 <= range2))
                continue;
            var item = AtDeath(death);
            HudRules.Row([item], MathF.Sqrt(distance2), row);
            if (row.Count > 0)
                World.Add(new HudMark(death.Anchor, 2f, death.PointKey, row.ToArray(), item.Asks ? (byte)4 : (byte)3, distance2));
        }

        foreach (var (at, kind) in features.EnemyMarkers ? Rules.Pack?.Places ?? [] : [])
            if (Vector3.DistanceSquared(at, player) is var distance2 && distance2 <= range2 && Wanted(kind) is { } item)
            {
                HudRules.Row([item], MathF.Sqrt(distance2), row);
                if (row.Count > 0)
                    World.Add(new HudMark(at, 1f, null, row.ToArray(), 2, distance2));
            }

        World.Sort(static (a, b) => a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank) : a.Distance2.CompareTo(b.Distance2));
    }

    private static readonly HudItem Finished = new(HudSign.Done, "", "Done.", 0);

    /// <summary>Something asked for at a spot, not at an enemy.</summary>
    public HudItem? Wanted(HudKind kind) =>
        kind.Sign == HudSign.Asked && kind.Word.Length > 0 && Rules.Settings.Asked
            ? new HudItem(HudSign.Asked, kind.Word, "We ask for: " + kind.Word + ".", kind.Order) : null;

    // The question mark was there a moment ago and its answer has just been read.
    private bool JustLearned(OverlayEnemy enemy, IReadOnlyList<HudItem> items)
    {
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
        if (enemy.NameId == 0 || !Rules.Settings.Weakness)
            return false;
        if (items.Any(i => i.Sign == HudSign.Weakness))
        {
            weaknessAsked.Add(enemy.NameId);
            return false;
        }

        if (weaknessAsked.Remove(enemy.NameId) && Rules.WeaknessOf?.Invoke(enemy.NameId) > 0)
            weaknessLearned[enemy.NameId] = nowTick;
        return weaknessLearned.TryGetValue(enemy.NameId, out var at) && nowTick - at < OverlayRates.ConfirmFlashMs;
#else
        return false;
#endif
    }

    // ---- The map ----

    public bool HasClock(CoveragePoint point) => deadPlaces.ContainsKey(point.Key);

    /// <summary>Everything at a place on the map, the most important first. A dead enemy has its clock and nothing before it.</summary>
    /// <param name="placeMissing">The place isn't known, and the map boxes show such places.</param>
    public List<HudItem> AtPlace(CoveragePoint point, CoverageStatus status, bool placeMissing)
    {
        var items = new List<HudItem>(4);
        Fill(items, point, status, placeMissing);
        return items;
    }

    private void Fill(List<HudItem> items, CoveragePoint point, CoverageStatus status, bool placeMissing)
    {
        items.Clear();
        if (deadPlaces.TryGetValue(point.Key, out var death))
            items.Add(AtDeath(death));
        var entry = Rules.Entry(point.BnpcId);
        items.AddRange(Rules.All(new HudSubject(point.BnpcId, entry?.NameId ?? 0, entry != null, placeMissing,
            session.CanDrop(point.Level ?? session.LevelOf(point.BnpcId)), PlaceWords.Do(status, session.IsOccupied(point)))));
    }

    /// <summary>The one sign of a place on the map. What is only known never makes a sign there: that is for the hover.</summary>
    /// <param name="libra">False at a place that isn't the one for Occult Libra, see <see cref="LibraPlaces"/>.</param>
    public static HudItem Top(IReadOnlyList<HudItem> items, bool libra = true)
    {
        foreach (var item in items)
            if ((libra || item.Sign != HudSign.Weakness) && item.Asks || item.Sign >= HudSign.Back)
                return item;
        return default;
    }

    /// <summary>
    /// One Occult Libra is enough for all enemies of a name. So the map has their question mark once: at the nearest place where one
    /// can stand now, else at the nearest. At all their places it would cover everything else that is missing there.
    /// </summary>
    public void LibraPlaces(ReadOnlySpan<MapPoint> points, IReadOnlyList<HudItem[]> items, ICollection<int> places)
    {
        places.Clear();
        nearestLibra.Clear();
        for (var i = 0; i < points.Length; i++)
        {
            if (points[i].Point is not { } point || Top(items[i]).Sign != HudSign.Weakness)
                continue;
            var name = Rules.Entry(point.BnpcId)?.NameId ?? 0;
            if (!nearestLibra.TryGetValue(name, out var best) ||
                (points[i].NotUp, points[i].Distance2).CompareTo((points[best].NotUp, points[best].Distance2)) < 0)
                nearestLibra[name] = i;
        }

        foreach (var i in nearestLibra.Values)
            places.Add(i);
    }

    private readonly Dictionary<uint, int> nearestLibra = new();

    /// <summary>What is missing, in whole sentences, and the sign of the first one.</summary>
    public static (string Words, HudSign Sign) Missing(IReadOnlyList<HudItem> items)
    {
        var asks = items.Where(i => i.Asks && i.Sign != HudSign.Respawn).ToList();
        return asks.Count == 0 ? ("Nothing missing here.", HudSign.None) : (string.Join(" ", asks.Select(i => i.Words)), asks[0].Sign);
    }

    /// <summary>The same in a few words, for one line of many: "spawn, drops 118/300".</summary>
    public static string Short(IReadOnlyList<HudItem> items) =>
        string.Join(", ", items.Where(i => i.Asks || i.Sign >= HudSign.Back).Select(i => i.Sign switch
        {
            HudSign.Place => "spawn",
            HudSign.Weakness => "weakness",
#if XIVFORAYS_ROUTE
            HudSign.Drops => i.Text.Length > 0 ? "drops " + i.Text : "drops",
#endif
            _ => i.Text
        }));

    // Asked for every row of the file twice a second, so one list does for all of them.
    private readonly List<HudItem> scratch = new();

    /// <summary>A place lacks something that isn't about the place.</summary>
    public bool Asks(CoveragePoint point)
    {
        Fill(scratch, point, CoverageStatus.Confirmed, false);
        return scratch.Exists(static i => i.Asks && i.Sign != HudSign.Respawn);
    }

    /// <summary>Whether a place belongs on the map whatever the boxes for the places say: it lacks something else, or it has a clock.</summary>
    public bool Lacks(CoveragePoint point)
    {
        Fill(scratch, point, CoverageStatus.Confirmed, false);
        return Top(scratch).Sign != HudSign.None;
    }

    /// <summary>The lines under the name on the map: what is missing, then what we know, that only with the help on.</summary>
    public IEnumerable<string> Lines(CoveragePoint point, IReadOnlyList<HudItem> items)
    {
        foreach (var item in items)
            yield return item.Words;
        if (session.IsWorkedOut(point))
            yield return PlaceWords.WorkedOut;
        if (!Rules.Settings.Times)
            yield break;
        if (PlaceWords.When(ConditionOf(point.BnpcId, point)) is { Length: > 0 } when)
            yield return when;
        if (Rules.Return(point.BnpcId, ConditionOf(point.BnpcId, point), session.Snapshot) is { Seconds: > 0 } back)
            yield return "Respawns " + RespawnText.Clock(back.Seconds) + " after it dies.";
    }
}
