using System;
using System.Collections.Generic;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Kind 39: once per visit for each enemy type and skill. It is never told the skill's target.</summary>
internal sealed class EnemyCastNotes(bool on)
{
    public const int MaxPerVisit = 600;
    private readonly HashSet<(uint GameId, byte Type, uint Action)> noted = new();

    public Observation? See(Observation context, uint gameId, bool casting, uint actionId, byte actionType, float castSeconds)
    {
        if (!on || !casting || actionId == 0 || noted.Count >= MaxPerVisit || !noted.Add((gameId, actionType, actionId)))
            return null;
        return context with
        {
            Kind = ObservationKind.EnemyCast,
            GameId = gameId,
            ActionId = actionId,
            ActionType = actionType,
            CastMs = float.IsFinite(castSeconds) && castSeconds > 0 ? (uint)MathF.Round(castSeconds * 1000) : null
        };
    }

    public void Clear() => noted.Clear();
}
