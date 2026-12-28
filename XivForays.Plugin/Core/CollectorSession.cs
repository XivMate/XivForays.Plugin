using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>A live enemy as the overlay knows it (values only, never a game object).</summary>
internal sealed class OverlayEnemy
{
    public Guid TrackId { get; init; }
    public uint BnpcId { get; init; }
    public uint LayoutId { get; set; }
    public ushort FateId { get; set; }

    /// <summary>The spawn anchor used for matching: home position, else where it was first seen.</summary>
    public Vector3 Anchor { get; set; }

    public bool AnchorIsHome { get; set; }

    /// <summary>The home (DefaultPosition) as read when this instance first had one; never replaced later.</summary>
    public Vector3? Home { get; set; }

    /// <summary>It was already fighting when its home was read: the home may then be where it was pulled to.</summary>
    public bool HomeReadInFight { get; set; }

    public Vector3 Position { get; set; }
    public string Caption { get; set; } = "";
    public byte Level { get; set; }
    public string Name { get; set; } = "";
    public bool InCombat { get; set; }
    public PointMatch Match { get; set; }
    public int MatchedVersion { get; set; } = -1;
    public long SeenScan { get; set; }
    public long FirstSeenAtMs { get; init; }
    public bool ResolvedPackPoint { get; set; }
    /// <summary>The enemy name id, and whether a player can fight it: for the weakness sign.</summary>
    public uint NameId { get; set; }

    public bool Foe { get; set; }

    /// <summary>The middle of its body above its position, in yalms: there the signs stand.</summary>
    public float Middle { get; set; } = BodyMiddles.Unknown;
    /// <summary>The client's object id, for the reset warning.</summary>
    public ulong ObjectId { get; set; }
}

/// <summary>A death the overlay counts down for (feature 2).</summary>
internal sealed class OverlayDeath
{
    public Vector3 DeathPosition { get; init; }
    public Vector3? Home { get; init; }
    public string Caption { get; init; } = "";
    public Guid TrackId { get; init; }
    public uint BnpcId { get; init; }
    public byte Level { get; init; }
    public uint LayoutId { get; init; }
    /// <summary>Where it respawns (<see cref="SpawnAnchor"/>): the matched row, else its home, else the death spot.</summary>
    public Vector3 Anchor { get; init; }

    public AnchorSource AnchorSource { get; init; }

    /// <summary>False when the anchor height is unreliable (a row with a home height): distances are horizontal.</summary>
    public bool HeightKnown { get; init; } = true;

    /// <summary>A walk-past row or the death spot: the timer location is approximate.</summary>
    public bool AnchorApproximate => AnchorSource is AnchorSource.RowApproximate or AnchorSource.DeathSpot;

    public string? PointKey { get; init; }

    /// <summary>How the enemy was matched when it died (the reason shown when <see cref="PointKey"/> is null).</summary>
    public MatchKind MatchKind { get; init; }

    public long DiedAtMs { get; init; }
    public bool FateBound { get; init; }

    /// <summary>0 = unknown, 1 = own, 2 = party, 3 = other player. Pet kills use the owner's category.</summary>
    public byte DefeatBy { get; set; }

    public bool OwnOrParty => LogNotices.IsOwnOrParty(DefeatBy);
    public bool WatchedLocally { get; init; }

    /// <summary>The death joined the pack watch (a later defeat link does not add it again).</summary>
    public bool InPack { get; set; }

    public float MaxPlayerDistance { get; set; }

    /// <summary>How long it stays in the list: 10 minutes, for a star until it was due, for a night or weather enemy until the next one.</summary>
    public long KeepMs { get; set; } = OverlayRates.DeathKeepMs;
}

/// <summary>A local, server-equivalent confirmation (feature 4), kept until the coverage row says Confirmed.</summary>
internal sealed class OverlayConfirmation
{
    public required string Key { get; init; }
    public ConfirmationUploads.Key UploadKey { get; init; }

    /// <summary>The track whose appearance made it (provisional ones are keyed by it).</summary>
    public Guid TrackId { get; init; }

    public Vector3 Anchor { get; init; }
    public uint BnpcId { get; init; }
    public uint LayoutId { get; init; }
    public long AtMs { get; init; }

    /// <summary>The appearance had no layout id: "Spawn watched locally; server match uncertain".</summary>
    public bool NoLayout { get; init; }

    /// <summary>No coverage row matched: a new local point at the clean anchor.</summary>
    public bool Provisional { get; init; }
}

/// <summary>
/// The overlay's in-memory state of one visit: live enemies bound to coverage rows, deaths with their countdowns and
/// local confirmations. Fed from the existing 500 ms enemy scan (framework thread); reads only. Cleared on visit
/// change, zone change, recording stop and when the overlay is turned off. Never restored from an earlier instance.
/// </summary>
internal sealed class CollectorSession(ConfirmationUploads? uploads = null)
{
    public const int MaxDeaths = 64;
    public const int MaxConfirmations = 256;

    private readonly Dictionary<Guid, OverlayEnemy> live = new();
    private readonly List<Guid> gone = new();
    private readonly HashSet<string> claimed = new(StringComparer.Ordinal);
    private readonly List<OverlayDeath> deaths = new();
    private readonly Dictionary<string, OverlayConfirmation> confirmations = new(StringComparer.Ordinal);
    private readonly List<string> confirmedDrop = new();
    // Tracks with a provisional confirmation that has a layout id (no allocation when the labels ask per frame).
    private readonly Dictionary<Guid, OverlayConfirmation> watchedNew = new();
    // A defeat notice can name a track before the scan saw it at HP 0.
    private readonly Dictionary<Guid, byte> pendingDefeats = new();
    // Enemy levels seen this session (game data, not visit state): the map tooltip shows them.
    private readonly Dictionary<uint, byte> levels = new();
    private CoverageSnapshot? snapshot;
    private int snapshotVersion;
    private long scan;

    public WatchMeter Meter { get; } = new();

    /// <summary>Pack watch waits at the spawn anchors of the selected kills.</summary>
    public PackWatch Pack { get; } = new();

    /// <summary>Pack watch on: kills are added to <see cref="Pack"/>.</summary>
    public bool PackEnabled { get; set; }

    /// <summary>Off: enemies of FATEs, skirmishes and critical engagements are left out, but for their known weakness over the
    /// living enemy. They are recorded all the same.</summary>
    public bool ShowEventEnemies { get; set; }

    public bool Hides(CoveragePoint point) => point.Event && !ShowEventEnemies || snapshot?.NotShown(point.BnpcId) == true;
    public bool Hides(OverlayEnemy enemy) => HidesEnemy(enemy.Match.Point, enemy.BnpcId, enemy.FateId != 0);
    public bool Hides(OverlayDeath death) =>
        HidesEnemy(death.PointKey != null && snapshot?.ByKey.TryGetValue(death.PointKey, out var point) == true ? point : null,
            death.BnpcId, death.FateBound);

    // Its place decides first. Without one: an enemy the file has in events only, or one of a FATE. In Eureka notorious
    // monsters belong to a FATE too, so there only the file decides. Anything else stays.
    private bool HidesEnemy(CoveragePoint? point, uint bnpcId, bool fate) =>
        snapshot?.NotShown(bnpcId) == true || !ShowEventEnemies && (point?.Event ?? (snapshot?.OnlyInEvents(bnpcId) == true ||
            fate && ForayZones.IsLiveCatalogueField(Territory)));

    /// <summary>The territory the player is in.</summary>
    public uint Territory { get; set; }

    /// <summary>The player's own elemental level in Eureka, 0 elsewhere and while it is not known.</summary>
    public uint OwnLevel { get; set; }

    /// <summary>The level the player counts as in Eureka: the synced one, else the own one.</summary>
    public uint SyncedLevel { get => field == 0 ? OwnLevel : field; set; }

    /// <summary>False only in Eureka for an enemy below the player's level there. Not known counts as true.</summary>
    public bool CanDrop(byte level) => !ForayZones.IsEureka(Territory) || level == 0 || level >= SyncedLevel;

    /// <summary>The level of this enemy as seen this session, else from the file, else 0.</summary>
    public byte LevelOf(uint bnpcId) => levels.TryGetValue(bnpcId, out var seen) ? seen : snapshot?.LevelOf(bnpcId) ?? 0;

    /// <summary>The keep-within radius of the pack watch (yalms).</summary>
    public float PackRadius { get; set; } = PackWatch.DefaultRadius;

    /// <summary>Feature 4 on: local confirmations override the downloaded status. Off: the public status only.</summary>
    public bool LocalOverrides { get; set; } = true;
    public Vector3 Player { get; private set; }
    public bool HasPlayer { get; private set; }
    public long NowMs { get; private set; }

    /// <summary>The scan feeding this session ran during the last 2 s (recording is active).</summary>
    public bool ScanActive(long nowMs) => scan > 0 && nowMs - NowMs < 2000;

    public IReadOnlyDictionary<Guid, OverlayEnemy> Live => live;

    /// <summary>The live enemies for drawing (a struct enumerator: no allocation per frame).</summary>
    public Dictionary<Guid, OverlayEnemy>.ValueCollection LiveValues => live.Values;
    public IReadOnlyList<OverlayDeath> Deaths => deaths;
    public IReadOnlyDictionary<string, OverlayConfirmation> Confirmations => confirmations;
    public CoverageSnapshot? Snapshot => snapshot;

    /// <summary>The newest local confirmation, for the 3 s "Confirmed locally" flash.</summary>
    public OverlayConfirmation? LastConfirmation { get; private set; }

    public void Clear()
    {
        live.Clear();
        claimed.Clear();
        deaths.Clear();
        confirmations.Clear();
        uploads?.Clear();
        watchedNew.Clear();
        pendingDefeats.Clear();
        Pack.Clear();
        LastConfirmation = null;
        Meter.Clear();
        HasPlayer = false;
        scan = 0;
    }

    /// <summary>A new or refreshed coverage file: rebind the live enemies, drop local overrides the server now agrees with.</summary>
    public void SetSnapshot(CoverageSnapshot? next)
    {
        if (ReferenceEquals(next, snapshot))
            return;
        snapshot = next;
        snapshotVersion++;
        claimed.Clear();
        foreach (var enemy in live.Values)
            enemy.MatchedVersion = -1;
        if (next == null)
            return;
        confirmedDrop.Clear();
        foreach (var (key, confirmation) in confirmations)
            if (ServerConfirms(next, confirmation))
                confirmedDrop.Add(key);
        foreach (var key in confirmedDrop)
            if (confirmations.Remove(key, out var dropped))
            {
                watchedNew.Remove(dropped.TrackId);
                uploads?.Forget(dropped.UploadKey);
            }
    }

    public void Identify(Guid trackId, ulong objectId)
    {
        if (live.TryGetValue(trackId, out var enemy))
            enemy.ObjectId = objectId;
    }

    public void IdentifyFoe(Guid trackId, uint nameId, bool foe, float middle = BodyMiddles.Unknown)
    {
        if (!live.TryGetValue(trackId, out var enemy))
            return;
        enemy.NameId = nameId;
        enemy.Foe = foe;
        enemy.Middle = middle;
    }

    public void BeginScan(long nowMs, Vector3? player)
    {
        NowMs = nowMs;
        scan++;
        if (player is not { } position)
            return;
        Player = position;
        HasPlayer = true;
        Meter.Add(nowMs, position);
        foreach (var death in deaths)
            death.MaxPlayerDistance = MathF.Max(death.MaxPlayerDistance, Vector3.Distance(death.Anchor, position));
        deaths.RemoveAll(d => nowMs - d.DiedAtMs > d.KeepMs);
    }

    /// <summary>A live enemy this scan. The match is made once per track (and again only when the file changes).</summary>
    public void Seen(Guid trackId, uint bnpcId, uint layoutId, Vector3? home, Vector3 firstPosition, Vector3 position,
        bool inCombat, ushort fateId, string name = "", byte? forayLevel = null)
    {
        if (!live.TryGetValue(trackId, out var enemy))
        {
            enemy = new OverlayEnemy { TrackId = trackId, BnpcId = bnpcId, FirstSeenAtMs = NowMs };
            live[trackId] = enemy;
        }

        enemy.LayoutId = layoutId;
        enemy.FateId = fateId;
        if (enemy.Home == null && home != null)
        {
            enemy.Home = home;
            enemy.HomeReadInFight = inCombat;
        }

        var newAnchor = enemy.MatchedVersion < 0 || !enemy.AnchorIsHome && enemy.Home != null;
        if (newAnchor)
        {
            enemy.Anchor = enemy.Home ?? firstPosition;
            enemy.AnchorIsHome = enemy.Home != null;
        }

        enemy.Position = position;
        var file = snapshot?.LevelOf(bnpcId);
        var level = PlayerLevel.Live(Territory, forayLevel, file);
        if (level != 0 && bnpcId != 0 && (levels.Count < 1024 || levels.ContainsKey(bnpcId)))
            levels[bnpcId] = level;
        else if (level == 0)
            level = file ?? 0;
        if (enemy.Name != name || enemy.Level != level)
        {
            enemy.Name = name;
            enemy.Level = level;
            var text = PlayerLevel.Text(Territory, level);
            enemy.Caption = text.Length == 0 ? name : (name.Length == 0 ? "" : name + "  ") + text;
        }
        enemy.InCombat = inCombat;
        enemy.SeenScan = scan;
        if (enemy.MatchedVersion != snapshotVersion)
            Bind(enemy);
        // It is up again: any countdown of the same point ends.
        if (enemy.Match.Point is { } point && deaths.Count > 0)
            deaths.RemoveAll(d => d.PointKey == point.Key && d.TrackId != trackId);
        if (newAnchor)
            FillPack(enemy, false);
    }

    /// <summary>A waiting pack point this enemy brings back ends with its countdown.</summary>
    private void FillPack(OverlayEnemy enemy, bool born)
    {
        if (!PackEnabled || enemy.ResolvedPackPoint || Pack.PendingCount == 0)
            return;
        var ownsLayout = true;
        foreach (var other in live.Values)
            ownsLayout &= other == enemy || other.LayoutId != enemy.LayoutId || other.BnpcId != enemy.BnpcId;
        if (Pack.MatchRespawn(enemy, ownsLayout, born) is not { } match)
            return;
        Pack.Respawned(match.Key, NowMs, HasPlayer ? PackWatch.DistanceTo(match, Player) : float.MaxValue, PackRadius, enemy);
        enemy.ResolvedPackPoint = true;
        if (match.Death != null)
            deaths.Remove(match.Death);
    }

    /// <summary>
    /// An observed live to HP 0 transition at <paramref name="deathPosition"/> (the corpse). The timer anchors at the
    /// respawn spot (<see cref="SpawnAnchor"/>): the matched row, else the home, and the corpse only when neither exists.
    /// </summary>
    public void Died(Guid trackId, uint bnpcId, uint layoutId, Vector3? home, Vector3 deathPosition, ushort fateId)
    {
        live.TryGetValue(trackId, out var enemy);
        var row = enemy?.Match.Point;
        var resolved = SpawnAnchor.Resolve(row, enemy?.Home ?? home, deathPosition);
        var anchor = resolved.Position;
        var key = row?.Key;
        if (enemy != null && enemy.Match.Point != null)
            claimed.Remove(enemy.Match.Point.Key);
        live.Remove(trackId);
        deaths.RemoveAll(d => d.TrackId == trackId);
        // Full: the oldest goes, but never a star for the many that died after it.
        if (deaths.Count >= MaxDeaths)
            deaths.RemoveAt(Math.Max(0, deaths.FindIndex(d => d.KeepMs == OverlayRates.DeathKeepMs)));
        var death = new OverlayDeath
        {
            DeathPosition = deathPosition,
            Home = enemy?.Home ?? home,
            Caption = enemy?.Caption ?? "",
            TrackId = trackId,
            BnpcId = bnpcId,
            Level = enemy?.Level ?? LevelOf(bnpcId),
            LayoutId = layoutId,
            Anchor = anchor,
            AnchorSource = resolved.Source,
            HeightKnown = resolved.HeightKnown,
            PointKey = key,
            MatchKind = enemy?.Match.Kind ?? MatchKind.None,
            DiedAtMs = NowMs,
            FateBound = fateId != 0,
            WatchedLocally = PackEnabled && enemy != null && !LiveOnlyNeedsData(enemy, out _),
            MaxPlayerDistance = HasPlayer ? Vector3.Distance(anchor, Player) : 0,
            KeepMs = Math.Max(OverlayRates.DeathKeepMs, fateId != 0 ? 0 :
                RespawnTable.For(row?.BnpcId ?? bnpcId, WhenOf(bnpcId, row), Territory, snapshot).Seconds * 1000L + OverlayRates.DueKeepMs),
            DefeatBy = pendingDefeats.Remove(trackId, out var by) ? by : (byte)0
        };
        deaths.Add(death);
        AddToPack(death);
        if (death.OwnOrParty && Counts(death.Level))
            OwnKill?.Invoke(trackId, bnpcId);
    }

    /// <summary>The pack watch key of a death: its coverage row, else its track (an unmatched kill).</summary>
    public static string PackKey(OverlayDeath death) => death.PointKey ?? "track:" + death.TrackId.ToString("N");

    // In Eureka only the place says when. In Bozja and the Horns the enemy does too, for a kill at a place not known yet.
    private string WhenOf(uint bnpcId, CoveragePoint? point) =>
        ForayZones.IsLiveCatalogueField(Territory) ? snapshot?.WhenOf(bnpcId, point) ?? "" : point?.Condition ?? "";

    /// <summary>
    /// A non-FATE death joins the pack watch, anchored exactly like its countdown (the death's
    /// <see cref="OverlayDeath.Anchor"/>: the matched row, else the home, else the death spot flagged approximate). An
    /// own or party kill always joins. So do other players' kills, and deaths with an unknown killer at needed rows.
    /// Only own and party kills can count as already done.
    /// </summary>
    private void AddToPack(OverlayDeath death)
    {
        if (!PackEnabled || death.FateBound || death.InPack || Hides(death))
            return;
        CoveragePoint? point = null;
        if (death.PointKey != null)
            snapshot?.ByKey.TryGetValue(death.PointKey, out point);
        var alreadyDone = death.WatchedLocally || point != null && StatusOf(point, out _) == CoverageStatus.Confirmed;
        if (!death.OwnOrParty && (alreadyDone || (death.DefeatBy == 0 && point == null)))
            return;
        death.InPack = true;
        Pack.Killed(new PackPoint
        {
            Key = PackKey(death),
            Death = death,
            Name = point?.Name ?? "",
            BnpcId = point?.BnpcId ?? death.BnpcId,
            Anchor = death.Anchor,
            HeightKnown = death.HeightKnown,
            Source = death.AnchorSource,
            Condition = WhenOf(death.BnpcId, point),
            AlreadyDone = alreadyDone,
            DiedAtMs = death.DiedAtMs
        });
    }

    /// <summary>
    /// A local confirmation of an unmatched pack point: the same enemy, within the match distance of its anchor, made
    /// after it died.
    /// </summary>
    public bool ConfirmedNear(uint bnpcId, Vector3 anchor, long sinceMs)
    {
        foreach (var confirmation in confirmations.Values)
            if (confirmation.BnpcId == bnpcId && confirmation.AtMs >= sinceMs &&
                CoverageMatcher.DistanceXz(confirmation.Anchor.X, confirmation.Anchor.Z, anchor.X, anchor.Z) <= OverlayRates.MatchYalms)
                return true;
        return false;
    }

    /// <summary>A pack point that came back is Confirmed now, locally or in the coverage.</summary>
    public bool PackConfirmed(PackPoint point) => point.Confirmed |= confirmations.ContainsKey(point.Key) ||
        IsConfirmedRow(point.Key) ||
        point.Key.StartsWith("track:", StringComparison.Ordinal) && ConfirmedNear(point.BnpcId, point.Anchor, point.DiedAtMs);

    private bool IsConfirmedRow(string key) =>
        snapshot?.ByKey.TryGetValue(key, out var row) == true && StatusOf(row, out _) == CoverageStatus.Confirmed;

    /// <summary>An own or party kill: the enemy's track, as its record carries it, and its id. Can come twice for one kill.</summary>
    internal Action<Guid, uint>? OwnKill { get; set; }

    /// <summary>
    /// The kill is one the count takes: in Eureka from the synced level to 7 above the real one, the rule of _pays in
    /// tools/coverage/drop_rolls.py, and never with a level missing. Everywhere else always.
    /// </summary>
    internal bool Counts(byte level) => !ForayZones.IsEureka(Territory) ||
        level != 0 && OwnLevel != 0 && level >= SyncedLevel && level <= OwnLevel + 7;

    /// <summary>Which linked kills the overlay is told of. Another player's only matters to the pack watch.</summary>
    public bool Hears(byte? by) => LogNotices.IsOwnOrParty(by) || by == (byte)ObjectCategory.OwnPet ||
        PackEnabled && by == (byte)ObjectCategory.OtherPlayer;

    /// <summary>
    /// One record per tracked death: true the first time. The overlay is then told, and nothing that is recorded or sent
    /// comes back from it, so what it listens to changes no record.
    /// </summary>
    public static bool ClaimDefeat(IDictionary<Guid, long> claimed, CollectorSession? overlay, Guid track, byte? by, long nowMs,
        Action<Action> safely)
    {
        if (!claimed.TryAdd(track, nowMs))
            return false;
        if (overlay != null && overlay.Hears(by))
            safely(() => overlay.DefeatLinked(track, by.GetValueOrDefault()));
        return true;
    }

    /// <summary>A kind 13 defeat notice linked to this track, before or after the scan sees the death.</summary>
    public void DefeatLinked(Guid trackId, byte defeatBy)
    {
        if (defeatBy == (byte)ObjectCategory.OwnPet)
            defeatBy = (byte)ObjectCategory.Self;
        if (LogNotices.IsOwnOrParty(defeatBy) &&
            (deaths.Find(d => d.TrackId == trackId) is { } dead ? (dead.BnpcId, dead.Level) :
                live.GetValueOrDefault(trackId) is { } enemy ? (enemy.BnpcId, enemy.Level) : ((uint, byte)?)null) is var (killed, level) &&
            Counts(level))
            OwnKill?.Invoke(trackId, killed);
        foreach (var death in deaths)
            if (death.TrackId == trackId)
            {
                var first = death.DefeatBy == 0;
                death.DefeatBy = defeatBy;
                if (first)
                    AddToPack(death);
                return;
            }

        if (pendingDefeats.Count >= MaxDeaths)
            pendingDefeats.Clear();
        pendingDefeats[trackId] = defeatBy;
    }

    /// <summary>Deaths for the list: your kills first, then party kills, then other observed deaths; newest first.</summary>
    /// <param name="only">Just these.</param>
    public int SortedDeaths(OverlayDeath[] buffer, IReadOnlyList<OverlayDeath>? only = null)
    {
        var n = Math.Min(buffer.Length, deaths.Count);
        var count = 0;
        foreach (var rank in DefeatOrder)
            for (var i = deaths.Count - 1; i >= 0 && count < n; i--)
                if ((deaths[i].OwnOrParty ? deaths[i].DefeatBy : 0) == rank && (only == null || only.Contains(deaths[i])))
                    buffer[count++] = deaths[i];
        return count;
    }

    private static readonly byte[] DefeatOrder = [1, 2, 0];

    /// <summary>
    /// An emitted kind 1 / 15 / 16 record. Only server-equivalent evidence (<see cref="LocalConfirmation"/>) confirms;
    /// a respawn watched from beyond 100 y never does.
    /// </summary>
    public OverlayConfirmation? Evidence(Observation record)
    {
        if (record.Kind == ObservationKind.EnemyAppeared && record.Respawn is { } respawn &&
            deaths.Find(d => d.TrackId == respawn.PreviousTrackId) is { } previous)
        {
            deaths.Remove(previous);
            // Seen runs first. A layout-only capture link can point farther away or to a second nearby death.
            var appeared = record.EnemyTrackId is { } id ? live.GetValueOrDefault(id) : null;
            var canUseLink = previous.PointKey != null && respawn.AnchorDistance <= PackWatch.SameLayoutYalms || (appeared == null && respawn.AnchorDistance <= OverlayRates.MatchYalms);
            if (PackEnabled && previous.InPack && canUseLink && appeared?.ResolvedPackPoint != true &&
                previous.BnpcId == record.GameId && previous.DiedAtMs < NowMs)
            {
                Pack.Respawned(PackKey(previous), NowMs, HasPlayer ? Vector3.Distance(Player, previous.Anchor) : float.MaxValue, PackRadius, appeared);
                if (appeared != null)
                    appeared.ResolvedPackPoint = true;
            }
        }
        if (record is { Kind: ObservationKind.EnemyAppeared, SeenSpawning: true, EnemyTrackId: { } newborn } &&
            live.TryGetValue(newborn, out var born))
            FillPack(born, true);
        var evidence = LocalConfirmation.Evaluate(record);
        if (evidence == LocalEvidence.None || record.EnemyTrackId is not { } trackId)
            return null;
        Pack.Watched(trackId);

        var home = record.Kind switch
        {
            ObservationKind.EnemySpawnPose => record.Pose!.HomePosition!,
            ObservationKind.EnemyFormChange => record.FormChange!.After.HomePosition!,
            _ => record.HomePosition!
        };
        var anchor = new Vector3(home[0], home[1], home[2]);
        live.TryGetValue(trackId, out var enemy);
        var bnpc = enemy?.BnpcId ?? record.GameId ?? 0;
        var layout = enemy?.LayoutId ?? record.LayoutId ?? 0;
        var point = enemy?.Match.Point;
        if (point == null && snapshot != null)
            point = CoverageMatcher.Match(snapshot, bnpc, layout, anchor.X, anchor.Z).Point;
        var key = point?.Key ?? LocalKey(trackId);
        if (confirmations.TryGetValue(key, out var existing))
            return existing;
        if (point is { Status: CoverageStatus.Confirmed, WorkedOut: false })
            return null; // already public: nothing new to show
        if (confirmations.Count >= MaxConfirmations)
            return null;
        var confirmation = new OverlayConfirmation
        {
            Key = key,
            UploadKey = new(trackId, record.Kind, record.ObservedAtMs),
            TrackId = trackId,
            Anchor = anchor,
            BnpcId = bnpc,
            LayoutId = layout,
            AtMs = NowMs,
            NoLayout = evidence == LocalEvidence.NoLayout,
            Provisional = point == null
        };
        confirmations[key] = confirmation;
        uploads?.Watch(confirmation.UploadKey);
        if (confirmation is { Provisional: true, NoLayout: false })
            watchedNew[trackId] = confirmation;
        LastConfirmation = confirmation;
        return confirmation;
    }

    /// <summary>Removes live enemies the scan did not see (out of range or gone; never treated as a death).</summary>
    public void EndScan()
    {
        gone.Clear();
        foreach (var (id, enemy) in live)
            if (enemy.SeenScan != scan)
                gone.Add(id);
        foreach (var id in gone)
        {
            if (live[id].Match.Point is { } point)
                claimed.Remove(point.Key);
            live.Remove(id);
        }
    }

    /// <summary>The status the overlay shows for a row, with the local override; <paramref name="local"/> = awaiting public coverage.</summary>
    public CoverageStatus StatusOf(CoveragePoint point, out OverlayConfirmation? local)
    {
        if (LocalOverrides && (point.Status != CoverageStatus.Confirmed || point.WorkedOut) &&
            confirmations.TryGetValue(point.Key, out local))
            // The server drops a sighting without a layout id: the site would never call this place known.
            return local.NoLayout ? point.Status : CoverageStatus.Confirmed;
        local = null;
        return point.Status;
    }

    /// <summary>The place is to be called worked out: the file says so and no real spawn was watched here since.</summary>
    public bool IsWorkedOut(CoveragePoint point) =>
        point.WorkedOut && !(StatusOf(point, out var local) == CoverageStatus.Confirmed && local is { NoLayout: false });

    public bool IsOccupied(CoveragePoint point) => claimed.Contains(point.Key);

    /// <summary>
    /// The spawn of this unmatched track was watched cleanly with a layout id: a provisional "local:" confirmation that
    /// the server will turn into a new point.
    /// </summary>
    public bool WatchedNewPoint(Guid trackId) => watchedNew.ContainsKey(trackId);

    /// <summary>Without a catalogue only a clean local confirmation changes the marker to a known place.</summary>
    public bool LiveOnlyNeedsData(OverlayEnemy enemy, out OverlayConfirmation? local)
    {
        if (watchedNew.TryGetValue(enemy.TrackId, out local))
            return false;
        if (enemy.Home is not { } home || enemy.LayoutId == 0)
            return true;

        // A respawn can have a new track. Reuse evidence only for the same layout, enemy and home.
        foreach (var confirmation in watchedNew.Values)
            if (confirmation.LayoutId == enemy.LayoutId && confirmation.BnpcId == enemy.BnpcId &&
                CoverageMatcher.DistanceXz(confirmation.Anchor.X, confirmation.Anchor.Z, home.X, home.Z) <= OverlayRates.MatchYalms)
            {
                local = confirmation;
                return false;
            }

        return true;
    }

    private static string LocalKey(Guid trackId) => "local:" + trackId.ToString("N");

    /// <summary>
    /// The level of a spawn point's enemy for a tooltip: from the file, else as seen this session. "" when it has none;
    /// "missing" only when the file carries levels and nobody has recorded this one.
    /// </summary>
    public string LevelText(CoveragePoint point)
    {
        if (point.Level is { } known)
            return PlayerLevel.Text(Territory, known);
        if (levels.TryGetValue(point.BnpcId, out var seen))
            return PlayerLevel.Text(Territory, seen);
        return !point.Event && snapshot?.HasLevels == true ? PlayerLevel.Missing(Territory) : "";
    }

    private void Bind(OverlayEnemy enemy)
    {
        if (enemy.Match.Point is { } old)
            claimed.Remove(old.Key);
        enemy.MatchedVersion = snapshotVersion;
        if (snapshot == null)
        {
            enemy.Match = PointMatch.NoMatch();
            return;
        }

        var match = CoverageMatcher.Match(snapshot, enemy.BnpcId, enemy.LayoutId, enemy.Anchor.X, enemy.Anchor.Z, claimed);
        enemy.Match = match;
        if (match.Point != null)
            claimed.Add(match.Point.Key);
    }

    private static bool ServerConfirms(CoverageSnapshot next, OverlayConfirmation confirmation)
    {
        if (next.ByKey.TryGetValue(confirmation.Key, out var row) && row is { Status: CoverageStatus.Confirmed, WorkedOut: false })
            return true;
        // The row key can change when aggregation replaces an approximate row: reconcile by layout and position too.
        foreach (var candidate in next.WithBnpc(confirmation.BnpcId))
            if (candidate is { Status: CoverageStatus.Confirmed, WorkedOut: false } &&
                (confirmation.LayoutId == 0 || candidate.LayoutId == 0 || candidate.LayoutId == confirmation.LayoutId) &&
                CoverageMatcher.DistanceXz(candidate.X, candidate.Z, confirmation.Anchor.X, confirmation.Anchor.Z) <=
                OverlayRates.MatchYalms)
                return true;
        return false;
    }
}
