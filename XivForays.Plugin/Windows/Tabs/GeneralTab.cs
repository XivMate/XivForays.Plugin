using System.Linq;
using Dalamud.Bindings.ImGui;
using XivMate.DataGathering.Forays.Dalamud.Gathering.Fate;
using XivMate.DataGathering.Forays.Dalamud.Services;

namespace XivMate.DataGathering.Forays.Dalamud.Windows.Tabs;

/// <summary>
/// Recording choices and collector displays.
/// </summary>
internal class GeneralTab(
    Plugin plugin,
    FateModule fateModule,
    CollectorOverlayService collectorOverlay) : ITab
{
    /// <summary>Hover help of the Kugane lockbox checkbox.</summary>
    internal const string KuganeLockboxHelp =
        "Off by default. With Crowdsource data on, this setting records Eureka and Bozja lockboxes opened in Kugane. " +
        "It sends the box, items received or full-inventory flag, time, zone and map.";

    /// <inheritdoc />
    public int Index => 1;

    /// <inheritdoc />
    public string TabTitle => "General";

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
        ImGui.TextWrapped("Unticking this stops sending at once and deletes the records that were not sent yet.");

        ImGui.Spacing();
        ImGui.TextUnformatted("Record in");
        var changed = false;
        var recordEureka = configuration.RecordEureka;
        if (ImGui.Checkbox("Eureka##RecordEureka", ref recordEureka))
        {
            configuration.RecordEureka = recordEureka;
            changed = true;
        }

        changed |= Box("Bozja (incl. Zadnor, Delubrum)##RecordBozja", configuration.RecordBozja, v => configuration.RecordBozja = v,
            "In Gangos it records only your forgotten fragment appraisals: fragment, result and amount, kept or not, how many are left, time, zone and map.");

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
            "Rhalgr's Reach, with your position. Only Eureka quests are named. Needs Crowdsource data to be on.");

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

    private void DrawCollectorOverlay(Configuration.Configuration configuration)
    {
        ImGui.Separator();
        ImGui.TextUnformatted("Collector overlay");
        var changed = Box("Enable Collector Game Overlay##OverlayGameEnabled", configuration.OverlayGameEnabled,
            v => configuration.OverlayGameEnabled = v, "Show markers in the game. Live enemy updates need Crowdsource data and recording for this area.");
        if (configuration.OverlayGameEnabled)
        {
            ImGui.Indent();
            changed |= Box("Show respawn countdown##OverlayRespawn", configuration.OverlayRespawn,
                v => configuration.OverlayRespawn = v, "Shows a clock after a death. In Bozja, Zadnor and the Occult Crescent it shows the time since death.");
            changed |= Box("Show what each enemy still needs (spawn point or drop data)##OverlayEnemyMarkers", configuration.OverlayEnemyMarkers,
                v => configuration.OverlayEnemyMarkers = v, "Watch a respawn to confirm a spawn point. Drop rates need many kills.");
            changed |= Box("Spawns now only##OverlayWorldSpawnsNow", configuration.OverlayWorldSpawnsNow,
                v => configuration.OverlayWorldSpawnsNow = v, "Hide markers when the time, weather or FATE rules prevent a spawn.");
            changed |= Box("Pack watch helper##OverlayPackWatch", configuration.OverlayPackWatch,
                v => configuration.OverlayPackWatch = v, "Shows where to stand to watch as many of the pack's respawns as possible.");
            ImGui.Unindent();
        }

        changed |= Box("Enable Collector Map Overlay##OverlayMapEnabled", configuration.OverlayMapEnabled,
            v => configuration.OverlayMapEnabled = v, "Show known spawn points on your current area map. Hover a point for details.");
        if (configuration.OverlayMapEnabled)
        {
            ImGui.Indent();
            ImGui.TextUnformatted("Types to show");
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
                "Hides points whose condition is known to be unmet right now (night, weather or FATE). Unknown conditions stay shown.");
            ImGui.SameLine();
            changed |= Box("Pending respawn only##OverlayMapPendingOnly", configuration.OverlayMapPendingOnly, v => configuration.OverlayMapPendingOnly = v,
                "Only the points of enemies killed recently that are waiting to respawn (green ring; hover for the ~timer). The status boxes above still apply.");
            ImGui.Unindent();
        }

        if (configuration.OverlayGameEnabled || configuration.OverlayMapEnabled || configuration.OverlayWindowEnabled)
            changed |= Box("FATE and engagement enemies##OverlayEventEnemies", configuration.OverlayEventEnemies,
                v => configuration.OverlayEventEnemies = v,
                "Also show enemies that only come with a FATE, skirmish or critical engagement: on the map, in the game and in the window. They are recorded either way.");

        changed |= Box("Enable Collector Window##OverlayWindowEnabled", configuration.OverlayWindowEnabled,
            v => configuration.OverlayWindowEnabled = v, "Show nearby points, spawn conditions, range, readiness and coverage status.");
        if (configuration.OverlayWindowEnabled)
        {
            ImGui.Indent();
            changed |= Box("Point to the picked row##OverlayPointer", configuration.OverlayPointer,
                v => configuration.OverlayPointer = v, "With the Game Overlay on, show a guide to the point you pick in the list.");
            changed |= Box("Spawns now only##OverlayListSpawnsNow", configuration.OverlayListSpawnsNow,
                v => configuration.OverlayListSpawnsNow = v, "Hide rows when the time, weather or FATE rules prevent a spawn. The picked row stays.");
            ImGui.Unindent();
        }

        if (changed)
        {
            configuration.Save();
            collectorOverlay.ApplyConfig(configuration);
        }
    }

    internal static bool Box(string label, bool value, System.Action<bool> set, string tooltip)
    {
        var current = value;
        var changed = ImGui.Checkbox(label, ref current);
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            try
            {
                ImGui.PushTextWrapPos(ImGui.GetFontSize() * 30);
                try
                {
                    ImGui.TextUnformatted(tooltip);
                }
                finally
                {
                    ImGui.PopTextWrapPos();
                }
            }
            finally
            {
                ImGui.EndTooltip();
            }
        }

        if (changed)
            set(current);
        return changed;
    }
}
