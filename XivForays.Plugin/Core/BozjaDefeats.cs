using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

// A complete roster at the callback. Only the size and membership bit enter an observation.
internal sealed class BozjaParty
{
    private readonly HashSet<uint> members = [];
    internal uint Local { get; }
    internal byte? Size { get; }

    internal BozjaParty(uint local, int count, IEnumerable<uint> entities)
    {
        Local = local;
        if (local is 0 or 0xE0000000 || count is < 0 or > 8) return;
        foreach (var entity in entities)
            if (entity is 0 or 0xE0000000 || !members.Add(entity)) return;
        if (members.Count == count && (count == 0 || members.Contains(local)))
            Size = (byte)Math.Max(1, count);
    }

    // A creature here is a summon whose owner could not be read. That says nothing about the party.
    internal byte? ContainsKiller(uint killer) =>
        Size == null || killer is 0 or 0xE0000000 || DeathPackets.IsBattleNpc(killer) ? null : (byte)(members.Contains(killer) ? 1 : 0);

    internal Observation Stamp(Observation notice, IReadOnlyList<LedgerDeath>? deaths)
    {
        var death = notice.PktSeq is { } seq ? deaths?.FirstOrDefault(d => d.Seq == seq) :
            deaths is [var only] ? only : null;
        return notice with { PartySize = Size, KillerInParty = death == null ? null : ContainsKiller(death.KillerEntity) };
    }
}

/// <summary>Row 557 describes a side, but its target name row cannot identify an individual death.</summary>
internal static class BozjaDefeats
{
    internal readonly record struct Candidate(Guid Track, uint Entity, uint GameId, uint NameId, byte? Claim, byte? ClaimType);
    internal readonly record struct PacketActor(Guid Track, uint GameId, uint NameId, byte By);

    // FieldDeathsNear has already checked scope, continuity and the notice tick. A packet
    // identifies the last hit even if the party shared damage or the corpse is gone.
    internal static Observation LinkByPacket(Observation notice, IReadOnlyList<LedgerDeath> deaths, uint? nameId,
        bool alliance, Func<LedgerDeath, PacketActor?> actorAtDeath, HashSet<long> bound, Func<Guid, bool> claim)
    {
        if (alliance || !ForayZones.IsBozjaField(notice.TerritoryId) || notice.NoticeRow != LogNotices.DefeatRow ||
            notice.EnemyMatch != (byte)EnemyMatch.ActorDeathOpen || notice.EnemyTrackId != null ||
            !LogNotices.IsOwnOrParty(notice.DefeatBy) || notice.NoticeDefeatBy != notice.DefeatBy ||
            (nameId is not > 0 && notice.GameId is not > 0))
            return notice;

        var possible = new List<(LedgerDeath Death, PacketActor Actor)>();
        foreach (var death in deaths.OrderByDescending(d => d.Seq))
            if (!bound.Contains(death.Seq) && DeathPackets.IsBattleNpc(death.Entity) &&
                !(notice.CaptureSeq is { } seq && death.Seq >= seq) &&
                actorAtDeath(death) is { } actor && actor.By == notice.DefeatBy &&
                !(nameId is > 0 && actor.NameId != nameId) && !(notice.GameId is > 0 && actor.GameId != notice.GameId) &&
                actor.GameId != 0 && actor.Track != Guid.Empty)
                possible.Add((death, actor));
        if (MixedTypes(possible.Select(p => p.Actor.GameId)))
            return notice;

        foreach (var (death, actor) in possible)
        {
            if (!claim(actor.Track))
                continue;
            bound.Add(death.Seq);
            return Bound(notice, actor.Track, actor.GameId, death.Seq, death.TickUs);
        }
        return notice;
    }

    // One name can belong to several enemy types (Earth Sprites 11849 and 11869). The notice prints only the name, so
    // with unbound deaths of two types it must take neither (review 1826-B4, finding 4).
    private static bool MixedTypes(IEnumerable<uint> gameIds) => gameIds.Distinct().Skip(1).Any();

    private enum Route { Visible, Packet }

    private static bool Supported(Candidate enemy, int groupSize, DamageTotals? hits, Route route)
    {
        if (hits is { OutsiderTouched: true } or { UnresolvedTouch: true } or { Unknown: > 0 }
            or { Killer: not (null or DamageSide.Own) })
            return false;

        var partyClaim = enemy.ClaimType == 2 &&
            (ObjectCategory?)enemy.Claim is ObjectCategory.Self or ObjectCategory.Party or ObjectCategory.Unknown;
        if (hits is { Party: > 0 } or { FirstTouch: > 1 }) return false;
        return groupSize switch
        {
            1 => (route != Route.Visible || enemy.Claim == (byte)ObjectCategory.Self && enemy.ClaimType == 1) &&
                hits is not { UnresolvedClaim: true },
            >= 2 and <= 8 => partyClaim && hits is { FirstTouch: 1, Killer: DamageSide.Own },
            _ => false
        };
    }

    private static bool SelfNotice(Observation notice, bool alliance, uint local) =>
        ForayZones.IsBozjaField(notice.TerritoryId) && notice.NoticeRow == LogNotices.DefeatRow &&
        notice.NoticeDefeatBy == (byte)ObjectCategory.Self && notice.DefeatBy == notice.NoticeDefeatBy &&
        !alliance && local is not (0 or 0xE0000000);

    internal static Observation Link(Observation notice, Candidate enemy, uint? nameId, int groupSize, bool alliance,
        uint local, LedgerDeath? death, DamageTotals? hits, Func<Guid, bool> claim)
    {
        if (!SelfNotice(notice, alliance, local) || notice.EnemyCandidates != 1 || nameId is not > 0 ||
            enemy.NameId != nameId || death == null || death.Entity >> 28 != 4 || death.KillerEntity != local)
            return notice;
        return Bind(notice, enemy, groupSize, death, hits, claim, Route.Visible);
    }

    internal static Observation LinkByDeath(Observation notice, IReadOnlyList<LedgerDeath> deaths, uint local,
        uint? nameId, int groupSize, bool alliance, Func<uint, Candidate?> lookup, Func<long, bool> deathUnused,
        Func<Guid, bool> claim, Func<long, DamageTotals?> hitsAt)
    {
        if (notice.EnemyMatch != (byte)EnemyMatch.ActorDeathOpen || notice.EnemyTrackId != null ||
            !SelfNotice(notice, alliance, local))
            return notice;

        if (MixedTypes(deaths.Where(d => d.Entity >> 28 == 4 && d.KillerEntity == local && deathUnused(d.Seq))
                .Select(d => lookup(d.Entity))
                .Where(e => e is { GameId: > 0 } seen && (nameId is not > 0 || seen.NameId == nameId))
                .Select(e => e!.Value.GameId)))
            return notice;

        // Notices follow packet order. Only a known different type can be skipped safely.
        foreach (var death in deaths.OrderBy(d => d.Seq))
        {
            if (death.Entity >> 28 != 4 || !deathUnused(death.Seq)) continue;
            if (lookup(death.Entity) is not { } enemy) return notice;
            if (nameId is > 0 && enemy.NameId != nameId) continue;
            if (death.KillerEntity != local) return notice;
            return Bind(notice, enemy, groupSize, death, hitsAt(death.Seq), claim, Route.Packet);
        }
        return notice;
    }

    private static Observation Bind(Observation notice, Candidate enemy, int groupSize, LedgerDeath death,
        DamageTotals? hits, Func<Guid, bool> claim, Route route)
    {
        if (enemy.Track == Guid.Empty || enemy.GameId == 0 || death.Entity != enemy.Entity ||
            !Supported(enemy, groupSize, hits, route) || !claim(enemy.Track))
            return notice;

        return Bound(notice, enemy.Track, enemy.GameId, death.Seq, death.TickUs);
    }

    private static Observation Bound(Observation notice, Guid track, uint gameId, long seq, long tickUs) =>
        notice with
        {
            EnemyMatch = (byte)EnemyMatch.ActorDeath, EnemyTrackId = track, GameId = gameId,
            DeathPacketDefeatBy = notice.DefeatBy, PacketPath = (byte)PacketPath.On,
            PacketPathWhy = (byte)PacketPathWhy.None, PktSeq = seq, PktTickUs = tickUs
        };

    internal sealed record Pending(Observation Notice, uint Local, byte? Membership, OrderedDeath[] Deaths);
    internal readonly record struct OrderedDeath(long Seq, long TickUs, uint GameId, Guid Track);

    // Freeze the packet actors at notice time. No live tracker, combat tag or damage lookup at receipt.
    internal static Pending? AwaitPickup(Observation notice, IReadOnlyList<LedgerDeath> deaths, uint local,
        bool alliance, BozjaParty party, Func<uint, (uint GameId, uint TypeId, Guid Track)?> actor, uint? targetType)
    {
        if (!SelfNotice(notice, alliance, local) || notice.EnemyMatch != (byte)EnemyMatch.ActorDeathOpen ||
            notice.EnemyTrackId != null || (notice.GameId is not > 0 && targetType is not > 0) || party.Size == null)
            return null;
        var candidates = new List<OrderedDeath>();
        foreach (var death in deaths)
            if (death.Entity >> 28 == 4 && death.KillerEntity == local && actor(death.Entity) is { } seen &&
                (targetType == null || targetType == seen.TypeId) && (notice.GameId == null || notice.GameId == seen.GameId))
                candidates.Add(new(death.Seq, death.TickUs, seen.GameId, seen.Track));
        // A notice that names two enemy types stays unknown on this path too.
        if (MixedTypes(candidates.Select(c => c.GameId))) return null;
        return candidates.Count == 0 ? null : new(notice, local, party.ContainsKiller(local), candidates.ToArray());
    }

    internal static Observation ByPickup(Pending pending, long orderDeathSeq, long tickUs, uint killer,
        uint recipient, uint item, Func<long, bool> reserve, uint[]? activeRelicQuests = null, bool straight = false)
    {
        var notice = pending.Notice;
        if (killer != pending.Local || recipient != pending.Local) return notice;
        foreach (var death in pending.Deaths)
            if (death.Seq == orderDeathSeq && death.TickUs == tickUs && death.Track != Guid.Empty &&
                (straight || DropTable.Embedded.Check(death.GameId, item, activeRelicQuests) != LinkRule.TableVerdict.Disagrees) &&
                reserve(orderDeathSeq))
                return Bound(notice, death.Track, death.GameId, death.Seq, death.TickUs) with
                    { KillerInParty = pending.Membership };
        return notice;
    }

    // Agreement identifies the enemy type even if no individual death can be linked.
    internal static Observation NameFromDeaths(Observation notice, uint? noticeNameId,
        IReadOnlyList<LedgerDeath> deaths, Func<uint, (uint GameId, uint NameId)?> seen)
    {
        if (notice.GameId != null || deaths.Count == 0 || seen(deaths[0].Entity) is not { } rows ||
            noticeNameId.HasValue && noticeNameId != rows.NameId)
            return notice;

        for (var i = 1; i < deaths.Count; i++)
            if (seen(deaths[i].Entity) != rows)
                return notice;

        return notice with
        {
            GameId = rows.GameId,
#if XIVFORAYS_DEV
            ObserverNameId = rows.NameId, ObserverBaseId = rows.GameId,
#endif
        };
    }

    // Only positive structured matches at notice time count. Missing roster slots and
    // unresolved sources must never turn a failed comparison into an outsider.
    public static byte Category(bool self, bool complete, bool party, bool visibleOther) =>
        (byte)(self ? ObjectCategory.Self : !complete ? ObjectCategory.None :
            party ? ObjectCategory.Party : visibleOther ? ObjectCategory.OtherPlayer : ObjectCategory.None);

    public static Observation Open(Observation notice, byte? visible) => notice with
    {
        EnemyMatch = (byte)EnemyMatch.ActorDeathOpen, EnemyCandidates = visible
    };

    public static Observation Notice(Observation context, byte by, byte? visible, Func<QuestStep[]?> readSteps)
    {
        var notice = context with
        {
            Kind = ObservationKind.SelfDefeat, NoticeRow = LogNotices.DefeatRow,
            NoticeDefeatBy = by, DefeatBy = by
        };
        return QuestCapture.WithBozjaJournal(Open(notice, visible), readSteps);
    }
}
