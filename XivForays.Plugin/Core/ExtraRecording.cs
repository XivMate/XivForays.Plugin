namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The extra records of capture revision 91, each with its own switch here and nowhere else. A switch that is false makes the
/// plugin send what it sent before. All are on, in every build.
/// </summary>
internal static class ExtraRecording
{
    /// <summary>Kind 39: a skill an enemy was seen casting.</summary>
    public static readonly bool EnemyCasts = true;

    /// <summary>Kind 40: an effect an enemy put on itself.</summary>
    public static readonly bool EnemyEffects = true;

    /// <summary>Kind 41: where an enemy gave up its chase.</summary>
    public static readonly bool LetGo = true;

    /// <summary>Kind 42: a known chest place of a Horn passed with no chest there.</summary>
    public static readonly bool EmptyChestPlaces = true;

    /// <summary>Kind 43: the own Occult Libra was cast and no weakness came.</summary>
    public static readonly bool LibraNothing = true;

    /// <summary>Kinds 44 and 45: an own use of a watched action, and what became of the enemy.</summary>
    public static readonly bool OwnUses = true;

    /// <summary>Bozja and Zadnor stars are watched for 35 minutes after their death, not 30: they take 30:10.</summary>
    public static readonly bool StarsComingBack = true;
}
