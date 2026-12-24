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

    /// <summary>
    /// No label in the game over an enemy at a known place: there is nothing to do. "Show confirmed enemies too" brings it
    /// back, and the short flash right after a watched spawn always shows. The map keeps its dot and its words.
    /// </summary>
    internal static bool NothingToSay(CoverageStatus status, bool showConfirmed, bool flash) =>
        status == CoverageStatus.Confirmed && !showConfirmed && !flash;

#if XIVFORAYS_ROUTE
    internal DropRolls? Drops { get; init; }
    private string RollsLeft(uint enemy) => Drops?.Text(enemy) ?? "";
    private string WithRolls(string task, CoverageStatus status, uint enemy) => Drops?.Line(task, status, enemy) ?? task;
#else
    private static string RollsLeft(uint _) => "";
    private static string WithRolls(string task, CoverageStatus _, uint enemy) => task;
#endif

    internal readonly record struct LiveRow(string Text, CoverageStatus Status, float Distance2);
    public readonly List<LiveRow> Nearby = new(OverlayRates.MaxListRows + 1);
    internal readonly record struct Marker(Vector3 Position, string Text, Kind Type, float Distance2, bool Hollow = false);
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
            if (world && features.EnemyMarkers && NothingToSay(status, features.ShowConfirmed, flashing) && RollsLeft(enemy.BnpcId).Length == 0)
                WorldReason = "confirmed hidden";
            else if (world && (flashing || features.EnemyMarkers))
            {
                var text = flashing ? flash!.NoLayout ? "Spawn watched locally" : "Confirmed locally" : WithRolls(PlaceWords.Do(status, true), status, enemy.BnpcId);
                if (enemy.Caption.Length > 0)
                    text = enemy.Caption + "\n" + text;
                World.Add(new(enemy.Position, text, flashing ? Kind.Flash : needsSpawn ? Kind.Spawn : Kind.Known, distance2));
                lastShown |= flashing && flash == last;
            }
            else
                WorldReason = "enemy markers off";

            var detail = WithRolls(PlaceWords.Do(status, true), status, enemy.BnpcId);
            if (!unmatchedMapOnly && features.NearbyList)
            {
                var at = Nearby.Count;
                while (at > 0 && Nearby[at - 1].Distance2 > distance2)
                    at--;
                if (at < features.ListRows)
                {
                    var caption = enemy.Caption.Length == 0 ? "Enemy" : enemy.Caption;
                    Nearby.Insert(at, new($"{caption} ({MathF.Sqrt(distance2):0} y)  {detail}", status, distance2));
                    if (Nearby.Count > features.ListRows)
                        Nearby.RemoveAt(features.ListRows);
                }
            }
            if (showMap && !features.MapFilter.PendingOnly && count < map.Length)
                map[count++] = new(null, status, false, false, false, distance2, enemy.Position,
                    enemy.Caption.Length == 0 ? detail : enemy.Caption + "\n" + detail);
            else if (features.MapFilter.PendingOnly)
                MapReason = "pending only";
        }

        // A confirmation may arrive without a matching live track in this tick.
        if (world && !lastShown && last != null && now - last.AtMs < OverlayRates.ConfirmFlashMs &&
            Vector3.DistanceSquared(last.Anchor, player) is var gap && gap <= range2)
            World.Add(new(last.Anchor, last.NoLayout ? "Spawn watched locally" : "Confirmed locally", Kind.Flash, gap));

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
