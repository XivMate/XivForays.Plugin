using System.Collections.Generic;
using System.Numerics;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// How far above an enemy's position the middle of its body is: halfway between the lowest and the highest point the game draws.
/// The signs stand there. It is measured a few times per model and size, then kept, so a sign doesn't bob with the wings.
/// </summary>
internal sealed class BodyMiddles
{
    /// <summary>Nothing known about the body: where the signs always hung.</summary>
    public const float Unknown = 2.5f;

    /// <summary>So many looks, this far apart, make the resting height: two seconds, a few wing beats.</summary>
    public const int Looks = 10;
    public const long ApartMs = 200;

    private readonly Dictionary<(int Model, int Size), (float Sum, int Count, long LastMs)> known = new();

    /// <summary>The middle of a box in the world, above the enemy's position. Null: this can't be the box of that body.</summary>
    public static float? Of(Vector3 low, Vector3 high, Vector3 position)
    {
        var tall = high.Y - low.Y;
        if (!(tall is > 0.05f and < 100f))
            return null;
        // Wide enough for a long tail, and it catches a box that isn't given in the world's coordinates.
        var reach = Vector3.Distance(low, high) + 1f;
        var middle = (low + high) / 2;
        if (!(Vector3.Distance(middle, position) <= reach))
            return null;
        return middle.Y - position.Y;
    }

    /// <summary>Whether another look at this body is of use now.</summary>
    public bool Wants(int model, float size, long nowMs) =>
        !known.TryGetValue(Key(model, size), out var seen) || seen.Count < Looks && nowMs - seen.LastMs >= ApartMs;

    public void Look(int model, float size, float middle, long nowMs)
    {
        if (known.Count > 1024)
            known.Clear();
        known.TryGetValue(Key(model, size), out var seen);
        known[Key(model, size)] = (seen.Sum + middle, seen.Count + 1, nowMs);
    }

    /// <param name="height">The height the game has for the enemy, for when its body can't be measured.</param>
    public float Middle(int model, float size, float height) =>
        known.TryGetValue(Key(model, size), out var seen) ? seen.Sum / seen.Count
        : height is > 0.05f and < 100f ? height / 2 : Unknown;

    private static (int, int) Key(int model, float size) => (model, (int)System.MathF.Round(size * 100));
}
