using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// The live tracker's hands in the game: reads the FATE and encounter lists once a second and opens the page. It reads
/// them only in the zones that have a tracker, from coming in until leaving, so a press late in a visit knows all of it. Nothing is sent before the press, or the tick box's press on entering. Read-only, and apart from the recording and its switches.
/// </summary>
internal sealed class LiveTrackerService : IDisposable
{
    private readonly IFramework framework;
    private readonly IFateTable fateTable;
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly IObjectTable objectTable;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly LiveTrackerHttp http;
    /// <summary>The plugin's settings, for the upload key (read when a request is made, never kept apart) and the tick box.</summary>
    private Configuration.Configuration? settings;
    private readonly LiveTracker tracker;
    private readonly LiveTrackerPublic publicTrackers;
    private bool listening, failed, disposed;
    private long nextLookMs;
    private readonly TrackerPage page = new(TrackerPageHttp.Get);

    public LiveTrackerService(IFramework framework, IFateTable fateTable, IClientState clientState, ICondition condition,
        IObjectTable objectTable, IDataManager data, IPluginLog log)
    {
        (this.framework, this.fateTable, this.clientState, this.condition) = (framework, fateTable, clientState, condition);
        (this.objectTable, this.data, this.log) = (objectTable, data, log);
        http = new LiveTrackerHttp(() => settings?.SystemConfiguration.ApiKey);
        tracker = new LiveTracker(http, m => log.Information(m));
        publicTrackers = new LiveTrackerPublic(http);
        clientState.TerritoryChanged += OnTerritoryChanged;
        clientState.Logout += OnLogout;
        Listen();
    }

    public void Follow(Configuration.Configuration configuration) => settings = configuration;

    public LiveView View => tracker.View;
    public string? ZoneHere => LiveTrackerProtocol.ZoneOf(clientState.TerritoryType);

    /// <summary>The ffxiv-eureka tracker the player put in. In memory only, and gone when they leave the zone.</summary>
    public string? EurekaTracker => ZoneHere is { } here && eureka is { } e && e.Zone == here ? e.Id : null;
    private (string Zone, string Id)? eureka;

    /// <summary>False when the text is no tracker link. Nothing of it is kept then.</summary>
    public bool UseEurekaTracker(string? text)
    {
        if (!ForayZones.IsEureka(clientState.TerritoryType) || ZoneHere is not { } zone || LiveTrackerProtocol.EurekaId(text) is not { } id)
            return false;
        eureka = (zone, id);
        tracker.GiveEureka(id); // Does nothing while the live tracker is off.
        return true;
    }

    public PublicView PublicTrackers => publicTrackers.View;

    /// <summary>One press, one question: which public trackers are there for this data center and zone?</summary>
    public void AskPublicTrackers(Configuration.Configuration configuration)
    {
        if (!configuration.TrackerOn())
            return;
        settings = configuration;
        // The NMs that tell which one fits come from the looks. They stay on this PC.
        publicTrackers.Ask(configuration.TrackerAddress(), ZoneHere, DataCenter());
    }

    /// <summary>The one the player is on now, also when their home is on another.</summary>
    private string? DataCenter() => objectTable.LocalPlayer is { CurrentWorld.ValueNullable: { } world } && world.DataCenter.ValueNullable is { } dc
        ? dc.Name.ExtractText() : null;

    public void ForgetEurekaTracker()
    {
        eureka = null;
        tracker.GiveEureka(null);
    }

    public string? EurekaLink(string siteAddress, string id) =>
        ZoneHere is { } zone ? LiveTrackerProtocol.EurekaLink(siteAddress, zone, id) : null;

    /// <summary>The page to open; empty while there is none. Asks our site once, away from the calling thread.</summary>
    public string PageAddress(Configuration.Configuration configuration)
    {
        var known = configuration.PageAddress();
        if (known.Length > 0 || !configuration.TrackerOn())
            return known;
        _ = page.Ask();
        return page.Found;
    }

    public bool NoPage(Configuration.Configuration configuration) => configuration.PageAddress().Length == 0 && page.None;

    /// <summary>The tracker's tick box. Unticked, everything stops at once.</summary>
    public void Switch(Configuration.Configuration configuration, bool on)
    {
        settings = configuration;
        configuration.LiveTrackerSwitch = on;
        if (on)
            configuration.TrackerOnEnter = null;
        else
            Off();
        configuration.Save();
    }

    private void Off()
    {
        eureka = null;
        publicTrackers.Clear();
        tracker.SwitchedOff();
    }

    /// <summary>The button: starts the tracker, or opens its page again.</summary>
    public void Open(Configuration.Configuration configuration)
    {
        if (!configuration.CanCrowdsourceData || !configuration.TrackerOn())
            return;
        settings = configuration;
        Remember(configuration, true);
        if (OwnLink(PageAddress(configuration)) is { } link)
            OpenPage(link);
        else if (tracker.Press(clientState.TerritoryType, configuration.TrackerAddress(), Environment.TickCount64, DataCenter()))
            tracker.GiveEureka(EurekaTracker);
    }

    /// <summary>The Start button: as on entering, no page opens.</summary>
    public void Start(Configuration.Configuration configuration)
    {
        if (!configuration.CanCrowdsourceData || !configuration.TrackerOn())
            return;
        settings = configuration;
        Remember(configuration, true);
        if (tracker.Press(clientState.TerritoryType, configuration.TrackerAddress(), Environment.TickCount64, DataCenter(), openPage: false))
            tracker.GiveEureka(EurekaTracker);
    }

    /// <summary>The Stop button. It holds until Start is pressed, so it is saved.</summary>
    public void Stop(Configuration.Configuration configuration)
    {
        Remember(configuration, false);
        tracker.Stop();
    }

    private static void Remember(Configuration.Configuration configuration, bool wanted)
    {
        if (configuration.TrackerOnEnter == wanted || wanted && configuration.TrackerOnEnter == null)
            return;
        configuration.TrackerOnEnter = wanted;
        configuration.Save();
    }

    /// <summary>The tracker's page, also while it is still being checked. Null without a tracker or a page address.</summary>
    public string? PageLink(string siteAddress) => tracker.View switch
    {
        { State: LiveState.Live } v => LiveTrackerProtocol.Link(siteAddress, v.Zone, v.Code),
        { State: LiveState.Checking, MaybeCode.Length: > 0 } v => LiveTrackerProtocol.Link(siteAddress, v.Zone, v.MaybeCode, v.Check),
        _ => null
    };

    /// <summary>For the player and whom they trust: with it a page can press Pop, Done and change a time. Null: only the plain link is there.</summary>
    public string? EditLink(string siteAddress) => tracker.EditLink(siteAddress);

    public void MakeRelay() => tracker.MakeRelay(Environment.TickCount64);

    /// <summary>Our page following the ffxiv-eureka tracker of this instance, with its password. It has all that the live view has not.</summary>
    private string? RelayLink(string siteAddress) => tracker.View is { State: LiveState.Live, Relay: { Made: true } relay } v
        ? LiveTrackerProtocol.RelayLink(siteAddress, v.Zone, relay) : null;

    /// <summary>What the button opens.</summary>
    private string? OwnLink(string siteAddress) => RelayLink(siteAddress) ?? EditLink(siteAddress) ?? PageLink(siteAddress);

    public static void OpenPage(string? link)
    {
        if (link != null)
            WebPage.Open(link);
    }

    /// <summary>Once a second, but only in a zone that has a tracker. Everywhere else nothing runs.</summary>
    private void Listen()
    {
        var wanted = !disposed && ZoneHere != null;
        if (wanted == listening)
            return;
        listening = wanted;
        nextLookMs = 0;
        if (wanted)
            framework.Update += OnUpdate;
        else
            framework.Update -= OnUpdate;
    }

    // Also for the same zone again: that is another visit, and may be another instance.
    private void OnTerritoryChanged(uint territory)
    {
        Left();
        Listen();
    }

    private void OnLogout(int type, int code) => Left();

    private void Left()
    {
        eureka = null;
        publicTrackers.Clear();
        tracker.Leave();
    }

    private void OnUpdate(IFramework updated)
    {
        var now = Environment.TickCount64;
        if (now < nextLookMs)
            return;
        nextLookMs = now + 1000;
        try
        {
            // Switched off, the game's lists are not read and nothing is kept.
            if (settings is not { } own || !own.TrackerOn())
            {
                Off();
                return;
            }

            _ = PageAddress(own);
            Look(now);
            _ = tracker.Send(now, () => Environment.TickCount64);
            if (tracker.TakeOpen(now))
                OpenPage(OwnLink(PageAddress(own)));
        }
        catch (Exception e)
        {
            if (!failed)
                log.Warning($"Live tracker: a look failed ({e.GetType().Name}); further ones are not logged.");
            failed = true;
        }
    }

    private void Look(long now)
    {
        var territory = clientState.TerritoryType;
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] || objectTable.LocalPlayer == null)
        {
            tracker.Gap(paused: false, now);
            return;
        }
        if (!data.GetExcelSheet<TerritoryType>().TryGetRow(territory, out var row) ||
            LiveTrackerProtocol.PausesOnMap(territory, clientState.MapId, row.Map.RowId))
        {
            tracker.Gap(paused: true, now);
            return;
        }

        var fates = new List<FateSnapshot>();
        foreach (var fate in fateTable)
            if (fate.TerritoryType.RowId == territory)
                fates.Add(new FateSnapshot(fate.FateId, (byte)fate.State, fate.Progress, fate.StartTimeEpoch,
                    fate.Position.X, fate.Position.Y, fate.Position.Z, fate.Radius));
        publicTrackers.Look(fates);
        var pcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        tracker.Look(territory, fates, Encounters(territory), pcMs + (GameClock.ServerOffsetMs() ?? 0), now, FallenStars(territory));
        if (settings is { CanCrowdsourceData: false })
            tracker.SharingOff();
        else if (settings is { } own && own.TrackerStartsOnEnter(own.CanCrowdsourceData) && tracker.PressOnEnter(territory, own.TrackerAddress(), now, DataCenter()))
            tracker.GiveEureka(EurekaTracker);
    }

    /// <summary>The star enemies that lie dead where the game shows them to this player. None out of sight: nobody is told of those.</summary>
    private List<uint>? FallenStars(uint territory)
    {
        if (!ForayZones.IsBozjaField(territory))
            return null;
        var found = new List<uint>();
        foreach (var obj in objectTable)
            if (obj is IBattleNpc { CurrentHp: 0, MaxHp: > 0 } enemy && LiveTrackerProtocol.IsStar(territory, enemy.BaseId))
                found.Add(enemy.BaseId);
        return found;
    }

    /// <summary>The same list as ForaySignalModule.SampleEncounters reads. Null when it isn't there.</summary>
    private static unsafe List<LiveEncounter>? Encounters(uint territory)
    {
        if (!ForayZones.HasCriticalEngagements(territory))
            return null;
        var events = EventFramework.Instance();
        var director = events == null ? null : events->DirectorModule.ActiveContentDirector;
        if (director == null)
            return null;
        var type = ((PublicContentDirector*)director)->Type;
        DynamicEventContainer* container =
            ForayZones.IsBozja(territory) && type == PublicContentDirectorType.Bozja ? &((PublicContentBozja*)director)->DynamicEventContainer :
            ForayZones.IsOccultCrescent(territory) && type == PublicContentDirectorType.OccultCrescent ? &((PublicContentOccultCrescent*)director)->DynamicEventContainer :
            null;
        if (container == null)
            return null;
        var found = new List<LiveEncounter>();
        foreach (ref var e in container->Events)
            if (e.DynamicEventId != 0 && e.State != DynamicEventState.Inactive)
                found.Add(new(e.DynamicEventId, (byte)e.State, e.StartTimestamp > 0 ? e.StartTimestamp : null, e.SecondsLeft,
                    e.Duration * 60u)); // The sheet's length in minutes.
        return found;
    }

    public void Dispose()
    {
        disposed = true;
        clientState.TerritoryChanged -= OnTerritoryChanged;
        clientState.Logout -= OnLogout;
        Listen();
        eureka = null;
        publicTrackers.Dispose();
        tracker.Dispose();
        http.Dispose();
    }
}
