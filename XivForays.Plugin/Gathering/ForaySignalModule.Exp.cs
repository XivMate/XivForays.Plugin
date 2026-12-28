using System;
using System.Collections.Generic;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

// Kind 25 samples Eureka EXP and level. Positive gains wait for reward evidence before pairing with a defeat.
internal sealed partial class ForaySignalModule
{
    private readonly ExpQueue expQueue = new(bufferWarnings);
    private Guid? expVisit;

    private void ClearExp()
    {
        expQueue.Clear();
        defeatPacketSeqs.Clear();
    }

    private void PrepareExpScope()
    {
        if (linker.FollowRecordingVersion(forayService.RecordingVersion))
        {
            boundFieldDeaths.Clear();
            ClearExp();
            chainEnd.Clear();
            playerContext.ClearChain();
            enemies.ClearDefeatPreviews();
            ClearBurst();
        }
        var visit = forayService.VisitId;
        if (expVisit is { } previousVisit && previousVisit != visit)
        {
            boundFieldDeaths.Clear();
            FlushDepartedExp(visit);
            defeatPacketSeqs.Clear();
        }
        expVisit = visit;
    }

    private void NoteExpCompletion(FateExpCompletion completion)
    {
        if (!Enabled || completion.VisitId != forayService.VisitId)
            return;
        var mono = Environment.TickCount64;
        PrepareExpScope();
        // Only the kind 7 callback carries EndMs. A reward window read is not another end.
        if (ForayZones.IsOccultCrescent(completion.TerritoryId) && completion.EndMs is { } endMs)
        {
            linker.NoteFateEnd(completion.VisitId, completion.FateId, endMs);
            potHunt.NoteFateEnd(completion.VisitId, completion.FateId, mono);
        }
        expQueue.NoteCompletion(completion, mono);
    }

    /// <summary>
    /// A defeat notice, Eureka only, ANY category including defeatBy 3 (an EXP gain after someone else's kill is what the
    /// outside-party credit test looks for). Returns its key for the drop linker (0 outside Eureka).
    /// </summary>
    private long NoteExpDefeatNotice(Observation defeat) =>
        defeat.Kind == ObservationKind.SelfDefeat && ForayZones.IsEureka(defeat.TerritoryId) ? expQueue.DefeatNotice(defeat) : 0;

    /// <summary>The drop linker finished the defeat with this key (enemy found or given up): its EXP pins are filled.</summary>
    private void NoteExpDefeatDone(long key, Observation defeat) => expQueue.DefeatFinished(key, defeat);

    /// <summary>An EXP LogMessage row (gain, loss, level up or down, far below): remembered now, finished by <see cref="ExpTick"/>.</summary>
    private void RecordExpNotice(uint row, int[] parameters, long packetTick, bool blind = false)
    {
        var mono = Environment.TickCount64;
        var context = observations.GetContext();
        if (!ForayZones.IsEureka(context.TerritoryId))
            return;
        PrepareExpScope();
        context = BeginNotice(context, mono);
        context = StampNotice(context, row == 9051 && parameters.Length > 1
            ? () => ledger.PairExp(parameters[1], packetTick) : null);
#if XIVFORAYS_DEV
        ObserverLog.Note((int)ObservationKind.ElementalExp, "logmessage", row, parameters: parameters, ordinal: context.NoticeOrdinal);
#endif
        var chain = playerContext.ChainAt(context.VisitId, context.ObservedAtMs);
        var snapshot = playerContext.Snapshot(context);
        ObserveBurst(context, snapshot, row is FieldworkRows.LevelUpRow or FieldworkRows.LevelDownRow);
        var group = (byte)Math.Clamp(snapshot?.GroupSize ?? partyList.Length, 1, byte.MaxValue);
        if (row == 9051)
            EarlyChecklist(context with { Kind = ObservationKind.ElementalExp, GroupSize = group, ExpSource = ExpSource.Kill });
        EmitExp(expQueue.Notice(new PendingExp(context.ObservedAtMs, context.ObservedAtMs + FieldworkRows.ExpAfterDelayMs, context,
            snapshot, row, parameters, chain.Number, chain.AgeMs, group) { Blind = blind }, mono));
    }

    /// <summary>
    /// Called from <see cref="GainTick"/> with the 1 s sample of <paramref name="visit"/> (null outside Eureka).
    /// </summary>
    private void ExpTick(Guid visit, GainSample? sample)
    {
        if (sample is { } s)
            EmitExp(expQueue.Sample(visit, s, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Environment.TickCount64));
    }

    /// <summary>
    /// The visit changed (also into a zone that is not recorded): the departed visit's defeats are finished first (only
    /// those), then that visit's EXP notices leave, so each takes the enemy of its pinned defeat.
    /// </summary>
    private void FlushDepartedExp(Guid currentVisit)
    {
        try
        {
            linker.FlushOtherVisits(currentVisit, Emit);
            EmitExp(expQueue.FlushOtherVisits(currentVisit, Environment.TickCount64));
            SendBurstRecords(Environment.TickCount64, currentVisit);
        }
        catch (Exception ex)
        {
            log.Warning($"Foray EXP finishing failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>
    /// Display and local logic only (job 1914C): the checklist is told as soon as a kill is known, not after the record
    /// has been held for FATE classification (3 s) and the burst window (1 s). The tracker counts each track once, so the
    /// later uploaded record changes nothing. Nothing here is uploaded.
    /// </summary>
    private void EarlyChecklist(Observation record)
    {
        try
        {
            if (record.Kind == ObservationKind.ElementalExp)
            {
                if (record is not { PacketPath: 1, PktVerdict: (byte)LinkVerdict.Linked } ||
                    record.VisitId != forayService.VisitId) return;
                ledger.Guard(() => record = record with { PacketOwnerTrackId = PacketOwner(record)?.EnemyTrackId });
            }
            checklist.Note(record);
        }
        catch (Exception)
        {
            log.Warning("Checklist observation could not be processed.");
        }
    }

    private void EmitExp(List<Observation> records)
    {
        foreach (var record in records)
        {
            Emit(record);
#if XIVFORAYS_DEV
            LogNotes.Note(log, ElementalExp.DevLine(record));
#endif
        }
    }
}
