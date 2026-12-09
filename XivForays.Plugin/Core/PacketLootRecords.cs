using System;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Kind 9 records made from the item pickup rows 1232, 1233, 2071 and 2072 (job 1508P): the kill link and the FATE id come
/// from packets (the award packet 517, the death packets, the FATE end packet 2357), never from text or from time alone.
/// Dependency-free: the plugin module supplies only the enemy lookup.
/// </summary>
internal static class PacketLootRecords
{
    /// <summary>A FATE end packet (2357) this close to the row, before or after it, names the FATE of a reward line.</summary>
    public const long FateSpanUs = 250_000;

    /// <summary>
    /// At the row: the row's own tick is kept (runtime only) and a kill drop row (1232, 1233) is paired with its award packet,
    /// which gives the record its Pkt link fields. FATE reward rows (2071, 2072) have no award packet and are not paired.
    /// </summary>
    public static Observation StampRow(Observation record, uint row, int itemParameter, long tickUs, PacketLedger ledger)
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
            }))
            return PacketStamp.ForNotice(record, null, ledger.PathState, ledger.Why, ledger);
        return result;
    }

    /// <summary>
    /// An item row that arrives after its chat line: the chat route already made the record (no row, no packet link). The
    /// held record takes the row, the row's own tick and, for a kill drop row, the award packet pairing, exactly as a record
    /// made from the row would have.
    /// </summary>
    public static Observation EnrichFromRow(Observation held, uint row, int itemParameter, long tickUs, PacketLedger ledger) =>
        held.NoticeRow != null ? held : StampRow(held with { NoticeRow = row }, row, itemParameter, tickUs, ledger);

    /// <summary>
    /// The one finalize sequence for a loot record that leaves the burst hold (job 1508P): the packet values first, then
    /// the FATE reward tracker re-reads the loot it noted at Emit. <paramref name="inLedgerScope"/> is false when the ledger
    /// no longer holds this record's visit; the packet values are then not applied (never read from another visit).
    /// </summary>
    public static Observation Finalize(Observation record, PacketLedger ledger, Func<Observation, Guid?> ownerTrack,
        FateRewardTracker tracker, bool inLedgerScope = true)
    {
        var final = inLedgerScope ? AtEmit(record, ledger, ownerTrack) : record;
        if (final.Kind == ObservationKind.Loot && final.NoticeRow is { } row && LogNotices.IsPacketLootRow(row))
            tracker.ReviseLoot(final);
        return final;
    }

    /// <summary>
    /// Before the ledger leaves its visit or territory: held loot of that visit is sent now, through the normal path, so it
    /// is finalized against the ledger and enemy lookup it was recorded in. The caller resets the ledger scope after.
    /// </summary>
    public static void DrainBeforeScopeChange(BurstContext burst, PacketLedger ledger, Guid visit, uint territory, long now,
        Action<Observation> send)
    {
        if (ledger.WouldLeaveScope(visit, territory))
            burst.DrainWhere(r => r.Kind == ObservationKind.Loot, now, send);
    }

    /// <summary>
    /// At the point the record leaves the burst hold: a Linked kill drop takes its enemy from the death packet
    /// (<paramref name="ownerTrack"/> resolves the owner death to the enemy track in memory), and a FATE reward row takes the
    /// FATE id when exactly one distinct 2357 FATE id lies within <see cref="FateSpanUs"/> either side of the row. Two or
    /// more ids, or none: no id (never the nearest by time).
    /// </summary>
    public static Observation AtEmit(Observation record, PacketLedger ledger, Func<Observation, Guid?> ownerTrack)
    {
        if (record.Kind != ObservationKind.Loot || record.NoticeRow is not { } row || !LogNotices.IsPacketLootRow(row) ||
            ledger.PathState != PacketPath.On)
            return record;
        var result = record;
        if (LogNotices.IsKillDropRow(row))
        {
            if (record.PacketPath == 1 && record.PktVerdict == (byte)LinkVerdict.Linked && ownerTrack(record) is { } track)
                result = record with { DefeatTrackId = track };
        }
        else if (record.LootRowTickUs is { } tick)
        {
            var ids = ledger.FateEndIdsNear(tick, FateSpanUs);
            if (ids.Length == 1)
                result = record with { FateRewardId = ids[0] };
        }
        if (ReferenceEquals(result, record))
            return record;
        var fallback = record.PacketFallback ?? new PacketFallback();
        return result with { PacketFallback = fallback with { Loot = PacketFallback.Snapshot(record) } };
    }
}
