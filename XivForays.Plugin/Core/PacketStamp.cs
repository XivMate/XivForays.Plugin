using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Pure numeric packet snapshots. Runtime identities are resolved by the framework-thread caller only.</summary>
internal static class PacketStamp
{
    public static Observation ForNotice(Observation record, PacketLedger.NoticePairing? pair, PacketPath path,
        PacketPathWhy why, PacketLedger ledger, LedgerEntry? packet = null)
    {
        record = Clear(record);
        if (path != PacketPath.On || pair == null)
            return record with { PacketPath = path == PacketPath.Off ? (byte)0 : (byte)2,
                PacketPathWhy = (byte)(path == PacketPath.Off ? why : PacketPathWhy.Unpaired) };
        var link = pair.Link;
        var fates = link is { Fates.Length: > 0 } ? link.Fates : null;
        return record with
        {
            PacketPath = 1, PacketPathWhy = 0, PktSeq = pair.PacketSeq, PktTickUs = pair.PacketTickUs,
            PktVerdict = link == null ? null : (byte)link.Verdict, PktOwnerSeq = link?.OwnerDeathSeq,
            PktCandidates = link is { CandidateDeathSeqs.Length: > 0 } ? (long[])link.CandidateDeathSeqs.Clone() : null,
            PktOrderDeathSeq = link?.OrderDeathSeq,
            HitProof = link is { Proof: not HitProof.NotAsked } ? (byte)link.Proof : null,
            PktCandidateTicksUs = link is { CandidateDeathSeqs.Length: > 0 }
                ? link.CandidateDeathSeqs.Select(seq => ledger.DeathOf(seq)!.TickUs).ToArray() : null,
            PktFateSeqs = fates?.Select(f => f.Seq).ToArray(),
            PktFateTicksUs = fates?.Select(f => f.TickUs).ToArray(),
            PktFateCategories = fates?.Select(f => f.Category).ToArray(),
            PktFateIds = fates?.Select(f => f.Id).ToArray(),
            PktFateStates = fates?.Select(f => f.State).ToArray(),
            PktAmbiguous = pair.PairingAmbiguous,
            PktChainNumber = packet?.Category == 12 ? packet.A1 : null,
            PktChainSecondsX100 = packet?.Category == 12 ? packet.A2 : null,
            PktExpTotalAfter = packet is { Category: 109, A2: 0x80000010 } ? packet.A3 : null,
            PktExpToNext = packet is { Category: 109, A2: 0x80000010 } ? packet.A4 : null,
            PktExpAmount = packet is { Category: 109, A2: 0x80000010 } ? packet.A5 : null,
            PktExpBonus = packet is { Category: 109, A2: 0x80000010 } ? packet.A6 : null
        };
    }

    public static Observation AtEmit(Observation record, PacketPath path, PacketPathWhy why, Balance? balance) =>
        path != PacketPath.On ? AtEnqueue(record, path, why) :
        record with { PktBalance = balance.HasValue ? (byte)balance.Value : null };

    /// <summary>Called under the ledger guard at the final enqueue boundary so a gap cannot split the decision.</summary>
    public static Observation AtEnqueue(Observation record, PacketPath path, PacketPathWhy why)
    {
        record = Enqueued(record, path, why);
        // Only what an engagement paid can say it, and never the EXP line itself: at the cap there is none.
        return record.ExpAtCap == null || record.LootSource == (byte)LootSource.CriticalEngagement &&
            !(record.NoticeRow is { } row && LogNotices.IsLevelExpRow(row)) ? record : record with { ExpAtCap = null };
    }

    private static Observation Enqueued(Observation record, PacketPath path, PacketPathWhy why)
    {
        // The packet itself is direct evidence even when the notice linker has a gap.
        if (record.Kind is ObservationKind.DeathPacket or ObservationKind.GameFact or ObservationKind.Appraisal)
            return record;
        record = GameFacts.Masked(record);
        if (path != PacketPath.On && record.Kind == ObservationKind.Notice && (record.PktSeq ?? record.LootRowTickUs) != null)
            record = record with { LootSource = null, EncounterId = null };
        record = path == PacketPath.On
            ? record with { PacketFallback = null, ChainFromPacket = false, ChainBeforePacket = null, LootTierBeforePacket = null }
            : Clear(PacketFallback.Restore(record)) with { PacketPath = (byte)path, PacketPathWhy = (byte)why,
                HitProof = record.HitProof };
        if (!ForayZones.IsBozjaField(record.TerritoryId)) return record;
        if (record.Kind == ObservationKind.Loot)
        {
            var loot = BozjaPickups.AtEnqueue(record);
            return loot is { PktGapMs: not null, PktOwnerSeq: null, PktOrderDeathSeq: null } ? loot with { PktGapMs = null } : loot;
        }
        if (path != PacketPath.On && record.Kind == ObservationKind.SelfDefeat &&
            record.EnemyMatch == (byte)EnemyMatch.ActorDeath)
            record = BozjaDefeats.Open(record, record.EnemyCandidates) with
            {
                GameId = null, EnemyTrackId = null, DeathPacketDefeatBy = null
            };
        return DamageRecords.AtEnqueue(record);
    }

    public static Balance? BalanceFor(Observation record, PacketLedger ledger, IReadOnlyDictionary<long, long> defeatPackets)
    {
        if (record.Kind == ObservationKind.Loot && record.PktSeq is { } lootSeq)
            return ledger.BalanceOf(lootSeq);
        if (record.Kind != ObservationKind.Loot)
            return record.PktSeq is { } seq ? ledger.BalanceOf(seq) : null;
        var ordinals = record.ExpLinkCandidateOrdinals is { Length: > 0 } candidates ? candidates :
            record.DefeatTrackId.HasValue && record.ExpLinkProposedOrdinal is { } proposed ? [proposed] : Array.Empty<long>();
        var deaths = ordinals.Where(defeatPackets.ContainsKey).Select(o => defeatPackets[o]).Distinct().ToArray();
        var balance = ledger.BalanceOfCandidates(deaths);
        return deaths.Length == ordinals.Distinct().Count() || balance == Balance.Imbalanced ? balance : null;
    }

    public static Observation Clear(Observation record) => record with
    {
        KillerInParty = null, KillerFromNotice = null, DropAnswer = null, DropMixed = null, LinkKind = null, LinkRule = null, LinkTable = null, FieldLootDeath = null,
        BundleStartSeq = null, FrontSeq = null, FrontCategory = null, FrontAgeUs = null, // They stand on the packet number.
        HitProof = null, PktGapMs = null, PktSeq = null, PktTickUs = null, PktVerdict = null, PktOwnerSeq = null, PktOrderDeathSeq = null, PktCandidates = null,
        PktCandidateTicksUs = null, PktFateSeqs = null, PktAmbiguous = null,
        PktFateTicksUs = null, PktFateCategories = null, PktFateIds = null, PktFateStates = null,
        PktBalance = null, PktChainNumber = null, PktChainSecondsX100 = null,
        PktExpTotalAfter = null, PktExpToNext = null, PktExpAmount = null, PktExpBonus = null, PktExpBeforeWhy = null,
        PktKettleYield = null, PktKettleBar = null, PktKettleA5 = null,
        PktKettleBaseYield = null, PktKettleBaseBar = null, PktAmountKind = null, PktAmountWhy = null
    };

    /// <summary>Only the light identity is filled. Existing link/source classifications keep their meaning.</summary>
    public static Observation LightIdentity(Observation record, Observation? owner, Guid[]? candidates = null)
    {
        if (record.PacketPath != 1 || record.PktSeq == null) return record;
        var linked = record.PktVerdict == (byte)LinkVerdict.Linked ? owner : null;
        var fallback = record.PacketFallback ?? new PacketFallback();
        return record with
        {
            PacketFallback = fallback with { Identity = fallback.Identity ?? PacketFallback.Snapshot(record) },
            GameId = linked?.GameId, DefeatTrackId = linked?.EnemyTrackId,
            Form = linked?.Form, IsMutated = linked?.IsMutated, IsAdapted = linked?.IsAdapted,
            EnemyCombatLevel = linked?.EnemyCombatLevel, EnemyElementalLevel = linked?.EnemyElementalLevel,
            EnemyKnowledgeLevel = linked?.EnemyKnowledgeLevel,
            LightCandidateTracks = record.Kind == ObservationKind.KettleLight &&
                record.PktVerdict is (byte)LinkVerdict.GroupedSeveralDeaths or (byte)LinkVerdict.GroupedDeathAndFate
                ? candidates : record.LightCandidateTracks
        };
    }
}
