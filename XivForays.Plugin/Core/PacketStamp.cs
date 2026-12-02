using System;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Pure numeric packet snapshots. Runtime identities are resolved by the framework-thread caller only.</summary>
internal static class PacketStamp
{
    public static Observation ForNotice(Observation record, PacketLedger.NoticePairing? pair, PacketPath path,
        PacketPathWhy why, LedgerEntry? packet = null)
    {
        record = Clear(record);
        if (path != PacketPath.On || pair == null)
            return record with { PacketPath = path == PacketPath.Off ? (byte)0 : (byte)2,
                PacketPathWhy = (byte)(path == PacketPath.Off ? why : PacketPathWhy.Unpaired) };
        var link = pair.Link;
        return record with
        {
            PacketPath = 1, PacketPathWhy = 0, PktSeq = pair.PacketSeq,
            PktVerdict = link == null ? null : (byte)link.Verdict, PktOwnerSeq = link?.OwnerDeathSeq,
            PktCandidates = link is { CandidateDeathSeqs.Length: > 0 } ? (long[])link.CandidateDeathSeqs.Clone() : null,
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
        path == PacketPath.Off ? PacketLightRecords.WithoutPacket(record, why) :
        record with { PktBalance = record.PktSeq.HasValue && balance.HasValue ? (byte)balance.Value : null };

    public static Observation Clear(Observation record) => record with
    {
        PktSeq = null, PktVerdict = null, PktOwnerSeq = null, PktCandidates = null, PktAmbiguous = null,
        PktBalance = null, PktChainNumber = null, PktChainSecondsX100 = null,
        PktExpTotalAfter = null, PktExpToNext = null, PktExpAmount = null, PktExpBonus = null,
        PktKettleYield = null, PktKettleBar = null, PktKettleA5 = null,
        PktKettleBaseYield = null, PktKettleBaseBar = null, PktAmountKind = null, PktAmountWhy = null
    };

    /// <summary>Only the light identity is filled. Existing link/source classifications keep their meaning.</summary>
    public static Observation LightIdentity(Observation record, Observation? owner, Guid[]? candidates = null)
    {
        if (record.PacketPath != 1 || record.PktSeq == null) return record;
        var linked = record.PktVerdict == (byte)LinkVerdict.Linked ? owner : null;
        return record with
        {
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
