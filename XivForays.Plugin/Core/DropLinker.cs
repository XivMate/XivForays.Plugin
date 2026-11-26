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
    FreshNearest = 4
}

/// <summary>One enemy that could be the target of a defeat notice: HP 0 now, not yet linked to another notice.</summary>
internal readonly record struct DefeatCandidate(int Index, bool NameMatches, bool DiedSinceLastScan, long? DiedAtMs, float Distance);

/// <summary>
/// Picks the enemy of a defeat notice. The notice names its target only by its name row, so a name match is preferred;
/// without one (the English chat fallback, or a name row that is not a BNpcName) only the final attempt may take any
/// fresh death. Among several, the freshest death wins (died since the last scan, then the latest death), then the
/// nearest to the player.
/// </summary>
internal static class DefeatMatch
{
    /// <summary>Deaths older than this are not candidates.</summary>
    public const long FreshMs = 3000;

    /// <summary>
    /// The defeat record for a chosen enemy: with its enemy fields (<paramref name="withEnemy"/>) when the match
    /// <see cref="Claims"/> it, else (another player's kill on a weak match) the category only, with the match kind and
    /// candidate count but no track, enemy id, form, levels or position, so several notices never point at one corpse.
    /// </summary>
    public static Observation Fill(Observation defeat, EnemyMatch match, byte candidates, Func<Observation> withEnemy) =>
        Claims(defeat.DefeatBy, match)
            ? withEnemy()
            : defeat with { EnemyMatch = (byte)match, EnemyCandidates = candidates };

    /// <summary>
    /// Whether a matched enemy is claimed (no later notice may take it). Own and party kills always claim it; another
    /// player's kill (defeatBy 3) only with an exact match (one name match), so a weak guess never takes the corpse
    /// from a later own or party notice.
    /// </summary>
    public static bool Claims(byte? defeatBy, EnemyMatch match) =>
        LogNotices.IsOwnOrParty(defeatBy) || match == EnemyMatch.NameUnique;

    public static (int Index, EnemyMatch Match, byte Candidates)? Choose(IReadOnlyList<DefeatCandidate> candidates,
        bool hasName, bool finalAttempt, long nowMs)
    {
        var fresh = candidates.Where(c => c.DiedSinceLastScan || c.DiedAtMs is { } at && nowMs - at <= FreshMs).ToList();
        var named = hasName ? fresh.Where(c => c.NameMatches).ToList() : [];
        bool byName;
        List<DefeatCandidate> pool;
        if (named.Count > 0)
        {
            byName = true;
            pool = named;
        }
        else if (finalAttempt || !hasName)
        {
            byName = false;
            pool = fresh;
        }
        else
            return null;

        if (pool.Count == 0)
            return null;
        var best = pool.OrderByDescending(c => c.DiedSinceLastScan).ThenByDescending(c => c.DiedAtMs ?? long.MinValue)
            .ThenBy(c => c.Distance).First();
        var match = byName
            ? pool.Count == 1 ? EnemyMatch.NameUnique : EnemyMatch.NameNearest
            : pool.Count == 1 ? EnemyMatch.FreshUnique : EnemyMatch.FreshNearest;
        return (best.Index, match, (byte)Math.Min(pool.Count, byte.MaxValue));
    }
}

/// <summary>
/// Links loot (kind 9) to the latest eligible defeat and pairs chain notices (kind 10) in defeat notice order. A defeat notice
/// can come before the enemy scan sees HP 0, so its enemy is looked up again until it is found or
/// <see cref="ResolveMs"/> has passed. Loot and chain records that follow an unresolved defeat are held until it
/// resolves and are then emitted with their original time. FATE guard: a loot record in an open FATE reward window
/// is never linked to a kill. Both links prefer own and party defeats, with another player's latest defeat as fallback.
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

    private sealed class Entry(Observation record, uint? nameId, long key)
    {
        public Observation Record { get; set; } = record;
        public uint? NameId { get; } = nameId;

        /// <summary>The caller's key for this defeat notice (0 none), handed back with the finished record.</summary>
        public long Key { get; } = key;
        public bool Resolved { get; set; }
        public List<Observation> Held { get; } = new();
    }

    private readonly List<Entry> pending = new();
    private readonly DefeatPairing<Entry> chainDefeats = new();

    /// <summary>The latest own or party defeat, and the latest other player's defeat (kept apart so the first wins).</summary>
    private Entry? lastOwn, lastOther;

    public int PendingCount => pending.Count;

    /// <summary>
    /// Called with the caller's key (<see cref="Defeat"/> <c>key</c>, when not 0) and the finished kind 13 record just
    /// before that record is emitted (enemy found, or given up). Kind 25 follows its pinned defeat by this key, so two
    /// defeats of the same category in the same millisecond that finish in reverse order still reach the right notice.
    /// </summary>
    public Action<long, Observation>? DefeatDone { get; set; }

    /// <summary>A defeat notice. Emitted at once when its enemy is found, else on a later <see cref="Tick"/>.</summary>
    public void Defeat(Observation record, uint? nameId, Resolver resolve, Action<Observation> emit, long key = 0)
    {
        FlushOtherVisits(record.VisitId, emit);
        var entry = new Entry(record, nameId, key);
        chainDefeats.Add(record, entry);
        if (LogNotices.IsOwnOrParty(record.DefeatBy))
            lastOwn = entry;
        else
            lastOther = entry;
        if (resolve(record, nameId, false, record.ObservedAtMs) is { } found)
        {
            entry.Record = found;
            entry.Resolved = true;
            if (key != 0)
                DefeatDone?.Invoke(key, found);
            emit(found);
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
    }

    /// <summary>A loot notice, with the FATE id when a FATE reward window is open.</summary>
    public void Loot(Observation record, uint? fateRewardId, Action<Observation> emit)
    {
        if (fateRewardId != null)
        {
            emit(record with { FateRewardId = fateRewardId });
            return;
        }

        Linked(record, DefeatFor(record), emit);
    }

    /// <summary>A chain notice takes its own newest unconsumed defeat, independently of elemental EXP and loot.</summary>
    public void Chain(Observation record, Action<Observation> emit)
    {
        if (chainDefeats.At(record.VisitId, record.ObservedAtMs).PairLatest() is not { } pair)
        {
            emit(record);
            return;
        }

        Linked(record with { ExpLinkMethod = (byte)pair.Method, ExpLinkCandidates = pair.Candidates }, pair.Defeat, emit);
    }

    /// <summary>Drop chain links across a content recording change without disturbing pending loot.</summary>
    public void ClearChain()
    {
        chainDefeats.Clear();
        foreach (var entry in pending)
            entry.Held.RemoveAll(record => record.Kind == ObservationKind.Chain);
    }

    /// <summary>Retries the unresolved defeats; one past <see cref="ResolveMs"/> is emitted as it is.</summary>
    public void Tick(long nowMs, Resolver resolve, Action<Observation> emit)
    {
        for (var i = 0; i < pending.Count; i++)
        {
            var entry = pending[i];
            var final = nowMs - entry.Record.ObservedAtMs >= ResolveMs;
            var found = resolve(entry.Record, entry.NameId, final, nowMs);
            if (found == null && !final)
                continue;
            if (found != null)
                entry.Record = found;
            Complete(entry, emit);
            pending.RemoveAt(i--);
        }
    }

    /// <summary>Emits everything still held (unresolved defeats as they are) and forgets the last defeat.</summary>
    public void Flush(Action<Observation> emit)
    {
        foreach (var entry in pending)
            Complete(entry, emit);
        pending.Clear();
        lastOwn = lastOther = null;
        chainDefeats.Clear();
    }

    /// <summary>
    /// The visit changed: completes only the defeats of OTHER visits (unresolved ones as they are) and forgets the last
    /// defeat when it belongs to another visit. A defeat already noted in <paramref name="current"/> keeps retrying.
    /// </summary>
    public void FlushOtherVisits(Guid current, Action<Observation> emit)
    {
        chainDefeats.FlushOtherVisits(current);
        for (var i = 0; i < pending.Count; i++)
        {
            if (pending[i].Record.VisitId == current)
                continue;
            Complete(pending[i], emit);
            pending.RemoveAt(i--);
        }

        if (lastOwn is { } own && own.Record.VisitId != current)
            lastOwn = null;
        if (lastOther is { } other && other.Record.VisitId != current)
            lastOther = null;
    }

    /// <summary>Drops everything (sharing turned off).</summary>
    public void Clear()
    {
        pending.Clear();
        lastOwn = lastOther = null;
        chainDefeats.Clear();
    }

    private static bool InWindow(Entry? defeat, Observation record) =>
        defeat != null && defeat.Record.VisitId == record.VisitId &&
        record.ObservedAtMs - defeat.Record.ObservedAtMs is >= 0 and <= MaxDefeatAgeMs;

    public bool HasDefeatCandidate(Observation record) => DefeatFor(record) != null;

    // An own or party defeat in the window wins over another player's, even an older one or an unresolved one.
    private Entry? DefeatFor(Observation record) =>
        InWindow(lastOwn, record) ? lastOwn : InWindow(lastOther, record) ? lastOther : null;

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
                emit(defeat.Held[0] with { ExpLinkMethod = null, ExpLinkCandidates = null });
                defeat.Held.RemoveAt(0);
            }

            defeat.Held.Add(record);
            return;
        }

        emit(Link(record, defeat.Record));
    }

    private void Complete(Entry entry, Action<Observation> emit)
    {
        entry.Resolved = true;
        if (entry.Key != 0)
            DefeatDone?.Invoke(entry.Key, entry.Record);
        emit(entry.Record);
        foreach (var held in entry.Held)
            emit(Link(held, entry.Record));
        entry.Held.Clear();
    }

    private static Observation Link(Observation record, Observation defeat) => record with
    {
        DefeatTrackId = defeat.EnemyTrackId,
        DefeatAgeMs = (uint)Math.Max(0, record.ObservedAtMs - defeat.ObservedAtMs),
        DefeatBy = defeat.DefeatBy
    };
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
