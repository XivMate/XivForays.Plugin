using System;
using System.Collections.Generic;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// One kind 19 read as the death tracker sees it (numbers only): the shared context of the read, the Dead flag
/// (IsDead or HP 0), HP percent, elemental level (shared context) and Eureka EXP (null outside Eureka or when the
/// director was not readable), group size, the allow-listed own status ids and the raise kind they show
/// (<see cref="DeathTracker.RaiseKind"/>).
/// </summary>
internal readonly record struct DeathSample(
    Observation Context,
    bool Dead,
    float HpPct,
    uint? Level,
    uint? Exp,
    int GroupSize,
    int[] StatusIds,
    byte Raise);

/// <summary>
/// Field work P5 (job 2356P): kind 28, one record per death of the local player. Fed from EVERY kind 19 read (about
/// every 2 s), not only the recorded ones. KO = the first read with Dead true; revive = the first read after that with
/// Dead false; the record is finished on the read after the revive read (its EXP and level are the "after" values,
/// see <see cref="FieldworkRows.RaiseSeenNone"/>). "Before" is the last read with Dead false before the KO. A visit
/// that ends while dead (or before the read after the revive) gives the record with what is known.
/// Pure state machine: no game reads, so it is tested directly.
/// </summary>
internal sealed class DeathTracker
{
    private DeathSample? lastAlive;
    private bool dying;
    private Observation? koContext;
    private long koAtMs;
    private uint? levelBefore, expBefore;
    private int groupSize;
    private byte raise;
    private readonly SortedSet<int> statusesWhileDead = new();
    private DeathSample? revive;
    private long reviveAtMs;

    /// <summary>Set by each <see cref="Observe"/> call: 0 no edge, 1 the KO read, 2 the revive read, 3 the record finished.</summary>
    internal int LastEdge { get; private set; }

    /// <summary>The allow-listed status ids seen while dead for the death in progress (dev debug line).</summary>
    internal IReadOnlyCollection<int> StatusesWhileDead => statusesWhileDead;

    internal bool Dying => dying;

    internal (uint? Level, uint? Exp) Before => (levelBefore, expBefore);

    /// <summary>0 none, 1 a status named in RaiseStatusNames, 2 one named in ReraiseStatusNames (2 wins).</summary>
    internal static byte RaiseKind(IEnumerable<int> statusIds, IReadOnlySet<uint> raiseIds, IReadOnlySet<uint> reraiseIds)
    {
        var kind = FieldworkRows.RaiseSeenNone;
        foreach (var id in statusIds)
        {
            if (id <= 0)
                continue;
            if (reraiseIds.Contains((uint)id))
                return FieldworkRows.RaiseSeenReraise;
            if (raiseIds.Contains((uint)id))
                kind = FieldworkRows.RaiseSeenRaise;
        }

        return kind;
    }

    /// <summary>
    /// EXP lost: before minus after when the level did not change; 0 when nothing was lost (same or more EXP); null
    /// when it cannot be worked out (a value missing, or the level changed, for example a level drop).
    /// </summary>
    internal static int? ExpLost(uint? levelBefore, uint? expBefore, uint? levelAfter, uint? expAfter)
    {
        if (levelBefore == null || expBefore == null || levelAfter == null || expAfter == null)
            return null;
        if (levelBefore != levelAfter)
            return null;
        var lost = (long)expBefore.Value - expAfter.Value;
        return lost > 0 ? (int)Math.Min(lost, int.MaxValue) : 0;
    }

    /// <summary>Feed one read (nowMs = Unix ms of the read); returns a finished kind 28 record, or null.</summary>
    internal Observation? Observe(DeathSample sample, long nowMs)
    {
        LastEdge = 0;
        if (!dying)
        {
            if (sample.Dead)
                StartDeath(sample, nowMs);
            else
                lastAlive = sample;
            return null;
        }

        if (revive == null)
        {
            if (sample.Dead)
            {
                Note(sample);
                return null;
            }

            revive = sample;
            reviveAtMs = nowMs;
            lastAlive = sample;
            LastEdge = 2;
            return null;
        }

        // The read after the revive read: it gives the "after" values (each falls back to the revive read's).
        Observation finished;
        if (sample.Dead)
        {
            // Dead again before an "after" read: finish with the revive read, then start the new death.
            finished = Finish(revive.Value.Level, revive.Value.Exp);
            StartDeath(sample, nowMs);
        }
        else
        {
            finished = Finish(sample.Level ?? revive.Value.Level, sample.Exp ?? revive.Value.Exp);
            lastAlive = sample;
            LastEdge = 3;
        }

        return finished;
    }

    /// <summary>
    /// The visit ended (zone change or recording stopped): the death in progress as a record (ReviveAtMs null when
    /// still dead), or null; the tracker is then empty.
    /// </summary>
    internal Observation? VisitEnded()
    {
        Observation? finished = null;
        if (dying)
            finished = revive == null ? Finish(null, null) : Finish(revive.Value.Level, revive.Value.Exp);
        Clear();
        return finished;
    }

    internal void Clear()
    {
        lastAlive = null;
        dying = false;
        koContext = null;
        revive = null;
        statusesWhileDead.Clear();
        raise = FieldworkRows.RaiseSeenNone;
        LastEdge = 0;
    }

    private void StartDeath(DeathSample sample, long nowMs)
    {
        dying = true;
        koContext = sample.Context;
        koAtMs = nowMs;
        levelBefore = lastAlive?.Level;
        expBefore = lastAlive?.Exp;
        groupSize = sample.GroupSize;
        raise = FieldworkRows.RaiseSeenNone;
        statusesWhileDead.Clear();
        revive = null;
        Note(sample);
        LastEdge = 1;
    }

    private void Note(DeathSample sample)
    {
        raise = Math.Max(raise, sample.Raise);
        foreach (var id in sample.StatusIds)
            statusesWhileDead.Add(id);
    }

    private Observation Finish(uint? levelAfter, uint? expAfter)
    {
        var record = koContext! with
        {
            Kind = ObservationKind.Death,
            ObservedAtMs = koAtMs,
            KoAtMs = koAtMs,
            ReviveAtMs = revive == null ? null : reviveAtMs,
            RaiseSeen = raise,
            DeathLevelBefore = levelBefore,
            DeathExpBefore = expBefore,
            DeathLevelAfter = levelAfter,
            DeathExpAfter = expAfter,
            ExpLost = ExpLost(levelBefore, expBefore, levelAfter, expAfter),
            GroupSize = (byte)Math.Clamp(groupSize, 1, byte.MaxValue)
        };
        dying = false;
        koContext = null;
        revive = null;
        statusesWhileDead.Clear();
        raise = FieldworkRows.RaiseSeenNone;
        return record;
    }

#if XIVFORAYS_DEV
    /// <summary>Dev builds only: one line per edge with the raw values (numbers only), plus the record when one finished.</summary>
    internal string DevLine(DeathSample sample, Observation? finished)
    {
        var edge = LastEdge switch { 1 => "dead", 2 => "revive", 3 => "record", _ => "none" };
        var line = $"[dev fieldwork] death {edge} hp={sample.HpPct} dead={sample.Dead} level={sample.Level?.ToString() ?? "-"} " +
                   $"exp={sample.Exp?.ToString() ?? "-"} statuses=[{string.Join(",", sample.StatusIds)}] " +
                   $"whileDead=[{string.Join(",", statusesWhileDead)}] raise={raise} " +
                   $"before={levelBefore?.ToString() ?? "-"}/{expBefore?.ToString() ?? "-"}";
        if (finished != null)
            line += $" | record ko={finished.KoAtMs} revive={finished.ReviveAtMs?.ToString() ?? "-"} raise={finished.RaiseSeen} " +
                    $"before={finished.DeathLevelBefore?.ToString() ?? "-"}/{finished.DeathExpBefore?.ToString() ?? "-"} " +
                    $"after={finished.DeathLevelAfter?.ToString() ?? "-"}/{finished.DeathExpAfter?.ToString() ?? "-"} " +
                    $"lost={finished.ExpLost?.ToString() ?? "-"} group={finished.GroupSize}";
        return line;
    }
#endif
}
