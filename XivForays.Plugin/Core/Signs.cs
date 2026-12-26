namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Where a sign makes no sense (docs/SIGNS.md).</summary>
internal static class Signs
{
    /// <summary>Whether drops are counted here. In Eureka and the Occult Crescent they aren't, so no enemy there asks for kills.</summary>
    public static bool Counted(uint territory) => !ForayZones.IsEureka(territory) && !ForayZones.IsOccultCrescent(territory);

    /// <summary>
    /// An enemy without a row where an X would send the player to a place that isn't in question: one of a FATE without a
    /// fixed point, and in Eureka one whose place the file has, but not surely as this one.
    /// </summary>
    public static bool NoPlaceToFind(uint territory, MatchKind kind, uint layoutId, bool fateBound) =>
        layoutId == 0 && fateBound && kind != MatchKind.Ambiguous ||
        ForayZones.IsEureka(territory) && kind is MatchKind.Ambiguous or MatchKind.BnpcMismatch or MatchKind.Taken;
}
