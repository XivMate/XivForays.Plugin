using System.Collections.Generic;
using Dalamud.Bindings.ImGui;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;
using static XivMate.DataGathering.Forays.Dalamud.Windows.Tabs.GeneralTab;

namespace XivMate.DataGathering.Forays.Dalamud.Windows.Tabs;

internal sealed class AdvancedTab(CollectorOverlayService collectorOverlay, PoseCaptureService poseCapture) : ITab
{
    public int Index => 2;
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
        ImGui.TextUnformatted("Collector overlay");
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
        if (ImGui.SliderFloat("Marker scale##OverlayScale", ref scale, 0.5f, 2f, "%.1f"))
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
        if (ImGui.SliderInt("Max map markers##OverlayMapMax", ref mapMax, MapRates.MinMaxMarkers, MapRates.MaxMaxMarkers))
        {
            configuration.OverlayMapMaxMarkers = mapMax;
            dragged = true;
        }
        released |= ImGui.IsItemDeactivatedAfterEdit();

        changed |= Box("Show confirmed enemies too##OverlayShowConfirmed", configuration.OverlayShowConfirmed, v => configuration.OverlayShowConfirmed = v,
            "Also mark enemies in the game where there is nothing to do. The map shows those places with its own Confirmed box.");

        ImGui.SetNextItemWidth(200);
        var killSource = configuration.OverlayPackEveryoneNearby ? 1 : 0;
        if (ImGui.Combo("Count kills from", ref killSource, PackKillSources))
        {
            configuration.OverlayPackEveryoneNearby = killSource == 1;
            changed = true;
        }

        ImGui.SetNextItemWidth(200);
        var radius = configuration.OverlayPackRadius;
        if (ImGui.SliderFloat("Pack watch: keep within (y)##OverlayPackRadius", ref radius, PackWatch.MinRadius, PackWatch.MaxRadius, "%.0f"))
        {
            configuration.OverlayPackRadius = radius;
            dragged = true;
        }
        released |= ImGui.IsItemDeactivatedAfterEdit();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Pack watch plans with 9 yalms less, because some enemies come back a few yalms beside their last spot.");

        changed |= Box("Pack watch: ring at each spawn point##OverlayPackRings", configuration.OverlayPackRings, v => configuration.OverlayPackRings = v,
            "Also a small ring at each waiting spawn point: green and thick when you are in range, yellow and thin when too far. A dot in the middle: the place is known, without it is approximate. Off: only the one area.");
        changed |= Box("Hide while in combat##OverlayHideInCombat", configuration.OverlayHideInCombat, v => configuration.OverlayHideInCombat = v,
            "Hides the window and the markers while you are in combat.");

        ImGui.Separator();
        ImGui.TextUnformatted("Recording");
        var capturePass = configuration.CapturePass;
        if (ImGui.Checkbox("Capture pass (60 s idle tracks)##CapturePass", ref capturePass))
        {
            configuration.CapturePass = capturePass;
            poseCapture.CapturePass = capturePass;
            changed = true;
        }

        if (changed || dragged)
            collectorOverlay.ApplyConfig(configuration);
        if (edits.FinishEdit(dragged, released, changed))
            configuration.Save();
    }
}
