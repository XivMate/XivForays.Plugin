using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Gathering.Fate;
using XivMate.DataGathering.Forays.Dalamud.Services;

namespace XivMate.DataGathering.Forays.Dalamud.Windows.Tabs;

/// <summary>
/// Tab for FATE tracking configuration and status display
/// </summary>
internal class GeneralTab(
    Plugin plugin,
    FateModule fateModule,
    CollectorOverlayService collectorOverlay) : ITab
{
    /// <summary>Hover help of the Kugane lockbox checkbox.</summary>
    internal const string KuganeLockboxHelp =
        "Off by default. When on, the plugin also records in Kugane, but only one thing: when a Eureka lockbox leaves " +
        "your inventory and items arrive within a few seconds, it records which lockbox it was and which items you " +
        "received. Lockbox records carry the time, zone and map. Needs Crowdsource data to be on.";

    /// <inheritdoc />
    public int Index => 1;

    /// <inheritdoc />
    public string TabTitle => "General";

    private static readonly IReadOnlyList<string> BozjaJournalModes = ["Relic quests only", "Full journal"];

    /// <inheritdoc />
    public void Draw(Configuration.Configuration configuration)
    {
        var canCrowdsourceData = configuration.CanCrowdsourceData;
        if (ImGui.Checkbox("Crowdsource data##CrowdsourceData", ref canCrowdsourceData))
        {
            configuration.CanCrowdsourceData = canCrowdsourceData;
            configuration.Save();
            plugin.ReloadModules();
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Record in");
        var changed = false;
        var recordEureka = configuration.RecordEureka;
        if (ImGui.Checkbox("Eureka##RecordEureka", ref recordEureka))
        {
            configuration.RecordEureka = recordEureka;
            changed = true;
        }

        var recordBozja = configuration.RecordBozja;
        if (ImGui.Checkbox("Bozja (incl. Zadnor, Delubrum)##RecordBozja", ref recordBozja))
        {
            configuration.RecordBozja = recordBozja;
            changed = true;
        }

        ImGui.Indent();
        var journalMode = configuration.RecordFullBozjaJournal ? 1 : 0;
        ImGui.SetNextItemWidth(200);
        if (ImGui.Combo("Bozja quests", ref journalMode, BozjaJournalModes))
        {
            configuration.RecordFullBozjaJournal = journalMode == 1;
            changed = true;
        }
        ImGui.PushTextWrapPos();
        ImGui.TextUnformatted("In the Southern Front and Zadnor, this adds quest numbers and steps to your pickups, your kills and party kills.");
        ImGui.PopTextWrapPos();
        ImGui.Unindent();

        var recordOccultCrescent = configuration.RecordOccultCrescent;
        if (ImGui.Checkbox("Occult Crescent##RecordOccultCrescent", ref recordOccultCrescent))
        {
            configuration.RecordOccultCrescent = recordOccultCrescent;
            changed = true;
        }

        changed |= Box("Record lockbox openings in Kugane##RecordLockboxesInKugane", configuration.RecordLockboxesInKugane,
            v => configuration.RecordLockboxesInKugane = v, KuganeLockboxHelp);
        changed |= Box("Record quest activity outside Eureka##RecordQuestNpcsOutsideEureka",
            configuration.RecordQuestNpcsOutsideEureka, v => configuration.RecordQuestNpcsOutsideEureka = v,
            "Off by default. Records NPC interactions, NPC dialogue, quest progress and cutscene timing in Kugane and " +
            "Rhalgr's Reach, with your position and active quest steps. Needs Crowdsource data to be on.");

        // The zone gate reads these live, so no module reload is needed.
        if (changed)
            configuration.Save();

        if (configuration.RecordsNothing)
            ImGui.TextUnformatted(configuration.RecordLockboxesInKugane || configuration.RecordQuestNpcsOutsideEureka
                ? "All forays are unticked. The separate options above can still record activity."
                : "All areas are unticked. Nothing will be recorded.");

        ImGui.Spacing();
        DrawCollectorOverlay(configuration);

        ImGui.Spacing();
        if (!configuration.CanCrowdsourceData)
        {
            return;
        }

        var fateCount = fateModule.ActiveFates.Count();
        ImGui.TextUnformatted($"Fates on map: {fateCount}");
    }

    /// <summary>
    /// The optional collector overlay. Everything is off by default so each part can be turned on and tested on its
    /// own. Off = no downloads, no window, no drawing. The overlay only reads; it never changes what is recorded.
    /// </summary>
    private void DrawCollectorOverlay(Configuration.Configuration configuration)
    {
        ImGui.Separator();
        ImGui.TextUnformatted("Collector overlay");
        var changed = Box("Enable collector overlay##OverlayEnabled", configuration.OverlayEnabled, v => configuration.OverlayEnabled = v,
            "Downloads the public coverage of your current Eureka zone (nothing is sent) and shows the parts ticked below. Off: no downloads, no extra work.");
        if (!configuration.OverlayEnabled)
        {
            if (changed)
                Apply(configuration);
            return;
        }

        ImGui.Indent();
        changed |= Box("1. Nearby needed list##OverlayNearbyList", configuration.OverlayNearbyList, v => configuration.OverlayNearbyList = v,
            "A small window with the nearest spawn points that still need a confirmation: distance, compass direction; click a row to pin it as the watch point.");
        if (configuration.OverlayNearbyList)
        {
            ImGui.Indent();
            changed |= Box("Point to the picked row##OverlayPointer", configuration.OverlayPointer, v => configuration.OverlayPointer = v,
                "For the row you clicked: a marker over the spot, a guide line on the ground from you to it, and an arrow with the distance at the screen edge when it is off screen.");
            changed |= Box("Spawns now only##OverlayListSpawnsNow", configuration.OverlayListSpawnsNow, v => configuration.OverlayListSpawnsNow = v,
                "Leaves out points whose condition is known to be unmet right now (night, weather or FATE, as in box 8). Unknown conditions stay listed; the picked row always stays.");
            ImGui.Unindent();
        }

        changed |= Box("2. Respawn countdown##OverlayRespawn", configuration.OverlayRespawn, v => configuration.OverlayRespawn = v,
            "Approximate countdown on the spots of enemies that just died, your own kills first, from the measured respawn of that enemy (~50 s by default). Night and weather enemies say when they can be back instead. At zero: Awaiting spawn.");
        changed |= Box("3. Range and readiness##OverlayRange", configuration.OverlayRange, v => configuration.OverlayRange = v,
            "For the selected or pinned point: distance against the 80 y watch range, the 5 s history meter, Move closer, and continuity lost beyond 100 y.");
        changed |= Box("4. Confirmed locally feedback##OverlayLocalConfirm", configuration.OverlayLocalConfirm, v => configuration.OverlayLocalConfirm = v,
            "Shows Confirmed locally the moment a clean spawn is seen (the same rule the server uses), then upload pending until the public coverage agrees.");
        changed |= Box("5. Status markers over visible enemies##OverlayEnemyMarkers", configuration.OverlayEnemyMarkers, v => configuration.OverlayEnemyMarkers = v,
            "Colour, word and shape over each loaded enemy: To confirm, Walk-past, Never seen (and Confirmed if ticked below).");
        if (configuration.OverlayEnemyMarkers)
        {
            ImGui.Indent();
            changed |= Box("Show confirmed##OverlayShowConfirmed", configuration.OverlayShowConfirmed, v => configuration.OverlayShowConfirmed = v,
                "Also mark enemies whose spawn point is already Confirmed.");
            ImGui.Unindent();
        }

        changed |= Box("6. Markers on empty needed points##OverlayEmptyPoints", configuration.OverlayEmptyPoints, v => configuration.OverlayEmptyPoints = v,
            "Markers where a needed spawn point is not currently occupied. Approximate (walk-past) points are hollow; points with an uncertain height stay in the list only.");
        if (configuration.OverlayEnemyMarkers || configuration.OverlayEmptyPoints)
        {
            ImGui.Indent();
            changed |= Box("Spawns now only (5 and 6)##OverlayWorldSpawnsNow", configuration.OverlayWorldSpawnsNow, v => configuration.OverlayWorldSpawnsNow = v,
                "Markers in the world leave out points whose condition is known to be unmet right now (night, weather or FATE, as in box 8). Unknown conditions stay shown; the picked point always stays.");
            ImGui.Unindent();
        }

        changed |= Box("7. Pack watch##OverlayPackWatch", configuration.OverlayPackWatch, v => configuration.OverlayPackWatch = v,
            "After you (or your party) kill a pack, or you see anyone kill enemies at spawn points that still need their respawn watched: one area on the ground (and on the map) from where every spawn point still waiting for its respawn is within the radius below, the best spot in it, and one status line until all of them are back. When no spot covers all of them, the area covers the most and the line says which are left out.");
        ImGui.Indent();
        if (configuration.OverlayPackWatch)
        {
            ImGui.SetNextItemWidth(200);
            var radius = configuration.OverlayPackRadius;
            if (ImGui.SliderFloat("Keep within (y)##OverlayPackRadius", ref radius, PackWatch.MinRadius, PackWatch.MaxRadius, "%.0f"))
            {
                configuration.OverlayPackRadius = radius;
                changed = true;
            }

            changed |= Box("Ring at each spawn point##OverlayPackRings", configuration.OverlayPackRings, v => configuration.OverlayPackRings = v,
                "Also a small ring at each waiting spawn point (a filled centre for a row or home spot, hollow when approximate). Off: only the one area.");
        }

        changed |= Box("Single-point 80 y / 70 y rings##OverlayRings", configuration.OverlayRings, v => configuration.OverlayRings = v,
            "80 y watch and 70 y photo circles around the selected point only (approximate guide; the numbers in the window decide).");
        ImGui.Unindent();
        changed |= Box("8. Spawn conditions##OverlayConditions", configuration.OverlayConditions, v => configuration.OverlayConditions = v,
            "Shows the condition text (weather, night, FATE) and greys a point when the condition is known to be unmet right now.");
        changed |= Box("9. Show on the in-game map##OverlayMap", configuration.OverlayMap, v => configuration.OverlayMap = v,
            "Draws the spawn points of your zone over the game's area map window (it follows zoom and pan), in the same colours and shapes as the markers in the world. Hover a point for the enemy, level, status and condition. The picked row and the Pack watch area are shown too. The minimap is not covered yet.");
        if (configuration.OverlayMap)
        {
            ImGui.Indent();
            changed |= Box("Confirmed##OverlayMapConfirmed", configuration.OverlayMapConfirmed, v => configuration.OverlayMapConfirmed = v,
                "Points a plugin player already saw spawn (nothing more to do there).");
            ImGui.SameLine();
            changed |= Box("To confirm##OverlayMapToConfirm", configuration.OverlayMapToConfirm, v => configuration.OverlayMapToConfirm = v,
                "Exact points only seen nearby: watch one respawn to confirm.");
            ImGui.SameLine();
            changed |= Box("Walk-past only##OverlayMapWalkPast", configuration.OverlayMapWalkPast, v => configuration.OverlayMapWalkPast = v,
                "Approximate points only seen walking past (hollow circles).");
            ImGui.SameLine();
            changed |= Box("Never seen##OverlayMapNeverSeen", configuration.OverlayMapNeverSeen, v => configuration.OverlayMapNeverSeen = v,
                "Exact points the plugin never saw.");
            changed |= Box("Spawns now only##OverlayMapSpawnsNow", configuration.OverlayMapSpawnsNow, v => configuration.OverlayMapSpawnsNow = v,
                "Hides points whose condition is known to be unmet right now (night, weather or FATE, as in box 8). Unknown conditions stay shown.");
            ImGui.SameLine();
            changed |= Box("Pending respawn only##OverlayMapPendingOnly", configuration.OverlayMapPendingOnly, v => configuration.OverlayMapPendingOnly = v,
                "Only the points of enemies killed recently that are waiting to respawn (green ring; hover for the ~timer). The status boxes above still apply.");
            ImGui.SetNextItemWidth(200);
            var mapMax = configuration.OverlayMapMaxMarkers;
            if (ImGui.SliderInt("Max map markers##OverlayMapMax", ref mapMax, MapRates.MinMaxMarkers, MapRates.MaxMaxMarkers))
            {
                configuration.OverlayMapMaxMarkers = mapMax;
                changed = true;
            }

            ImGui.Unindent();
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("Options");
        ImGui.SetNextItemWidth(200);
        var distance = configuration.OverlayDisplayYalms;
        if (ImGui.SliderFloat("Display distance (y)##OverlayDisplay", ref distance, 20f, OverlayRates.MaxDisplayYalms, "%.0f"))
        {
            configuration.OverlayDisplayYalms = distance;
            changed = true;
        }

        ImGui.SetNextItemWidth(200);
        var scale = configuration.OverlayMarkerScale;
        if (ImGui.SliderFloat("Marker scale##OverlayScale", ref scale, 0.5f, 2f, "%.1f"))
        {
            configuration.OverlayMarkerScale = scale;
            changed = true;
        }

        ImGui.SetNextItemWidth(200);
        var opacity = configuration.OverlayOpacity;
        if (ImGui.SliderFloat("Marker opacity##OverlayOpacity", ref opacity, 0.2f, 1f, "%.2f"))
        {
            configuration.OverlayOpacity = opacity;
            changed = true;
        }

        ImGui.SetNextItemWidth(200);
        var maxMarkers = configuration.OverlayMaxMarkers;
        if (ImGui.SliderInt("Max markers##OverlayMaxMarkers", ref maxMarkers, 8, OverlayRates.DefaultMaxMarkers))
        {
            configuration.OverlayMaxMarkers = maxMarkers;
            changed = true;
        }

        ImGui.SetNextItemWidth(200);
        var listRows = configuration.OverlayListRows;
        if (ImGui.SliderInt("List rows##OverlayListRows", ref listRows, OverlayRates.MinListRows, OverlayRates.MaxListRows))
        {
            configuration.OverlayListRows = listRows;
            changed = true;
        }

        changed |= Box("Hide while in combat##OverlayHideInCombat", configuration.OverlayHideInCombat, v => configuration.OverlayHideInCombat = v,
            "Hides the window and the markers while you are in combat.");
        changed |= Box("Hide overlay##OverlayHidden", configuration.OverlayHidden, v => configuration.OverlayHidden = v,
            "Quickly hides the window and all markers without changing the other settings (recording is not affected).");
        ImGui.Unindent();

        if (changed)
            Apply(configuration);
    }

    private void Apply(Configuration.Configuration configuration)
    {
        configuration.Save();
        collectorOverlay.ApplyConfig(configuration);
    }

    private static bool Box(string label, bool value, System.Action<bool> set, string tooltip)
    {
        var current = value;
        var changed = ImGui.Checkbox(label, ref current);
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 30);
            ImGui.TextUnformatted(tooltip);
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }

        if (changed)
            set(current);
        return changed;
    }
}
