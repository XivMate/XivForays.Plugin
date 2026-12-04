using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal readonly record struct TreasureSample(ulong ObjectId, uint BaseId, byte Kind, byte? Grade, Vector3 Position)
{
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
