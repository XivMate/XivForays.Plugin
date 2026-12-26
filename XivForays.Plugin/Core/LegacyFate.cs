using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static class LegacyFate
{
    public static Fate Create(FateSnapshot fate, string name, int level, Observation context) => new Fate
    {
        FateId = fate.FateId,
        Name = name,
        X = fate.X,
        Y = fate.Y,
        Z = fate.Z,
        Radius = fate.Radius,
        StartedAt = fate.StartedAt,
        InstanceId = context.VisitId,
        TerritoryId = (int)context.TerritoryId,
        MapId = (int)context.MapId,
        LevelId = level
    };

    public static void End(Fate fate, Observation context) => fate.EndedAt = context.ObservedAtMs / 1000;
}
