using System;
using System.Collections.Generic;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Configuration;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Observed tracks only. These never enter the catalogue or claim a spawn by proximity.</summary>
internal sealed class LiveFieldMarkers
{
    internal enum Kind { Flash, Clock, Spawn, Known }

    internal static string ScanNeeded(uint territory) =>
        "Live feedback needs Crowdsource data and recording in " +
        (ForayZones.IsOccultCrescent(territory) ? "the Occult Crescent." : ForayZones.IsBozja(territory) ? "Bozja." : "Eureka.");

    internal static string LiveOnlyText(uint territory) =>
        (ForayZones.IsOccultCrescent(territory) ? "Occult Crescent" : "Bozja") + ": live markers only (no spawn catalogue yet)";

    /// <summary>The sign of an enemy or a place. Without a count it is never a tick.</summary>
    internal Sign SignOf(CollectorSession session, CoverageStatus status, uint enemy, byte level) =>
        Signs.Of(status, session.CanDrop(level), Full(enemy), Signs.Counted(session.Territory));

    /// <summary>"12/300" beside a diamond, else "".</summary>
    internal string NumberOf(Sign sign, uint enemy) => sign == Sign.DropsMissing ? RollsLeft(enemy) : "";

    /// <summary>For the collector window: at a place not known what to do there, at a known one what is left.</summary>
    internal string WindowText(string task, Sign sign, uint enemy, uint territory)
    {
        if (sign == Sign.None && !Signs.Counted(territory))
            return "";
        var rolls = RollsLeft(enemy);
        return sign == Sign.PlaceUnknown ? rolls.Length == 0 ? task : task.Length == 0 ? rolls : task + "\n" + rolls :
            sign == Sign.DropsMissing && rolls.Length > 0 ? rolls : Signs.Meaning(sign);
    }

    // A catalogue can arrive after a spawn was watched. Keep the local result for that live track
    // without changing the downloaded row or the Pack watch rules.
    private readonly Dictionary<string, CoverageStatus> bozjaRows = new(StringComparer.Ordinal);

    internal void PrepareCatalogue(CollectorSession session, uint territory, long now)
    {
        bozjaRows.Clear();
        if (!ForayZones.IsLiveCatalogueField(territory) || session.Snapshot is not { Points.Count: > 0 } || !session.ScanActive(now))
            return;
        foreach (var enemy in session.LiveValues)
            if (enemy.Match.Point is { } point)
                bozjaRows[point.Key] = !session.LiveOnlyNeedsData(enemy, out _)
                    ? CoverageStatus.Confirmed : Need(session.StatusOf(point, out _));
    }

    internal bool TryGetNeed(CoveragePoint point, out CoverageStatus status) =>
        bozjaRows.TryGetValue(point.Key, out status);

    internal static CoverageStatus Need(CoverageStatus status) => status switch
    {
        CoverageStatus.Confirmed => CoverageStatus.Confirmed,
        CoverageStatus.NeverSeen or CoverageStatus.Unknown => CoverageStatus.NeverSeen,
        _ => CoverageStatus.ToConfirm
    };

    /// <summary>The sign of a spawn that was just watched. Without a layout id the place is still not known.</summary>
    internal Sign SignOf(CollectorSession session, OverlayConfirmation made) =>
        SignOf(session, made.NoLayout ? CoverageStatus.NeverSeen : CoverageStatus.Confirmed, made.BnpcId, session.LevelOf(made.BnpcId));

#if XIVFORAYS_ROUTE
    internal DropRolls? Drops { get; init; }
    internal string RollsLeft(uint enemy) => Drops?.Text(enemy) ?? "";
    private bool Full(uint enemy) => Drops?.Full(enemy) == true;
#else
    internal string RollsLeft(uint _) => "";
    private bool Full(uint _) => false;
#endif

    internal readonly record struct LiveRow(string Text, CoverageStatus Status, Sign Sign, float Distance2);
    public readonly List<LiveRow> Nearby = new(OverlayRates.MaxListRows + 1);
    internal readonly record struct Marker(Vector3 Position, string Text, Kind Type, float Distance2, bool Hollow = false, Sign Sign = Sign.None);
    public readonly List<Marker> World = new();
    public string WorldReason { get; private set; } = "";
    public string MapReason { get; private set; } = "";

    public static bool Applies(uint territory, CoverageSnapshot? snapshot) =>
        (ForayZones.IsLiveCatalogueField(territory) || ForayZones.IsEureka(territory)) &&
        (snapshot == null || snapshot.Points.Count == 0);

    public int Prepare(CollectorSession session, uint territory, long now, Vector3 player, OverlayFeatures features,
        bool mapVisible, MapPoint[] map, bool unmatchedMapOnly = false, SpawnConditions? conditions = null)
    {
        World.Clear();
        Nearby.Clear();
        WorldReason = MapReason = "no observations";
        var world = !unmatchedMapOnly && features.DrawsWorld;
        var showMap = features.Map && mapVisible;
        if (unmatchedMapOnly ? !showMap || !ForayZones.IsLiveCatalogueField(territory) :
            !world && !showMap && !features.NearbyList || !Applies(territory, session.Snapshot))
            return 0;
        if (!session.ScanActive(now))
        {
            WorldReason = MapReason = "scan paused";
            return 0;
        }

        var count = 0;
        var eureka = ForayZones.IsEureka(territory);
        var range2 = features.DisplayYalms * features.DisplayYalms;
        var last = session.LastConfirmation;
        var lastShown = false;
        if (session.Live.Count > 0 || session.Deaths.Count > 0)
            WorldReason = MapReason = "out of range";
        foreach (var enemy in session.LiveValues)
        {
            if (unmatchedMapOnly && enemy.Match.Point != null)
                continue;
            if (session.Hides(enemy))
            {
                lastShown |= last?.TrackId == enemy.TrackId;
                continue;
            }
            var distance2 = Vector3.DistanceSquared(enemy.Position, player);
            if (!(distance2 <= range2))
                continue;
            var needsSpawn = session.LiveOnlyNeedsData(enemy, out var local);
            var flash = last?.TrackId == enemy.TrackId ? last : local?.TrackId == enemy.TrackId ? local : null;
            var flashing = flash != null && now - flash.AtMs < OverlayRates.ConfirmFlashMs;
            var status = needsSpawn ? CoverageStatus.NeverSeen : CoverageStatus.Confirmed;
            var sign = Signs.NoPlaceToFind(territory, enemy.Match.Kind, enemy.LayoutId, enemy.FateId != 0)
                ? Sign.None : SignOf(session, status, enemy.BnpcId, enemy.Level);
            if (world && features.EnemyMarkers && Signs.Hidden(sign, features.ShowConfirmed, flashing))
                WorldReason = sign == Sign.None ? "no sign for it" : "confirmed hidden";
            else if (world && (flashing || features.EnemyMarkers))
            {
                if (sign != Sign.None)
                    World.Add(new(enemy.Position, NumberOf(sign, enemy.BnpcId), flashing ? Kind.Flash : needsSpawn ? Kind.Spawn : Kind.Known,
                        distance2, Sign: sign));
                lastShown |= flashing && flash == last;
            }
            else
                WorldReason = "enemy markers off";

            if (!unmatchedMapOnly && features.NearbyList)
            {
                var at = Nearby.Count;
                while (at > 0 && Nearby[at - 1].Distance2 > distance2)
                    at--;
                if (at < features.ListRows)
                {
                    var caption = enemy.Caption.Length == 0 ? "Enemy" : enemy.Caption;
                    Nearby.Insert(at, new($"{caption} ({MathF.Sqrt(distance2):0} y)  {WindowText(PlaceWords.Do(status, true), sign, enemy.BnpcId, territory)}", status, sign, distance2));
                    if (Nearby.Count > features.ListRows)
                        Nearby.RemoveAt(features.ListRows);
                }
            }
            if (showMap && !features.MapFilter.PendingOnly && count < map.Length)
                map[count++] = new(null, status, false, false, false, distance2, enemy.Position,
                    enemy.Caption.Length == 0 ? "Enemy" : enemy.Caption.Replace("  ", "\n"), LiveSign: sign);
            else if (features.MapFilter.PendingOnly)
                MapReason = "pending only";
        }

        // A confirmation may arrive without a matching live track in this tick.
        if (world && !lastShown && last != null && now - last.AtMs < OverlayRates.ConfirmFlashMs &&
            Vector3.DistanceSquared(last.Anchor, player) is var gap && gap <= range2 && SignOf(session, last) is var made && made != Sign.None)
            World.Add(new(last.Anchor, NumberOf(made, last.BnpcId), Kind.Flash, gap, Sign: made));

        foreach (var death in session.Deaths)
        {
            if (unmatchedMapOnly && death.PointKey != null && !death.FateBound || session.Hides(death))
                continue;
            var distance2 = Vector3.DistanceSquared(death.Anchor, player);
            var clock = world && features.Respawn && distance2 <= range2;
            if (world && !features.Respawn && distance2 <= range2)
                WorldReason = "timers off";
            var mapDeath = showMap && !(eureka && death.FateBound);
            if (!clock && !mapDeath)
                continue;
            // Without a row there is no forecast. Only elapsed time matters for the countdown.
            var timer = RespawnTimer.ForDeath(territory, death, null, death.DiedAtMs, now, session.Snapshot, conditions);
            if (clock)
            {
                var note = eureka ? SpawnAnchor.Note(death.AnchorSource) : "";
                World.Add(new(death.Anchor, note.Length == 0 ? timer : timer + "\n" + note,
                    Kind.Clock, distance2, death.AnchorApproximate));
            }
            if (mapDeath && count < map.Length)
                map[count++] = new(null, CoverageStatus.Unknown, false, true, false,
                    Vector3.DistanceSquared(death.DeathPosition, player), death.DeathPosition,
                    death.Caption.Length == 0 ? timer : death.Caption + "\n" + timer);
        }

        // Flashes and clocks get first use of the shared cap. Off-screen markers spend nothing.
        World.Sort(static (a, b) =>
        {
            var order = ((int)a.Type).CompareTo((int)b.Type);
            return order != 0 ? order : a.Distance2.CompareTo(b.Distance2);
        });
        if (count > 1 && !unmatchedMapOnly)
            Array.Sort(map, 0, count, MapPoint.Nearest);
        return count;
    }
}
