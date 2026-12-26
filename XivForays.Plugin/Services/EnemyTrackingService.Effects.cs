using System;
using Dalamud.Game.ClientState.Objects.Types;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

public sealed partial class EnemyTrackingService
{
    private readonly EnemyEffectNotes effects = new(ExtraRecording.EnemyEffects);

    private void NoteEffects(IBattleNpc enemy, Observation context, Action<Observation> record)
    {
        if (!ExtraRecording.EnemyEffects || !IsFieldFoe(enemy))
            return;
        foreach (var status in enemy.StatusList)
            if (effects.See(context, enemy.BaseId, enemy.EntityId, status.StatusId, (uint)status.SourceId) is { } effect)
                record(effect);
    }
}
