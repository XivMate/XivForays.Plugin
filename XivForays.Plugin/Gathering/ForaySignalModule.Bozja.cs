using System;
using System.Collections.Generic;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

// Own pickups in the Bozjan Southern Front and Zadnor. BozjaPickups holds them and decides what gave them; this file only
// supplies the game values and queues the finished record.
internal sealed partial class ForaySignalModule
{
    private BozjaPickups? bozjaRoute;
    private BozjaPickups bozja => bozjaRoute ??= actorDeath.Bozja =
        new BozjaPickups(SendBozjaPickup, entity => enemies.DescribeEntity(entity)?.EnemyTrackId,
            territory => Enabled && forayService.IsContentEnabled(territory),
            (item, quantity, tick) => ledger.Guard(() => ledger.NoteLoot(checked((int)item), checked((int)quantity), tick)),
            () => forayService.BozjaOptOuts);

    private void RecordBozjaRow(uint row, uint itemId, uint quantity, Vector3 position, long mono, long tickUs)
    {
        PrepareExpScope();
        bozja.Follow(forayService.VisitId, forayService.RecordingVersion, tickUs);
        LootCounters.RowTaken();
        if (!bozja.TakeRow(BozjaRecord(itemId, quantity, row, position, mono), row, itemId, quantity, tickUs))
            LootCounters.RowPaired();
    }

    private void RecordBozjaChat(bool own, IReadOnlyList<uint> items, string text, string? itemName, bool english, string? ownName,
        Vector3 position, long mono)
    {
        PrepareExpScope();
        var nowUs = CaptureKey.TickUs();
        bozja.Follow(forayService.VisitId, forayService.RecordingVersion, nowUs);
        var result = bozja.Chat(forayService.VisitId, own, items, text, itemName, english, ownName, nowUs);
        if (result.Outcome == LootIntake.ChatOutcome.Paired)
            LootCounters.ChatPaired();
        else if (result.Outcome == LootIntake.ChatOutcome.Refused)
            LootCounters.Refused();
        else
        {
            LootCounters.Taken();
            bozja.TakeChat(BozjaRecord(result.ItemId, result.Quantity, null, position, mono), result.ItemId, result.Quantity, nowUs);
        }
    }

    /// <summary>The bare record: when, where, what, and the player's own chain. No kill, FATE or engagement.</summary>
    private Observation BozjaRecord(uint itemId, uint? quantity, uint? row, Vector3 position, long mono)
    {
        var context = BeginNotice(observations.GetContext(), mono);
        var chain = playerContext.ChainAt(context.VisitId, context.ObservedAtMs);
        var record = context with
        {
            Kind = ObservationKind.Loot, GameId = itemId, Quantity = quantity, NoticeRow = row,
            ChainNumber = chain.Number, ChainAgeMs = chain.AgeMs
        };
#if XIVFORAYS_DEV
        ObserverLog.Note((int)ObservationKind.Loot, row != null ? "logmessage" : "chat", row, itemId, quantity,
            ordinal: record.NoticeOrdinal);
#endif
        return QuestCapture.WithBozjaJournal(record, ReadJournalSteps);
    }

    private void DrainBozja()
    {
        var nowUs = CaptureKey.TickUs();
        bozja.Follow(forayService.VisitId, forayService.RecordingVersion, nowUs);
        bozja.Drain(nowUs);
    }

    /// <summary>Sharing was turned off: what is held is dropped, nothing leaves after the player opts out.</summary>
    private void FlushBozja()
    {
        try
        {
            bozja.Flush(CaptureKey.TickUs());
        }
        catch (Exception ex)
        {
            log.Warning($"Foray loot finishing failed ({ex.GetType().Name}).");
        }
    }

    private void SendBozjaPickup(Observation record)
    {
        record = BozjaPickups.Finish(record, ledger, rewardTracker, damage.AtDeath, damage.Why, record.VisitId == forayService.VisitId);
        LootCounters.BozjaRecord(record);
        QueueSignal(record);
    }
}
