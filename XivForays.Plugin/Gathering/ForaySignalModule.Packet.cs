using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

internal sealed partial class ForaySignalModule
{
    private bool disposing;
#if XIVFORAYS_DEV
    private string lastPacketComparison = "";
#endif
    private long? lastLedgerWarningUs;
    private long previousLate, previousOverflow;
    private readonly Dictionary<long, long> defeatPacketSeqs = [];
    private readonly SyncWindow syncWindow = new();

    private void RememberDefeatPacket(Observation record) => ledger.Guard(() =>
    {
        if (record.NoticeOrdinal is not { } ordinal || record.PktSeq is not { } seq || ledger.DeathOf(seq) == null) return;
        defeatPacketSeqs[ordinal] = seq;
        if (record.DefeatBy == 3 || record.NoticeDefeatBy == 3) damage.MarkOutsider(seq);
        if (defeatPacketSeqs.Count > DropLinker.MaxPending * 2)
            defeatPacketSeqs.Remove(defeatPacketSeqs.Keys.First());
    });

    private Observation StampPacketChain(Observation record)
    {
        var result = PacketChainRecords.Restore(record);
        if (record.VisitId != forayService.VisitId) return result;
        if (!ledger.Guard(() =>
        {
            result = PacketChainRecords.Apply(record, ledger, defeatPacketSeqs);
        })) return PacketLightRecords.WithoutPacket(PacketChainRecords.Restore(record), ledger.Why);
        return result;
    }

    private Observation StampNotice(Observation record, Func<PacketLedger.NoticePairing?>? pair)
    {
        var result = record;
        if (!ledger.Guard(() =>
        {
            var paired = pair?.Invoke();
            var raw = paired == null ? null : ledger.Entries.FirstOrDefault(e => e.Seq == paired.PacketSeq);
            result = PacketStamp.ForNotice(record, paired, ledger.PathState, ledger.Why, ledger, raw);
        })) return PacketStamp.ForNotice(record, null, ledger.PathState, ledger.Why, ledger);
        return result;
    }

    private Observation StampLightNotice(Observation record, LightPairing? packet)
    {
        var result = record;
        if (!ledger.Guard(() => result = PacketLightRecords.Stamp(record, packet, ledger.PathState, ledger.Why, ledger)))
            return PacketLightRecords.WithoutPacket(record, ledger.Why);
        return result;
    }

    private Observation? PacketOwner(Observation record)
    {
        if (record.VisitId != forayService.VisitId || record.PktOwnerSeq is not { } seq ||
            ledger.DeathOf(seq) is not { } death) return null;
        return enemies.DescribeEntity(death.Entity);
    }

    /// <summary>The enemy track of a loot row's owner death, resolved at the row while its visit is current (job 1508P).</summary>
    private Guid? LootOwnerTrack(Observation record) =>
        record.PktOwnerSeq is { } seq && ledger.DeathOf(seq) is { } death ? enemies.DescribeEntity(death.Entity)?.EnemyTrackId : null;

    private Observation StampLightIdentity(Observation record)
    {
        var result = record;
        if (!ledger.Guard(() =>
        {
            if (ledger.PathState != PacketPath.On || record.PacketPath != 1) return;
            var owner = PacketOwner(record);
#if XIVFORAYS_DEV
            ComparePacketOwner(record, owner);
#endif
            var candidates = record.VisitId != forayService.VisitId ? [] : (record.PktCandidates ?? [])
                .Select(seq => ledger.DeathOf(seq))
                .Select(death => death == null ? null : enemies.DescribeEntity(death.Entity)?.EnemyTrackId)
                .Where(track => track.HasValue).Select(track => track!.Value).Distinct().ToArray();
            result = PacketStamp.LightIdentity(record, owner, candidates.Length == 0 ? null : candidates);
        })) return PacketLightRecords.WithoutPacket(record, ledger.Why);
        return result;
    }

    private Observation PacketBeforeEmit(Observation record)
    {
        var result = record;
        if (!ledger.Guard(() =>
        {
            result = PacketStamp.AtEmit(StampPacketChain(record), ledger.PathState, ledger.Why,
                PacketStamp.BalanceFor(record, ledger, defeatPacketSeqs));
            if (record.VisitId == forayService.VisitId)
                result = PacketExpRecords.Apply(result, ledger);
            else if (result.Kind == ObservationKind.ElementalExp && result.NoticeRow == 9051)
                result = result with { PktExpBeforeWhy = 3 };
            if (record.VisitId == forayService.VisitId && result is
                { Kind: ObservationKind.ElementalExp, PacketPath: 1, PktVerdict: (byte)LinkVerdict.Linked })
                result = result with { PacketOwnerTrackId = PacketOwner(result)?.EnemyTrackId };
            var damageDeath = record.VisitId == forayService.VisitId
                ? DamageRecords.DeathSequence(result, ledger, defeatPacketSeqs) : null;
            result = DamageRecords.Apply(result, damageDeath is { } death ? damage.AtDeath(death) : null,
                record.VisitId == forayService.VisitId ? damage.Why : (byte)3);
            // Count once per emitted correction, not on each unresolved defeat retry.
            var number = result.Kind == ObservationKind.Loot ? result.LootKillChainNumber : result.ChainNumber;
            if (result.ChainFromPacket && result.ChainBeforePacket is { } old && number is { } packet && old != packet)
            {
                ledger.NoteChainDifference();
#if XIVFORAYS_DEV
                lightLog.Add(FormattableString.Invariant($"chain old={old} pkt={packet}"));
#endif
            }
#if XIVFORAYS_DEV
            if (result.PacketPath == 1 && result.Kind is ObservationKind.Chain or ObservationKind.ElementalExp)
                ComparePacketOwner(result, PacketOwner(result));
#endif
        })) return PacketLightRecords.WithoutPacket(PacketChainRecords.Restore(record), ledger.Why);
        return result;
    }

#if XIVFORAYS_DEV
    private void ComparePacketOwner(Observation record, Observation? owner)
    {
        if (record.PktVerdict != (byte)LinkVerdict.Linked || record.DefeatTrackId == owner?.EnemyTrackId) return;
        var line = FormattableString.Invariant($"packet comparison kind={(byte)record.Kind} seq={record.PktSeq} owner={record.PktOwnerSeq} old={record.DefeatTrackId?.ToString() ?? "none"} pkt={record.PktVerdict}");
        lightLog.Add(line);
        ObserverLog.Write(line);
    }
#endif

    private void LedgerSettled(SettleReport report)
    {
        try
        {
            var stats = report.Stats;
            var late = stats.LateEntries - previousLate;
            var overflow = stats.Overflow - previousOverflow;
            previousLate = stats.LateEntries;
            previousOverflow = stats.Overflow;
            var imbalance = report.Groups.Count(g => g.Balance == Balance.Imbalanced);
            if (report.UnmatchedNotices == 0 && report.UnmatchedPackets == 0 && imbalance == 0 && late == 0 && overflow == 0) return;
            var line = FormattableString.Invariant($"Packet ledger alarms: notices {report.UnmatchedNotices}, packets {report.UnmatchedPackets}, imbalances {imbalance}, late {late}, overflow {overflow}");
#if XIVFORAYS_DEV
            ObserverLog.Write(line + " seqs=" + string.Join(",", report.Groups.SelectMany(g => g.PacketSeqs)
                .Concat(ledger.UnmatchedPackets.TakeLast(report.UnmatchedPackets)).Distinct()));
#endif
            if (!LogNotes.Full)
            {
                QuietSummary.Shared.Alarm(); // Told with the hourly memory line.
                return;
            }
            var now = CaptureKey.TickUs();
            if (lastLedgerWarningUs == null || now - lastLedgerWarningUs >= 60_000_000)
            {
                lastLedgerWarningUs = now;
                log.Warning(line);
            }
        }
        catch (Exception) { ledger.Disable("guard"); }
    }
}
