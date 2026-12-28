using System;
using System.Collections.Generic;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static class DamageRecords
{
    private static bool Eligible(Observation record) =>
        record.Kind is ObservationKind.SelfDefeat or ObservationKind.Chain or ObservationKind.ElementalExp or
            ObservationKind.KettleLight or ObservationKind.LightGain or ObservationKind.Loot &&
        !(record.Kind == ObservationKind.Chain && record.ChainEvent == ChainEvents.End) &&
        !(record.Kind == ObservationKind.LightGain && record.GainSource == GainSources.Fate);

    public static long? DeathSequence(Observation record, PacketLedger ledger, IReadOnlyDictionary<long, long> defeats)
    {
        if (!Eligible(record)) return null;
        // The field ledger has timing candidates only. It cannot select the death for
        // a notice, even when the oldest packet is the only packet left after replay.
        // Only a kill that is tied to its own death message names one.
        if (ForayZones.IsBozjaField(record.TerritoryId))
            return Tied(record) && ledger.DeathOf(record.PktSeq!.Value) is { } own && own.TickUs == record.PktTickUs ? own.Seq : null;
        if (record.Kind == ObservationKind.SelfDefeat && record.PacketPath == 1 && record.PktSeq is { } death &&
            ledger.DeathOf(death) != null) return death;
        if (record.Kind is ObservationKind.Chain or ObservationKind.ElementalExp or ObservationKind.KettleLight or ObservationKind.LightGain &&
            record.PacketPath == 1 && record.PktSeq is { } reward && ledger.LinkOf(reward) is
            { Verdict: LinkVerdict.Linked, OwnerDeathSeq: { } owner } && record.PktOwnerSeq == owner) return owner;
        if (record.Kind == ObservationKind.Loot)
        {
            var ordinal = record.ExpLinkCandidateOrdinals is { Length: 1 } candidates ? candidates[0] :
                record.DefeatTrackId.HasValue && record.ExpLinkMethod != (byte)ExpLinkMethod.Open ? record.ExpLinkProposedOrdinal : null;
            if (ordinal is { } key && defeats.TryGetValue(key, out var seq) && ledger.DeathOf(seq) != null) return seq;
        }
        return null;
    }

    /// <summary>A Southern Front or Zadnor kill whose notice and death message are one kill.</summary>
    private static bool Tied(Observation record) => record is
    {
        Kind: ObservationKind.SelfDefeat, EnemyMatch: (byte)EnemyMatch.ActorDeath, EnemyTrackId: not null,
        PacketPath: (byte)PacketPath.On, PktSeq: not null, PktTickUs: not null
    };

    // The hits were sorted with the party as it was then. A killer on another side means that it has changed: say nothing.
    private static bool SameKiller(byte? by, DamageSide? killer) =>
        by is not (>= 1 and <= 3) || killer is null or DamageSide.Unknown || (byte)killer == by;

    /// <summary>
    /// Who did how much on a Southern Front or Zadnor kill: only from the very death it is tied to, never from one near it.
    /// Any other kill there carries none of these fields. Records of other zones and kinds come back as they are.
    /// </summary>
    public static Observation Field(Observation kill, PacketLedger ledger, Func<long, DamageTotals?> atDeath, byte why)
    {
        if (kill.Kind != ObservationKind.SelfDefeat || !ForayZones.IsBozjaField(kill.TerritoryId)) return kill;
        if (DeathSequence(kill, ledger, NoDefeats) is not { } death) return WithoutAttribution(kill);
        var totals = why == 0 ? atDeath(death) : null;
        return SameKiller(kill.DefeatBy, totals?.Killer) ? Apply(kill, totals, why) : WithoutAttribution(kill);
    }

    private static readonly Dictionary<long, long> NoDefeats = [];

    /// <summary>The last look before a kill leaves: without its tie to the death it keeps none of the shares either.</summary>
    internal static Observation AtEnqueue(Observation kill) =>
        kill.Kind == ObservationKind.SelfDefeat && ForayZones.IsBozjaField(kill.TerritoryId) && !Tied(kill) ? WithoutAttribution(kill) : kill;

    /// <summary>The same shares on the death message itself, when the player or the party damaged the enemy: a kill a stranger
    /// finished has no tied notice. Southern Front and Zadnor only.</summary>
    public static Observation OnDeath(Observation death, DamageTotals? totals, byte why) =>
        death.Kind == ObservationKind.DeathPacket && ForayZones.IsBozjaField(death.TerritoryId) && why == 0 &&
        totals is { } t && (t.Own > 0 || t.Party > 0) && SameKiller(death.DeathPacketDefeatBy, t.Killer)
            ? Stamp(death, t, why) : death;

    /// <summary>The whole fight on the death record, every ticked zone and every enemy. Nothing when hits were not being read.</summary>
    public static Observation Fight(Observation death, FightTotals? totals, byte why)
    {
        if (death.Kind != ObservationKind.DeathPacket || why != 0) return death;
        if (totals is not { } t) return death with { FightSeen = 0 };
        static int[]? Any(long[] sides) => Array.TrueForAll(sides, v => v == 0) ? null : Array.ConvertAll(sides, DamageTotals.Clamp);
        return death with
        {
            FightDamage = Array.ConvertAll(t.Damage, DamageTotals.Clamp), FightBack = Any(t.Back), FightTicks = Any(t.Ticks),
            FightShares = t.MaxHp == 0 ? null : Array.ConvertAll(t.Damage, v => Math.Round((double)v / t.MaxHp, 3)),
            FightMaxHp = t.MaxHp == 0 ? null : DamageTotals.Clamp(t.MaxHp), FightHpFirst = DamageTotals.Clamp(t.HpFirst),
            FightHealed = DamageTotals.Clamp(t.Healed), FightMissing = DamageTotals.Clamp(t.Missing), FightOthers = t.Others,
            FightSeen = t.FromStart ? (byte)1 : (byte)2, FightRoster = t.Party,
            FightHits = t.Hits, FightHitsCut = t.HitsCut == 0 ? null : t.HitsCut, FightEndMs = t.EndMs, FightAgainMs = t.AgainMs,
            FightHeals = t.Heals.Length == 0 ? null : t.Heals, FightHealsCut = t.HealsCut == 0 ? null : t.HealsCut
        };
    }

    /// <summary>The measured time between the kill and its loot, whatever limit the link rule has. Also where the link stayed open.</summary>
    public static Observation Gap(Observation loot, PacketLedger ledger) =>
        loot is { Kind: ObservationKind.Loot, PktTickUs: { } tick } && (loot.PktOwnerSeq ?? loot.PktOrderDeathSeq) is { } seq &&
        (ledger.DeathOf(seq)?.TickUs ?? (loot.FieldLootDeath is { } held && held.Seq == seq ? held.TickUs : Listed(loot, seq))) is { } died && tick >= died
            ? loot with { PktGapMs = Math.Round((tick - died) / 1000d, 3) } : loot;

    // The kill's time on the record itself, for when the journal was cleared before the record left.
    private static long? Listed(Observation loot, long seq) =>
        loot is { PktCandidates: { } kills, PktCandidateTicksUs: { } ticks } && Array.IndexOf(kills, seq) is >= 0 and var place && place < ticks.Length
            ? ticks[place] : null;

    /// <summary>
    /// [job, level, damage] for each other member, sorted. Party damage that none of them dealt (a member who has left
    /// since) is one row [0, 0, damage], so the rows add up to the party's damage. Null when there is neither.
    /// </summary>
    public static int[][]? MemberDamage(ReadOnlySpan<(uint Id, int Job, int Level)> members,
        ReadOnlySpan<(uint Id, long Amount)> shares, long party)
    {
        var rows = new List<int[]>(members.Length + 1);
        var rest = party;
        foreach (var (id, job, level) in members)
        {
            long dealt = 0;
            foreach (var share in shares)
                if (share.Id == id && id is not (0 or 0xE0000000))
                    dealt = share.Amount;
            rest -= dealt;
            rows.Add([job, level, DamageTotals.Clamp(dealt)]);
        }
        if (rest > 0)
            rows.Add([0, 0, DamageTotals.Clamp(rest)]);
        return rows.Count == 0 ? null : ContextRules.SortRows(rows);
    }

    private static bool? OutsiderTouched(Observation record, DamageTotals? totals, byte why)
    {
        var bozjaKill = record.Kind is ObservationKind.SelfDefeat or ObservationKind.DeathPacket && ForayZones.IsBozjaField(record.TerritoryId);
        if (bozjaKill && (why != 0 || totals is null or { UnresolvedTouch: true } or { UnresolvedClaim: true } or { Unknown: > 0 })) return null;
        if (record.DefeatBy == 3 || record.NoticeDefeatBy == 3) return true;
        if (totals is not { } t || why != 0) return null;
        // Other damage includes NPCs. Only resolved players establish an outsider on a Bozja kill.
        if (!bozjaKill) return t.OutsiderTouched;
        if (t.OutsiderPlayerTouched) return true;
        return t.FirstHit && t.MaxHp > 0 && (double)t.Own + t.Party + t.Other >= t.MaxHp ? false : null;
    }

    internal static Observation WithoutAttribution(Observation record) => record with
    {
        DmgOwn = null, DmgParty = null, DmgOther = null, DmgUnknown = null, DmgMaxHp = null,
        DmgCoverage = null, DmgPath = null, DmgPathWhy = null, FirstTouch = null,
        OutsiderTouched = null, OutsiderActions = null, PartyDamage = null
    };

    public static Observation Apply(Observation record, DamageTotals? totals, byte why)
    {
        if (!Eligible(record)) return record;
        if (ForayZones.IsBozjaField(record.TerritoryId) &&
            (record.Kind != ObservationKind.SelfDefeat || record.EnemyTrackId == null ||
             record.EnemyMatch != (byte)EnemyMatch.ActorDeath))
            return WithoutAttribution(record);
        return Stamp(record, totals, why);
    }

    private static Observation Stamp(Observation record, DamageTotals? totals, byte why)
    {
        var outsiderTouched = OutsiderTouched(record, totals, why);
        if (totals is not { } t || why != 0)
            return record with { DmgOwn = null, DmgParty = null, DmgOther = null, DmgUnknown = null, DmgMaxHp = null,
                FirstTouch = null, OutsiderActions = null, OutsiderTouched = outsiderTouched, PartyDamage = null,
                DmgCoverage = null, DmgPath = 0, DmgPathWhy = why == 0 ? (byte)3 : why };
        return record with { PartyDamage = record.Kind == ObservationKind.SelfDefeat ? t.Members : null,
            DmgOwn = DamageTotals.Clamp(t.Own), DmgParty = DamageTotals.Clamp(t.Party),
            DmgOther = DamageTotals.Clamp(t.Other), DmgUnknown = DamageTotals.Clamp(t.Unknown),
            DmgMaxHp = t.MaxHp == 0 ? null : DamageTotals.Clamp(t.MaxHp), DmgCoverage = t.Coverage,
            OutsiderTouched = outsiderTouched,
            FirstTouch = t.FirstTouch, OutsiderActions = t.OutsiderActions,
            DmgPath = t.FirstHit ? (byte)1 : (byte)0, DmgPathWhy = t.FirstHit ? (byte)0 : (byte)3 };
    }
}
