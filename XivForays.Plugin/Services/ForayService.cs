using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>Who the recorder is, compared in memory and never written or sent.</summary>
internal readonly record struct OwnCharacter(uint Entity, uint World, string Name);

/// <summary>
/// The zone gate. Territory IDs (any client language) from <see cref="ForayZones"/>; any map layer that
/// belongs to the zone (Baldesion Arsenal, the Dalriada, Delubrum floors, Forked Tower ...) is accepted.
/// Outside a gated territory every check is a single cached boolean, so no other work happens.
/// The per-content toggles (Record in: Eureka / Bozja / Occult Crescent) are read live from the configuration on
/// every check, so ticking or unticking takes effect at once without a zone change.
/// </summary>
public sealed class ForayService : IDisposable
{
    private readonly IClientState clientState;
    private readonly ICondition condition;
    private readonly IDataManager dataManager;
    private readonly Plugin plugin;
    private uint territoryId;
    private bool forayTerritory;
    private uint cachedMapId = uint.MaxValue;
    private bool cachedMapRecordable;

    public Guid VisitId { get; private set; } = Guid.NewGuid();
    internal DebugAttribution Attribution { get; } = new();
    /// <summary>The overlay's request for the zone list, for the heartbeat; null while the overlay is off.</summary>
    internal PackFeed? ListFeed { get; set; }
    private ChatFilterCheck chatFilters = new();
    private int filterVersion;

    internal ChatFilterCheck ChatFilters
    {
        get
        {
            if (filterVersion != RecordingVersion)
            {
                chatFilters = new();
                filterVersion = RecordingVersion;
            }
            return chatFilters;
        }
    }

    internal void ClearChatFilters() => chatFilters = new();

    internal string? ChatFilterWarning => plugin.Configuration.CanCrowdsourceData && IsInRecordableTerritory()
        ? ChatFilters.Read(Environment.TickCount64).Warning : null;

    public ForayService(IClientState clientState, ICondition condition, IDataManager dataManager, Plugin plugin)
    {
        this.plugin = plugin;
        this.clientState = clientState;
        this.condition = condition;
        this.dataManager = dataManager;
        loggedOut = !clientState.IsLoggedIn;
        OnTerritoryChanged(clientState.TerritoryType);
        clientState.TerritoryChanged += OnTerritoryChanged;
        clientState.Logout += OnLogout;
        clientState.Login += OnLogin;
        if (plugin.RecorderLease is { } lease)
        {
            lease.TookOver += StartVisit;
            lease.Lost += StartVisit;
            lease.GaveUp += OnGaveUp;
        }
    }

    /// <summary>
    /// False while another copy of the plugin in this game holds the recorder lease (job 1508G): every capture gate below
    /// is false. Separate from the zone checks, so the UI can say "standby" instead of "not in a foray zone".
    /// </summary>
    public bool IsRecorder => RecorderGate.Admit(plugin.RecorderLease, plugin.IsDisposed);

    private bool Standby => !IsRecorder;

    /// <summary>Visits this copy recorded in; their visit-end flush is admitted even after the lease went to another copy.</summary>
    internal FlushAuthorization Flush { get; } = new();

    /// <summary>Admission of a record about to be queued: the normal gate, or the flush of a visit this copy recorded in.</summary>
    public bool Admits(Guid recordVisit) => RecorderGate.AdmitRecord(plugin.RecorderLease, plugin.IsDisposed, Flush, recordVisit);

    private void OnGaveUp() => Flush.Add(VisitId);

    // Taking the lease over, or losing it, starts a new visit id: the modules close what they hold exactly as on a
    // zone change. A visit that starts this way is not a zone entry.
    private void StartVisit()
    {
        VisitId = Guid.NewGuid();
        Attribution.StartVisit(VisitId);
        ClearChatFilters();
    }

    internal static bool IsEureka(uint territory) => ForayZones.IsEureka(territory);
    internal static bool IsOccultCrescent(uint territory) => ForayZones.IsOccultCrescent(territory);

    internal Configuration.Configuration Settings => plugin.Configuration;

    /// <summary>True when the user has ticked the content (Eureka, Bozja or Occult Crescent) this territory belongs to.</summary>
    public bool IsContentEnabled(uint territory) => plugin.Configuration.RecordsTerritory(territory);

    /// <summary>Changes whenever a Record in toggle changes (job 2356P).</summary>
    public int RecordingVersion => plugin.Configuration.RecordingVersion;

    /// <summary>Rises each time Bozja is unticked.</summary>
    public int BozjaOptOuts => plugin.Configuration.BozjaOptOuts;


    /// <summary>The "Record lockbox openings in Kugane" opt-in (job 0056C), read live.</summary>
    public bool RecordsLockboxesInKugane => plugin.Configuration.RecordLockboxesInKugane;

    /// <summary>The client's map id now (a plain property read, no game function call): the Kugane kind 26 mapId.</summary>
    public uint CurrentMapId => clientState.MapId;

    /// <summary>The territory the player is in (from TerritoryChanged).</summary>
    public uint TerritoryId => territoryId;

    internal bool IsLoggedIn => clientState.IsLoggedIn;

    public bool IsInRecordableTerritory() => IsReceiving() && !IsLoading;

    /// <summary>
    /// The same without the loading screen: what the game says to the player counts there too. A teleport inside the zone shows
    /// one, and a party member's kill can pay in those seconds. Positions and everything in view mean nothing then.
    /// </summary>
    internal bool IsReceiving() => !Standby && forayTerritory && IsContentEnabled(territoryId) && IsInTerritory() && MapMatchesTerritory();

    /// <summary>Whether what the player is paid here belongs into the records at all, whatever the game shows at the moment.</summary>
    internal bool WantsAwards => !Standby && forayTerritory && IsContentEnabled(territoryId);

    internal bool IsLoading => condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];

    // Kept in memory for the visit only, and forgotten at logout: the own character can be missing for a moment while the screen loads.
    private (Guid Visit, OwnCharacter Who) own;

    private bool loggedOut;

    private void OnLogout(int type, int code)
    {
        own = default;
        loggedOut = true;
        Follow();
    }

    // Logging in again in the same zone is no zone change.
    private void OnLogin()
    {
        loggedOut = false;
        Follow();
    }

    /// <summary>
    /// Turns on what belongs here and the rest off. By zone and ticks alone: neither a loading screen nor an unreadable character
    /// counts as leaving, so what is paid during a teleport inside the zone is kept.
    /// </summary>
    internal void Follow()
    {
        if (!plugin.Loaded || plugin.IsDisposed)
            return;
        if (!Plugin.Framework.IsInFrameworkUpdateThread)
        {
            _ = Plugin.Framework.RunOnFrameworkThread(Follow);
            return;
        }
        var config = plugin.Configuration;
        var place = loggedOut ? Place.None : Places.Of(territoryId, config, config.CanCrowdsourceData);
        if (!place.HasFlag(Place.Lease))
            plugin.RecorderLease?.Tick(false); // Given back at once, for another copy.
        else if (Standby)
            place &= Place.Lease | Place.Map;
        plugin.Zones.Follow(place);
    }

    /// <summary>The own character, also while it can't be read for a moment. Null when it was not seen in this visit yet.</summary>
    internal OwnCharacter? Own()
    {
        if (Plugin.ObjectTable.LocalPlayer is { } player)
            own = (VisitId, new OwnCharacter(player.EntityId, player.HomeWorld.RowId, player.Name.TextValue));
        return own.Visit == VisitId ? own.Who : null;
    }

    /// <summary>Its number, or 0. Off the game's thread only the remembered one.</summary>
    internal uint OwnEntity(bool gameThread = true) =>
        gameThread && Plugin.ObjectTable.LocalPlayer is { } player ? player.EntityId : own.Visit == VisitId ? own.Who.Entity : 0;

    public bool IsInQuestRecordingTerritory()
    {
        var config = plugin.Configuration;
        return !Standby && ForayZones.IsQuestRecordingEnabled(territoryId, config.RecordEureka, config.RecordQuestNpcsOutsideEureka) &&
               HasLoadedTerritory() && MapMatchesTerritory();
    }

    private bool HasLoadedTerritory() => IsInTerritory() && !IsLoading;

    private bool IsInTerritory() => clientState.IsLoggedIn && territoryId == clientState.TerritoryType;

    private bool MapMatchesTerritory()
    {
        var mapId = clientState.MapId;
        if (mapId != cachedMapId)
        {
            cachedMapId = mapId;
            cachedMapRecordable = mapId != 0 &&
                                  dataManager.GetExcelSheet<Map>().TryGetRow(mapId, out var map) &&
                                  map.TerritoryType.RowId == territoryId;
        }

        return cachedMapRecordable;
    }

    /// <summary>
    /// Kind 26: 1 a recorded Eureka zone, 2 opted-in Kugane, 3 a recorded Bozja zone, else 0.
    /// </summary>
    public byte LockboxPlace()
    {
        if (ForayZones.IsEureka(territoryId))
            return IsInRecordableTerritory() ? FieldworkRows.PlaceEureka : (byte)0;
        if (ForayZones.IsBozja(territoryId))
            return IsInRecordableTerritory() ? FieldworkRows.PlaceBozja : (byte)0;
        return IsInKuganeOptIn() ? FieldworkRows.PlaceKugane : (byte)0;
    }

    /// <summary>Whether an appraisal here is recorded: the Bozja zones, and Gangos, where nothing else is.</summary>
    public bool RecordsAppraisals =>
        ForayZones.IsBozja(territoryId) ? IsReceiving()
            : territoryId == ForayZones.Gangos && !Standby && plugin.Configuration.RecordBozja && IsInTerritory() && MapMatchesTerritory();

    /// <summary>In Kugane, logged in, not loading, with the Kugane lockbox opt-in on.</summary>
    public bool IsInKuganeOptIn() =>
        !Standby && territoryId == FieldworkRows.Kugane && plugin.Configuration.RecordLockboxesInKugane && HasLoadedTerritory();

    private void OnTerritoryChanged(uint territory)
    {
        if (IsRecorder)
            Flush.Add(VisitId); // the visit being left was recorded by this copy
        territoryId = territory;
        forayTerritory = ForayZones.IsForayTerritory(territory);
        cachedMapId = uint.MaxValue;
        cachedMapRecordable = false;
        StartVisit();
        if (clientState.IsLoggedIn)
            loggedOut = false;
        Follow();
    }

    public void Dispose()
    {
        clientState.TerritoryChanged -= OnTerritoryChanged;
        clientState.Logout -= OnLogout;
        clientState.Login -= OnLogin;
        own = default;
        if (plugin.RecorderLease is { } lease)
        {
            lease.TookOver -= StartVisit;
            lease.Lost -= StartVisit;
            lease.GaveUp -= OnGaveUp;
        }
    }
}
