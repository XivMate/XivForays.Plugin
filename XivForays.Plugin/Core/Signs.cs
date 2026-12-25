namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>What is still to do at an enemy or a place, as one sign in the game and on the map.</summary>
internal enum Sign : byte
{
    /// <summary>Nothing is drawn: it can't drop anything for the player now, or it has no place of its own.</summary>
    None,

    /// <summary>Blue X.</summary>
    PlaceUnknown,

    /// <summary>Yellow diamond, with the count beside it when there is one.</summary>
    DropsMissing,

    /// <summary>Green tick.</summary>
    Done
}

/// <summary>The one rule behind every sign. The place comes first, and only a fresh, full count makes a tick.</summary>
internal static class Signs
{
    /// <summary>
    /// Whether drops are counted here. In Eureka and the Occult Crescent they aren't yet, so a known place has no sign
    /// there: no diamond, no tick and no number.
    /// </summary>
    public static bool Counted(uint territory) => !ForayZones.IsEureka(territory) && !ForayZones.IsOccultCrescent(territory);

    /// <param name="canDrop">False only when it is known that the enemy can't drop anything for the player now.</param>
    /// <param name="full">There is a fresh count of this enemy and it is full. A missing or old count is not.</param>
    public static Sign Of(CoverageStatus status, bool canDrop, bool full, bool counted = true) =>
        status != CoverageStatus.Confirmed ? Sign.PlaceUnknown :
        !canDrop || !counted ? Sign.None :
        full ? Sign.Done : Sign.DropsMissing;

    /// <summary>
    /// An enemy without a row where an X would send the player to a place that isn't in question: one of a FATE without a
    /// fixed point, and in Eureka one whose place the file has, but not surely as this one.
    /// </summary>
    public static bool NoPlaceToFind(uint territory, MatchKind kind, uint layoutId, bool fateBound) =>
        layoutId == 0 && fateBound && kind != MatchKind.Ambiguous ||
        ForayZones.IsEureka(territory) && kind is MatchKind.Ambiguous or MatchKind.BnpcMismatch or MatchKind.Taken;

    /// <summary>ABGR for ImGui: sky blue, amber, teal.</summary>
    public static uint Colour(Sign sign) => CoverageStatusMap.Colour(sign switch
    {
        Sign.PlaceUnknown => CoverageStatus.WalkPast,
        Sign.DropsMissing => CoverageStatus.ToConfirm,
        Sign.Done => CoverageStatus.Confirmed,
        _ => CoverageStatus.Unknown
    });

    /// <summary>What the sign means. For the plugin's window only, never over the game.</summary>
    public static string Meaning(Sign sign) => sign switch
    {
        Sign.PlaceUnknown => "Place not known",
        Sign.DropsMissing => "Place known, drops missing",
        Sign.Done => "Done",
        _ => "No drops for you"
    };

    /// <summary>No label in the game: there is no sign, or it is done and "Show confirmed enemies too" is off.</summary>
    public static bool Hidden(Sign sign, bool showConfirmed, bool flash) =>
        sign == Sign.None || sign == Sign.Done && !showConfirmed && !flash;
}
