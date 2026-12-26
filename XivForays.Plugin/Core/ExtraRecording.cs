namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The extra records of capture revision 91, each with its own switch here and nowhere else. A switch that is off makes the
/// plugin send what it sent before. On in the maintainer's own builds (developer or walk-on-map), off in a published one.
/// </summary>
internal static class ExtraRecording
{
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
    private static readonly bool Mine = true;
#else
    private static readonly bool Mine = false;
#endif

    /// <summary>Kind 39: a skill an enemy was seen casting.</summary>
    public static readonly bool EnemyCasts = Mine;

    /// <summary>Kind 40: an effect an enemy put on itself.</summary>
    public static readonly bool EnemyEffects = Mine;

    /// <summary>Kind 41: where an enemy gave up its chase.</summary>
    public static readonly bool LetGo = Mine;

    /// <summary>Kind 42: a known chest place of a Horn passed with no chest there.</summary>
    public static readonly bool EmptyChestPlaces = Mine;

    /// <summary>Kind 43: the own Occult Libra was cast and no weakness came.</summary>
    public static readonly bool LibraNothing = Mine;

    // switches end
}
