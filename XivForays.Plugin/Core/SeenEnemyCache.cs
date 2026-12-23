using System;
using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

// A death packet can outlive the visible track. Keep its anonymous key with the last live rows.
internal sealed class SeenEnemyCache
{
    private const int Capacity = 1024;
    private readonly Dictionary<uint, (uint GameId, uint NameId, Guid Track)> seen = [];
    private Guid visitId;

    internal void Reset(Guid visit)
    {
        seen.Clear();
        visitId = visit;
    }

    internal void Remember(uint entity, uint gameId, uint nameId, Guid track = default)
    {
        if (seen.Count == Capacity && !seen.ContainsKey(entity))
            seen.Clear();
        seen[entity] = (gameId, nameId, track);
    }

    internal (uint GameId, uint NameId)? SeenEntity(Guid visit, uint entity) =>
        visit == visitId && seen.TryGetValue(entity, out var rows) && rows.GameId != 0 && rows.NameId != 0
            ? (rows.GameId, rows.NameId) : null;

    internal (uint GameId, uint TypeId, Guid Track)? SeenActor(Guid visit, uint entity) =>
        visit == visitId && seen.TryGetValue(entity, out var rows) && rows.GameId != 0 && rows.Track != Guid.Empty
            ? rows : null;
}
