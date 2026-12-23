using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>How a defeat notice found its enemy (kind 13 <c>enemyMatch</c>).</summary>
internal enum EnemyMatch : byte
{
    None = 0,
    NameUnique = 1,
    NameNearest = 2,
    FreshUnique = 3,
    FreshNearest = 4,
    WeakNameOnly = 5,
    ActorDeath = 6,
    ActorDeathOpen = 7
}

/// <summary>One enemy that could be the target of a defeat notice: HP 0 now, not yet linked to another notice.</summary>
internal readonly record struct DefeatCandidate(int Index, bool NameMatches, bool DiedSinceLastScan, long? DiedAtMs, float Distance);

internal readonly record struct VisibleDeath<T>(T Target, Guid Track, uint Name, bool NewlyDead, long? DiedAtMs, float Distance);

/// <summary>One framework pass. Claims can change between notices even when the visible objects do not.</summary>
internal sealed class DefeatScan<T>(Func<IEnumerable<VisibleDeath<T>>> read, Func<Guid, bool> claimed) : IDisposable
{
    private List<VisibleDeath<T>>? deaths;
    private readonly List<DefeatCandidate> candidates = [];

    public (T Target, EnemyMatch Match, byte Candidates)? Choose(uint? name, long nowMs)
    {
        deaths ??= read().ToList();
        candidates.Clear();
        for (var i = 0; i < deaths.Count; i++)
        {
            var death = deaths[i];
            if (!claimed(death.Track))
                candidates.Add(new DefeatCandidate(i, death.Name == name, death.NewlyDead, death.DiedAtMs, death.Distance));
        }
        return DefeatMatch.Choose(candidates, name.HasValue, nowMs) is { } best
            ? (deaths[best.Index].Target, best.Match, best.Candidates) : null;
    }

    public void Dispose() => deaths = null;
}

/// <summary>
/// Picks the enemy of a defeat notice. The notice names its target only by its name row, so a name match is preferred;
/// without a usable BNpcName row, any fresh death is a candidate.
/// Among several, the freshest death wins (died since the last scan, then the latest death), then the
/// nearest to the player.
/// </summary>
internal static class DefeatMatch
{
    /// <summary>Deaths older than this are not candidates.</summary>
    public const long FreshMs = 3000;

    /// <summary>
    /// The defeat record for a chosen enemy: with its enemy fields (<paramref name="withEnemy"/>) when the match
    /// <see cref="Claims"/> it, else the category only, with the match kind and
    /// candidate count but no track, enemy id, form, levels or position, so several notices never point at one corpse.
    /// </summary>
    public static Observation Fill(Observation defeat, EnemyMatch match, byte candidates, Func<Observation> withEnemy) =>
        ForayZones.IsBozjaField(defeat.TerritoryId) ? BozjaDefeats.Open(defeat, candidates) :
        Claims(defeat.DefeatBy, match)
            ? withEnemy()
            : defeat with { EnemyMatch = (byte)match, EnemyCandidates = candidates };

    /// <summary>
    /// Packet matches claim the track. A single visible corpse with the notice name can reserve it for own or party.
    /// </summary>
    public static bool Claims(byte? defeatBy, EnemyMatch match) =>
        match == EnemyMatch.ActorDeath || LogNotices.IsOwnOrParty(defeatBy) &&
        match is EnemyMatch.NameUnique or EnemyMatch.WeakNameOnly;

    public static Observation ApplyActorKiller(Observation defeat, ObjectCategory killer) =>
        killer is ObjectCategory.Self or ObjectCategory.Party or ObjectCategory.OtherPlayer
            ? defeat with { DefeatBy = (byte)killer }
            : defeat;

    public static Observation? FromActorDeath(Observation defeat, ActorDeathEvidence.Match packet, Guid? track,
        bool claimed, Guid? visibleTrack, byte visibleCount)
    {
        if (ForayZones.IsBozjaField(defeat.TerritoryId))
            return BozjaDefeats.Open(defeat, visibleCount);
        if (!packet.Open && packet.Death == null)
            return null;

        var packetBy = packet.Killer == ObjectCategory.None ? (byte?)null : (byte)packet.Killer;
        var visibleConflict = visibleCount == 1 && visibleTrack != track;
        if (packet.Open || track == null || claimed || visibleConflict)
            return defeat with { EnemyMatch = (byte)EnemyMatch.ActorDeathOpen, EnemyCandidates = visibleCount,
                DeathPacketDefeatBy = packetBy };

        return ApplyActorKiller(defeat, packet.Killer) with
        {
            EnemyTrackId = track, EnemyMatch = (byte)EnemyMatch.ActorDeath, EnemyCandidates = visibleCount,
            DeathPacketDefeatBy = packetBy
        };
    }

    public static (int Index, EnemyMatch Match, byte Candidates)? Choose(IReadOnlyList<DefeatCandidate> candidates,
        bool hasName, long nowMs)
    {
        var pool = candidates.Where(c => (!hasName || c.NameMatches) &&
            (c.DiedSinceLastScan || c.DiedAtMs is { } at && nowMs - at is >= 0 and <= FreshMs)).ToList();
        if (pool.Count == 0)
            return null;
        var best = pool.OrderByDescending(c => c.DiedSinceLastScan).ThenByDescending(c => c.DiedAtMs ?? long.MinValue)
            .ThenBy(c => c.Distance).First();
        var match = hasName
            ? pool.Count == 1 ? EnemyMatch.WeakNameOnly : EnemyMatch.NameNearest
            : pool.Count == 1 ? EnemyMatch.FreshUnique : EnemyMatch.FreshNearest;
        return (best.Index, match, (byte)Math.Min(pool.Count, byte.MaxValue));
    }
}

/// <summary>
/// Preserves loot (kind 9) and chain notices (kind 10) with their candidates. A defeat notice
/// can come before the enemy scan sees HP 0, so its enemy is looked up again until it is found or
/// <see cref="ResolveMs"/> has passed. Loot and chain records that follow an unresolved defeat are held until it
/// resolves and are then emitted with their original time. FATE guard: a loot record in an open FATE reward window
/// is never linked to a kill. An ordinary Eureka receipt is kept open.
/// Pure (no Dalamud types) so it can be tested.
/// </summary>
internal sealed class DropLinker
{
    /// <summary>How long a defeat notice keeps looking for its enemy.</summary>
    public const long ResolveMs = 1500;

    /// <summary>Loot notices later than this after the defeat are not linked to it.</summary>
    public const long MaxDefeatAgeMs = 5000;

    /// <summary>
    /// Bounds: at most this many unresolved defeats (the oldest is finalised without an enemy, as the resolve timeout
    /// does) and this many notices held on one defeat (the oldest is sent unlinked).
    /// </summary>
    public const int MaxPending = 64, MaxHeld = 64;

    /// <summary>
    /// Looks up the enemy for a defeat record: (nameId, finalAttempt, nowMs) to the record with its enemy fields
    /// filled, or null when not found (yet).
    /// </summary>
    public delegate Observation? Resolver(Observation defeat, uint? nameId, bool finalAttempt, long nowMs);

    private sealed class Entry(Observation record, uint? nameId, long key, uint? defeatChainNumber)
    {
        public Observation Record { get; set; } = record;
        public uint? NameId { get; } = nameId;

        /// <summary>The caller's key for this defeat notice (0 none), handed back with the finished record.</summary>
        public long Key { get; } = key;
        public bool Resolved { get; set; }
        public uint? DefeatChainNumber { get; } = defeatChainNumber ?? record.ChainNumber;
        public uint? PairedChainNumber { get; set; }
        public List<Observation> Held { get; } = new();
#if XIVFORAYS_DEV
        public int Attempts { get; set; }
#endif
    }

    private readonly List<Entry> pending = new();
    private readonly DefeatPairing<Entry> chainDefeats = new(d => d.Record.DefeatBy, d => d.Resolved);
    private readonly List<(Observation Record, DefeatPairing<Entry>.Window Window, bool Gap)> pendingChains = [];
    private readonly Queue<Observation> readyChains = new();

    private readonly List<Entry> recentLootDefeats = new();
    private (Guid Visit, long At)? lootEvicted;
    private readonly OccultRewards occult = new();
    private readonly List<(Observation Open, Entry? Defeat, bool Fixed)> occultLoot = [];
    private (Guid Visit, uint Number)? lastChain;

    public int PendingCount => pending.Count + occultLoot.Count;
    public int? RecordingVersion { get; private set; }

    public bool FollowRecordingVersion(int version)
    {
        if (RecordingVersion == version)
            return false;
        var changed = RecordingVersion.HasValue;
        RecordingVersion = version;
        if (changed)
            Clear();
        return changed;
    }

    /// <summary>
    /// Called with the caller's key (<see cref="Defeat"/> <c>key</c>, when not 0) and the finished kind 13 record just
    /// before that record is emitted (enemy found, or given up). Kind 25 follows its pinned defeat by this key, so two
    /// defeats of the same category in the same millisecond that finish in reverse order still reach the right notice.
    /// </summary>
    public Action<long, Observation>? DefeatDone { get; set; }

    /// <summary>A defeat notice. Emitted at once when its enemy is found, else on a later <see cref="Tick"/>.</summary>
    public void Defeat(Observation record, uint? nameId, Resolver resolve, Action<Observation> emit, long key = 0,
        uint? defeatChainNumber = null)
    {
        FlushOtherVisits(record.VisitId, emit);
        var entry = new Entry(record, nameId, key, defeatChainNumber);
        chainDefeats.Add(record, entry);
        recentLootDefeats.RemoveAll(d => !InWindow(d, record));
        if (recentLootDefeats.Count == MaxPending)
        {
            var evicted = recentLootDefeats[0].Record;
            lootEvicted = (evicted.VisitId, evicted.ObservedAtMs);
            recentLootDefeats.RemoveAt(0);
        }
        recentLootDefeats.Add(entry);
        if (Resolve(entry, resolve, false, record.ObservedAtMs) is { } found)
        {
            entry.Record = found;
            entry.Resolved = true;
            if (key != 0)
                DefeatDone?.Invoke(key, found);
            emit(found);
            DrainChains(emit);
            return;
        }

        if (pending.Count >= MaxPending)
        {
            var oldest = pending[0];
            pending.RemoveAt(0);
            oldest.Record = oldest.Record with { EnemyMatch = oldest.Record.EnemyMatch ?? (byte)EnemyMatch.None };
            Complete(oldest, emit);
        }

        pending.Add(entry);
        DrainChains(emit);
    }

    public void NoteFateEnd(Guid visit, uint fateId, long atMs) => occult.NoteFateEnd(visit, fateId, atMs);

    public void NoteEncounterEnd(Guid visit, uint id, long atMs, bool wasBattle) =>
        occult.NoteEncounterEnd(visit, id, atMs, wasBattle);

    /// <summary>A loot notice, with a candidate when a FATE has recently finished.</summary>
    public void Loot(Observation record, uint? fateCandidate, Action<Observation> emit)
    {
        // Settled at the row (DelubrumLoot). The time since a kill says nothing there.
        if (ForayZones.IsDelubrum(record.TerritoryId))
        {
            emit(record with { ExpLinkMethod = (byte)ExpLinkMethod.Open });
            return;
        }
        var candidates = recentLootDefeats.Where(d => InWindow(d, record)).ToArray();
        var incomplete = lootEvicted is { } lost && lost.Visit == record.VisitId &&
            record.ObservedAtMs - lost.At is >= 0 and <= MaxDefeatAgeMs;
        var isOccult = ForayZones.IsOccultCrescent(record.TerritoryId);
        // Several kills in the window: the award packet that has exactly one death before it names the kill.
        if (isOccult && candidates.Length > 1 && !incomplete && PacketOwner(record, candidates) is { } owner)
            candidates = [owner];
        // Proven at the row: a coffer pickup needs no nearby end or kill.
        if (isOccult && record.LootSource == (byte)LootSource.Coffer)
        {
            emit(record);
            return;
        }
        var rewardRow = record.NoticeRow is { } row && LogNotices.IsFateRewardRow(row);
        if (isOccult || rewardRow || fateCandidate != null || ForayZones.IsEureka(record.TerritoryId) || candidates.Length > 1 || incomplete)
        {
            var open = record with
            {
                FateRewardCandidateId = fateCandidate,
                ExpLinkMethod = (byte)ExpLinkMethod.Open,
                ExpLinkCandidates = candidates.Length,
                ExpLinkCandidateOrdinals = candidates.Select(d => d.Record.NoticeOrdinal).OfType<long>().ToArray(),
                LootSource = isOccult ? (byte)LootSource.NotKnown : record.LootSource
            };
            // Several or missing defeats leave the source open. A chat copy still waits for its numbered row.
            var settled = incomplete || candidates.Length > 1;
            if (!isOccult || settled && record.NoticeRow != null && !OccultRewards.WaitsForEvent(open))
            {
                emit(open);
                return;
            }

            // Ends can follow the pickup. Pin the sole defeat now so later notices cannot change the candidates.
            occult.Follow(record.VisitId);
            occult.NoteAward(open);
            if (occultLoot.Count == MaxHeld)
            {
                emit(occultLoot[0].Open);
                occultLoot.RemoveAt(0);
            }
            occultLoot.Add((open, settled ? null : candidates.SingleOrDefault(), settled));
            return;
        }
        if (candidates.Length == 0)
        {
            emit(record);
            return;
        }
        var defeat = candidates[0];
        // No packets here: only a defeat notice that names the player or the party proves a kill of theirs.
        if (!LogNotices.IsOwnOrParty(defeat.Record.DefeatBy))
        {
            emit(Unlinked(record) with
            {
                HitProof = (byte)HitProof.NoCapture, ExpLinkCandidates = 1,
                ExpLinkCandidateOrdinals = defeat.Record.NoticeOrdinal is { } stranger ? [stranger] : null
            });
            return;
        }
        Linked(new DefeatLink<Entry>(defeat, 0, ExpLinkMethod.SoleCandidate, 1)
        {
            CandidateOrdinals = defeat.Record.NoticeOrdinal is { } ordinal ? [ordinal] : null
        }.Annotate(record with { HitProof = record.HitProof ?? (byte)HitProof.Killer }), defeat, emit);
    }

    /// <summary>An event's phantom job EXP waits for the engagement's end like the silver paid with it.</summary>
    public void EventNotice(Observation record, Action<Observation> emit)
    {
        occult.Follow(record.VisitId);
        if (occultLoot.Count == MaxHeld)
        {
            emit(occultLoot[0].Open);
            occultLoot.RemoveAt(0);
        }
        occultLoot.Add((record, null, false));
    }

    private static Entry? PacketOwner(Observation record, Entry[] candidates)
    {
        if (record.PacketPath != (byte)PacketPath.On || record.PktVerdict != (byte)LinkVerdict.Linked ||
            record.PktAmbiguous == true || record.PktOwnerSeq is not { } death)
            return null;
        var owners = candidates.Where(d => d.Record.PktSeq == death && d.Record.PktAmbiguous != true).ToArray();
        return owners.Length == 1 ? owners[0] : null;
    }

    // A numeric row can follow a chat copy during the event window or while a kill is resolving.
    public bool RevisePickup(Guid visit, long ordinal, uint row, uint item, uint quantity,
        Func<Observation, Observation>? stamp = null)
    {
        bool Matches(Observation o) => o.VisitId == visit && o.NoticeOrdinal == ordinal &&
            o.Kind == ObservationKind.Loot && o.NoticeRow == null;
        Observation Update(Observation o)
        {
            var updated = o with { NoticeRow = row, GameId = item, Quantity = quantity };
            return stamp?.Invoke(updated) ?? updated;
        }
        var index = occultLoot.FindIndex(p => Matches(p.Open));
        if (index >= 0)
        {
            var (open, defeat, settled) = occultLoot[index];
            open = Update(open);
            occult.NoteAward(open);
            occultLoot[index] = (open, defeat, settled);
            return true;
        }
        foreach (var entry in pending)
        {
            index = entry.Held.FindIndex(Matches);
            if (index < 0) continue;
            entry.Held[index] = Update(entry.Held[index]);
            return true;
        }
        return false;
    }

    /// <summary>A chain notice takes its own newest unconsumed defeat, independently of elemental EXP and loot.</summary>
    public void Chain(Observation record, Action<Observation> emit)
    {
        var skipped = record.ChainNumber is { } number &&
            (lastChain is { } last && last.Visit == record.VisitId
                ? number > last.Number && number - last.Number > 1
                : number > 1);
        if (record.ChainNumber is { } current)
            lastChain = (record.VisitId, current);
        var window = chainDefeats.At(record.VisitId, record.ObservedAtMs);
        if (pendingChains.Count == MaxHeld)
        {
            var oldest = pendingChains[0];
            pendingChains.RemoveAt(0);
            var open = oldest.Window.PairLatest(takeSlot: false, noticeSkipped: true);
            emit(open?.Annotate(oldest.Record) ?? oldest.Record);
        }
        pendingChains.Add((record, window, skipped));
        DrainChains(emit);
    }

    private void DrainChains(Action<Observation> emit)
    {
        PairReadyChains();
        while (readyChains.TryDequeue(out var chain))
            emit(chain);
    }

    private void PairReadyChains()
    {
        while (pendingChains.Count > 0)
        {
            var (record, window, gap) = pendingChains[0];
            if (window.Waiting)
                return;
            pendingChains.RemoveAt(0);
            var pair = window.PairLatest(blockMs: FieldworkRows.CreditBlockMs, noticeSkipped: gap,
                creditSupported: !window.History.Any(c => !c.Consumed && c.Defeat.Record.EnemyMatch == (byte)EnemyMatch.ActorDeathOpen));
            var chain = pair?.Annotate(record) ?? record;
            if (pair?.Defeat is { } defeat)
            {
                chain = Link(chain, defeat);
                if (chain.DefeatTrackId.HasValue)
                    defeat.PairedChainNumber = chain.ChainNumber;
            }
            readyChains.Enqueue(chain);
        }
    }

    public void ClearChain(Observation ended, long? seenAt = null, bool boundaryUncertain = false)
    {
        if (boundaryUncertain && seenAt is { } detection)
            chainDefeats.MarkBoundary(ended.VisitId, detection);
        else
            chainDefeats.ClearThrough(ended.VisitId, ended.ObservedAtMs);
        if (lastChain?.Visit == ended.VisitId)
            lastChain = null;
    }

    /// <summary>Retries the unresolved defeats; one past <see cref="ResolveMs"/> is emitted as it is.</summary>
    public void Tick(long nowMs, Resolver resolve, Action<Observation> emit)
    {
        for (var i = 0; i < pending.Count; i++)
        {
            var entry = pending[i];
            var final = nowMs - entry.Record.ObservedAtMs >= ResolveMs;
            var found = Resolve(entry, resolve, final, nowMs);
            if (found == null && !final)
                continue;
            if (found != null)
                entry.Record = found;
            Complete(entry, emit);
            pending.RemoveAt(i--);
        }
        DrainChains(emit);
        if (occultLoot.Count == 0)
            return;

        occult.Prune(nowMs);
        for (var i = 0; i < occultLoot.Count; i++)
        {
            var (open, defeat, settled) = occultLoot[i];
            if (nowMs - open.ObservedAtMs <= OccultRewards.HoldMs(open))
                continue;
            occultLoot.RemoveAt(i--);
            var decided = settled && !OccultRewards.WaitsForEvent(open) ? open
                : occult.Decide(open, defeat?.Record.PktSeq, killsKnown: !settled,
                    ownKill: defeat == null || LogNotices.IsOwnOrParty(defeat.Record.DefeatBy));
            if (decided.LootSource == (byte)LootSource.Enemy)
                Linked(decided, defeat, emit);
            else
                emit(decided);
        }
    }

    private void FlushOccult(Action<Observation> emit, Guid? current = null)
    {
        // A visit boundary cuts the forward window short. Preserve the receipt without credit.
        for (var i = 0; i < occultLoot.Count; i++)
        {
            if (occultLoot[i].Open.VisitId == current)
                continue;
            emit(occultLoot[i].Open);
            occultLoot.RemoveAt(i--);
        }
        if (current is { } visit)
            occult.Follow(visit);
        else
            occult.Clear();
    }

    /// <summary>Emits everything still held (unresolved defeats as they are) and forgets the last defeat.</summary>
    public void Flush(Action<Observation> emit)
    {
        foreach (var entry in pending)
            Complete(entry, emit);
        DrainChains(emit);
        FlushOccult(emit);
        pending.Clear();
        recentLootDefeats.Clear();
        lootEvicted = null;
        chainDefeats.Clear();
        lastChain = null;
    }

    /// <summary>
    /// The visit changed: completes only the defeats of OTHER visits (unresolved ones as they are) and forgets the last
    /// defeat when it belongs to another visit. A defeat already noted in <paramref name="current"/> keeps retrying.
    /// </summary>
    public void FlushOtherVisits(Guid current, Action<Observation> emit)
    {
        chainDefeats.FlushOtherVisits(current);
        if (lastChain?.Visit != current)
            lastChain = null;
        for (var i = 0; i < pending.Count; i++)
        {
            if (pending[i].Record.VisitId == current)
                continue;
            Complete(pending[i], emit);
            pending.RemoveAt(i--);
        }
        DrainChains(emit);

        FlushOccult(emit, current);
        recentLootDefeats.RemoveAll(d => d.Record.VisitId != current);
        if (lootEvicted?.Visit != current)
            lootEvicted = null;
    }

    /// <summary>The plugin closes: pickups that still wait for an end are sent without a source instead of lost.</summary>
    public void FlushLoot(Action<Observation> emit) => FlushOccult(emit);

    /// <summary>Drops everything (sharing turned off).</summary>
    public void Clear()
    {
        occult.Clear();
        occultLoot.Clear();
        pending.Clear();
        recentLootDefeats.Clear();
        lootEvicted = null;
        chainDefeats.Clear();
        lastChain = null;
        pendingChains.Clear();
        readyChains.Clear();
    }

    private static bool InWindow(Entry? defeat, Observation record) =>
        defeat != null && defeat.Record.VisitId == record.VisitId &&
        record.ObservedAtMs - defeat.Record.ObservedAtMs is >= 0 and <= MaxDefeatAgeMs;

    public bool HasDefeatCandidate(Observation record) => recentLootDefeats.Any(d => InWindow(d, record));

    /// <summary>
    /// A recent kill that is not known to be another player's. The kills of players outside the party go on all around a
    /// coffer, so they do not stand against a pickup that the packets show without an award.
    /// </summary>
    public bool HasOwnDefeatCandidate(Observation record) =>
        lootEvicted is { } lost && lost.Visit == record.VisitId && record.ObservedAtMs - lost.At is >= 0 and <= MaxDefeatAgeMs ||
        recentLootDefeats.Any(d => InWindow(d, record) && d.Record.DefeatBy != (byte)ObjectCategory.OtherPlayer);

    private static Observation? Resolve(Entry entry, Resolver resolve, bool final, long nowMs)
    {
#if XIVFORAYS_DEV
        entry.Record = entry.Record with { ObserverResolveAttempts = ++entry.Attempts, ObserverResolveMs = nowMs - entry.Record.ObservedAtMs };
        var found = resolve(entry.Record, entry.NameId, final, nowMs);
        if (ObserverLog.Recording)
            ObserverLog.NoteResolve(found ?? entry.Record);
        return found;
#else
        return resolve(entry.Record, entry.NameId, final, nowMs);
#endif
    }

    private static void Linked(Observation record, Entry? defeat, Action<Observation> emit)
    {
        if (defeat == null)
        {
            emit(record);
            return;
        }

        if (!defeat.Resolved)
        {
            if (defeat.Held.Count >= MaxHeld)
            {
                emit(Unlinked(defeat.Held[0]));
                defeat.Held.RemoveAt(0);
            }

            defeat.Held.Add(record);
            return;
        }

        emit(Link(record, defeat));
    }

    private void Complete(Entry entry, Action<Observation> emit)
    {
        entry.Resolved = true;
        if (entry.Key != 0)
            DefeatDone?.Invoke(entry.Key, entry.Record);
        emit(entry.Record);
        // Settle chain evidence before filling held loot, with chain emission still after the held loot.
        if (entry.Held.Count > 0)
            PairReadyChains();
        foreach (var held in entry.Held)
            emit(Link(held, entry));
        entry.Held.Clear();
    }

    private static Observation Unlinked(Observation record) => record with
    {
        ExpLinkMethod = (byte)ExpLinkMethod.Open,
        LootSource = ForayZones.IsOccultCrescent(record.TerritoryId) && record.Kind == ObservationKind.Loot
            ? (byte)LootSource.NotKnown : record.LootSource
    };

    private static Observation Link(Observation record, Entry entry)
    {
        var defeat = entry.Record;
        if (defeat.EnemyMatch == (byte)EnemyMatch.ActorDeathOpen ||
            record.NoticeRow is { } row && LogNotices.IsFateRewardRow(row))
            return Unlinked(record);

        var killChain = record.Kind == ObservationKind.Loot && defeat.EnemyTrackId.HasValue
            ? entry.PairedChainNumber ?? entry.DefeatChainNumber
            : null;
        return record with
        {
            DefeatTrackId = defeat.EnemyTrackId,
            DefeatAgeMs = (uint)Math.Max(0, record.ObservedAtMs - defeat.ObservedAtMs),
            DefeatBy = defeat.DefeatBy,
            LootKillChainNumber = killChain,
            LootChainTierCrossed = LootChainTiers.Crossed(killChain, record.ChainNumber)
        };
    }
}

/// <summary>The player's chain at a moment (kinds 3 and 9): the last chain notice while the chain timer runs.</summary>
internal sealed class ChainNow
{
    private Guid visit;
    private bool ended;

    public uint? LastNumber { get; private set; }
    public long? LastAtMs { get; private set; }

    public void Follow(Guid currentVisit)
    {
        if (visit == currentVisit)
            return;
        Clear();
        visit = currentVisit;
    }

    public void Note(Guid currentVisit, uint number, long atMs)
    {
        Follow(currentVisit);
        ended = false;
        LastNumber = number;
        LastAtMs = atMs;
    }

    public void End(Guid currentVisit, Guid endedVisit)
    {
        if (endedVisit != currentVisit)
            return;
        Follow(currentVisit);
        ended = true;
        LastNumber = null;
        LastAtMs = null;
    }

    public void Clear()
    {
        visit = Guid.Empty;
        ended = false;
        LastNumber = null;
        LastAtMs = null;
    }

    public (uint? Number, uint? AgeMs) At(Guid currentVisit, bool? chainRunning, long nowMs)
    {
        if (visit == currentVisit && ended)
            return (0, null);
        if (chainRunning == null)
            return (null, null);
        return visit == currentVisit
            ? At(LastNumber, LastAtMs, chainRunning.Value, nowMs)
            : At(null, null, chainRunning.Value, nowMs);
    }

    /// <summary>
    /// (chainNumber, chainAgeMs): the last notice number while the timer runs, 0 when no chain runs, null number when
    /// a chain runs but no notice was seen this visit.
    /// </summary>
    public static (uint? Number, uint? AgeMs) At(uint? lastNumber, long? lastAtMs, bool chainRunning, long nowMs)
    {
        if (!chainRunning)
            return (0, null);
        if (lastNumber is not { } number || lastAtMs is not { } at)
            return (null, null);
        return (number, (uint)Math.Clamp(nowMs - at, 0, uint.MaxValue));
    }
}

/// <summary>
/// FATE reward window: a FATE in the zone that reached 100 % or the Ended state, seen at most <see cref="HoldMs"/>
/// ago. Its rewards ("You obtain" crystals, lockboxes, ...) arrive around then and must not be linked to a kill.
/// Fed from the FATE scan and again at each loot notice.
/// </summary>
internal sealed class FateRewardWindow
{
    public const long HoldMs = 5000;

    private readonly Dictionary<uint, (long LastMs, float X, float Z)> finishing = new();
    private Guid visitId;

    public static bool IsFinishing(byte state, byte progress) =>
        state != FateLifecycle.Failed && (state == FateLifecycle.Ended || progress >= 100);

    public void Observe(Guid visit, IEnumerable<FateSnapshot> fates, long nowMs)
    {
        if (visit != visitId)
        {
            finishing.Clear();
            visitId = visit;
        }

        foreach (var fate in fates)
            if (IsFinishing(fate.State, fate.Progress))
                finishing[fate.FateId] = (nowMs, fate.X, fate.Z);
    }

    /// <summary>The open window's FATE id (nearest to the player when several), else null.</summary>
    public uint? Open(Guid visit, long nowMs, float playerX, float playerZ)
    {
        if (visit != visitId)
            return null;
        uint? best = null;
        var bestDistance = float.MaxValue;
        foreach (var (id, (lastMs, x, z)) in finishing)
        {
            if (nowMs - lastMs > HoldMs)
                continue;
            var distance = (x - playerX) * (x - playerX) + (z - playerZ) * (z - playerZ);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = id;
            }
        }

        return best;
    }

    public void Clear()
    {
        finishing.Clear();
        visitId = Guid.Empty;
    }
}
