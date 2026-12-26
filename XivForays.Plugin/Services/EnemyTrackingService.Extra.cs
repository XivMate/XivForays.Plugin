using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

// What the extra records (Core/ExtraRecording.cs) share. Each has its own file beside this one.
public sealed partial class EnemyTrackingService
{
    // Not the friendly fighters, the unseen parts of a boss or anything a player brought along.
    private static bool IsFieldFoe(IBattleNpc enemy) =>
        enemy.IsTargetable && (enemy.StatusFlags & StatusFlags.Hostile) != 0 && enemy.OwnerId is 0 or 0xE0000000;
}
