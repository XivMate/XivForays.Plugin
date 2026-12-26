using System;
using Dalamud.Game.ClientState.Objects.Types;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

public sealed partial class EnemyTrackingService
{
    private readonly EnemyCastNotes casts = new(ExtraRecording.EnemyCasts);

    private void NoteCast(IBattleNpc enemy, Observation context, Action<Observation> record)
    {
        if (!ExtraRecording.EnemyCasts || !enemy.IsCasting || !IsFieldFoe(enemy))
            return;
        if (casts.See(context, enemy.BaseId, true, enemy.CastActionId, (byte)enemy.CastActionType, enemy.TotalCastTime) is { } cast)
            record(cast);
    }
}
