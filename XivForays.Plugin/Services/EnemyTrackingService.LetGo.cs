using System;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

public sealed partial class EnemyTrackingService
{
    private readonly LetGoNotes letGo = new(ExtraRecording.LetGo);

    private void NoteLetGo(IBattleNpc enemy, TrackedEnemy current, Observation context, Action<Observation> record)
    {
        if (!ExtraRecording.LetGo || current.FateId != 0 || !IsFieldFoe(enemy))
            return;
        // Whether there is a target, nothing about who it is.
        var hasTarget = enemy.TargetObjectId is not (0 or 0xE0000000);
        var position = new Vector3(current.Position.X, current.Position.Y, current.Position.Z);
        if (letGo.See(context, current.Id, current.Position.MobIngameId, current.LayoutId, position, current.Home,
                enemy.CurrentHp > 0, hasTarget) is { } note)
            record(note);
    }
}
