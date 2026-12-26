using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal readonly record struct TreasureSample(ulong ObjectId, uint BaseId, byte Kind, byte? Grade, Vector3 Position)
{
    public static (byte Kind, byte? Grade) ClassifyName(string name) => name.ToLowerInvariant() switch
    {
        "bronze coffer" or "bronze treasure coffer" => (1, 1),
        "silver coffer" or "silver treasure coffer" => (1, 2),
        "gold coffer" or "gold treasure coffer" => (1, 3),
        "treasure coffer" => (1, null),
        "happy bunny" => (2, null),
        "persistent pot" or "pleading pot" => (3, null),
        "chewed carrot" or "fortune carrot" => (4, null),
        _ => (0, null)
    };

    public bool IsFirstSight(TreasureSample previous) =>
        previous.ObjectId != ObjectId || previous.BaseId != BaseId;

    public Observation? Record(Observation context, TreasureSample? previous)
    {
        if (previous is { } seen && !IsFirstSight(seen) &&
            (Kind == 2 || Vector3.DistanceSquared(seen.Position, Position) < 4))
            return null;

        return context with
        {
            Kind = ObservationKind.Treasure,
            GameId = BaseId,
            ObjectId = ObjectId,
            TreasureKind = Kind,
            TreasureGrade = Grade,
            X = Position.X,
            Y = Position.Y,
            Z = Position.Z
        };
    }
}
