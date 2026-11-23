using System;
using System.Collections.Generic;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

// Kind 25 elemental EXP (field work P1, job 2356P). Follows kind 22 light gain: the notice is remembered at once and
// finished about 1 s later from the 1 s sample (Eureka EXP and level), with the defeat link of kind 9. Numbers only.
// The bookkeeping is Core.ExpQueue; this file only feeds it and emits what it returns.
internal sealed partial class ForaySignalModule
{
    private readonly ExpQueue expQueue = new();

    private void ClearExp() => expQueue.Clear();

    /// <summary>
    /// A defeat notice (<paramref name="finished"/> false) or a finished kind 13 record (true), Eureka only, ANY category
    /// including defeatBy 3: an EXP gain after someone else's kill is what the outside-party credit test looks for.
    /// </summary>
    private void NoteExpDefeat(Observation defeat, bool finished)
    {
        if (defeat.Kind != ObservationKind.SelfDefeat || !ForayZones.IsEureka(defeat.TerritoryId))
            return;
        if (finished)
            expQueue.DefeatFinished(defeat);
        else
            expQueue.DefeatNotice(defeat);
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
        EmitExp(expQueue.Notice(new PendingExp(context.ObservedAtMs, context.ObservedAtMs + FieldworkRows.ExpAfterDelayMs, context,
            snapshot, row, parameters, chain.Number, chain.AgeMs, group)));
    }

    /// <summary>
    /// Called from <see cref="GainTick"/> with the 1 s sample of <paramref name="visit"/> (null outside Eureka): notices of
    /// other visits leave first, then this visit's notices take their after read and finish.
    /// </summary>
    private void ExpTick(Guid visit, GainSample? sample)
    {
        if (expQueue.PendingCount > 0)
            EmitExp(expQueue.FlushOtherVisits(visit));
        if (sample is { } s)
            EmitExp(expQueue.Sample(visit, s, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
    }

    /// <summary>The visit changed (also into a zone that is not recorded): notices of the departed visit leave now.</summary>
    private void FlushDepartedExp(Guid currentVisit)
    {
        if (expQueue.PendingCount == 0)
            return;
        try
        {
            EmitExp(expQueue.FlushOtherVisits(currentVisit));
        }
        catch (Exception ex)
        {
            log.Warning($"Foray EXP finishing failed ({ex.GetType().Name}).");
        }
    }

    private void EmitExp(List<Observation> records)
    {
        foreach (var record in records)
        {
            Emit(record);
#if XIVFORAYS_DEV
            log.Information(ElementalExp.DevLine(record));
#endif
        }
    }
}
