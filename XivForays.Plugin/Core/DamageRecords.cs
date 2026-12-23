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
        // The field ledger has timing candidates only. It cannot select the death for
        // a notice, even when the oldest packet is the only packet left after replay.
        if (!Eligible(record) || ForayZones.IsBozjaField(record.TerritoryId)) return null;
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

    private static bool? OutsiderTouched(Observation record, DamageTotals? totals, byte why)
    {
        var bozjaKill = record.Kind == ObservationKind.SelfDefeat && ForayZones.IsBozjaField(record.TerritoryId);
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
        OutsiderTouched = null, OutsiderActions = null
    };

    public static Observation Apply(Observation record, DamageTotals? totals, byte why)
    {
        if (!Eligible(record)) return record;
        if (ForayZones.IsBozjaField(record.TerritoryId) &&
            (record.Kind != ObservationKind.SelfDefeat || record.EnemyTrackId == null ||
             record.EnemyMatch != (byte)EnemyMatch.ActorDeath))
            return WithoutAttribution(record);
        var outsiderTouched = OutsiderTouched(record, totals, why);
        if (totals is not { } t || why != 0)
            return record with { DmgOwn = null, DmgParty = null, DmgOther = null, DmgUnknown = null, DmgMaxHp = null,
                FirstTouch = null, OutsiderActions = null, OutsiderTouched = outsiderTouched,
                DmgCoverage = null, DmgPath = 0, DmgPathWhy = why == 0 ? (byte)3 : why };
        return record with { DmgOwn = DamageTotals.Clamp(t.Own), DmgParty = DamageTotals.Clamp(t.Party),
            DmgOther = DamageTotals.Clamp(t.Other), DmgUnknown = DamageTotals.Clamp(t.Unknown),
            DmgMaxHp = t.MaxHp == 0 ? null : DamageTotals.Clamp(t.MaxHp), DmgCoverage = t.Coverage,
            OutsiderTouched = outsiderTouched,
            FirstTouch = t.FirstTouch, OutsiderActions = t.OutsiderActions,
            DmgPath = t.FirstHit ? (byte)1 : (byte)0, DmgPathWhy = t.FirstHit ? (byte)0 : (byte)3 };
    }
}
