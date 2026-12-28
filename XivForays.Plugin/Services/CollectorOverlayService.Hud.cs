using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>The signs in the game and on the map: Core/HudBoard.cs says which, this draws them.</summary>
internal sealed partial class CollectorOverlayService
{
    private const int MaxHoverPlaces = 6;

    // Only for whoever ticked "Finished places too".
    private static readonly HudItem Finished = new(HudSign.Done, "", "Nothing missing here.", 999);

    private readonly HudBoard board = new();
    private readonly HudSpots spots = new();
    private readonly Dictionary<uint, HudForecast?> forecasts = new();
    private readonly int[] singleRanks = new int[MapRates.MaxMaxMarkers];
    private HudItem[][] mapItems = [];
    private HudItem[] mapTops = [];
    private int[] mapOrder = [];
    private int[] mapRanks = [];
    private PackFeed? packFeed;
#if XIVFORAYS_ROUTE
    private readonly PackFolder packFolder = new();
    private bool testList;
#endif

    private string ListError =>
#if XIVFORAYS_ROUTE
        testList ? packFolder.Error :
#endif
        packFeed?.Error ?? "";

    /// <summary>How fresh the list of this zone is, for the settings.</summary>
    internal string ListAge
    {
        get
        {
            if (!ticking || support != ZoneSupport.Supported)
                return "In a zone, this says how old the count is.";
            if (board.Rules.Pack is not { } list)
                return ListError.Length > 0 ? "No list for this zone (" + ListError + ")." : "Getting the list for this zone.";
            var minutes = Math.Max(0, (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - list.AsOfMs) / 60_000);
            var age = minutes < 1 ? "just now" : minutes < 120 ? minutes.ToString(CultureInfo.InvariantCulture) + " min ago"
                : (minutes / 60).ToString(CultureInfo.InvariantCulture) + " hours ago";
            return (!Signs.Counted(territory) ? "List made " + age + "." :
                minutes * 60_000 > HudRules.NumberKeepsMs ? "Counted " + age + ". Too old, so no number is shown."
                    : "Counted " + age + ". Your kills since then are added.") +
                (ListError.Length > 0 ? " The last check failed (" + ListError + ")." : "");
        }
    }

    private void UseHudSettings(Configuration.Configuration configuration)
    {
        board.Rules.Settings = configuration.Hud;
        tetherOn = configuration.HudResetLine;
#if XIVFORAYS_ROUTE
        testList = configuration.HudTestList;
#endif
    }

    /// <summary>First on every tick in a zone: the list, the forecast and the clocks.</summary>
    private void PrepareHud(long now)
    {
        board.Rules.Pack = ListNow(now);
        // The list says how often both files are asked for, and where enemies give up.
        if (feed != null)
            feed.PaceMs = board.Rules.Pack?.PollMs ?? CoverageFeed.PollMs;
        tether.Rules = board.Rules.Pack?.Leash;
        board.Forecast = ForecastOf(territory);
        board.PrepareClocks(session, now, unixNow, pinnedKey);
    }

    // From the server, for every build. A maintainer's build can be told to read this PC's own files instead.
    private HudPack? ListNow(long now)
    {
        var zone = support == ZoneSupport.Supported ? territory : 0u;
#if XIVFORAYS_ROUTE
        if (testList)
        {
            packFeed?.Stop();
            return packFolder.Newest(zone, true, now);
        }
#endif
        packFeed?.Tick(now, zone);
        return packFeed?.Pack;
    }

    // The zone's weather table from the game's own sheets, read once.
    private HudForecast? ForecastOf(uint zone)
    {
        if (forecasts.TryGetValue(zone, out var known))
            return known;
        HudForecast? made = null;
        if (dataManager.GetExcelSheet<TerritoryType>().TryGetRow(zone, out var row) && row.WeatherRate.RowId != 0 &&
            dataManager.GetExcelSheet<WeatherRate>().TryGetRow(row.WeatherRate.RowId, out var rates))
        {
            var names = dataManager.GetExcelSheet<Weather>(ClientLanguage.English);
            var table = new List<HudWeather>();
            for (var i = 0; i < rates.Weather.Count && i < rates.Rate.Count; i++)
                table.Add(new HudWeather((byte)rates.Weather[i].RowId, rates.Rate[i],
                    names.TryGetRow(rates.Weather[i].RowId, out var weather) ? weather.Name.ExtractText() : ""));
            made = new HudForecast(table);
        }

        return forecasts[zone] = made;
    }

    // ---- In the game ----

    private void DrawHud(ImDrawListPtr list, ref int budget)
    {
        diagnostics.WorldReason = enemies.OverlayFaulted ? "scan error" : board.WorldReason;
        var full = HudScale.Half(HudSize, features.SignScale, 0);
        spots.Clear(full);
        var target = Plugin.TargetManager.Target?.GameObjectId ?? 0;
        foreach (var mark in board.World)
        {
            if (budget <= 0)
                break;
            var front = gameGui.WorldToScreen(mark.At + new Vector3(0, mark.Up, 0), out var at, out var inView);
            // One place, one row: a living enemy, its clock and the X of its empty place never stand there together.
            var claimed = front && inView && (mark.Key == null || labels.TryClaim(mark.Key, mark.At));
            if (claimed && mark is { Key: null, Clock: true })
                labels.TryClaim(null, mark.At);
            if (!diagnostics.TryLabel(front, inView, claimed))
                continue;
            var size = SignHalf(mark.At);
            if (DrawRowIfFree(list, at, mark.Rank == 0 ? size * 1.2f : size, mark.Enemy != 0 && mark.Enemy == target ? Named(mark) : mark, mark.Rank == 0 ? 1f : features.Opacity))
                budget--;
        }
    }

    // Over your target the word stands beside the element.
    private static HudMark Named(in HudMark mark) =>
        mark with { Row = Array.ConvertAll(mark.Row, i => i.IsElement ? i with { Text = i.Words.TrimEnd('.') } : i) };

    // Close together the texts go first. A clock never covers a living enemy's signs: it gives way.
    private bool DrawRowIfFree(ImDrawListPtr list, Vector2 at, float size, in HudMark mark, float alpha)
    {
        IReadOnlyList<HudItem> row = mark.Row;
        var (min, max) = Box(row);
        if (!spots.Free(min, max))
        {
            row = mark.Row.Where(i => i.Sign != HudSign.Asked).Select(i => i with { Text = "" }).ToArray();
            (min, max) = Box(row);
            if (row.Count == 0 || mark.Clock && !spots.Free(min, max))
                return false;
        }

        spots.Use(min, max);
        DrawHudRow(list, at, size, row, alpha);
        diagnostics.Drawn++;
        return true;

        (Vector2, Vector2) Box(IReadOnlyList<HudItem> of)
        {
            var half = new Vector2(HudRowWidth(size, of) / 2, size);
            return (at - half, at + half);
        }
    }

    // Half the height of a sign over this spot in the game.
    private float SignHalf(Vector3 spot) =>
        HudScale.Half(HudSize, features.SignScale, CoverageMatcher.DistanceXz(spot.X, spot.Z, player.X, player.Z));

    private void DrawEmptyPlaces(ImDrawListPtr list, ref int budget)
    {
        if (!features.EmptyPoints || !board.Rules.Settings.Places)
            return;
        for (var i = 0; i < emptyCount && budget > 0; i++)
        {
            var marker = empty[i];
            var front = gameGui.WorldToScreen(marker.Position + new Vector3(0, 0.5f, 0), out var at, out var inView);
            if (!diagnostics.TryLabel(front, inView, front && inView && labels.TryClaim(marker.Key, marker.Position)))
                continue;
            DrawHudSign(list, at, SignHalf(marker.Position) * (marker.Pinned ? 1.2f : 1f), HudSign.Place,
                features.Opacity, faint: marker.Greyed);
            diagnostics.Drawn++;
            budget--;
        }
    }

    // ---- On the map ----

    private readonly HashSet<int> libraPlaces = new();

    /// <summary>The signs of the prepared map points, and the order they take their room in.</summary>
    private void PrepareMapSigns()
    {
        if (mapItems.Length < mapPointCount)
        {
            mapItems = new HudItem[mapPoints.Length][];
            mapTops = new HudItem[mapPoints.Length];
            mapOrder = new int[mapPoints.Length];
            mapRanks = new int[mapPoints.Length];
        }

        for (var i = 0; i < mapPointCount; i++)
            mapItems[i] = ItemsAt(mapPoints[i]);
        board.LibraPlaces(mapPoints.AsSpan(0, mapPointCount), mapItems, libraPlaces);
        for (var i = 0; i < mapPointCount; i++)
        {
            mapTops[i] = HudBoard.Top(mapItems[i], mapPoints[i].Point == null || libraPlaces.Contains(i));
            // Only a place that is confirmed: no sign can also mean that a box hides it.
            if (features.MapFilter.Confirmed && board.Rules.Settings.Places && mapPoints[i].Point is { } done &&
                StatusNow(done) == CoverageStatus.Confirmed && HudBoard.Top(mapItems[i]).Sign == HudSign.None)
                mapTops[i] = Finished;
            // The points come nearest first. By the row's key instead, the same ones stay while the player walks.
            mapRanks[i] = Math.Min(mapTops[i].Order, 999) << 20 |
                string.GetHashCode(mapPoints[i].Point?.Key, StringComparison.Ordinal) & 0xFFFFF;
            mapOrder[i] = i;
        }

        Array.Sort(mapRanks, mapOrder, 0, mapPointCount);
        for (var i = 0; i < mapPointCount; i++)
            mapRanks[mapOrder[i]] = i;
        foreach (var camp in camps.All)
        {
            HudItem best = default;
            foreach (var point in camp.Lines)
                if (HudBoard.Top(ItemsAt(point, false)) is { Sign: not HudSign.None } top && (best.Sign == HudSign.None || top.Order < best.Order))
                    best = top;
            camp.Sign = best.Sign;
        }
    }

    private HudItem[] ItemsAt(MapPoint marker)
    {
        if (marker.Point is { } point)
            return [.. ItemsAt(point, marker.Picked)];
        if (marker.Pending)
            return board.Dead.FirstOrDefault(d => d.TrackId == marker.Track) is { } death ? [board.AtDeath(death)] : [];
        return session.Live.TryGetValue(marker.Track, out var enemy) ? [.. board.AtEnemy(enemy, liveMarkers)] : [];
    }

    private List<HudItem> ItemsAt(CoveragePoint point, bool picked)
    {
        var status = StatusNow(point);
        return board.AtPlace(point, status, status != CoverageStatus.Confirmed && (picked || features.MapFilter.ShowsStatus(status)));
    }

    // What was just seen of an enemy that stands there goes before the file.
    private CoverageStatus StatusNow(CoveragePoint point) =>
        liveMarkers.TryGetNeed(point, out var need) ? need : session.StatusOf(point, out _);

    /// <summary>What to read on the map: the place under the pointer, then the ones whose signs it stands for.</summary>
    private string MapWords(int hovered, ReadOnlySpan<int> all, MapView view, float reach)
    {
        var marker = mapPoints[hovered];
        var text = new StringBuilder();
        if (marker.Point is { } point)
        {
            text.Append(Head(point, "\n"));
            foreach (var line in board.Lines(point, mapItems[hovered]))
                text.Append('\n').Append(line);
        }
        else
        {
            text.Append(marker.LiveText);
            foreach (var item in mapItems[hovered])
                text.Append('\n').Append(item.Words);
        }

        if (marker.Picked)
            text.Append("\nPicked in the list");

        var at = view.ToScreen(marker.X, marker.Z);
        var more = 0;
        foreach (var i in all)
        {
            if (i == hovered || mapPoints[i].Point is not { } other || mapTops[i].Sign == HudSign.None ||
                Vector2.Distance(at, view.ToScreen(other.X, other.Z)) > reach)
                continue;
            if (++more == 1)
                text.Append("\n\nAlso here:");
            if (more <= MaxHoverPlaces)
                text.Append('\n').Append(Short(other, mapItems[i]));
        }

        if (more > MaxHoverPlaces)
            text.Append("\nand ").Append(more - MaxHoverPlaces).Append(" more");
        return text.ToString();
    }

    private string Head(CoveragePoint point, string between)
    {
        var level = session.LevelText(point);
        return NameOf(point.Name, point.BnpcId) + (level.Length > 0 ? between + level : "");
    }

    /// <summary>"Bozjan Antlion  Rank I: place, drops 118/300"</summary>
    private string Short(CoveragePoint point, IReadOnlyList<HudItem> items) => Head(point, "  ") + ": " + HudBoard.Short(items);

    private string CampWords(BozjaCamps.Camp camp) =>
        camp.Tooltip(session, point => ItemsAt(point, false) is { Count: > 0 } items ? Short(point, items) : Head(point, "  "));

    // ---- In the list ----

    /// <summary>Everything missing at a place, for the list and the picked row.</summary>
    private (string Words, HudSign Sign) ListWords(CoveragePoint point)
    {
        var status = StatusNow(point);
        return HudBoard.Missing(board.AtPlace(point, status, status != CoverageStatus.Confirmed));
    }

    private string LiveWords(OverlayEnemy enemy) =>
        HudBoard.Missing(board.AtEnemy(enemy, liveMarkers)) is { Sign: not HudSign.None } missing ? missing.Words : "";

    private static uint ListColour(HudSign sign) => sign == HudSign.None ? 0xFFB0B0B0u : HudColour(sign);
}
