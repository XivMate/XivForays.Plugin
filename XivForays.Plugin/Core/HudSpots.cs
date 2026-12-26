using System;
using System.Collections.Generic;
using System.Numerics;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Room for the signs. On the map: the same sign is drawn once where several would touch, and no sign lies on a more important one.
/// In the game: a clock never covers the signs of a living enemy.
/// </summary>
internal sealed class HudSpots
{
    private readonly Dictionary<(int, int), List<(Vector2 At, HudSign Sign)>> cells = new();
    private readonly List<(Vector2 Min, Vector2 Max)> boxes = new();
    private float near = 1, touch = 1;

    /// <param name="size">Half the height of a sign on screen.</param>
    public void Clear(float size)
    {
        foreach (var cell in cells.Values)
            cell.Clear();
        if (cells.Count > 4096)
            cells.Clear();
        boxes.Clear();
        near = MathF.Max(1, size * 2.6f);
        touch = MathF.Max(1, size * 1.5f);
    }

    /// <summary>How close a sign that was left out is to the one that stands for it.</summary>
    public float Reach => near;

    /// <summary>Asked in the order of importance.</summary>
    public bool Take(Vector2 at, HudSign sign)
    {
        var (x, y) = ((int)MathF.Floor(at.X / near), (int)MathF.Floor(at.Y / near));
        for (var i = x - 1; i <= x + 1; i++)
            for (var j = y - 1; j <= y + 1; j++)
                if (cells.TryGetValue((i, j), out var cell))
                    foreach (var (other, drawn) in cell)
                        if (Vector2.DistanceSquared(at, other) is var d2 && d2 < (drawn == sign ? near * near : touch * touch))
                            return false;
        if (!cells.TryGetValue((x, y), out var mine))
            cells[(x, y)] = mine = new List<(Vector2, HudSign)>(2);
        mine.Add((at, sign));
        return true;
    }

    /// <summary>A row of signs in the game, by its corners.</summary>
    public bool Free(Vector2 min, Vector2 max)
    {
        foreach (var box in boxes)
            if (min.X < box.Max.X && max.X > box.Min.X && min.Y < box.Max.Y && max.Y > box.Min.Y)
                return false;
        return true;
    }

    public void Use(Vector2 min, Vector2 max) => boxes.Add((min, max));
}
