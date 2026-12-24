using System.Globalization;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The level of an enemy as the zone itself counts it, in words: Knowledge level (Occult Crescent), elemental level
/// (Eureka) or rank (Bozja). Never the combat level the engine gives every enemy (80 or 100).
/// </summary>
internal static class PlayerLevel
{
    /// <summary>The coverage file and the game write a star enemy of Bozja as rank 6.</summary>
    public const byte Star = 6;

    private static readonly string[] Ranks = ["I", "II", "III", "IV", "V"];

    /// <summary>"" for 0 (the enemy has none) and for a value the zone cannot have.</summary>
    public static string Text(uint territory, byte level)
    {
        if (level == 0)
            return "";
        var number = level.ToString(CultureInfo.InvariantCulture);
        if (ForayZones.IsOccultCrescent(territory))
            return "Knowledge level " + number;
        if (ForayZones.IsEureka(territory))
            return "Elemental level " + number;
        if (!ForayZones.IsBozja(territory) || level > Star)
            return "";
        return level == Star ? "Star rank" : "Rank " + Ranks[level - 1];
    }

    /// <summary>What to say when nobody has recorded it yet. Ranks are not recorded, so walking past would not help there.</summary>
    public static string Missing(uint territory) =>
        ForayZones.IsOccultCrescent(territory) ? "Knowledge level: missing, walk past it" :
        ForayZones.IsEureka(territory) ? "Elemental level: missing, walk past it" :
        ForayZones.IsBozja(territory) ? "Rank: missing" : "";

    /// <summary>
    /// The level the game itself holds for a live enemy, or 0. In the Occult Crescent it says 1 for "none" as well, so a
    /// 1 counts only when the coverage file says the same.
    /// </summary>
    public static byte Live(uint territory, byte? forayLevel, byte? file) =>
        forayLevel is not { } level || ForayZones.IsOccultCrescent(territory) && level == 1 && file != 1 ||
        ForayZones.IsBozja(territory) && level > Star ? (byte)0 : level;
}
