using System.Collections.Generic;
using Dalamud.Bindings.ImGui;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;
using static XivMate.DataGathering.Forays.Dalamud.Windows.Tabs.GeneralTab;

namespace XivMate.DataGathering.Forays.Dalamud.Windows.Tabs;

internal sealed class AdvancedTab(CollectorOverlayService collectorOverlay) : ITab
{
    public int Index => 3;
    public string TabTitle => "Advanced";

    private static readonly IReadOnlyList<string> PackKillSources = ["Me and my party", "Everyone nearby"];
    private readonly SaveGate edits = new();

    public void Flush(Configuration.Configuration configuration)
    {
        if (edits.Take())
            configuration.Save();
    }

    public void Draw(Configuration.Configuration configuration)
    {
        ImGui.TextUnformatted("Signs");
        collectorOverlay.DrawDiagnostics();
        var changed = false;
        var dragged = false;
        var released = false;
        ImGui.SetNextItemWidth(200);
        var distance = configuration.OverlayDisplayYalms;
        if (ImGui.SliderFloat("Display distance (y)##OverlayDisplay", ref distance, 20f, OverlayRates.MaxDisplayYalms, "%.0f"))
        {
            configuration.OverlayDisplayYalms = distance;
            dragged = true;
        }
        released |= ImGui.IsItemDeactivatedAfterEdit();

        ImGui.SetNextItemWidth(200);
        var scale = configuration.OverlayMarkerScale;
        if (ImGui.SliderFloat("Marker size on the map##OverlayScale", ref scale, 0.5f, 2f, "%.1f"))
        {
            configuration.OverlayMarkerScale = scale;
            dragged = true;
        }
        released |= ImGui.IsItemDeactivatedAfterEdit();

        ImGui.SetNextItemWidth(200);
        var opacity = configuration.OverlayOpacity;
        if (ImGui.SliderFloat("Marker opacity##OverlayOpacity", ref opacity, 0.2f, 1f, "%.2f"))
        {
            configuration.OverlayOpacity = opacity;
            dragged = true;
        }
        released |= ImGui.IsItemDeactivatedAfterEdit();

        ImGui.SetNextItemWidth(200);
        var maxMarkers = configuration.OverlayMaxMarkers;
        if (ImGui.SliderInt("Max markers##OverlayMaxMarkers", ref maxMarkers, 8, OverlayRates.DefaultMaxMarkers))
        {
            configuration.OverlayMaxMarkers = maxMarkers;
            dragged = true;
        }
        released |= ImGui.IsItemDeactivatedAfterEdit();

        ImGui.SetNextItemWidth(200);
        var listRows = configuration.OverlayListRows;
        if (ImGui.SliderInt("List rows##OverlayListRows", ref listRows, OverlayRates.MinListRows, OverlayRates.MaxListRows))
        {
            configuration.OverlayListRows = listRows;
            dragged = true;
        }
        released |= ImGui.IsItemDeactivatedAfterEdit();

        ImGui.SetNextItemWidth(200);
        var mapMax = configuration.OverlayMapMaxMarkers;
        if (ImGui.SliderInt("Max map markers, nearest to you##OverlayMapMax", ref mapMax, MapRates.MinMaxMarkers, MapRates.MaxMaxMarkers))
        {
            configuration.OverlayMapMaxMarkers = mapMax;
            dragged = true;
        }
        released |= ImGui.IsItemDeactivatedAfterEdit();

        changed |= DrawBoxes(configuration);
        ImGui.Separator();
        ImGui.TextUnformatted("Where to stand to see a pack respawn");
        ImGui.SetNextItemWidth(200);
        var killSource = configuration.OverlayPackEveryoneNearby ? 1 : 0;
        if (ImGui.Combo("Count kills from", ref killSource, PackKillSources))
        {
            configuration.OverlayPackEveryoneNearby = killSource == 1;
            changed = true;
        }

        ImGui.SetNextItemWidth(200);
        var radius = configuration.OverlayPackRadius;
        if (ImGui.SliderFloat("Keep within (y)##OverlayPackRadius", ref radius, PackWatch.MinRadius, PackWatch.MaxRadius, "%.0f"))
        {
            configuration.OverlayPackRadius = radius;
            dragged = true;
        }
        released |= ImGui.IsItemDeactivatedAfterEdit();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The plan uses 9 yalms less, because some enemies respawn a few yalms beside their last spot.");

        changed |= Box("Ring at each spawn point##OverlayPackRings", configuration.OverlayPackRings, v => configuration.OverlayPackRings = v,
            "Also a small ring at each waiting spawn point: green and thick when you are in range, yellow and thin when too far. A dot in the middle: the place is known, without it is approximate. Off: only the one area.");
        if (changed || dragged)
            collectorOverlay.ApplyConfig(configuration);
        if (edits.FinishEdit(dragged, released, changed))
            configuration.Save();
    }

    /// <summary>The finer choices that used to be on the first page.</summary>
    internal static bool DrawBoxes(Configuration.Configuration configuration)
    {
        var changed = Box("Signs at living enemies in the game##OverlayEnemyMarkers", configuration.OverlayEnemyMarkers,
            v => configuration.OverlayEnemyMarkers = v, "Off: in the game only the clocks of dead enemies are left.");
        changed |= Box("FATE and engagement enemies##OverlayEventEnemies", configuration.OverlayEventEnemies, v => configuration.OverlayEventEnemies = v,
            "Also show enemies that only come with a FATE, skirmish or critical engagement: on the map, in the game and in the list. They are recorded either way.");
        changed |= Box("Point to the picked row##OverlayPointer", configuration.OverlayPointer, v => configuration.OverlayPointer = v,
            "With \"In the game\" and \"In a list\" on, show a guide to the place you pick in the list.");
        changed |= Box("Hide while in combat##OverlayHideInCombat", configuration.OverlayHideInCombat, v => configuration.OverlayHideInCombat = v,
            "Hides the list and the signs in the game while you are in combat.");
#if XIVFORAYS_ROUTE
        changed |= Box("Use the lists on this PC##HudTestList", configuration.HudTestList, v => configuration.HudTestList = v,
            "Reads pack-test-<zone>.json or pack-<zone>.json from this PC and asks the server for none. Only for trying out a new list.");
#endif

        ImGui.Separator();
        ImGui.TextUnformatted("Spawns we don't know, on the map");
        changed |= Box("To confirm##OverlayMapToConfirm", configuration.OverlayMapToConfirm, v => configuration.OverlayMapToConfirm = v, PlaceWords.Confirm);
        ImGui.SameLine();
        changed |= Box("Walk-past only##OverlayMapWalkPast", configuration.OverlayMapWalkPast, v => configuration.OverlayMapWalkPast = v, PlaceWords.WalkPast);
        ImGui.SameLine();
        changed |= Box("Never seen##OverlayMapNeverSeen", configuration.OverlayMapNeverSeen, v => configuration.OverlayMapNeverSeen = v,
            "Nobody has seen it stand here yet.");
        changed |= Box("Finished places too##OverlayMapConfirmed", configuration.OverlayMapConfirmed, v => configuration.OverlayMapConfirmed = v,
            "A small green tick where nothing is missing, on the map only.");
        changed |= Box("Only places with a clock##OverlayMapPendingOnly", configuration.OverlayMapPendingOnly, v => configuration.OverlayMapPendingOnly = v,
            "On the map only the places of enemies killed a short while ago.");
        return changed;
    }
}
