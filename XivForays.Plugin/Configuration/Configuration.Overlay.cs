using System;
using System.Linq;
using System.Runtime.Serialization;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Configuration;

/// <summary>Collector settings. Recording consent is independent of all three displays.</summary>
public partial class Configuration
{
    public bool OverlayGameEnabled { get; set; } = true;
    public bool OverlayMapEnabled { get; set; } = true;
    public bool OverlayWindowEnabled { get; set; }

    // The master and numbered options are read only during migration.
    public bool OverlayEnabled { get; set; }
    public bool OverlayNearbyList { get; set; }
    public bool OverlayRange { get; set; }
    public bool OverlayLocalConfirm { get; set; }
    public bool OverlayMap { get; set; }
    public bool OverlayConditions { get; set; }
    public bool OverlayHidden { get; set; }

    // Read the old empty-point choice separately regardless of JSON key order. Version 2 saves
    // both names with the single marker choice so the two can no longer disagree on disk.
    private bool legacyEmptyPoints;
    public bool OverlayEmptyPoints
    {
        get => OverlaySettingsVersion < 2 ? legacyEmptyPoints : OverlayEnemyMarkers;
        set => legacyEmptyPoints = value;
    }

    public bool OverlayPointer { get; set; } = true;

    // Missing keys meant off in older profiles. These two options start on for new installs.
    private bool? respawn;
    private bool? enemyMarkers;

    public bool OverlayRespawn
    {
        get => respawn ?? OverlaySettingsVersion >= 2;
        set => respawn = value;
    }

    public bool OverlayEnemyMarkers
    {
        get => enemyMarkers ?? OverlaySettingsVersion >= 2;
        set => enemyMarkers = value;
    }

    /// <summary>No box any more: what is finished has no sign. Kept for whoever goes back to an older version.</summary>
    public bool OverlayShowConfirmed { get; set; } = false;

    /// <summary>Pack watch: the spawn points of a killed pack, the spot that keeps all of them in range.</summary>
    public bool OverlayPackWatch
    {
        get => packWatch ?? HudSettingsVersion >= 1; // On for new installs, off where an older version never asked.
        set => packWatch = value;
    }

    private bool? packWatch;

    /// <summary>Missing from older profiles, so they also start with just own and party kills.</summary>
    public bool OverlayPackEveryoneNearby { get; set; } = false;

    /// <summary>Pack watch keep-within radius (yalms, 50 to 80, default 60: a margin under the 80 y rule).</summary>
    public float OverlayPackRadius { get; set; } = PackWatch.DefaultRadius;

    /// <summary>Pack watch: a small ring at each waiting spawn point as well as the one area (off by default).</summary>
    public bool OverlayPackRings { get; set; } = false;

    /// <summary>Single-point ground circles (80 y watch, 70 y photo) around the selected point, under Pack watch.</summary>
    public bool OverlayRings { get; set; } = false;

    public bool OverlayMapConfirmed { get; set; } = false;
    public bool OverlayMapToConfirm { get; set; } = true;
    public bool OverlayMapWalkPast { get; set; } = true;
    public bool OverlayMapNeverSeen { get; set; } = true;

    /// <summary>
    /// Hide points whose condition (night, weather, FATE) is known to be unmet now. On by default; a config saved
    /// before overlay settings version 1 stored false here without the choice being made, so <see cref="MigrateOverlay"/> turns it on.
    /// </summary>
    public bool OverlayMapSpawnsNow { get; set; } = true;

    /// <summary>The nearby list leaves out points whose condition is known to be unmet now (the picked row stays).</summary>
    public bool OverlayListSpawnsNow { get; set; } = true;

    /// <summary>Markers in the world leave out points whose condition is known to be unmet now (the picked point stays).</summary>
    public bool OverlayWorldSpawnsNow { get; set; } = true;

    /// <summary>
    /// The one switch "Only show what's up now" over the three above, which stay as they are saved. Null: they differ, from
    /// the time each display had its own box. Nothing changes them until the switch is pressed.
    /// </summary>
    internal bool? OverlayOnlyUpNow =>
        OverlayMapSpawnsNow == OverlayWorldSpawnsNow && OverlayMapSpawnsNow == OverlayListSpawnsNow ? OverlayMapSpawnsNow : null;

    internal void SetOverlayOnlyUpNow(bool on) => OverlayMapSpawnsNow = OverlayWorldSpawnsNow = OverlayListSpawnsNow = on;

    /// <summary>"On for the map. Off for the game and the window. Press it to turn it on for all three." "" when they agree.</summary>
    internal string OverlayOnlyUpNowMixed()
    {
        if (OverlayOnlyUpNow != null)
            return "";
        (string Name, bool On)[] all = [("the map", OverlayMapSpawnsNow), ("the game", OverlayWorldSpawnsNow), ("the window", OverlayListSpawnsNow)];
        string Names(bool on) => string.Join(" and ", all.Where(d => d.On == on).Select(d => d.Name));
        return $"On for {Names(true)}. Off for {Names(false)}. Press it to turn it on for all three.";
    }

#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
    /// <summary>A sign over an enemy in the Horns whose weakness isn't known (Core/WeaknessBook.cs).</summary>
    public bool OverlayWeaknessMissing { get; set; } =
#if XIVFORAYS_ROUTE
        true;
#else
        false;
#endif

    /// <summary>The element's sign over an enemy whose weakness is known.</summary>
    public bool OverlayWeaknessKnown { get => weaknessKnown ?? true; set => weaknessKnown = value; }

    private bool? weaknessKnown;

    /// <summary>
    /// Notes of older versions, by enemy name id. A name has one enemy for each knowledge level and these don't say which,
    /// so they only make a weakness "probably". Kept: what was noted is the player's.
    /// </summary>
    public System.Collections.Generic.Dictionary<uint, byte> WeaknessSeen { get; set; } = new();

    /// <summary>Enemy base id to the weakness seen on that enemy on this PC (bits, Core/WeaknessBook.cs).</summary>
    public System.Collections.Generic.Dictionary<uint, byte> WeaknessSeenByEnemy { get; set; } = new();

    /// <summary>Enemy base id to name id, for the enemies of <see cref="WeaknessSeenByEnemy"/>.</summary>
    public System.Collections.Generic.Dictionary<uint, uint> WeaknessNameOfEnemy { get; set; } = new();
#endif

#if XIVFORAYS_ROUTE
    /// <summary>"Drops that need more kills" (docs/SIGNS.md). Not in a published build.</summary>
    public bool OverlayDropRolls { get; set; } = true;

    /// <summary>A line to the spawn place with the yalms, for enemies in a fight (Core/Tether.cs). Not in a published build.</summary>
    public bool OverlayResetTether { get => resetLine ?? true; set => resetLine = value; }

    private bool? resetLine;
#endif

    /// <summary>Enemies of FATEs, skirmishes and critical engagements on every display (off by default). They are recorded either way.</summary>
    public bool OverlayEventEnemies { get; set; } = false;

    /// <summary>Only points of recently killed enemies that wait for their respawn.</summary>
    public bool OverlayMapPendingOnly { get; set; } = false;

    /// <summary>Markers drawn per map view at most (the nearest to the player first).</summary>
    public int OverlayMapMaxMarkers { get; set; } = MapRates.DefaultMaxMarkers;

    /// <summary>World markers are drawn within this distance of the player (yalms, 20 to 150).</summary>
    public float OverlayDisplayYalms { get; set; } = OverlayRates.DefaultDisplayYalms;

    /// <summary>The size of the signs on the map.</summary>
    public float OverlayMarkerScale { get; set; } = 1f;

    /// <summary>The size of the signs over enemies and places in the game. New, so that an older map size doesn't make them big.</summary>
    public float HudSignScale { get; set; } = HudScale.Start;

    public float OverlayOpacity { get; set; } = 0.9f;
    public int OverlayMaxMarkers { get; set; } = OverlayRates.DefaultMaxMarkers;
    public int OverlayListRows { get; set; } = OverlayRates.MaxListRows;
    public bool OverlayHideInCombat { get; set; } = false;

    public const int CurrentOverlayVersion = 3;
    public int OverlaySettingsVersion { get; set; } = CurrentOverlayVersion;

    // A new object uses today's defaults. A saved profile without a version predates version 1.
    [OnDeserializing]
    private void BeforeOverlayLoad(StreamingContext context) => OverlaySettingsVersion = HudSettingsVersion = 0;

    public bool MigrateOverlay()
    {
        if (OverlaySettingsVersion >= CurrentOverlayVersion)
            return false;
        if (OverlaySettingsVersion < 2)
            MigrateDisplays();
        OverlayRings = false;
        OverlaySettingsVersion = CurrentOverlayVersion;
        return true;
    }

    private void MigrateDisplays()
    {
        if (OverlaySettingsVersion < 1)
            OverlayMapSpawnsNow = true;

        // Preserve the old effective passes, including the pointer and the window's status panels.
        OverlayGameEnabled = OverlayEnabled && (OverlayNearbyList && OverlayPointer || OverlayRespawn ||
            OverlayLocalConfirm || OverlayEnemyMarkers || OverlayEmptyPoints || OverlayPackWatch || OverlayRings);
        OverlayMapEnabled = OverlayEnabled && OverlayMap;
        OverlayWindowEnabled = OverlayEnabled && (OverlayNearbyList || OverlayRange || OverlayRespawn ||
            OverlayLocalConfirm || OverlayPackWatch || OverlayMap);
        OverlayHidden = false;
        respawn ??= false;
        OverlayEnemyMarkers = OverlayEnemyMarkers || OverlayEmptyPoints;
    }

    /// <summary>The settings in force, with every value clamped to its range.</summary>
    internal OverlayFeatures OverlayFeatures => new(
        OverlayGameEnabled,
        OverlayWindowEnabled,
        OverlayWindowEnabled && OverlayGameEnabled && OverlayPointer,
        OverlayGameEnabled && OverlayRespawn,
        OverlayGameEnabled && OverlayEnemyMarkers,
        // It shows where to watch for what we lack, so "Help us collect" off hides it too.
        OverlayGameEnabled && OverlayPackWatch && HudCollect,
        Math.Clamp(float.IsFinite(OverlayPackRadius) ? OverlayPackRadius : PackWatch.DefaultRadius, PackWatch.MinRadius, PackWatch.MaxRadius),
        OverlayGameEnabled && OverlayRings,
        Math.Clamp(float.IsFinite(OverlayDisplayYalms) ? OverlayDisplayYalms : OverlayRates.DefaultDisplayYalms, 20f, OverlayRates.MaxDisplayYalms),
        Math.Clamp(float.IsFinite(OverlayMarkerScale) ? OverlayMarkerScale : 1f, 0.5f, 2f),
        Math.Clamp(float.IsFinite(OverlayOpacity) ? OverlayOpacity : 0.9f, 0.2f, 1f),
        Math.Clamp(OverlayMaxMarkers, 8, OverlayRates.DefaultMaxMarkers),
        Math.Clamp(OverlayListRows, OverlayRates.MinListRows, OverlayRates.MaxListRows),
        OverlayHideInCombat,
        OverlayMapEnabled,
        new MapFilter(OverlayMapConfirmed, OverlayMapToConfirm, OverlayMapWalkPast, OverlayMapNeverSeen, OverlayMapSpawnsNow,
            OverlayMapPendingOnly),
        Math.Clamp(OverlayMapMaxMarkers, MapRates.MinMaxMarkers, MapRates.MaxMaxMarkers),
        OverlayWindowEnabled && OverlayListSpawnsNow,
        OverlayGameEnabled && OverlayWorldSpawnsNow,
        OverlayGameEnabled && OverlayPackWatch && HudCollect && OverlayPackRings,
        OverlayGameEnabled && OverlayPackWatch && HudCollect && OverlayPackEveryoneNearby,
        OverlayEventEnemies,
        HudScale.Clamp(HudSignScale));
}

/// <summary>Effective features, with each display's switch already applied.</summary>
internal readonly record struct OverlayFeatures(
    bool DrawsWorld,
    bool DrawWindow,
    bool Pointer,
    bool Respawn,
    bool EnemyMarkers,
    bool PackWatch,
    float PackRadius,
    bool Rings,
    float DisplayYalms,
    float MarkerScale,
    float Opacity,
    int MaxMarkers,
    int ListRows,
    bool HideInCombat,
    bool Map,
    MapFilter MapFilter,
    int MapMaxMarkers,
    bool ListSpawnsNow,
    bool WorldSpawnsNow,
    bool PackRings = false,
    bool PackEveryoneNearby = false,
    bool EventEnemies = false,
    float SignScale = HudScale.Start)
{
    public bool Enabled => DrawsWorld || Map || DrawWindow;
    public bool NeedsDownload => Enabled;
    public bool NeedsScan => Enabled;
    public bool LocalConfirm => Enabled;
    public bool NearbyList => DrawWindow;
    public bool Range => DrawWindow;
    public bool Conditions => DrawWindow;
    public bool EmptyPoints => EnemyMarkers;
}
