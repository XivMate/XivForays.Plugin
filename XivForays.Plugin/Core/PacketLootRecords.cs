using System;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Kind 9 records made from the item pickup rows 1232, 1233, 2071 and 2072 (job 1508P) and the cluster row: the kill link and the FATE id come
/// from packets (the award packet 517, the death packets, the FATE end packet 2357), never from text or from time alone.
/// Dependency-free: the plugin module supplies only the enemy lookup.
/// </summary>
internal static class PacketLootRecords
{
    /// <summary>A FATE end packet (2357) this close to the row, before or after it, names the FATE of a reward line.</summary>
    public const long FateSpanUs = 250_000;

    /// <summary>True for a FATE reward row (not a kill drop) whose forward FATE packet window has not closed at <paramref name="nowUs"/>.</summary>
    public static bool ForwardWindowOpen(Observation record, long nowUs) =>
        record.Kind == ObservationKind.Loot && record.NoticeRow is { } row && LogNotices.IsPacketLootRow(row) &&
        !LogNotices.IsKillDropRow(row) && record.LootRowTickUs is { } tick && nowUs < tick + FateSpanUs;

    /// <summary>
    /// At the row: the row's own tick is kept (runtime only) and a kill drop row (1232, 1233) is paired with its award packet,
    /// which gives the record its Pkt link fields. A Linked pairing resolves the owner death to its enemy track right now,
    /// while the visit is still current (<paramref name="ownerTrack"/>), and keeps it on the record for the emit. FATE reward
    /// rows (2071, 2072) have no award packet and are not paired.
    /// </summary>
    public static Observation StampRow(Observation record, uint row, int itemParameter, long tickUs, PacketLedger ledger,
        Func<Observation, Guid?> ownerTrack)
    {
        record = record with { LootRowTickUs = tickUs };
        if (!LogNotices.IsKillDropRow(row))
            return record;
        var result = record;
        if (!ledger.Guard(() =>
            {
                var pair = ledger.PairLoot(row, itemParameter, tickUs);
                var raw = pair == null ? null : ledger.Entries.FirstOrDefault(e => e.Seq == pair.PacketSeq);
                result = PacketStamp.ForNotice(record, pair, ledger.PathState, ledger.Why, ledger, raw);
                if (result.PacketPath == 1 && result.PktVerdict == (byte)LinkVerdict.Linked && ownerTrack(result) is { } track)
                    result = result with { LootOwnerTrackId = track };
            }))
            return PacketStamp.ForNotice(record, null, ledger.PathState, ledger.Why, ledger);
        return result;
    }

    /// <summary>
    /// An item row that arrives after its chat line: the chat route already made the record (no row, no packet link). The
    /// held record takes the row, the row's own tick and, for a kill drop row, the award packet pairing and the enemy track,
    /// exactly as a record made from the row would have.
    /// </summary>
    public static Observation EnrichFromRow(Observation held, uint row, int itemParameter, long tickUs, PacketLedger ledger,
        Func<Observation, Guid?> ownerTrack) =>
        held.NoticeRow != null ? held : StampRow(held with { NoticeRow = row }, row, itemParameter, tickUs, ledger, ownerTrack);

    /// <summary>
    /// The one finalize step for a loot record that leaves the burst hold (job 1508P): the packet values are set, then the
    /// FATE reward tracker is told of the loot, so it never sees a provisional receipt. Everything it needs was resolved at
    /// the row (the enemy track) or is kept outside the ledger scope (the FATE end packets).
    /// </summary>
    public static Observation Finalize(Observation record, PacketLedger ledger, FateRewardTracker tracker)
    {
        var final = AtEmit(record, ledger);
        if (FateRewardTracker.IsRewardLoot(final))
            tracker.NoteLoot(final);
        return final;
    }

    /// <summary>
    /// At the point the record leaves the burst hold: a Linked kill drop takes the enemy track resolved at its row, and a
    /// FATE reward row takes the FATE id when exactly one distinct 2357 FATE id of its visit lies within
    /// <see cref="FateSpanUs"/> either side of the row. Two or more ids, or none: no id (never the nearest by time).
    /// </summary>
    public static Observation AtEmit(Observation record, PacketLedger ledger)
    {
        // Bozjan Southern Front and Zadnor only: every loot record says what gave it, "not known" until a packet shows it.
        var bozja = record.Kind == ObservationKind.Loot && ForayZones.IsBozjaField(record.TerritoryId);
        if (bozja)
            record = record with { LootSource = (byte)LootSource.NotKnown };
        if (record.Kind != ObservationKind.Loot || record.NoticeRow is not { } row || !LogNotices.IsPacketLootRow(row) ||
            ledger.PathState != PacketPath.On)
            return record;
        // A chat line that came before its row may carry the older link by time: with the row, only packets name an enemy here.
        var result = bozja && record.DefeatTrackId != null
            ? record with { DefeatTrackId = null, DefeatBy = null, DefeatAgeMs = null, ExpLinkMethod = (byte)ExpLinkMethod.Open }
            : record;
        if (LogNotices.IsKillDropRow(row))
        {
            // The end of the player's own critical engagement just before the award packet. With a death in the span as well
            // the source stays not known: neither is chosen.
            var ended = bozja && record.PacketPath == 1 && record.PktTickUs is { } award
                ? ledger.EncounterEndsBefore(record.VisitId, award) : [];
            if (record.PacketPath == 1 && record.PktVerdict == (byte)LinkVerdict.Linked && record.LootOwnerTrackId is { } track &&
                ended.Length == 0)
                result = result with { DefeatTrackId = track };
            if (bozja && record.PacketPath == 1)
            {
                if (record.PktCandidates is { Length: > 0 })
                {
                    if (ended.Length == 0)
                        result = result with { LootSource = (byte)LootSource.Enemy };
                }
                else if (ended.Length == 1)
                    result = result with
                    {
                        LootSource = (byte)LootSource.CriticalEngagement, EncounterId = ended[0].Id, EncounterNumber = ended[0].Key,
                        EncounterGapUs = record.PktTickUs - ended[0].TickUs
                    };
            }
        }
        else if (record.LootRowTickUs is { } tick)
        {
            var ids = ledger.FateEndIdsNear(record.VisitId, tick, FateSpanUs);
            if (ids.Length == 1)
                result = result with { FateRewardId = ids[0], LootSource = bozja ? (byte)LootSource.Skirmish : null };
        }
        if (ReferenceEquals(result, record))
            return record;
        var fallback = record.PacketFallback ?? new PacketFallback();
        return result with { PacketFallback = fallback with { Loot = PacketFallback.Snapshot(record) } };
    }
}
