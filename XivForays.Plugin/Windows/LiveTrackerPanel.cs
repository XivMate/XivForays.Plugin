using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;
using XivMate.DataGathering.Forays.Dalamud.Windows.Tabs;

namespace XivMate.DataGathering.Forays.Dalamud.Windows;

/// <summary>The live tracker's part of the home window. docs/LIVE_TRACKER.md.</summary>
internal sealed class LiveTrackerPanel(Plugin plugin, LiveTrackerService service)
{
    private readonly SaveGate edits = new();
    private string pasted = "";
    private bool noTracker;

    public void Close()
    {
        pasted = "";
        if (edits.Take())
            plugin.Configuration.Save();
    }

    public void Draw()
    {
        using var _ = Core.SlowPart.Draw("tracker panel");
        var configuration = plugin.Configuration;
        var on = configuration.TrackerOn();
        if (ImGui.Checkbox("Live tracker##LiveTrackerSwitch", ref on))
            service.Switch(configuration, on);
        GeneralTab.Small(on ? LiveTrackerWords.Sends : LiveTrackerWords.SwitchHelp);
        if (!on)
            return;
        var page = service.PageAddress(configuration);
        var view = service.View;
        var sharing = configuration.CanCrowdsourceData;
        var inZone = service.ZoneHere != null;
        var hasService = LiveTrackerProtocol.Address(configuration.TrackerAddress()) != null;

        var head = LiveTrackerHome.Top(view, sharing, configuration.TrackerStartsOnEnter(sharing), inZone, hasService);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(head.Line);
        if (head.Stop is { } stop)
        {
            ImGui.SameLine();
            if (ImGui.Button(stop ? "Stop##Tracker" : "Start##Tracker"))
            {
                if (stop)
                    service.Stop(configuration);
                else
                    service.Start(configuration);
            }
        }
        if (head.Under is { } under)
            GeneralTab.Small(under);

        if (service.NoPage(configuration))
            GeneralTab.Small(LiveTrackerWords.NoPage);

        var link = service.PageLink(page);
        ImGui.BeginDisabled(!LiveTrackerHome.CanOpen(view, sharing, inZone, hasService, link != null));
        if (MainWindow.Big(FontAwesomeIcon.BroadcastTower, "Open live tracker", "tracker", Full))
            service.Open(configuration);
        ImGui.EndDisabled();

        if (sharing && inZone)
        {
            var edit = service.EditLink(page);
            Copy(FontAwesomeIcon.Link, "Copy link", "look", view.State == LiveState.Live ? link : null, LiveTrackerHome.LookHint);
            ImGui.SameLine();
            Copy(FontAwesomeIcon.Pen, "Copy link with edit", "edit", edit, LiveTrackerHome.EditHint);
        }

        DrawPublicOfOurs(view, ForayZones.IsEureka(Plugin.ClientState.TerritoryType) && inZone);
        if (sharing && inZone && ForayZones.IsEureka(Plugin.ClientState.TerritoryType))
        {
            if (LiveTrackerHome.Follows(service.EurekaTracker, view) is { } follows)
                GeneralTab.Small(follows);
            if (ImGui.CollapsingHeader("Use another tracker"))
                DrawEureka(configuration);
        }
    }

    private static Vector2 Full => new(ImGui.GetContentRegionAvail().X, 36 * ImGuiHelpers.GlobalScale);
    private static Vector2 Half => Full with { X = (Full.X - ImGui.GetStyle().ItemSpacing.X) / 2 };

    /// <summary>A copy button with the line under it that says who may do what.</summary>
    private static void Copy(FontAwesomeIcon icon, string label, string id, string? link, string hint)
    {
        var width = ImGui.GetContentRegionAvail().X;
        if (id == "look")
            width = (width - ImGui.GetStyle().ItemSpacing.X) / 2;
        ImGui.BeginGroup();
        ImGui.BeginDisabled(link == null);
        if (MainWindow.Big(icon, label, id, new Vector2(width, 32 * ImGuiHelpers.GlobalScale)))
            ImGui.SetClipboardText(link!);
        ImGui.EndDisabled();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
        ImGui.TextDisabled(hint);
        ImGui.PopTextWrapPos();
        ImGui.EndGroup();
    }

    /// <summary>The tracker everybody knows: made at one press, filled by itself, and still here to share after leaving.</summary>
    private void DrawPublicOfOurs(LiveView view, bool eurekaHere)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (eurekaHere && plugin.Configuration.CanCrowdsourceData && view.Relay is not { Made: true })
        {
            ImGui.BeginDisabled(!LiveTrackerHome.CanMake(view.Relay, now));
            if (MainWindow.Big(FontAwesomeIcon.Plus, "Make a public ffxiv-eureka tracker", "make", Full))
                service.MakeRelay();
            ImGui.EndDisabled();
            if (LiveTrackerHome.MakeLine(view.Relay, now) is { } why)
                GeneralTab.Small(why);
        }

        if (LiveTrackerHome.Made(view) is not { } made)
            return;
        GeneralTab.Small(LiveTrackerHome.Line(view));
        if (MainWindow.Big(FontAwesomeIcon.Link, "Copy public link", "link", Half))
            ImGui.SetClipboardText(LiveTrackerProtocol.EurekaAddress(made.Id));
        ImGui.SameLine();
        if (MainWindow.Big(FontAwesomeIcon.Key, "Copy password", "password", new Vector2(ImGui.GetContentRegionAvail().X, 36 * ImGuiHelpers.GlobalScale)))
            ImGui.SetClipboardText(made.Password);
        GeneralTab.Small(LiveTrackerWords.RelayShare);
    }

    private void DrawEureka(Configuration.Configuration configuration)
    {
        var own = service.EurekaTracker;
        // Newest first. The player's own one is never swapped for another, only shown beside it.
        var given = service.View.Eureka.Where(id => id != own).ToList();
        if (own != null)
        {
            ImGui.TextUnformatted("ffxiv-eureka tracker " + own);
            DrawEurekaButtons(configuration, own);
            ImGui.SameLine();
            if (ImGui.Button("Forget it"))
                service.ForgetEurekaTracker();
        }
        if (given.Count > 0)
            ImGui.TextWrapped(own == null ? LiveTrackerWords.EurekaGiven : LiveTrackerWords.EurekaOther);
        foreach (var id in given)
        {
            ImGui.TextUnformatted(id);
            ImGui.SameLine();
            DrawEurekaButtons(configuration, id);
        }
        var open = service.PublicTrackers;
        if ((own != null || given.Count > 0 || open.Trackers.Count > 0) && LiveTrackerProtocol.Address(service.PageAddress(configuration)) == null)
            GeneralTab.Small(LiveTrackerWords.NoPage);
        if (own != null)
        {
            GeneralTab.Small(LiveTrackerWords.EurekaSends);
        }

        DrawPublic(configuration, open, id => id == own || given.Contains(id));
        if (own != null)
            return;

        ImGui.TextWrapped(LiveTrackerWords.EurekaHow);
        ImGui.SetNextItemWidth(220);
        ImGui.InputTextWithHint("##EurekaTracker", "Paste the link, then Enter", ref pasted, 100);
        if (ImGui.IsItemDeactivatedAfterEdit() && pasted.Length > 0) // Not while typing: "ffxiv-" alone looks like an ID.
            Use(pasted, keepText: true);
        // Reads the clipboard at this press only.
        ImGui.SameLine();
        if (ImGui.Button("Use the one I copied"))
            Use(ImGui.GetClipboardText(), keepText: false);
        if (noTracker)
            ImGui.TextWrapped(LiveTrackerWords.NoEurekaTracker);
        GeneralTab.Small(LiveTrackerWords.EurekaSends);
    }

    /// <summary>The one that fits first. The rest is for the player to pick from.</summary>
    private void DrawPublic(Configuration.Configuration configuration, PublicView open, Func<string, bool> shown)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (open.Trackers.FirstOrDefault(t => t.Id == open.Looks && !shown(t.Id)) is { } fits)
        {
            ImGui.TextUnformatted(LiveTrackerWords.PublicFits);
            Row(fits);
        }
        var rest = open.Trackers.Where(t => t.Id != open.Looks && !shown(t.Id)).ToList();
        if (rest.Count > 0)
            ImGui.TextWrapped(LiveTrackerWords.PublicOthers);
        foreach (var tracker in rest)
            Row(tracker);

        ImGui.BeginDisabled(open.State == PublicState.Asking || LiveTrackerProtocol.Address(configuration.TrackerAddress()) == null);
        if (ImGui.Button("Show public trackers"))
            service.AskPublicTrackers(configuration);
        ImGui.EndDisabled();
        if (open.Trackers.Count == 0 && open.State != PublicState.NotAsked)
        {
            ImGui.SameLine();
            ImGui.TextUnformatted(LiveTrackerWords.Public(open.State));
        }
        GeneralTab.Small(LiveTrackerWords.PublicHow);

        void Row(PublicTracker tracker)
        {
            ImGui.TextWrapped(tracker.Id + ": " + LiveTrackerWords.Tracker(tracker, now));
            DrawEurekaButtons(configuration, tracker.Id);
        }
    }

    private void DrawEurekaButtons(Configuration.Configuration configuration, string id)
    {
        var link = service.EurekaLink(service.PageAddress(configuration), id);
        ImGui.BeginDisabled(link == null);
        if (ImGui.Button("Open it on our site##" + id))
            LiveTrackerService.OpenPage(link);
        ImGui.SameLine();
        if (ImGui.Button("Copy link##" + id))
            ImGui.SetClipboardText(link!);
        ImGui.EndDisabled();
    }

    private void Use(string? text, bool keepText)
    {
        noTracker = !service.UseEurekaTracker(text);
        if (!noTracker || !keepText)
            pasted = "";
    }

    public void DrawAddresses(Configuration.Configuration configuration)
    {
        if (!ImGui.CollapsingHeader("Addresses"))
            return;
        Address("Tracker##LiveTrackerService", configuration.LiveTrackerService, Configuration.Configuration.OurTracker,
            v => configuration.LiveTrackerService = v);
        Address("Page##LiveTrackerSite", configuration.LiveTrackerSite, Configuration.Configuration.OurPage,
            v => configuration.LiveTrackerSite = v);
        GeneralTab.Small("Empty means ours.");
    }

    private void Address(string label, string value, string ours, Action<string> set)
    {
        ImGui.SetNextItemWidth(260);
        var changed = ImGui.InputTextWithHint(label, ours, ref value, 200);
        if (changed)
            set(value.Trim());
        if (edits.FinishEdit(changed, ImGui.IsItemDeactivatedAfterEdit(), false))
            plugin.Configuration.Save();
        if (value.Length > 0 && LiveTrackerProtocol.Address(value) == null)
            GeneralTab.Small("Needs https://, or http://localhost on this PC.");
    }
}
