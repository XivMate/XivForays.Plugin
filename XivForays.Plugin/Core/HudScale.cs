using System;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// How big the signs over enemies and places in the game are: full size close by, smaller with distance, never under a size
/// at which the text can still be read. The map has its own size.
/// </summary>
internal static class HudScale
{
    public const float Small = 0.65f, Medium = 0.9f, Large = 1.2f;

    /// <summary>Where it starts: between small and medium.</summary>
    public const float Start = 0.75f;

    public const float Min = 0.6f, Max = 1.4f;

    /// <summary>Full size up to this distance.</summary>
    public const float FullYalms = 20f;

    /// <summary>Half the height of the smallest sign, in pixels.</summary>
    public const float LeastHalf = 7f;

    /// <summary>The text is this many times half the height of its sign.</summary>
    public const float FontPerHalf = 1.7f;

    public const float LeastFont = 13f;

    /// <summary>Between two signs of one row, in pixels.</summary>
    public const float Gap = 2f;

    public static float Font(float half) => MathF.Max(LeastFont, half * FontPerHalf);

    /// <summary>The width of signs without words side by side.</summary>
    public static float Width(float half, int signs) => signs * (2 * half + 2) + (signs - 1) * Gap;

    public static float Clamp(float scale) => Math.Clamp(float.IsFinite(scale) ? scale : Start, Min, Max);

    /// <summary>1 close by, about three quarters at 43 yalms.</summary>
    public static float Distance(float yalms) => yalms > FullYalms ? MathF.Pow(FullYalms / yalms, 0.4f) : 1f;

    /// <summary>Half the height of a sign on screen.</summary>
    public static float Half(float full, float scale, float yalms) => MathF.Max(LeastHalf, full * Clamp(scale) * Distance(yalms));
}
