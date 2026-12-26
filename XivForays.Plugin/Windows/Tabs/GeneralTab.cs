using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using XivMate.DataGathering.Forays.Dalamud.Core;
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
        var changed = DrawOnlyUpNow(configuration);
#if XIVFORAYS_ROUTE
        changed |= Box("Show kills needed for drops##OverlayDropRolls", configuration.OverlayDropRolls,
            v => configuration.OverlayDropRolls = v,
            "The number beside the yellow diamond, for example \"212/300\". Off, or with an old count, the diamond has no number and nothing gets a tick.");
        if (configuration.OverlayDropRolls)
            ImGui.TextDisabled(collectorOverlay.DropRollsAge);
#endif
        changed |= Box("Enable Collector Game Overlay##OverlayGameEnabled", configuration.OverlayGameEnabled,
            v => configuration.OverlayGameEnabled = v, "Show markers in the game. Live enemy updates need Crowdsource data and recording for this area.");
        if (configuration.OverlayGameEnabled)
        {
            ImGui.Indent();
            changed |= Box("Show respawn countdown##OverlayRespawn", configuration.OverlayRespawn,
                v => configuration.OverlayRespawn = v, "Shows when a dead enemy is back. Where nobody has measured it yet, it shows how long ago it died.");
            changed |= Box("Show what to do at each enemy##OverlayEnemyMarkers", configuration.OverlayEnemyMarkers,
                v => configuration.OverlayEnemyMarkers = v, "The signs explained below.");
            changed |= Box("Pack watch helper##OverlayPackWatch", configuration.OverlayPackWatch,
                v => configuration.OverlayPackWatch = v, "Shows where to stand to watch as many of the pack's respawns as possible.");
#if XIVFORAYS_ROUTE
            changed |= Box("Reset line in fights##OverlayResetTether", configuration.OverlayResetTether,
                v => configuration.OverlayResetTether = v, "Yalms from the spawn place; at the limit the enemy gives up.");
#endif
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
            changed |= Box("Sign for missing weakness##OverlayWeaknessMissing", configuration.OverlayWeaknessMissing,
                v => configuration.OverlayWeaknessMissing = v,
                "South and North Horn: a question mark over an enemy nobody has cast Occult Libra on yet, as far as this plugin knows.");
            changed |= Box("Show known weakness##OverlayWeaknessKnown", configuration.OverlayWeaknessKnown,
                v => configuration.OverlayWeaknessKnown = v, "South and North Horn: the element's sign over an enemy whose weakness is known.");
            CollectorOverlayService.DrawWeaknessKey(configuration.OverlayWeaknessMissing, configuration.OverlayWeaknessKnown);
#endif
            ImGui.Unindent();
        }

        changed |= Box("Enable Collector Map Overlay##OverlayMapEnabled", configuration.OverlayMapEnabled,
            v => configuration.OverlayMapEnabled = v, "Show known spawn points on your current area map. Hover a point for details.");
        if (configuration.OverlayMapEnabled)
        {
            ImGui.Indent();
            ImGui.TextUnformatted("Types to show");
            changed |= Box("Confirmed##OverlayMapConfirmed", configuration.OverlayMapConfirmed, v => configuration.OverlayMapConfirmed = v,
                "Places we know: a diamond or a tick.");
            ImGui.SameLine();
            changed |= Box("To confirm##OverlayMapToConfirm", configuration.OverlayMapToConfirm, v => configuration.OverlayMapToConfirm = v,
                "Blue X. " + PlaceWords.Confirm);
            ImGui.SameLine();
            changed |= Box("Walk-past only##OverlayMapWalkPast", configuration.OverlayMapWalkPast, v => configuration.OverlayMapWalkPast = v,
                "Blue X. " + PlaceWords.WalkPast);
            ImGui.SameLine();
            changed |= Box("Never seen##OverlayMapNeverSeen", configuration.OverlayMapNeverSeen, v => configuration.OverlayMapNeverSeen = v,
                "Blue X. Nobody has seen it stand here yet.");
            changed |= Box("Pending respawn only##OverlayMapPendingOnly", configuration.OverlayMapPendingOnly, v => configuration.OverlayMapPendingOnly = v,
                "Only the points of enemies killed recently that are waiting to respawn (green ring; hover for the ~timer). The status boxes above still apply.");
            ImGui.Unindent();
        }

        if (configuration.OverlayGameEnabled || configuration.OverlayMapEnabled)
            DrawSigns(configuration.OverlayShowConfirmed);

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
            ImGui.Unindent();
        }

        if (changed)
        {
            configuration.Save();
            collectorOverlay.ApplyConfig(configuration);
        }
    }

    /// <summary>The only place that says what the signs in the game and on the map mean.</summary>
    private static void DrawSigns(bool ticksShown)
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("Signs");
        var list = ImGui.GetWindowDrawList();
        var line = ImGui.GetTextLineHeight();
        foreach (var sign in new[] { Sign.PlaceUnknown, Sign.DropsMissing, Sign.Done })
        {
            CollectorOverlayService.DrawSign(list, ImGui.GetCursorScreenPos() + new Vector2(line * 0.6f, line * 0.5f), line * 0.4f, sign);
            ImGui.Dummy(new Vector2(line * 1.2f, line));
            ImGui.SameLine();
            ImGui.TextUnformatted(Signs.Meaning(sign));
        }
#if XIVFORAYS_ROUTE
        ImGui.TextDisabled("12/300: kills, one for each player recording.");
        ImGui.TextDisabled("Diamond, tick and number: Bozja and Zadnor only.");
#else
        ImGui.TextDisabled("Diamond: Bozja and Zadnor only.");
#endif
        ImGui.TextDisabled(ticksShown ? "No sign: no drops for you." : "No sign: done, or no drops for you.");
        ImGui.Spacing();
    }

    internal const string OnlyUpNowHelp =
        "On: only what can be there right now, by day or night, the weather and the FATEs that are up. " +
        "Off: everything, and what isn't up now is fainter. " +
        "Places where we don't know the time or weather yet always show, and so does one you picked.";

    /// <summary>One switch for the map, the game and the window. It shows the mixed mark while old settings differ.</summary>
    private static bool DrawOnlyUpNow(Configuration.Configuration configuration)
    {
        const int all = 0b111;
        var flags = (configuration.OverlayMapSpawnsNow ? 1 : 0) | (configuration.OverlayWorldSpawnsNow ? 2 : 0) |
            (configuration.OverlayListSpawnsNow ? 4 : 0);
        // The game's UI library draws the mixed mark by itself while some of the bits are set, and a press then sets them all.
        var pressed = ImGui.CheckboxFlags("Only show what's up now##OverlayOnlyUpNow", ref flags, all);
        Help(OnlyUpNowHelp);
        if (pressed)
            configuration.SetOverlayOnlyUpNow((flags & all) == all);
        else if (configuration.OverlayOnlyUpNow == null)
            ImGui.TextWrapped(configuration.OverlayOnlyUpNowMixed());
        return pressed;
    }

    internal static bool Box(string label, bool value, System.Action<bool> set, string tooltip)
    {
        var current = value;
        var changed = ImGui.Checkbox(label, ref current);
        Help(tooltip);
        if (changed)
            set(current);
        return changed;
    }

    private static void Help(string tooltip)
    {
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
    }
}
