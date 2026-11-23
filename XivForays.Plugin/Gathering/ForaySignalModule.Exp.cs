using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

// Kind 25 elemental EXP (field work P1, job 2356P). Follows kind 22 light gain: the notice is remembered at once and
// finished about 1 s later from the 1 s sample (Eureka EXP and level), with the defeat link of kind 9. Numbers only.
internal sealed partial class ForaySignalModule
{
    private readonly ExpDefeats expDefeats = new();
    private readonly List<PendingExp> pendingExp = [];

    private void ClearExp()
    {
        pendingExp.Clear();
        expDefeats.Clear();
    }

    /// <summary>A defeat notice or a finished kind 13 record (Eureka only): remembered for the kind 25 link.</summary>
    private void NoteExpDefeat(Observation defeat, bool finished)
    {
        if (defeat.Kind == ObservationKind.SelfDefeat && ForayZones.IsEureka(defeat.TerritoryId))
            expDefeats.Upsert(finished ? ExpDefeat.Finished(defeat) : ExpDefeat.Notice(defeat));
    }

    /// <summary>An EXP LogMessage row (gain, loss, level up or down, far below): remembered now, finished by <see cref="ExpTick"/>.</summary>
    private void RecordExpNotice(uint row, int[] parameters)
    {
        var context = observations.GetContext();
        if (!ForayZones.IsEureka(context.TerritoryId))
            return;
        var chain = playerContext.ChainAt(context.ObservedAtMs);
        var snapshot = playerContext.Snapshot(context);
        var group = (byte)Math.Clamp(snapshot?.GroupSize ?? partyList.Length, 1, byte.MaxValue);
        pendingExp.Add(new PendingExp(context.ObservedAtMs, context.ObservedAtMs + FieldworkRows.ExpAfterDelayMs, context, snapshot, row,
            parameters, chain.Number, chain.AgeMs, group));
    }

    /// <summary>Called from <see cref="GainTick"/> with the same 1 s sample (null outside Eureka): takes the after reads and finishes notices.</summary>
    private void ExpTick(GainSample? sample, bool flushAll)
    {
        if (pendingExp.Count == 0)
            return;
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        for (var i = 0; i < pendingExp.Count; i++)
        {
            var pending = pendingExp[i];
            // A flush before the notice is due (zone or visit change) has no after read: flag 64 then.
            if (!pending.AfterTaken && (flushAll || nowMs >= pending.DueMs))
                pendingExp[i] = pending = pending with { AfterTaken = true, After = nowMs >= pending.DueMs ? sample : null };
            var defeat = expDefeats.Find(pending.Context.VisitId, pending.NoticeMs);
            if (!flushAll && !ElementalExp.Ready(pending, defeat, nowMs))
                continue;
            pendingExp.RemoveAt(i--);
            var record = ElementalExp.Build(pending, gainSamples.Before(pending.NoticeMs), defeat);
            Emit(record);
#if XIVFORAYS_DEV
            log.Information(ElementalExp.DevLine(record));
#endif
        }
    }
}
