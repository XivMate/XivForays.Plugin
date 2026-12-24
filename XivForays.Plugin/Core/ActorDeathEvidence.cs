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
    public bool Attempted { get; private set; }
    public bool Installed { get; private set; }

    public void Install(Func<nint> resolve, Action<nint> enable, Action unavailable)
    {
        if (Attempted)
            return;
        Attempted = true;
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
    private readonly List<Packet> entries = [];
    private readonly List<Notice> notices = [];
    private long discardedAt = long.MinValue;
    private long discardedNoticeAt = long.MinValue;
    private (Guid Visit, int RecordingVersion)? scope;

    private sealed record Packet(ActorDeath Death, long At, EnemyStateSnapshot? Snapshot, long? TickUs)
    {
        public bool Claimed { get; set; }
    }

    private sealed record Notice(long Ordinal, uint? NameRow, long At, byte? Category)
    {
        public Match? Decision { get; set; }
    }

    internal readonly record struct Match(ActorDeath? Death, byte Candidates, bool Open, ObjectCategory Killer,
        EnemyStateSnapshot? Snapshot = null, long? DeathTickUs = null);

    public void Add(Guid visit, int version, long now, ActorDeath death, EnemyStateSnapshot? snapshot = null, long? deathTickUs = null)
    {
        Follow(visit, version, now);
        if (entries.Exists(e => e.Death.Entity == death.Entity))
            return;
        if (entries.Count == Capacity)
        {
            discardedAt = entries[0].At;
            entries.RemoveAt(0);
        }
        entries.Add(new Packet(death, now, snapshot, deathTickUs));
    }

    public void Note(Guid visit, int version, long ordinal, uint? nameRow, long noticed, long now, byte? category = null)
    {
        Follow(visit, version, now);
        if (notices.Count == Capacity)
        {
            discardedNoticeAt = notices[0].At;
            notices.RemoveAt(0);
        }
        notices.Add(new Notice(ordinal, nameRow, noticed, category));
    }

    public Match Resolve(Guid visit, int version, long ordinal, uint? nameRow, long noticed, long now,
        byte? noticeCategory, Func<ActorDeath, (bool Found, uint NameRow, ObjectCategory Killer)> describe)
    {
        if (now - noticed <= SettleMs)
            return default;
        Follow(visit, version, now);
        var current = notices.Find(n => n.Ordinal == ordinal) ?? new Notice(ordinal, nameRow, noticed, noticeCategory);
        if (current.Decision is { } decision)
            return decision;

        var burst = Burst(current);
        // A later notice can still extend the burst. Never commit a prefix on an earlier retry tick.
        var settled = now - burst[^1].At > SettleMs;
        if (!settled && now - burst[0].At < DropLinker.ResolveMs)
            return default;

        var incomplete = !settled || discardedAt >= burst[0].At - BeforeNoticeMs ||
            discardedNoticeAt >= burst[0].At - SettleMs || burst.Exists(n => n.Decision.HasValue);
        var packets = new List<(Packet Packet, ObjectCategory Killer)>();
        foreach (var packet in entries)
        {
            if (packet.At < burst[0].At - BeforeNoticeMs || packet.At > burst[^1].At + AfterNoticeMs)
                continue;
            var track = describe(packet.Death);
            if (!track.Found || nameRow is { } expected && track.NameRow != expected)
                continue;
            packets.Add((packet, track.Killer));
            // Unnamed notices can compete for a packet but cannot participate in a name-row assignment.
            incomplete |= packet.Claimed || notices.Exists(n => InWindow(packet.At, n.At) &&
                (n.NameRow == null || n.NameRow == track.NameRow) && !burst.Contains(n));
        }
        if (packets.Count == 0 && !incomplete)
            return default; // Keep retrying the visible route when there is no packet evidence.

        DecideBurst(burst, packets, incomplete, ordinal, noticeCategory);
        return current.Decision.GetValueOrDefault();
    }

    private static void DecideBurst(List<Notice> burst, List<(Packet Packet, ObjectCategory Killer)> packets,
        bool incomplete, long ordinal, byte? noticeCategory)
    {
        var valid = !incomplete && packets.Count == burst.Count;
        for (var i = 0; valid && i < burst.Count; i++)
        {
            var (packet, killer) = packets[i];
            var notice = burst[i];
            var category = notice.Category ?? (notice.Ordinal == ordinal ? noticeCategory : null);
            valid = InWindow(packet.At, notice.At) && (killer == ObjectCategory.None || category == (byte)killer);
        }

        // Reserve all pairs together, independent of the order in which the linker retries notices.
        for (var i = 0; i < burst.Count; i++)
        {
            var notice = burst[i];
            byte count = 0;
            var single = ObjectCategory.None;
            foreach (var candidate in packets)
                if (InWindow(candidate.Packet.At, notice.At))
                {
                    count++;
                    single = candidate.Killer;
                }
            if (valid)
            {
                var (packet, killer) = packets[i];
                packet.Claimed = true;
                notice.Decision = new Match(packet.Death, count, false, killer, packet.Snapshot, packet.TickUs);
            }
            else
                notice.Decision ??= new Match(null, count, true, count == 1 ? single : ObjectCategory.None);
        }
    }

    private List<Notice> Burst(Notice current)
    {
        if (current.NameRow == null)
            return [current];

        // Notices arrive on the framework thread in monotonic order. Consecutive overlapping
        // windows form one continuous interval, even when the first and last do not intersect.
        var burst = new List<Notice>();
        var found = false;
        foreach (var notice in notices)
        {
            if (notice.NameRow != current.NameRow)
                continue;
            if (burst.Count > 0 && notice.At - burst[^1].At > SettleMs)
            {
                if (found)
                    break;
                burst.Clear();
            }
            burst.Add(notice);
            found |= notice.Ordinal == current.Ordinal;
        }
        return found ? burst : [current];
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
