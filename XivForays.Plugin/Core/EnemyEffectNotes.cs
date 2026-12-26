using System.Collections.Generic;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Kind 40: once per visit for each enemy type and effect, only when the effect's source is that enemy itself. An effect
/// from a player, another enemy or an unknown source leaves no trace, not even a count. The source is only compared.
/// </summary>
internal sealed class EnemyEffectNotes(bool on)
{
    public const int MaxPerVisit = 600;
    private readonly HashSet<(uint GameId, uint Status)> noted = new();

    public Observation? See(Observation context, uint gameId, uint enemyEntity, uint statusId, uint sourceEntity)
    {
        if (!on || statusId == 0 || enemyEntity is 0 or 0xE0000000 || sourceEntity != enemyEntity ||
            noted.Count >= MaxPerVisit || !noted.Add((gameId, statusId)))
            return null;
        return context with { Kind = ObservationKind.EnemyEffect, GameId = gameId, StatusId = statusId };
    }

    public void Clear() => noted.Clear();
}
