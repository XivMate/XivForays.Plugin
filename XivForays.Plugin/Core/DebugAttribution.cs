using System;
using System.Collections.Generic;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Visit-local display data. Only the framework thread resolves names or handles records.</summary>
internal sealed class DebugAttribution
{
    private const int MaxEnemies = 256;
    private readonly object gate = new();
    private readonly Dictionary<Guid, (string Name, bool Noticed)> enemies = new();
    private readonly Queue<Guid> order = new();
    private Guid visit;
    private long lastDefeatOrdinal;
    private DebugSummary.Activity activity;

    internal void StartVisit(Guid current)
    {
        lock (gate)
        {
            visit = current;
            enemies.Clear();
            order.Clear();
            lastDefeatOrdinal = 0;
            activity = default;
        }
    }

    // GameId is a base row. The tracker has already read BNpcName using the separate name row.
    internal void RememberEnemy(Guid current, Guid track, string name)
    {
        lock (gate)
        {
            if (current != visit || string.IsNullOrWhiteSpace(name) || !enemies.TryAdd(track, (name, false)))
                return;
            order.Enqueue(track);
            if (order.Count > MaxEnemies)
                enemies.Remove(order.Dequeue());
        }
    }

    private string? Enemy(Guid? track) => track is { } id && enemies.TryGetValue(id, out var enemy) ? enemy.Name : null;

    internal void Note(Observation record, string? item = null)
    {
        lock (gate)
        {
            if (record.VisitId != visit)
                return; // A previous visit can still flush held notices.

            switch (record.Kind)
            {
                case ObservationKind.EnemyDied:
                    // A single scan can follow several notices. Preserve every reported killer.
                    if (record.EnemyTrackId is { } died && enemies.GetValueOrDefault(died).Noticed)
                        return;
                    activity = activity with
                    {
                        Kill = DebugSummary.KillLine(record.ObservedAtMs, Enemy(record.EnemyTrackId), record.DefeatBy)
                    };
                    break;
                case ObservationKind.SelfDefeat:
                    var name = record.GameId is > 0 && record.EnemyMatch is > 0 &&
                        record.EnemyMatch != (byte)EnemyMatch.ActorDeathOpen
                        ? Enemy(record.EnemyTrackId) : null;
                    if (name != null && record.EnemyTrackId is { } track)
                        enemies[track] = (name, true);
                    // An older unresolved notice can finish after a newer matched one.
                    if (record.NoticeOrdinal < lastDefeatOrdinal)
                        return;
                    lastDefeatOrdinal = record.NoticeOrdinal ?? lastDefeatOrdinal;
                    activity = activity with
                    {
                        Kill = DebugSummary.KillLine(record.ObservedAtMs, name, record.DefeatBy)
                    };
                    break;
                case ObservationKind.Loot:
                    if (ForayZones.IsBozjaField(record.TerritoryId) && record.NoticeRow == null)
                        return;
                    // Only the field zones require an explicit enemy source. Eureka uses the defeat link alone.
                    var source = record.LootSource is { } value ? (LootSource)value :
                        ForayZones.IsBozjaField(record.TerritoryId) ? LootSource.NotKnown : LootSource.Enemy;
                    activity = activity with
                    {
                        Pickup = DebugSummary.PickupLine(record.ObservedAtMs, record.Quantity, item, source,
                            Enemy(record.DefeatTrackId))
                    };
                    break;
            }
        }
    }

    internal DebugSummary.Activity Snapshot()
    {
        lock (gate)
            return activity;
    }
}
