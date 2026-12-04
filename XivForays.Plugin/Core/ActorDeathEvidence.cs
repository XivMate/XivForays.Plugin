using System;
using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal readonly record struct ActorDeath(uint Entity, uint Killer)
{
    public static ActorDeath? Parse(uint category, uint entity, uint firstArgument) =>
        category == 6 && entity is not (0 or 0xE0000000) ? new(entity, firstArgument) : null;
}

// Installation is attempted once per instance. An unresolved address or install failure leaves the fallback active.
internal sealed class ActorDeathHookGuard
{
    private bool attempted;
    public bool Installed { get; private set; }

    public void Install(Func<nint> resolve, Action<nint> enable, Action unavailable)
    {
        if (attempted)
            return;
        attempted = true;
        try
        {
            var address = resolve();
            if (address != 0)
            {
                enable(address);
                Installed = true;
                return;
            }
        }
        catch (Exception)
        {
            // The client binding can stop resolving after an update.
        }
        unavailable();
    }
}

internal sealed class ActorDeathEvidence
{
    private const int Capacity = 64;
    private const long BeforeNoticeMs = 60, AfterNoticeMs = 12;
    public const long SettleMs = BeforeNoticeMs + AfterNoticeMs;
    private readonly List<(ActorDeath Death, long At, EnemyStateSnapshot? Snapshot, long? TickUs)> entries = [];
    private readonly List<Notice> notices = [];
    private long discardedAt = long.MinValue;
    private long discardedNoticeAt = long.MinValue;
    private (Guid Visit, int RecordingVersion)? scope;

    private readonly record struct Notice(long Ordinal, uint? NameRow, long At);
    internal readonly record struct Match(ActorDeath? Death, byte Candidates, bool Open, ObjectCategory Killer,
        EnemyStateSnapshot? Snapshot = null, long? DeathTickUs = null);

    public void Add(Guid visit, int version, long now, ActorDeath death, EnemyStateSnapshot? snapshot = null, long? deathTickUs = null)
    {
        Follow(visit, version, now);
        if (entries.Exists(e => e.Death.Entity == death.Entity))
            return;
        if (entries.Count == Capacity)
        {
            discardedAt = now;
            entries.RemoveAt(0);
        }
        entries.Add((death, now, snapshot, deathTickUs));
    }

    public void Note(Guid visit, int version, long ordinal, uint? nameRow, long noticed, long now)
    {
        Follow(visit, version, now);
        if (notices.Count == Capacity)
        {
            discardedNoticeAt = notices[0].At;
            notices.RemoveAt(0);
        }
        notices.Add(new Notice(ordinal, nameRow, noticed));
    }

    public Match Resolve(Guid visit, int version, long ordinal, uint? nameRow, long noticed, long now,
        byte? noticeCategory, Func<ActorDeath, (bool Found, uint NameRow, ObjectCategory Killer)> describe)
    {
        if (now - noticed <= SettleMs)
            return default;
        Follow(visit, version, now);
        ActorDeath? single = null;
        EnemyStateSnapshot? snapshot = null;
        long? deathTickUs = null;
        var killer = ObjectCategory.None;
        var count = 0;
        var overlap = discardedAt >= noticed - BeforeNoticeMs || discardedNoticeAt >= noticed - SettleMs;
        foreach (var (death, at, state, tick) in entries)
        {
            if (!InWindow(at, noticed))
                continue;
            var track = describe(death);
            if (!track.Found || nameRow is { } expected && track.NameRow != expected)
                continue;
            count++;
            single = death;
            snapshot = state;
            deathTickUs = tick;
            killer = track.Killer;
            overlap |= notices.Exists(other => other.Ordinal != ordinal && InWindow(at, other.At) &&
                (other.NameRow == null || other.NameRow == track.NameRow));
        }
        var conflict = count == 1 && killer != ObjectCategory.None &&
                       noticeCategory is { } category && category != (byte)killer;
        var matched = count == 1 && !overlap && !conflict;
        return new(matched ? single : null, (byte)count,
            overlap || conflict || count > 1, count == 1 ? killer : ObjectCategory.None,
            matched ? snapshot : null, matched ? deathTickUs : null);
    }

    private static bool InWindow(long packet, long notice) => packet - notice is >= -BeforeNoticeMs and <= AfterNoticeMs;

    private void Follow(Guid visit, int version, long now)
    {
        if (scope != (visit, version))
            Clear();
        scope = (visit, version);
        entries.RemoveAll(e => now - e.At > 2 * DropLinker.ResolveMs);
        notices.RemoveAll(n => now - n.At > 2 * DropLinker.ResolveMs);
    }

    public void Clear()
    {
        entries.Clear();
        notices.Clear();
        discardedAt = long.MinValue;
        discardedNoticeAt = long.MinValue;
        scope = null;
    }
}
