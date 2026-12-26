using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Game;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

public sealed partial class EnemyTrackingService(
    IObjectTable objectTable, IDataManager dataManager, ForayService forayService, IClientState clientState,
    PoseCaptureService poseCapture, PlayerContextSampler playerContext, IFramework framework, IPluginLog log)
{
    private readonly Lazy<HashSet<uint>> adaptationIds = new(() => FindStatuses(dataManager, "Adaptation", "Adaption"));
    private readonly Lazy<HashSet<uint>> mutationIds = new(() => FindStatuses(dataManager, "Mutation"));
    private Dictionary<ulong, TrackedEnemy> tracked = new();
    private readonly SeenEnemyCache seen = new();
    // Position of each enemy's last appear/sample record, for the movement threshold.
    private Dictionary<ulong, (float X, float Y, float Z)> lastRecorded = new();
    private readonly Dictionary<Guid, long> defeatLinked = new();
    private readonly Dictionary<long, VisibleDefeat> visibleDefeats = new();
    // Scan buffers swapped each scan, so a scan does not allocate two dictionaries and a set.
    private Dictionary<ulong, TrackedEnemy> spareTracked = new();
    private Dictionary<ulong, (float X, float Y, float Z)> spareRecorded = new();
    private readonly HashSet<Guid> liveTracks = new();
    // Resolved monster name by name id (the sheet text and the display name never change for a name id).
    private readonly Dictionary<uint, string> names = new();
    private Guid visitId;
    private bool snapshotDisabled;
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
    private readonly WeaknessNotes weaknesses = new();

    /// <summary>The kinds whose weakness is known, set by the overlay that draws them.</summary>
    internal WeaknessBook? Weaknesses { get; set; }
#endif

    private readonly record struct VisibleDefeat(Guid Track, Observation Record);

    /// <summary>
    /// The collector overlay's session, set only while the overlay is on and a feature uses live enemies. Null means
    /// the scan does no overlay work at all. Read-only: the overlay never changes what is recorded.
    /// </summary>
    internal CollectorSession? Overlay { get; set; }

    public bool IsInRecordableTerritory() => forayService.IsInRecordableTerritory() && objectTable.LocalPlayer != null;

    public Dictionary<ulong, EnemyPosition> GetVisibleEnemies()
    {
        var positions = new Dictionary<ulong, EnemyPosition>();
        if (!IsInRecordableTerritory())
            return positions;

        // Debug view only: the same territory/map the upload context (ObservationService.GetContext) uses.
        var territory = (uint)clientState.TerritoryType;
        var map = clientState.MapId;
        foreach (var candidate in objectTable)
        {
            if (candidate is IBattleNpc enemy && IsEnemy(enemy) && enemy.CurrentHp > 0)
                positions[enemy.GameObjectId] = Read(enemy, forayService.VisitId, territory, map,
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds(), null).Position;
        }

        return positions;
    }

    internal void Reset()
    {
        tracked.Clear();
        seen.Reset(visitId);
        lastRecorded.Clear();
        defeatLinked.Clear();
        visibleDefeats.Clear();
        poseCapture.Reset();
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
        weaknesses.Clear();
#endif
        casts.Clear();
        effects.Clear();
        letGo.Clear();
        libra.Clear();
    }

    /// <summary>
    /// Scans visible enemies. Records appear/die/disappear and EnemySample only when level, adaptation,
    /// mutation or model changes, the enemy moved <see cref="StreamRates.EnemyMoveThreshold"/>, or
    /// <paramref name="periodicSample"/> is set. Returns the legacy snapshot when <paramref name="takeSnapshot"/>.
    /// </summary>
    internal List<EnemyPosition> Sample(Observation context, bool takeSnapshot, bool periodicSample,
        Action<Observation> record)
    {
        if (visitId != context.VisitId)
        {
            visitId = context.VisitId;
            Reset();
        }

        poseCapture.BeginScan(context);
        CountArrivals();
        var overlay = Overlay;
        if (overlay != null)
        {
            var playerPosition = objectTable.LocalPlayer?.Position;
            OverlaySafe(() => overlay.BeginScan(Environment.TickCount64, playerPosition));
            var inner = record;
            record = observation =>
            {
                // Register the confirmation before enqueue so even an immediate batch acceptance is seen.
                if (observation.Kind is ObservationKind.EnemyAppeared or ObservationKind.EnemySpawnPose or ObservationKind.EnemyFormChange)
                    OverlaySafe(() => overlay.Evidence(observation));
                inner(observation);
            };
        }

        var next = spareTracked;
        next.Clear();
        var nextRecorded = spareRecorded;
        nextRecorded.Clear();
        var snapshot = new List<EnemyPosition>();
        foreach (var candidate in objectTable)
        {
            if (candidate is not IBattleNpc enemy || !IsEnemy(enemy))
                continue;

            var id = enemy.GameObjectId;
            tracked.TryGetValue(id, out var previous);
            if (enemy.CurrentHp == 0 && previous?.Position.MobIngameId != enemy.BaseId)
                continue;

            Guid? replacedTrackId = null;
            if (previous != null && previous.Position.MobIngameId != enemy.BaseId)
            {
                record(ToObservation(previous, context, ObservationKind.EnemyDisappeared));
                // A live bnpcId change on the same object: pose capture records it as a form change.
                if (!previous.IsDead)
                    replacedTrackId = previous.Id;
                previous = null;
            }

            if (enemy.CurrentHp > 0 && previous is { IsDead: true })
            {
                record(ToObservation(previous, context, ObservationKind.EnemyDisappeared));
                previous = null;
            }

            var current = Read(enemy, context.VisitId, context.TerritoryId, context.MapId,
                context.ObservedAtMs / 1000, previous);
            if (current.IsDead)
                current = current with
                {
                    DiedAtMs = previous is { IsDead: true } ? previous.DiedAtMs : context.ObservedAtMs,
                    DeathClaim = previous?.DeathClaim, DeathClaimType = previous?.DeathClaimType
                };
            next[id] = current;
            if (current.IsDead)
            {
                if (previous is { IsDead: false })
                {
                    if (Overlay != null)
                        OverlaySafe(() => overlay!.Died(current.Id, current.Position.MobIngameId, current.LayoutId, current.Home,
                            new Vector3(current.Position.X, current.Position.Y, current.Position.Z), current.FateId));
                    var chain = playerContext.ChainAt(context.VisitId, context.ObservedAtMs);
                    var (claim, claimType, lastTarget) = poseCapture.Died(enemy, current.Id, current.LayoutId,
                        current.Home ?? current.FirstPosition, PoseMath.Form(current.Position.IsMutated, current.Position.IsAdapted));
                    next[id] = current with { DeathClaim = claim, DeathClaimType = claimType };
                    var died = ToObservation(current, context, ObservationKind.EnemyDied) with
                    {
                        Claim = claim,
                        ClaimType = claimType,
                        LastTargetCategory = lastTarget,
                        ChainNumber = chain.Number,
                        ChainAgeMs = chain.AgeMs
                    };
                    forayService.Attribution.RememberEnemy(context.VisitId, current.Id, current.Position.MobName);
                    record(died);
                    poseCapture.Note(died);
                }

                continue;
            }

            seen.Remember(current.EntityId, current.Position.MobIngameId, current.NameId, current.Id);
            NoteCast(enemy, context, record);
            NoteEffects(enemy, context, record);
            NoteLetGo(enemy, current, context, record);
            CheckLibra(enemy, current, context, record);
            if (Overlay != null)
                OverlaySafe(() => overlay!.Seen(current.Id, current.Position.MobIngameId, current.LayoutId, current.Home,
                    current.FirstPosition, new Vector3(current.Position.X, current.Position.Y, current.Position.Z),
                    current.Position.IsInCombat, current.FateId, current.Position.MobName,
                    current.ForayLevel));
#if XIVFORAYS_ROUTE
            if (Overlay != null)
                OverlaySafe(() => overlay!.Identify(current.Id, id));
#endif
            poseCapture.Observe(enemy, current.Id, replacedTrackId, current.Position.IsMutated, current.Position.IsAdapted,
                current.LayoutId, context, record);

            if (takeSnapshot)
                snapshot.Add(current.Position);

            var here = (current.Position.X, current.Position.Y, current.Position.Z);
            var hasLast = lastRecorded.TryGetValue(id, out var last);
            nextRecorded[id] = hasLast ? last : here;
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
            var weakness = ForayService.IsOccultCrescent(context.TerritoryId)
                ? weaknesses.Note(current.Position.MobIngameId, current.ForayLevel ?? 0, current.Weakness) : null;
            if (ForayService.IsOccultCrescent(context.TerritoryId) && current.Weakness != 0)
                Weaknesses?.Note(current.NameId, current.Weakness);
            if (Overlay != null)
                OverlaySafe(() => overlay!.IdentifyFoe(current.Id, current.NameId, current.Foe));
#endif
            if (previous == null)
            {
                var flags = poseCapture.SpawnFlags(id, current.Id);
                var (respawn, arrival) = poseCapture.Appeared(current.Position.MobIngameId, current.LayoutId,
                    current.Home ?? current.FirstPosition, PoseMath.Form(current.Position.IsMutated, current.Position.IsAdapted));
                var appeared = ToObservation(current, context, ObservationKind.EnemyAppeared) with
                {
                    Respawn = respawn,
                    Arrival = arrival,
                    SeenSpawning = flags?.SeenSpawning,
                    PresentAtStart = flags?.PresentAtStart,
                    FirstSeenDistance = flags?.FirstSeenDistance
                };
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
                appeared = appeared with { Weakness = weakness };
#endif
                record(appeared);
                if (appeared.Respawn != null || appeared.SeenSpawning == true)
                    poseCapture.SpawnPointSeen(appeared);
                nextRecorded[id] = here;
            }
            else if (periodicSample || previous.ForayLevel != current.ForayLevel ||
                     previous.Position.IsAdapted != current.Position.IsAdapted ||
                     previous.Position.IsMutated != current.Position.IsMutated ||
                     previous.ModelCharaId != current.ModelCharaId || previous.ModelScale != current.ModelScale ||
                     !hasLast || StreamRates.MovedEnough(here.X - last.X, here.Y - last.Y, here.Z - last.Z)
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
                     || weakness != null
#endif
                    )
            {
                var sample = ToObservation(current, context, ObservationKind.EnemySample);
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
                sample = sample with { Weakness = weakness };
#endif
                record(sample);
                nextRecorded[id] = here;
            }
        }

        foreach (var (id, enemy) in tracked)
        {
            if (!next.ContainsKey(id))
                record(ToObservation(enemy, context, ObservationKind.EnemyDisappeared));
        }

        letGo.EndScan(context.ObservedAtMs);
        poseCapture.EndScan(context, record);
        if (Overlay != null)
            OverlaySafe(() => overlay!.EndScan());
        if (defeatLinked.Count > 0)
        {
            liveTracks.Clear();
            foreach (var enemy in next.Values)
                liveTracks.Add(enemy.Id);
            foreach (var (track, claimedAt) in defeatLinked)
                if (!liveTracks.Contains(track) && Environment.TickCount64 - claimedAt > 2 * DropLinker.ResolveMs)
                    defeatLinked.Remove(track);
        }

        spareTracked = tracked;
        spareRecorded = lastRecorded;
        tracked = next;
        lastRecorded = nextRecorded;
        return snapshot;
    }

    // The same tests as the scan itself: another enemy type on the same object is one gone and one new.
    private void CountArrivals()
    {
        var count = new ArrivalCount();
        foreach (var enemy in tracked.Values)
            count.Before(enemy.IsDead);
        foreach (var candidate in objectTable)
        {
            if (candidate is not IBattleNpc enemy || !IsEnemy(enemy))
                continue;
            count.Now(enemy.BaseId, enemy.CurrentHp > 0, tracked.TryGetValue(enemy.GameObjectId, out var previous)
                ? (previous.Position.MobIngameId, previous.IsDead) : null);
        }

        poseCapture.Arrivals(count.Appeared, count.InViewBefore, count.Gone);
    }

    internal DefeatScan<IBattleNpc> NewDefeatScan() => new(VisibleDeaths, defeatLinked.ContainsKey);

    internal (uint GameId, uint NameId)? SeenEntity(Guid visit, uint entity) => seen.SeenEntity(visit, entity);

    internal (uint GameId, uint TypeId, Guid Track)? SeenActor(Guid visit, uint entity) => seen.SeenActor(visit, entity);

    internal BozjaDefeats.Candidate? FieldCandidate(Guid visit, IBattleNpc target)
    {
        var candidate = FieldCandidateByEntity(visit, target.EntityId);
        return tracked.TryGetValue(target.GameObjectId, out var visible) && visible.Id == candidate?.Track
            ? candidate : null;
    }

    // A packet can arrive before the next scan records the death and its combat tag.
    internal BozjaDefeats.Candidate? FieldCandidateByEntity(Guid visit, uint entity)
    {
        if (visitId != visit || FindEntity(entity) is not { } track)
            return null;
        return new(track.Id, track.EntityId, track.Position.MobIngameId, track.NameId, track.DeathClaim, track.DeathClaimType);
    }

    internal bool ClaimFieldDefeat(Guid track) => ClaimFieldDefeat(track, (byte)ObjectCategory.Self);
    internal bool ClaimFieldDefeat(Guid track, byte by) => ClaimDefeat(track, by);

    /// <summary>For the overlay only: nothing recorded changes. The same kill twice counts once.</summary>
    internal void ShowOwnKill(Guid track)
    {
        if (Overlay is { } session)
            OverlaySafe(() => session.DefeatLinked(track, (byte)ObjectCategory.Self));
    }

    private IEnumerable<VisibleDeath<IBattleNpc>> VisibleDeaths()
    {
        var player = objectTable.LocalPlayer;
        foreach (var candidate in objectTable)
        {
            if (candidate is not IBattleNpc enemy || !IsEnemy(enemy) || enemy.CurrentHp != 0 || !tracked.TryGetValue(enemy.GameObjectId, out var track) ||
                track.Position.MobIngameId != enemy.BaseId || defeatLinked.ContainsKey(track.Id))
                continue;
            var distance = player == null ? 0 : Vector3.Distance(player.Position, enemy.Position);
            yield return new VisibleDeath<IBattleNpc>(enemy, track.Id, enemy.NameId, !track.IsDead, track.DiedAtMs, distance);
        }
    }

    /// <summary>Framework thread only. A notice takes its own scan unless it is part of a retry pass.</summary>
    internal Observation? IdentifyDefeat(Observation defeat, uint? nameId, bool finalAttempt, long nowMs,
        DefeatScan<IBattleNpc> scan, bool waitForPacket = false)
    {
        if (visitId != defeat.VisitId)
            return finalAttempt ? defeat with { EnemyMatch = (byte)EnemyMatch.None } : null;

        VisibleDefeat? visible = null;
        if (scan.Choose(nameId, nowMs) is { } choice)
        {
            var target = choice.Target;
            var chosen = tracked[target.GameObjectId];
            visible = new VisibleDefeat(chosen.Id, FillDefeat(defeat, chosen, target, choice.Match, choice.Candidates));
        }

        if (waitForPacket && defeat.NoticeOrdinal is { } ordinal)
        {
            foreach (var (key, remembered) in visibleDefeats)
                if (nowMs - remembered.Record.ObservedAtMs > 2 * DropLinker.ResolveMs)
                    visibleDefeats.Remove(key);
            if (visibleDefeats.TryGetValue(ordinal, out var previous))
                visible = RetainVisibleEvidence(defeat, previous, visible, nameId.HasValue);
            if (visible is { } sampled && (visibleDefeats.ContainsKey(ordinal) || visibleDefeats.Count < DropLinker.MaxPending))
                visibleDefeats[ordinal] = sampled;
            return null;
        }

        if (visible is { } result)
        {
            if (result.Record.EnemyTrackId == null || ClaimDefeat(result.Track, result.Record.DefeatBy))
                return result.Record;
        }
        return finalAttempt ? defeat with { EnemyMatch = (byte)EnemyMatch.None } : null;
    }

    internal Observation FinishVisibleDefeat(Observation defeat)
    {
        if (defeat.NoticeOrdinal is { } ordinal && visibleDefeats.Remove(ordinal, out var result) &&
            visitId == defeat.VisitId && (result.Record.EnemyTrackId == null || ClaimDefeat(result.Track, result.Record.DefeatBy)))
        {
#if XIVFORAYS_DEV
            return result.Record with { ObserverResolveAttempts = defeat.ObserverResolveAttempts, ObserverResolveMs = defeat.ObserverResolveMs };
#else
            return result.Record;
#endif
        }
        return defeat with { EnemyMatch = (byte)EnemyMatch.None };
    }

    internal void ClearDefeatPreviews() => visibleDefeats.Clear();

    private static VisibleDefeat RetainVisibleEvidence(Observation defeat, VisibleDefeat previous,
        VisibleDefeat? current, bool named)
    {
        if (current is not { } next)
            return previous;
        if (next.Track == previous.Track)
            return next.Record.EnemyCandidates > previous.Record.EnemyCandidates ? next : previous;
        var count = Math.Max((byte)2, Math.Max(previous.Record.EnemyCandidates ?? 0, next.Record.EnemyCandidates ?? 0));
        var match = named ? EnemyMatch.NameNearest : EnemyMatch.FreshNearest;
        return new VisibleDefeat(previous.Track, defeat with { EnemyMatch = (byte)match, EnemyCandidates = (byte)count });
    }

    internal Observation? IdentifyActorDeath(Observation defeat, uint? nameId, ActorDeathEvidence evidence, IPartyList party)
    {
        if (visitId != defeat.VisitId || defeat.NoticeOrdinal is not { } ordinal)
            return null;
        var now = Environment.TickCount64;
        // Validate the current object generation when the entity is still visible. A recent death packet may
        // precede the HP update or outlive the object, so HP zero is not required for this route.
        var result = evidence.Resolve(defeat.VisitId, forayService.RecordingVersion, ordinal, nameId, defeat.NoticeMonoMs,
            now, defeat.NoticeDefeatBy, death => FindEntity(death.Entity) is { } track
                ? (true, track.NameId, KillerCategory(death.Killer, party)) : default);
        var chosen = result.Death is { } actor ? FindEntity(actor.Entity) : null;
        var sawVisible = visibleDefeats.TryGetValue(ordinal, out var visible);
        var count = sawVisible ? visible.Record.EnemyCandidates.GetValueOrDefault() : (byte)0;
        var match = DefeatMatch.FromActorDeath(defeat, result, chosen?.Id, chosen != null && defeatLinked.ContainsKey(chosen.Id),
            sawVisible ? visible.Track : null, count);
        if (match == null)
            return null;
        visibleDefeats.Remove(ordinal);
        if (match.EnemyMatch == (byte)EnemyMatch.ActorDeathOpen || chosen == null || result.Death is not { } death)
            return match;
        ClaimDefeat(chosen.Id, match.DefeatBy);
        // A matched callback snapshot is sufficient even after the native object has disappeared.
        return FillDefeat(match, chosen, result.Snapshot == null ? objectTable.SearchByEntityId(death.Entity) as IBattleNpc : null,
            EnemyMatch.ActorDeath, count, result.Snapshot, result.DeathTickUs);
    }

    /// <summary>Called only inside the hook's recording guard. A fault affects this optional path alone.</summary>
    internal EnemyStateSnapshot? SnapshotEnemyState(uint entity)
    {
        if (snapshotDisabled) return null;
        try
        {
            if (!framework.IsInFrameworkUpdateThread || visitId != forayService.VisitId ||
                FindEntity(entity) is not { } track || objectTable.SearchByEntityId(entity) is not IBattleNpc enemy ||
                !IsEnemy(enemy) || enemy.EntityId != track.EntityId || enemy.BaseId != track.Position.MobIngameId ||
                enemy.NameId != track.NameId) return null;
            return ReadEnemyState(enemy);
        }
        catch (Exception)
        {
            snapshotDisabled = true;
            try { log.Warning("Enemy death snapshot disabled."); } catch (Exception) { }
            return null;
        }
    }

    private unsafe EnemyStateSnapshot ReadEnemyState(IBattleNpc enemy)
    {
        var native = (BattleChara*)enemy.Address;
        var level = native->ForayInfo.Level;
        var mutated = false;
        var adapted = false;
        foreach (var status in enemy.StatusList)
        {
            mutated |= mutationIds.Value.Contains(status.StatusId);
            adapted |= adaptationIds.Value.Contains(status.StatusId);
        }
        var position = enemy.Position;
        return new EnemyStateSnapshot(
            ForayService.IsEureka(forayService.TerritoryId) && level > 0 ? level : null,
            ForayService.IsOccultCrescent(forayService.TerritoryId) && level > 0 ? level : null,
            enemy.Level, PoseMath.Form(mutated, adapted), position.X, position.Y, position.Z, 0, CaptureKey.TickUs());
    }

    private TrackedEnemy? FindEntity(uint entity)
    {
        if (objectTable.SearchByEntityId(entity) is { } obj)
            return obj is IBattleNpc enemy && IsEnemy(enemy) &&
                tracked.TryGetValue(enemy.GameObjectId, out var match) && match.EntityId == entity &&
                match.Position.MobIngameId == enemy.BaseId && match.NameId == enemy.NameId ? match : null;
        return tracked.Values.FirstOrDefault(t => t.EntityId == entity);
    }

    /// <summary>Framework-thread lookup with generation validation; returns only anonymous enemy identity fields.</summary>
    internal Observation? DescribeEntity(uint entity)
    {
        if (visitId != forayService.VisitId || FindEntity(entity) is not { } enemy) return null;
        forayService.Attribution.RememberEnemy(visitId, enemy.Id, enemy.Position.MobName);
        return new Observation
        {
            GameId = enemy.Position.MobIngameId, EnemyTrackId = enemy.Id,
            Form = PoseMath.Form(enemy.Position.IsMutated, enemy.Position.IsAdapted),
            IsMutated = enemy.Position.IsMutated, IsAdapted = enemy.Position.IsAdapted,
            EnemyCombatLevel = enemy.CombatLevel,
            EnemyElementalLevel = ForayService.IsEureka(forayService.TerritoryId) ? enemy.ForayLevel : null,
            EnemyKnowledgeLevel = ForayService.IsOccultCrescent(forayService.TerritoryId) ? enemy.ForayLevel : null
        };
    }

    // Called before the original ActorControl handler. An absent target or roster still
    // leaves a joinable packet. Never substitute a cached position for packet distance.
    internal Observation DeathPacket(long seq, long tick, uint entity, uint killer, uint secondField,
        IPartyList party, HitProof proof)
    {
        var at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var visit = forayService.VisitId;
        uint? gameId = null;
        Vector3? origin = null, target = null;
        var by = ObjectCategory.None;
        try
        {
            var obj = objectTable.SearchByEntityId(entity);
            if (obj is IBattleNpc enemy && IsEnemy(enemy))
            {
                gameId = enemy.BaseId;
                target = enemy.Position;
            }
            else if (obj == null)
                gameId = SeenEntity(visit, entity)?.GameId;
            origin = forayService.IsLoading ? null : objectTable.LocalPlayer?.Position;
        }
        catch (Exception) { /* Optional target evidence. */ }
        try { by = KillerCategory(killer, party); }
        catch (Exception) { /* Leave the killer unknown. */ }
        ObjectCategory? second = null;
        if (DeathPackets.SecondKiller(killer, secondField) is { } other)
        {
            second = ObjectCategory.None;
            try { second = KillerCategory(other, party); }
            catch (Exception) { /* Leave it unresolved. */ }
        }
        var offset = GameClock.ServerOffsetMs();
        return DeathPackets.Create(visit, forayService.TerritoryId, forayService.CurrentMapId,
            at, seq, tick, gameId, by, origin, target, second, proof,
            SeenActor(visit, entity) is { } seenAs && seenAs.GameId == gameId ? seenAs.Track : null) with { ServerOffsetMs = offset, PartyKey = GameClock.PartyKey(party, offset) };
    }

    /// <summary>The player behind a summoned creature, or null. The death record and the pickup route both use this.</summary>
    internal uint? SummonOwner(uint entity)
    {
        try { return objectTable.SearchByEntityId(entity) is { OwnerId: not (0 or 0xE0000000) } owned ? owned.OwnerId : null; }
        catch (Exception) { return null; }
    }

    private ObjectCategory KillerCategory(uint entity, IPartyList party)
    {
        entity = SummonOwner(entity) ?? entity;
        if (entity is 0 or 0xE0000000)
            return ObjectCategory.None;
        if (forayService.OwnEntity() == entity)
            return ObjectCategory.Self;
        foreach (var member in party)
            if (member.EntityId == entity)
                return ObjectCategory.Party;
        return objectTable.SearchByEntityId(entity) is IPlayerCharacter ? ObjectCategory.OtherPlayer : ObjectCategory.None;
    }

    private bool ClaimDefeat(Guid track, byte? by)
    {
        if (!defeatLinked.TryAdd(track, Environment.TickCount64))
            return false;
        if (Overlay is { } session && (LogNotices.IsOwnOrParty(by) || by == (byte)ObjectCategory.OwnPet ||
            session.PackEveryoneNearby && by == (byte)ObjectCategory.OtherPlayer))
            OverlaySafe(() => session.DefeatLinked(track, by.GetValueOrDefault()));
        return true;
    }

    private unsafe Observation FillDefeat(Observation defeat, TrackedEnemy chosen, IBattleNpc? target, EnemyMatch match,
        byte candidates, EnemyStateSnapshot? snapshot = null, long? deathTickUs = null)
    {
        var form = PoseMath.Form(chosen.Position.IsMutated, chosen.Position.IsAdapted);
        // Another player's kill on a weak match keeps the category and the match kind only (job 2356P review).
        return DefeatMatch.Fill(defeat, match, candidates, () =>
        {
            forayService.Attribution.RememberEnemy(defeat.VisitId, chosen.Id, chosen.Position.MobName);
            var fallback = new EnemyStateSnapshot(
                ForayService.IsEureka(defeat.TerritoryId) ? chosen.ForayLevel : null,
                ForayService.IsOccultCrescent(defeat.TerritoryId) ? chosen.ForayLevel : null,
                chosen.CombatLevel, form, chosen.Position.X, chosen.Position.Y, chosen.Position.Z, 0, chosen.ReadTickUs);
            var cached = true;
            if (snapshot == null && target != null)
            {
                try { fallback = ReadEnemyState(target); cached = false; }
                catch (Exception) { } // The retained numeric cache remains usable after a failed resolve read.
            }
            var record = defeat with
            {
                EnemyTrackId = chosen.Id,
                GameId = chosen.Position.MobIngameId,
                LayoutId = chosen.LayoutId == 0 ? null : chosen.LayoutId,
                FateId = chosen.FateId == 0 ? null : chosen.FateId,
                EnemyMatch = (byte)match,
                EnemyCandidates = candidates,
#if XIVFORAYS_DEV
                ObserverNameId = chosen.NameId,
                ObserverBaseId = chosen.Position.MobIngameId,
                ObserverClaim = target == null ? null : ((BattleChara*)target.Address)->CombatTagType,
#endif
            };
            return EnemyStateSelection.Apply(record, snapshot, fallback, cached, CaptureKey.TickUs(), deathTickUs);
        });
    }

    /// <summary>The overlay must never break recording: a failure detaches it until it is turned on again.</summary>
    private void OverlaySafe(System.Action action)
    {
        try
        {
            action();
        }
        catch (Exception)
        {
            Overlay = null;
            OverlayFaulted = true;
        }
    }

    /// <summary>The overlay hook failed once and was detached (shown in the overlay window).</summary>
    internal bool OverlayFaulted { get; set; }

    private static bool IsEnemy(IBattleNpc enemy) =>
        enemy.BattleNpcKind == BattleNpcSubKind.Combatant && enemy.BaseId != 0 && enemy.Address != IntPtr.Zero;

    private unsafe TrackedEnemy Read(IBattleNpc enemy, Guid visit, uint territory, uint map, long now,
        TrackedEnemy? previous)
    {
        var dead = enemy.CurrentHp == 0;
        var native = (BattleChara*)enemy.Address;
        var character = (Character*)enemy.Address;
        var forayLevel = native->ForayInfo.Level;
        // Model and scale identify mutated/transformed forms for the imaging work. Keep the last live value on death.
        int? modelCharaId = dead ? previous?.ModelCharaId : character->ModelContainer.ModelCharaId;
        float? modelScale = dead ? previous?.ModelScale : character->Scale;
        if (modelScale is { } scale && (!float.IsFinite(scale) || scale < 0))
            modelScale = null;
        var element = native->ForayInfo.Element;
        var inCombat = !dead && (enemy.TargetObject != null || enemy.CurrentHp < enemy.MaxHp);
        var adapted = dead && previous?.Position.IsAdapted == true;
        var mutated = dead && previous?.Position.IsMutated == true;
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
        byte weak = 0;
#endif
        if (!dead)
        {
            var adaptation = adaptationIds.Value;
            var mutation = mutationIds.Value;
            foreach (var status in enemy.StatusList)
            {
                adapted |= adaptation.Contains(status.StatusId);
                mutated |= mutation.Contains(status.StatusId);
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
                weak |= WeaknessNotes.Bit(status.StatusId);
#endif
            }
        }

        if (!names.TryGetValue(enemy.NameId, out var name))
        {
            name = dataManager.GetExcelSheet<BNpcName>().TryGetRow(enemy.NameId, out var row)
                ? row.Singular.ExtractText()
                : string.Empty;
            var displayName = enemy.Name.TextValue;
            if (name.Equals(displayName, StringComparison.OrdinalIgnoreCase))
                name = displayName;
            names[enemy.NameId] = name;
        }
        byte? level = forayLevel > 0 ? forayLevel : dead ? previous?.ForayLevel : null;
        var position = new EnemyPosition
        {
            MobIngameId = enemy.BaseId,
            MobName = name,
            Level = level ?? 0,
            X = enemy.Position.X,
            Y = enemy.Position.Y,
            Z = enemy.Position.Z,
            IsAdapted = adapted,
            IsMutated = mutated,
            TimeStamp = now,
            Element = element.ToString(CultureInfo.InvariantCulture),
            IsInCombat = inCombat,
            HasBeenInCombat = inCombat || previous?.Position.HasBeenInCombat == true,
            TerritoryId = (int)territory,
            MapId = (int)map,
            InstanceId = visit
        };

        // Pose capture v2 raw ids on kinds 1-4. Keep the last live values on death.
        var layoutId = dead && previous != null ? previous.LayoutId : character->GameObject.LayoutId;
        var fateId = dead && previous != null ? previous.FateId : character->GameObject.FateId;
        var homeRaw = (Vector3)character->GameObject.DefaultPosition;
        Vector3? home = dead && previous != null ? previous.Home
            : homeRaw == Vector3.Zero || !float.IsFinite(homeRaw.X) || !float.IsFinite(homeRaw.Y) || !float.IsFinite(homeRaw.Z)
                ? null : homeRaw;
        return new TrackedEnemy(previous?.Id ?? Guid.NewGuid(), position, dead, enemy.Level, level, element,
            modelCharaId, modelScale, layoutId, fateId, home, previous?.FirstPosition ?? enemy.Position,
            enemy.EntityId, enemy.NameId)
        {
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
            Weakness = weak,
            // Helpers, the invisible parts of a boss and friendly fighters are not both targetable and hostile.
            Foe = !dead && enemy.IsTargetable && (enemy.StatusFlags & StatusFlags.Hostile) != 0,
#endif
            ReadTickUs = CaptureKey.TickUs()
        };
    }

    private static Observation ToObservation(TrackedEnemy enemy, Observation context, ObservationKind kind) =>
        context with
        {
            Kind = kind,
            GameId = enemy.Position.MobIngameId,
            EnemyTrackId = enemy.Id,
            X = enemy.Position.X,
            Y = enemy.Position.Y,
            Z = enemy.Position.Z,
            EnemyElementalLevel = ForayService.IsEureka(context.TerritoryId) ? enemy.ForayLevel : null,
            EnemyKnowledgeLevel = ForayService.IsOccultCrescent(context.TerritoryId) ? enemy.ForayLevel : null,
            EnemyCombatLevel = enemy.CombatLevel,
            ElementId = ForayService.IsEureka(context.TerritoryId) ? enemy.ElementId : null,
            IsAdapted = enemy.Position.IsAdapted,
            IsMutated = enemy.Position.IsMutated,
            IsInCombat = enemy.Position.IsInCombat,
            ModelCharaId = enemy.ModelCharaId,
            ModelScale = enemy.ModelScale,
            LayoutId = enemy.LayoutId == 0 ? null : enemy.LayoutId,
            FateId = enemy.FateId == 0 ? null : enemy.FateId,
            HomePosition = enemy.Home is { } home ? PoseMath.Vec(home) : null
        };

    private static HashSet<uint> FindStatuses(IDataManager dataManager, params string[] names) =>
        dataManager.GetExcelSheet<Status>(ClientLanguage.English)
            .Where(row => names.Contains(row.Name.ExtractText(), StringComparer.OrdinalIgnoreCase))
            .Select(row => row.RowId).ToHashSet();

    private sealed record TrackedEnemy(Guid Id, EnemyPosition Position, bool IsDead, byte CombatLevel,
        byte? ForayLevel, byte ElementId, int? ModelCharaId, float? ModelScale, uint LayoutId, ushort FateId,
        Vector3? Home, Vector3 FirstPosition, uint EntityId, uint NameId)
    {
        /// <summary>Monotonic tick of the cached state read, independent of the coarse position timestamp.</summary>
        public long ReadTickUs { get; init; }
        /// <summary>The scan time (Unix ms) at which the tracker first saw this enemy dead.</summary>
        public long? DiedAtMs { get; init; }
        public byte? DeathClaim { get; init; }
        public byte? DeathClaimType { get; init; }
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
        /// <summary>The weakness statuses the enemy carries at this read, as Core.WeaknessNotes.Bit.</summary>
        public byte Weakness { get; init; }
        public bool Foe { get; init; }
#endif
    }
}
