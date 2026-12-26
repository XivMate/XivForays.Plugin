using System;
using Dalamud.Game.ClientState.Objects.Types;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

public sealed partial class EnemyTrackingService
{
    private readonly LibraNotes libra = new(ExtraRecording.LibraNothing);

    /// <summary>From the action hook the plugin already has, on the framework thread.</summary>
    internal void LibraCast(uint entity) => libra.Cast(entity, Environment.TickCount64);

    private void CheckLibra(IBattleNpc enemy, TrackedEnemy current, Observation context, Action<Observation> record)
    {
        if (!libra.Waits(enemy.EntityId) || !ForayService.IsOccultCrescent(context.TerritoryId) || !IsFieldFoe(enemy))
            return;
        var weakness = false;
        foreach (var status in enemy.StatusList)
            weakness |= LibraNotes.IsWeakness(status.StatusId);
        if (libra.See(context, enemy.EntityId, enemy.BaseId, current.ForayLevel ?? 0, weakness, Environment.TickCount64) is { } note)
            record(note);
    }
}
