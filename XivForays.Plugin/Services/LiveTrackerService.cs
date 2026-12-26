using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// The live tracker's hands in the game: reads the FATE and encounter lists once a second and opens the page. It listens to
/// the game only from the press until the instance is left. Read-only, and apart from the recording and its switches.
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
    private readonly LiveTrackerHttp http = new();
    private readonly LiveTracker tracker;
    private readonly LiveTrackerPublic publicTrackers;
    private bool listening, failed;
    private long nextLookMs;
    private string site = "";

    public LiveTrackerService(IFramework framework, IFateTable fateTable, IClientState clientState, ICondition condition,
        IObjectTable objectTable, IDataManager data, IPluginLog log)
    {
        (this.framework, this.fateTable, this.clientState, this.condition) = (framework, fateTable, clientState, condition);
        (this.objectTable, this.data, this.log) = (objectTable, data, log);
        tracker = new LiveTracker(http, m => log.Information(m));
        publicTrackers = new LiveTrackerPublic(http);
    }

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
        Listen();
        return true;
    }

    public PublicView PublicTrackers => publicTrackers.View;

    /// <summary>One press, one question: which public trackers are there for this data center and zone?</summary>
    public void AskPublicTrackers(Configuration.Configuration configuration)
    {
        if (publicTrackers.Ask(configuration.LiveTrackerService, ZoneHere, DataCenter()))
            Listen(); // To see the NMs that tell which one fits. They stay on this PC.
    }

    /// <summary>The one the player is on now, also when their home is on another.</summary>
    private string? DataCenter() => objectTable.LocalPlayer is { CurrentWorld.ValueNullable: { } world } && world.DataCenter.ValueNullable is { } dc
        ? dc.Name.ExtractText() : null;

    public void ForgetEurekaTracker()
    {
        eureka = null;
        tracker.GiveEureka(null);
        StopListeningWhenIdle();
    }

    public string? EurekaLink(string siteAddress, string id) =>
        ZoneHere is { } zone ? LiveTrackerProtocol.EurekaLink(siteAddress, zone, id) : null;

    /// <summary>The button: starts the tracker, or opens its page again.</summary>
    public void Open(Configuration.Configuration configuration)
    {
        site = configuration.LiveTrackerSite;
        if (PageLink(site) is { } link)
            OpenPage(link);
        else if (tracker.Press(clientState.TerritoryType, configuration.LiveTrackerService, Environment.TickCount64, DataCenter()))
        {
            tracker.GiveEureka(EurekaTracker);
            Listen();
        }
    }

    public void Stop()
    {
        tracker.Stop();
        StopListeningWhenIdle();
    }

    /// <summary>The tracker's page, also while it is still being checked. Null without a tracker or a page address.</summary>
    public string? PageLink(string siteAddress) => tracker.View switch
    {
        { State: LiveState.Live } v => LiveTrackerProtocol.Link(siteAddress, v.Zone, v.Code),
        { State: LiveState.Checking, MaybeCode.Length: > 0 } v => LiveTrackerProtocol.Link(siteAddress, v.Zone, v.MaybeCode, v.Check),
        _ => null
    };

    public static void OpenPage(string? link)
    {
        if (link != null)
            Util.OpenLink(link);
    }

    private void Listen()
    {
        if (listening)
            return;
        listening = true;
        nextLookMs = 0;
        framework.Update += OnUpdate;
        clientState.TerritoryChanged += OnTerritoryChanged;
        clientState.Logout += OnLogout;
    }

    private void StopListeningWhenIdle()
    {
        if (!listening || tracker.Running || eureka != null || publicTrackers.Wanted)
            return;
        listening = false;
        framework.Update -= OnUpdate;
        clientState.TerritoryChanged -= OnTerritoryChanged;
        clientState.Logout -= OnLogout;
    }

    // Also for the same zone again: that is another visit, and may be another instance.
    private void OnTerritoryChanged(uint territory) => Left();
    private void OnLogout(int type, int code) => Left();

    private void Left()
    {
        eureka = null;
        publicTrackers.Clear();
        tracker.Leave();
        StopListeningWhenIdle();
    }

    private void OnUpdate(IFramework updated)
    {
        var now = Environment.TickCount64;
        if (now < nextLookMs)
            return;
        nextLookMs = now + 1000;
        try
        {
            Look(now);
            _ = tracker.Send(now, () => Environment.TickCount64);
            if (tracker.TakeOpen(now))
                OpenPage(PageLink(site));
            StopListeningWhenIdle();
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
        if (!tracker.Running && !publicTrackers.Wanted)
            return;
        var territory = clientState.TerritoryType;
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] || objectTable.LocalPlayer == null)
        {
            tracker.Gap(paused: false, now);
            return;
        }
        // The raids are map layers of the zone, with lists of their own.
        if (!data.GetExcelSheet<TerritoryType>().TryGetRow(territory, out var row) || row.Map.RowId != clientState.MapId)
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
        tracker.Look(territory, fates, Encounters(territory), pcMs + (GameClock.ServerOffsetMs() ?? 0), now);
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
                found.Add(new(e.DynamicEventId, (byte)e.State, e.StartTimestamp > 0 ? e.StartTimestamp : null, e.SecondsLeft));
        return found;
    }

    public void Dispose()
    {
        eureka = null;
        publicTrackers.Dispose();
        tracker.Dispose();
        StopListeningWhenIdle();
        http.Dispose();
    }
}
