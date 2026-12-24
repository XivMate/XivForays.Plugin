using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

// Consent follows the recorded territory, even after the contributor has moved on.
internal readonly record struct UploadScope(bool Sharing, bool Eureka, bool Bozja, bool Occult, bool Boxes, bool Quests)
{
    public static UploadScope Everything => new(true, true, true, true, true, true);

    /// <summary>What both allow.</summary>
    public UploadScope And(UploadScope other) => new(Sharing && other.Sharing, Eureka && other.Eureka, Bozja && other.Bozja,
        Occult && other.Occult, Boxes && other.Boxes, Quests && other.Quests);

    public bool Allows(uint territory) =>
        Sharing && ForayZones.IsContentEnabled(territory, Eureka, Bozja, Occult);

    public bool Allows(Observation record)
    {
        if (QuestCapture.IsQuestKind(record.Kind))
            return Sharing && ForayZones.IsQuestRecordingEnabled(record.TerritoryId, Eureka, Quests);
        // The strict payload check runs before capture and packet stamps are added.
        if (record.TerritoryId == FieldworkRows.Kugane)
            return Sharing && Boxes && record.Kind == ObservationKind.ContainerOpened;
        if (record.TerritoryId == ForayZones.Gangos)
            return Sharing && Bozja && record.Kind == ObservationKind.Appraisal;
        return Allows(record.TerritoryId);
    }
}

// Each legacy entry covers one territory. Retire an outstanding attempt on opt-out so a
// late failure cannot put it back after sharing is enabled again.
internal sealed class LegacyUploadQueue<T>(int capacity, Func<T, uint> territory) where T : class
{
    private readonly Queue<T> waiting = new();
    private T? sending;
    private string? owner;

    /// <summary>These older routes cannot recognise a repeat, so nothing from before a key change goes out under the
    /// new key. The observations stream carries the same events and keeps them.</summary>
    public void KeepOnly(string currentOwner)
    {
        lock (waiting)
        {
            if (owner != null && owner != currentOwner)
            {
                waiting.Clear();
                sending = null;
            }
            owner = currentOwner;
        }
    }

    public void Enqueue(T item)
    {
        lock (waiting)
        {
            if (waiting.Count >= capacity)
                waiting.Dequeue();
            waiting.Enqueue(item);
        }
    }

    public void Retain(UploadScope scope)
    {
        lock (waiting)
        {
            if (sending != null && !scope.Allows(territory(sending)))
                sending = null;
            for (var i = waiting.Count; i > 0; --i)
            {
                var item = waiting.Dequeue();
                if (scope.Allows(territory(item)))
                    waiting.Enqueue(item);
            }
        }
    }

    // Start the request under the same lock as opt-out. Wait for the response outside it.
    public (T Item, Task<UploadOutcome> Request)? Start(Func<UploadScope> consent, Func<T, Task<UploadOutcome>> send)
    {
        lock (waiting)
        {
            if (sending != null)
                return null;
            while (waiting.TryDequeue(out var item))
            {
                if (!consent().Allows(territory(item)))
                    continue;
                var request = send(item);
                sending = item;
                return (item, request);
            }
            return null;
        }
    }

    public void Complete(T item, bool retry)
    {
        lock (waiting)
        {
            if (!ReferenceEquals(item, sending))
                return;
            sending = null;
            if (retry && waiting.Count < capacity)
                waiting.Enqueue(item);
        }
    }
}
