using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;
using XivMate.DataGathering.Forays.Dalamud.Windows.Tabs;

namespace XivMate.DataGathering.Forays.Dalamud.Windows;

/// <summary>/xivforays tracker: the live tracker's buttons. docs/LIVE_TRACKER.md.</summary>
internal sealed class LiveTrackerWindow : Window
{
    private readonly Plugin plugin;
    private readonly LiveTrackerService service;
    private readonly SaveGate edits = new();
    private string pasted = "";
    private bool noTracker;

    public LiveTrackerWindow(Plugin plugin, LiveTrackerService service) : base("Live tracker##XivForaysLiveTracker")
    {
        (this.plugin, this.service) = (plugin, service);
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(360, 200), MaximumSize = new Vector2(700, 900) };
    }

    public override void OnClose()
    {
        pasted = "";
        if (edits.Take())
            plugin.Configuration.Save();
    }

    public override void Draw()
    {
        var configuration = plugin.Configuration;
        DrawOwn(configuration);
        if (service.ZoneHere != null && ForayZones.IsEureka(Plugin.ClientState.TerritoryType))
        {
            ImGui.Separator();
            DrawEureka(configuration);
        }
        ImGui.Separator();
        DrawAddresses(configuration);
    }

    private void DrawOwn(Configuration.Configuration configuration)
    {
        var view = service.View;
        var on = view.State is LiveState.Waiting or LiveState.Checking or LiveState.Live;
        var hasService = LiveTrackerProtocol.Address(configuration.LiveTrackerService) != null;
        ImGui.TextWrapped(LiveTrackerWords.About);
        ImGui.Spacing();

        var link = service.PageLink(configuration.LiveTrackerSite);
        ImGui.BeginDisabled(on ? link == null : !hasService || service.ZoneHere == null);
        if (ImGui.Button("Open live tracker"))
            service.Open(configuration);
        ImGui.EndDisabled();
        if (on)
        {
            ImGui.SameLine();
            if (ImGui.Button("Stop"))
                service.Stop();
        }

        ImGui.TextWrapped(!on && !hasService ? LiveTrackerWords.NoService
            : !on && service.ZoneHere == null ? LiveTrackerWords.WrongZone
            : LiveTrackerWords.Status(view));

        if (view.State == LiveState.Live)
        {
            ImGui.Spacing();
            ImGui.SetWindowFontScale(2f);
            ImGui.TextUnformatted(view.Code);
            ImGui.SetWindowFontScale(1f);
            if (link != null)
            {
                if (ImGui.Button("Copy link"))
                    ImGui.SetClipboardText(link);
            }
            else
                GeneralTab.Small(LiveTrackerWords.NoSite);
        }

        GeneralTab.Small(LiveTrackerWords.Sends);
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
        if ((own != null || given.Count > 0 || open.Trackers.Count > 0) && LiveTrackerProtocol.Address(configuration.LiveTrackerSite) == null)
            GeneralTab.Small(LiveTrackerWords.NoSite);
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

        ImGui.BeginDisabled(open.State == PublicState.Asking || LiveTrackerProtocol.Address(configuration.LiveTrackerService) == null);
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
        var link = service.EurekaLink(configuration.LiveTrackerSite, id);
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

    private void DrawAddresses(Configuration.Configuration configuration)
    {
        if (!ImGui.CollapsingHeader("Addresses"))
            return;
        Address("Tracker##LiveTrackerService", configuration.LiveTrackerService, v => configuration.LiveTrackerService = v);
        Address("Page##LiveTrackerSite", configuration.LiveTrackerSite, v => configuration.LiveTrackerSite = v);
    }

    private void Address(string label, string value, Action<string> set)
    {
        ImGui.SetNextItemWidth(260);
        var changed = ImGui.InputTextWithHint(label, "https://", ref value, 200);
        if (changed)
            set(value.Trim());
        if (edits.FinishEdit(changed, ImGui.IsItemDeactivatedAfterEdit(), false))
            plugin.Configuration.Save();
        if (value.Length > 0 && LiveTrackerProtocol.Address(value) == null)
            GeneralTab.Small("Needs https://, or http://localhost on this PC.");
    }
}
