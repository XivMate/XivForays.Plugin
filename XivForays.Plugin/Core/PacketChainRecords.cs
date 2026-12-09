using System.Collections.Generic;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Uses same-death packet ownership, including the display rule for unlinked chains.</summary>
internal static class PacketChainRecords
{
    /// <summary>A display copy only. The observation supplied to enqueue keeps its original fields.</summary>
    public static Observation ForDisplay(Observation record, PacketLedger ledger)
    {
        if (record.Kind == ObservationKind.LightGain && record.GainSource == GainSources.Fate)
            return record with { ChainNumber = null };
        if (record.Kind == ObservationKind.LightGain && ledger.PathState == PacketPath.On && record.PacketPath == 1 &&
            record.PktVerdict == (byte)LinkVerdict.Linked && record.PktSeq is { } seq &&
            ledger.LinkOf(seq) is { Verdict: LinkVerdict.Linked, OwnerDeathSeq: { } death } && death == record.PktOwnerSeq &&
            ledger.ChainForDisplay(death) is { } chain)
            return record with { ChainNumber = chain.Number };
        return record;
    }

    public static Observation Restore(Observation record)
    {
        if (!record.ChainFromPacket) return record;
        var restored = record.Kind == ObservationKind.Loot
            ? record with { LootKillChainNumber = record.ChainBeforePacket,
                LootChainTierCrossed = record.LootTierBeforePacket,
                PacketPath = null, PacketPathWhy = null }
            : record with { ChainNumber = record.ChainBeforePacket };
        return restored with { ChainFromPacket = false, ChainBeforePacket = null, LootTierBeforePacket = null,
            PktChainNumber = null, PktChainSecondsX100 = null };
    }

    public static Observation Apply(Observation record, PacketLedger ledger, IReadOnlyDictionary<long, long> defeatPackets)
    {
        record = Restore(record);
        if (ledger.PathState != PacketPath.On) return record;
        // A FATE source has no kill: it never takes a chain number (same rule as the display copy).
        if (record.Kind == ObservationKind.LightGain && record.GainSource == GainSources.Fate) return record;
        long? deathSeq = null;
        switch (record.Kind)
        {
            case ObservationKind.SelfDefeat when KettleRows.InKettleZone(record.TerritoryId) && record.PacketPath == 1:
                deathSeq = record.PktSeq;
                break;
            case ObservationKind.ElementalExp or ObservationKind.KettleLight or ObservationKind.LightGain
                when record.PacketPath == 1 && record.PktVerdict == (byte)LinkVerdict.Linked && record.PktSeq is { } rewardSeq:
                var reward = ledger.LinkOf(rewardSeq);
                if (reward?.Verdict == LinkVerdict.Linked && reward.OwnerDeathSeq == record.PktOwnerSeq)
                    deathSeq = reward.OwnerDeathSeq;
                break;
            case ObservationKind.Loot when record.PacketPath == 1 && record.PktVerdict == (byte)LinkVerdict.Linked &&
                                          record.PktOwnerSeq is { } packetOwner:
                deathSeq = packetOwner;
                break;
            case ObservationKind.Loot:
                var ordinal = record.ExpLinkCandidateOrdinals is { Length: 1 } candidates ? candidates[0] :
                    record.DefeatTrackId.HasValue && record.ExpLinkMethod != (byte)ExpLinkMethod.Open
                        ? record.ExpLinkProposedOrdinal : null;
                if (ordinal is { } key && defeatPackets.TryGetValue(key, out var seq)) deathSeq = seq;
                break;
        }
        if (deathSeq is not { } death || ledger.DeathOf(death) == null) return record;
        var chain = ledger.RewardsOf(death).Chain;
        if (chain != null)
        {
            var link = ledger.LinkOf(chain.PacketSeq);
            if (link?.Verdict != LinkVerdict.Linked || link.OwnerDeathSeq != death) return record;
        }
        else
        {
            // Chain zero has no notice or link. The display rule requires a unique, non-FATE owner.
            chain = ledger.ChainForDisplay(death);
            // Only an unlinked chain 0 packet: a numbered or grouped packet that has a link belongs to the link's verdict.
            if (chain == null || chain.Number != 0 || ledger.LinkOf(chain.PacketSeq) != null) return record;
        }
        var result = record with { ChainFromPacket = true,
            ChainBeforePacket = record.Kind == ObservationKind.Loot ? record.LootKillChainNumber : record.ChainNumber,
            LootTierBeforePacket = record.Kind == ObservationKind.Loot ? record.LootChainTierCrossed : null,
            PktChainNumber = chain.Number, PktChainSecondsX100 = chain.SecondsX100 };
        return record.Kind == ObservationKind.Loot
            ? result with { LootKillChainNumber = chain.Number,
                LootChainTierCrossed = LootChainTiers.Crossed(chain.Number, record.ChainNumber), PacketPath = 1, PacketPathWhy = 0 }
            : result with { ChainNumber = chain.Number };
    }
}
