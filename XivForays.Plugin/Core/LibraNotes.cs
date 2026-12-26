using System.Collections.Generic;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Kind 43: the player's own Occult Libra hit an enemy, and <see cref="WaitMs"/> later it was still in view, alive and
/// without any of the four weakness statuses (5322 to 5325). Once per visit for each enemy type and knowledge level.
/// </summary>
internal sealed class LibraNotes(bool on)
{
    public const uint ActionId = 49094;
    public const long WaitMs = 3000, LapsedMs = 8000;
    public const int MaxPerVisit = 100;
    private readonly HashSet<(uint GameId, byte Level)> noted = new();
    private uint target;
    private long castAt;

    public static bool IsWeakness(uint statusId) => statusId is >= 5322 and <= 5325;

    /// <summary>The own cast, by the entity it hit. Kept in memory only.</summary>
    public void Cast(uint entity, long nowMs)
    {
        if (!on || entity is 0 or 0xE0000000)
            return;
        target = entity;
        castAt = nowMs;
    }

    public bool Waits(uint entity) => on && target != 0 && target == entity;

    /// <summary>Call for a living enemy in view that <see cref="Waits"/>.</summary>
    public Observation? See(Observation context, uint entity, uint gameId, byte level, bool weakness, long nowMs)
    {
        if (!Waits(entity))
            return null;
        var age = nowMs - castAt;
        if (!weakness && age < WaitMs)
            return null;
        target = 0;
        if (weakness || age > LapsedMs || noted.Count >= MaxPerVisit || !noted.Add((gameId, level)))
            return null;
        return context with
        {
            Kind = ObservationKind.LibraNothing,
            GameId = gameId,
            EnemyKnowledgeLevel = level == 0 ? null : level
        };
    }

    public void Clear()
    {
        noted.Clear();
        target = 0;
    }
}
