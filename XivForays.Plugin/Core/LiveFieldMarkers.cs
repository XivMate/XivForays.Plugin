using System;
using System.Collections.Generic;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Configuration;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Observed tracks only. These never enter the catalogue or claim a spawn by proximity.</summary>
internal sealed class LiveFieldMarkers
{
    internal static string ScanNeeded(uint territory) =>
        "Live signs need \"Share what I see\" and recording in " +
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

    internal readonly record struct LiveRow(string Text, CoverageStatus Status, float Distance2);
    public readonly List<LiveRow> Nearby = new(OverlayRates.MaxListRows + 1);
    public string MapReason { get; private set; } = "";

    public static bool Applies(uint territory, CoverageSnapshot? snapshot) =>
        (ForayZones.IsLiveCatalogueField(territory) || ForayZones.IsEureka(territory)) &&
        (snapshot == null || snapshot.Points.Count == 0);

    /// <param name="words">What is missing at an enemy. "": nothing, so it isn't in the list.</param>
    public int Prepare(CollectorSession session, uint territory, long now, Vector3 player, OverlayFeatures features,
        bool mapVisible, MapPoint[] map, bool unmatchedMapOnly = false,
        Func<OverlayEnemy, string>? words = null)
    {
        Nearby.Clear();
        MapReason = "no observations";
        var showMap = features.Map && mapVisible;
        if (unmatchedMapOnly ? !showMap || !ForayZones.IsLiveCatalogueField(territory) :
            !showMap && !features.NearbyList || !Applies(territory, session.Snapshot))
            return 0;
        if (!session.ScanActive(now))
        {
            MapReason = "scan paused";
            return 0;
        }

        var count = 0;
        var eureka = ForayZones.IsEureka(territory);
        var range2 = features.DisplayYalms * features.DisplayYalms;
        if (session.Live.Count > 0 || session.Deaths.Count > 0)
            MapReason = "out of range";
        foreach (var enemy in session.LiveValues)
        {
            if (unmatchedMapOnly && enemy.Match.Point != null)
                continue;
            if (session.Hides(enemy))
                continue;
            var distance2 = Vector3.DistanceSquared(enemy.Position, player);
            if (!(distance2 <= range2))
                continue;
            var status = session.LiveOnlyNeedsData(enemy, out _) ? CoverageStatus.NeverSeen : CoverageStatus.Confirmed;
            if (!unmatchedMapOnly && features.NearbyList && (words?.Invoke(enemy) ?? PlaceWords.Do(status, true)) is { Length: > 0 } task)
            {
                var at = Nearby.Count;
                while (at > 0 && Nearby[at - 1].Distance2 > distance2)
                    at--;
                if (at < features.ListRows)
                {
                    var caption = enemy.Caption.Length == 0 ? "Enemy" : enemy.Caption;
                    Nearby.Insert(at, new($"{caption} ({MathF.Sqrt(distance2):0} y)  {task}", status, distance2));
                    if (Nearby.Count > features.ListRows)
                        Nearby.RemoveAt(features.ListRows);
                }
            }
            if (showMap && !features.MapFilter.PendingOnly && count < map.Length)
                map[count++] = new(null, status, false, false, false, distance2, enemy.Position,
                    enemy.Caption.Length == 0 ? "Enemy" : enemy.Caption.Replace("  ", "\n"), Track: enemy.TrackId);
            else if (features.MapFilter.PendingOnly)
                MapReason = "pending only";
        }

        foreach (var death in session.Deaths)
        {
            if (!showMap || count >= map.Length)
                break;
            if (unmatchedMapOnly && death.PointKey != null && !death.FateBound || session.Hides(death) || eureka && death.FateBound)
                continue;
            map[count++] = new(null, CoverageStatus.Unknown, false, true, false,
                Vector3.DistanceSquared(death.DeathPosition, player), death.DeathPosition,
                death.Caption.Length == 0 ? "Enemy" : death.Caption.Replace("  ", "\n"), Track: death.TrackId);
        }

        if (count > 1 && !unmatchedMapOnly)
            Array.Sort(map, 0, count, MapPoint.Nearest);
        return count;
    }
}
