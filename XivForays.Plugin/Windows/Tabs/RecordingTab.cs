using System.Linq;
using Dalamud.Bindings.ImGui;
using XivMate.DataGathering.Forays.Dalamud.Gathering.Fate;
using XivMate.DataGathering.Forays.Dalamud.Services;
using static XivMate.DataGathering.Forays.Dalamud.Windows.Tabs.GeneralTab;

namespace XivMate.DataGathering.Forays.Dalamud.Windows.Tabs;

/// <summary>What is written down, and where. The signs have no part in it.</summary>
internal sealed class RecordingTab(FateModule fateModule, PoseCaptureService poseCapture) : ITab
{
    /// <summary>Hover help of the Kugane lockbox checkbox.</summary>
    internal const string KuganeLockboxHelp =
        "Off by default. With Share what I see on, this setting records Eureka and Bozja lockboxes opened in Kugane. " +
        "It sends the box, items received or full-inventory flag, time, zone and map.";

    public int Index => 2;
    public string TabTitle => "Recording";

    public void Draw(Configuration.Configuration configuration)
    {
        // The zone gate reads these live, so no module reload is needed.
        if (DrawBoxes(configuration))
        {
            poseCapture.CapturePass = configuration.CapturePass;
            configuration.Save();
        }

        if (configuration.CanCrowdsourceData)
            ImGui.TextUnformatted($"Fates on map: {fateModule.ActiveFates.Count()}");
    }

    internal static bool DrawBoxes(Configuration.Configuration configuration)
    {
        Small("Only while \"Share what I see\" is ticked in General.");
        ImGui.TextUnformatted("Record in");
        var changed = Box("Eureka##RecordEureka", configuration.RecordEureka, v => configuration.RecordEureka = v, "All four zones and the Baldesion Arsenal.");
        changed |= Box("Bozja (incl. Zadnor, Delubrum)##RecordBozja", configuration.RecordBozja, v => configuration.RecordBozja = v,
            "In Gangos it records only your forgotten fragment appraisals: fragment, result and amount, kept or not, how many are left, time, zone and map.");
        changed |= Box("Occult Crescent##RecordOccultCrescent", configuration.RecordOccultCrescent, v => configuration.RecordOccultCrescent = v,
            "South Horn and North Horn.");
        ImGui.Separator();
        changed |= Box("Record lockbox openings in Kugane##RecordLockboxesInKugane", configuration.RecordLockboxesInKugane,
            v => configuration.RecordLockboxesInKugane = v, KuganeLockboxHelp);
        changed |= Box("Record quest activity outside Eureka##RecordQuestNpcsOutsideEureka",
            configuration.RecordQuestNpcsOutsideEureka, v => configuration.RecordQuestNpcsOutsideEureka = v,
            "Off by default. Records NPC interactions, NPC dialogue, quest progress and cutscene timing in Kugane and " +
            "Rhalgr's Reach, with your position. Only Eureka quests are named. Needs Share what I see to be on.");
        changed |= Box("Capture pass (60 s idle tracks)##CapturePass", configuration.CapturePass, v => configuration.CapturePass = v,
            "Records how an enemy stands and moves for 60 seconds. Leave it off unless you were asked.");
        if (configuration.RecordsNothing)
            ImGui.TextUnformatted(configuration.RecordLockboxesInKugane || configuration.RecordQuestNpcsOutsideEureka
                ? "All forays are unticked. The separate options above can still record activity."
                : "All areas are unticked. Nothing will be recorded.");
        return changed;
    }
}
