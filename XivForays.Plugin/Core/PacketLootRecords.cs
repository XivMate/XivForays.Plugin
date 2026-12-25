using System;
using System.Collections.Generic;
using System.Numerics;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Kind 9 records made from the item pickup rows 1232, 1233, 2071 and 2072 (job 1508P): the kill link and the FATE id come
/// from packets (the award packet 517, the death packets, the FATE end packet 2357), never from text or from time alone.
/// Dependency-free: the plugin module supplies only the enemy lookup.
/// </summary>
/// <summary>Why an Occult Crescent pickup names a coffer, or does not.</summary>
internal enum CofferProof : byte
{
    /// <summary>A pot or carrot coffer: the game says that the player used it.</summary>
    Used = 1,
    /// <summary>A field coffer, which no message names: the only one in reach, and nothing else can have paid.</summary>
    OnlyOne = 2,
    /// <summary>Open: somebody else used the coffer, or a player from outside the party stands at it.</summary>
    Stranger = 3,
    /// <summary>Open: nothing shows the player at a coffer.</summary>
    NotSeen = 4,
    /// <summary>Open: another opening or payout in the same moment.</summary>
    Mixed = 5,
    /// <summary>Open: the line fits several awards, or its amount is another.</summary>
    Unpaired = 6,
    /// <summary>Open: a kill, a FATE or an engagement can have paid it.</summary>
    OtherPayer = 7,
    /// <summary>Open: several coffers are in reach.</summary>
    Several = 8
}

/// <summary>
/// The field coffers around the player at a pickup line. The player's target is not part of it: the game can have dropped it, or
/// never have had it, when the line comes.
/// </summary>
internal readonly record struct CoffersInReach(ulong[]? Ids, bool StrangerBeside)
{
    /// <summary>The player must stand this close to the coffer (yalms).</summary>
    public const float Reach = 10f;

    /// <summary>A player from outside the party this close to the coffer can be the one who opens it (yalms).</summary>
    public const float Beside = 5f;

    public static CoffersInReach At(Vector3 player, IEnumerable<(ulong Id, Vector3 Position)> coffers, IEnumerable<Vector3> strangers)
    {
        var near = coffers.Where(c => c.Id != 0 && Vector3.Distance(c.Position, player) <= Reach)
            .OrderBy(c => Vector3.Distance(c.Position, player)).Take(8).ToArray();
        return new CoffersInReach(near.Select(c => c.Id).ToArray(),
            near.Length > 0 && strangers.Any(s => near.Any(c => Vector3.Distance(c.Position, s) <= Beside)));
    }

    public bool Any => Ids is { Length: > 0 };

    public CofferProof Proof => !Any ? CofferProof.NotSeen : Ids!.Length > 1 ? CofferProof.Several :
        StrangerBeside ? CofferProof.Stranger : CofferProof.OnlyOne;
}

/// <summary>
/// The items of a pot or carrot coffer whose opening no use message has named yet: the message can come just after the opening
/// (recorded: 77.5 ms). They wait until it is there or <see cref="PacketLedger.UseUs"/> have passed, and are answered at once
/// when the visit ends or the plugin closes. Sharing off drops them with everything else that is held.
/// </summary>
internal sealed class CofferWait
{
    private const int Capacity = 64;

    private sealed record Held(Observation Row, Observation AtRow, uint BaseId, long UntilUs, Action<Observation> Answer);

    private readonly List<Held> held = [];

    public int Count => held.Count;

    /// <param name="row">The pickup before <see cref="PacketLootRecords.StampPotCoffer"/>.</param>
    /// <param name="atRow">What that gave at the row. It stays the answer if the packets are gone later.</param>
    /// <returns>True when it waits: <paramref name="answer"/> is then called later, once.</returns>
    public bool Hold(Observation row, Observation atRow, PacketLedger ledger, Func<uint, uint?> baseOf, long nowUs,
        Action<Observation> answer)
    {
        if (atRow.CofferProof != (byte)CofferProof.NotSeen || held.Count >= Capacity || row.PktSeq is not { } seq ||
            ledger.CofferBlockOf(seq) is not { Own: null } block || nowUs > block.TickUs + PacketLedger.UseUs ||
            baseOf(block.Entity) is not { } id || FieldworkRows.EventCofferGrade(id) == null)
            return false;
        held.Add(new Held(row, atRow, id, block.TickUs + PacketLedger.UseUs, answer));
        return true;
    }

    /// <summary>Answers what has its use message, has waited long enough or belongs to another visit.</summary>
    public void Tick(long nowUs, Guid visit, PacketLedger ledger) => Release(ledger, h =>
        h.Row.VisitId != visit || nowUs > h.UntilUs || ledger.CofferBlockOf(h.Row.PktSeq!.Value) is not { Own: null });

    /// <summary>The plugin closes: answered with what is known, not lost.</summary>
    public void Flush(PacketLedger ledger) => Release(ledger, _ => true);

    public void Clear() => held.Clear();

    private void Release(PacketLedger ledger, Predicate<Held> due)
    {
        for (var i = 0; i < held.Count; i++)
        {
            var h = held[i];
            if (!due(h))
                continue;
            held.RemoveAt(i--);
            // The base id was read at the row: the coffer can be gone from view by now.
            var now = PacketLootRecords.StampPotCoffer(h.Row, ledger, _ => h.BaseId);
            h.Answer(now.CofferProof == null ? h.AtRow : now);
        }
    }
}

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
    /// Occult Crescent: the row takes the capture sequence, tick and nearby deaths and FATEs of its award packet, as recorded
    /// evidence. The drop linker still decides the source, so no enemy track is resolved here. Rows without an award packet
    /// (FATE reward lines, items taken from a coffer) have no game order to record.
    /// </summary>
    public static Observation StampOccultRow(Observation record, uint row, int item, long tickUs, PacketLedger ledger)
    {
        // A FATE reward line keeps its own tick: the FATE end packets name its FATE when it leaves the hold (AtEmit).
        if (LogNotices.IsFateRewardRow(row))
            return record with { LootRowTickUs = tickUs };
        if (!LogNotices.IsKillDropRow(row) && !LogNotices.IsOccultPayRow(row))
            return record;
        var result = record;
        return ledger.Guard(() =>
        {
            var pair = ledger.PairLoot(row, item, tickUs);
            result = PacketStamp.ForNotice(record, pair, ledger.PathState, ledger.Why, ledger);
            if (result.PktSeq is { } seq)
                result = result with { EventMarked = ledger.IsEventAward(seq) };
        }) ? result : PacketStamp.ForNotice(record, null, ledger.PathState, ledger.Why, ledger);
    }

    private static Observation Refuse(Observation record, CofferProof why, ulong[]? candidates) => record with
    {
        CofferUnclear = true, CofferProof = (byte)why, CofferCandidates = candidates is { Length: > 0 } ? candidates : null
    };

    /// <summary>
    /// Occult Crescent: a pickup without an award packet came from a coffer. Recorded: no ordinary coffer's item had an award
    /// packet (a pot coffer's has one, see below), every kill's and event's had. It names the only field coffer in reach; the
    /// ends of FATEs and engagements near it are checked after the hold. The packet path must be on, or a missing packet proves
    /// nothing. A single award packet can still be missed without a gap being noticed, so a pickup shortly after an own or
    /// party kill stays open. Gil is never named: no recording shows what gives it here.
    /// </summary>
    public static Observation StampOccultCoffer(Observation record, CoffersInReach coffers, bool recentKill)
    {
        if (!ForayZones.IsOccultCrescent(record.TerritoryId) || record.NoticeRow is not { } row ||
            !LogNotices.IsKillDropRow(row) && !LogNotices.IsOccultPayRow(row) || !OccultRewards.IsUnawarded(record))
            return record;
        var proof = recentKill && coffers.Any ? CofferProof.OtherPayer : coffers.Proof;
        return proof == CofferProof.OnlyOne ? record with { FieldCoffer = coffers.Ids![0] } : Refuse(record, proof, coffers.Ids);
    }

    /// <summary>
    /// Occult Crescent pot and carrot coffers: their items, silver and gold do have award packets, and the coffer's own opening
    /// packet follows them. The pickup is tied to the coffer only when that packet names it, the game says that the player used
    /// it, and the award names no kill and no paying FATE. Any doubt leaves the source open, so that no kill, FATE or engagement
    /// takes it either.
    /// </summary>
    /// <param name="baseOf">The base id of a loaded object by its entity id, null when it can't be read.</param>
    public static Observation StampPotCoffer(Observation record, PacketLedger ledger, Func<uint, uint?> baseOf)
    {
        if (!ForayZones.IsOccultCrescent(record.TerritoryId) || record.PacketPath != (byte)PacketPath.On || record.PktSeq is not { } seq ||
            ledger.CofferBlockOf(seq) is not { } block)
            return record;
        // Another payout of the same item can already be waiting for its row. The amount tells the two apart, items have none.
        var paired = record.Quantity == block.Amount &&
                     (record.PktAmbiguous != true || record.NoticeRow is { } row && LogNotices.IsOccultPayRow(row));
        var proof = block.Own == false ? CofferProof.Stranger :
            block.Own == null || baseOf(block.Entity) is not { } id || FieldworkRows.EventCofferGrade(id) == null ? CofferProof.NotSeen :
            !block.Only ? CofferProof.Mixed : !paired ? CofferProof.Unpaired :
            !OccultRewards.IsLoneAward(record) ? CofferProof.OtherPayer : CofferProof.Used;
        return proof == CofferProof.Used
            ? record with { LootSource = (byte)LootSource.Coffer, ObjectId = block.Entity, CofferProof = (byte)proof }
            : Refuse(record, proof, [block.Entity]);
    }

    /// <summary>
    /// Occult Crescent field coffers whose reward comes with an award packet (recorded: obols in the North Horn). No packet
    /// names the coffer. It must be the only one in reach, and the packets must show nothing else that pays: no death,
    /// no paying FATE, no sign of an event payout, no other coffer's opening. The ends near it are checked after the hold.
    /// A doubt leaves the source open for everybody.
    /// </summary>
    public static Observation StampFieldCoffer(Observation record, CoffersInReach coffers, PacketLedger ledger)
    {
        if (!ForayZones.IsOccultCrescent(record.TerritoryId) || record.PacketPath != (byte)PacketPath.On || record.PktSeq is not { } seq ||
            record.LootSource == (byte)LootSource.Coffer || record.CofferUnclear || record.NoticeRow is not { } row ||
            ledger.FieldAwardOf(seq) is not { } award)
            return record;
        if (!coffers.Any || award.Payer == FieldAward.Event || row is 2164 or 2165 ||
            award.Payer == FieldAward.Kill && record.Quantity == award.Amount)
            return record;
        var paired = record.Quantity == award.Amount && (record.PktAmbiguous != true || LogNotices.IsOccultPayRow(row));
        var proof = award.Payer != FieldAward.Coffer || !OccultRewards.IsLoneAward(record) ? CofferProof.OtherPayer :
            !paired ? CofferProof.Unpaired : coffers.Proof;
        return proof == CofferProof.OnlyOne ? record with { FieldCoffer = coffers.Ids![0] } : Refuse(record, proof, coffers.Ids);
    }

    /// <summary>
    /// Eureka, Bozja and Zadnor: gil that the Challenge Log paid names its entry. It is never a kill's and never a coffer's, so the
    /// caller sends it on at once. A raw line and its award packet are needed; without them the source stays open.
    /// </summary>
    public static Observation StampChallenge(Observation record, long tickUs, PacketLedger ledger) =>
        record.NoticeRow == LogNotices.GilRow && record.Quantity is > 0 and var gil && !ForayZones.IsOccultCrescent(record.TerritoryId) &&
        ledger.ChallengeOf(gil, tickUs) is { } entry
            ? record with { LootSource = (byte)LootSource.ChallengeLog, ChallengeLogEntry = entry } : record;

    /// <summary>
    /// Eureka: the pickup has its own award packet and no enemy died and no FATE packet came in the ledger's span before it, or
    /// only one that neither the player nor the party hit, so it came from no kill. A defeat notice nearby then says nothing about it. A missing or shared packet proves nothing.
    /// </summary>
    public static bool ProvenWithoutKill(Observation loot) =>
        ForayZones.IsEureka(loot.TerritoryId) && loot.NoticeRow is { } row && LogNotices.IsKillDropRow(row) &&
        loot.PacketPath == (byte)PacketPath.On && loot.PktSeq != null && loot.PktAmbiguous == false &&
        loot.PktVerdict == (byte)LinkVerdict.Open &&
        (loot.PktCandidates == null || loot.PktCandidates.Length == 1 && loot.HitProof == (byte)HitProof.NotOurs);

    /// <summary>A phantom job EXP notice with its message, when it was paid with an event's silver or tomestones.</summary>
    public static Observation StampJobExp(Observation notice, long tickUs, PacketLedger ledger) =>
        notice.NoticeRow == LogNotices.JobExpRow && ForayZones.IsOccultCrescent(notice.TerritoryId) &&
        notice.NoticeParams is { } p && ledger.EventJobExp(p, tickUs) is { } exp
            ? notice with { PacketPath = (byte)PacketPath.On, PktSeq = exp.Seq, PktTickUs = exp.TickUs } : notice;

    /// <summary>EXP for the job's level keeps its engagement only when the packets around its line are those of an event payout.</summary>
    public static Observation LevelExp(Observation notice, PacketLedger ledger) =>
        notice is { Kind: ObservationKind.Notice, NoticeRow: { } row, EncounterId: not null, LootRowTickUs: { } tick } &&
        LogNotices.IsLevelExpRow(row) && !ledger.IsEventLevelExp(tick)
            ? notice with { LootSource = null, EncounterId = null } : notice;

    /// <summary>A line for a reward that did not fit takes the number of its award message, so it links like a pickup.</summary>
    public static Observation StampNotReceived(Observation notice, long tickUs, PacketLedger ledger) =>
        notice.NoticeRow is { } row && notice.NoticeParams is { } p && ledger.NotReceivedAward(row, p, tickUs) is { } award
            ? notice with { PacketPath = (byte)PacketPath.On, PktSeq = award.Seq, PktTickUs = award.TickUs } : notice;

    /// <summary>
    /// A raw line that says a payout a second time takes the number of the award packet that the pickup record holds too, so the
    /// two are never added up. Without such a packet it stays the only trace of that payout.
    /// </summary>
    public static Observation StampRepeatedPay(Observation notice, long tickUs, PacketLedger ledger) =>
        notice.NoticeRow == LogNotices.RepeatedPayRow && ForayZones.IsOccultCrescent(notice.TerritoryId) &&
        notice.NoticeParams is { } p && ledger.RepeatedPay(p, tickUs) is { } award
            ? notice with { PacketPath = (byte)PacketPath.On, PktSeq = award.Seq, PktTickUs = award.TickUs } : notice;

    /// <summary>
    /// Whether kind 29 may list this pickup as a coffer's contents. In the Occult Crescent an item with an award packet can
    /// come from a kill, a FATE or an engagement, so it and a payout row only count when a coffer is proven.
    /// </summary>
    public static bool CanBeCofferContents(Observation loot, bool payout) =>
        !ForayZones.IsOccultCrescent(loot.TerritoryId) || loot.LootSource == (byte)LootSource.Coffer || !payout && loot.PktSeq == null;

    /// <summary>
    /// An item row that arrives after its chat line: the chat route already made the record (no row, no packet link). The
    /// held record takes the row, the row's own tick and, for a kill drop row, the award packet pairing and the enemy track,
    /// exactly as a record made from the row would have.
    /// </summary>
    public static Observation EnrichFromRow(Observation held, uint row, int itemParameter, uint quantity, long tickUs, PacketLedger ledger,
        Func<Observation, Guid?> ownerTrack) =>
        held.NoticeRow != null ? held : StampRow(held with
        {
            NoticeRow = row, GameId = checked((uint)itemParameter), Quantity = quantity
        }, row, itemParameter, tickUs, ledger, ownerTrack);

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
        if (record.Kind != ObservationKind.Loot || record.NoticeRow is not { } row || !LogNotices.IsPacketLootRow(row) ||
            ledger.PathState != PacketPath.On)
            return record;
        var result = record;
        if (LogNotices.IsKillDropRow(row))
        {
            if (record.PacketPath == 1 && record.PktVerdict == (byte)LinkVerdict.Linked && record.LootOwnerTrackId is { } track)
                result = record with { DefeatTrackId = track };
        }
        else if (record.LootRowTickUs is { } tick)
            result = NameFate(record, tick, ledger);
        if (ReferenceEquals(result, record))
            return record;
        var fallback = record.PacketFallback ?? new PacketFallback();
        return result with { PacketFallback = fallback with { Loot = PacketFallback.Snapshot(record) } };
    }

    /// <summary>
    /// A FATE reward line can trail its end packet by more than <see cref="FateSpanUs"/> when the game stalls (recorded: 285 to
    /// 519 ms, 10 of 776 lines). Up to this span it is named only when that packet is the only one and names the FATE that the
    /// game's own table showed finishing.
    /// </summary>
    public const long LateFateSpanUs = 750_000;

    private static Observation NameFate(Observation record, long tick, PacketLedger ledger)
    {
        var ids = ledger.FateEndIdsNear(record.VisitId, tick, FateSpanUs);
        if (ids.Length == 0 && record.FateRewardCandidateId is { } finishing &&
            ledger.FateEndIdsNear(record.VisitId, tick, LateFateSpanUs) is [var late] && late == finishing)
            ids = [late];
        if (!ForayZones.IsOccultCrescent(record.TerritoryId))
            return ids.Length == 1 ? record with { FateRewardId = ids[0] } : record;
        if (ids.Length == 0)
            return record;
        // Several that ended with the line stay on the record as its candidates.
        if (ids.Length > 1)
            record = record with { PktFateIds = ids };
        // Only a FATE sends these lines, so a kill beside one says nothing. Two FATEs, or a table that names another: open.
        return ids.Length == 1 && (record.FateRewardId ?? ids[0]) == ids[0] && (record.FateRewardCandidateId ?? ids[0]) == ids[0]
            ? record with { LootSource = (byte)LootSource.Skirmish, FateRewardId = ids[0], FateRewardCandidateId = null }
            : record.FateRewardId == null ? record : record with { LootSource = (byte)LootSource.NotKnown, FateRewardId = null };
    }
}
