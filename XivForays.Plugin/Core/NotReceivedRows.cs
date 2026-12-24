namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The game's messages for a reward the player could not take (revision 75), by LogMessage row id: the same in every client
/// language, the text is never read. Each becomes a kind 23 record with its numbers, never thinned out. It is never a pickup.
/// </summary>
internal static class NotReceivedRows
{
    /// <summary>The bag is full.</summary>
    public static bool IsBagFull(uint row) => InventoryFullRows.IsFull(row) || row is 2075 or 10755 or 11597;

    /// <summary>A unique item the player already has.</summary>
    public static bool IsAlreadyOwned(uint row) => row is 461 or 1235 or 1241 or 1255 or 1268 or 1269 or 7002;

    /// <summary>A currency or item at its cap ("cannot carry any more").</summary>
    public static bool IsAtCap(uint row) => row is 1958 or 2173 or 2175 or 3539 or 4512 or 4575 or 4577;

    public static bool Is(uint row) => IsBagFull(row) || IsAlreadyOwned(row) || IsAtCap(row);
}
