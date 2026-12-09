using System;
using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The two item loot routes in one place (job 1508P): the LogMessage row (any client language) and the loot chat line
/// (fallback), paired so a pickup is one record whichever comes first. Dependency-free so tests drive the real decisions;
/// the plugin module only supplies the game values.
/// </summary>
internal sealed class LootIntake(LootPairing pairing)
{
    /// <param name="Record">True when the caller records this pickup; false when the other route already did.</param>
    internal readonly record struct RowResult(bool Record, uint ItemId, uint Quantity);

    /// <summary>
    /// A loot LogMessage row. Null when the row is not loot for this zone (the new item rows count in Eureka only), so
    /// the caller carries on with its other handling.
    /// </summary>
    public RowResult? Row(Guid visit, uint row, Func<int, int?> parameter, bool inEureka, long monoMs)
    {
        if (LogNotices.IsPacketLootRow(row) && !inEureka)
            return null;
        if (LogNotices.Loot(row, parameter) is not { } loot)
            return null;
        return new RowResult(pairing.Records(LootPairing.Route.Structured, visit, loot.ItemId, loot.Quantity, monoMs),
            loot.ItemId, loot.Quantity);
    }

    /// <summary>
    /// A loot channel chat line. Only the local player's own line counts (the game's source tag decides; a party member's
    /// line, or an own line in a form the text rules refuse, gives null). Null when refused or when the row route already
    /// recorded the pickup.
    /// </summary>
    public (uint ItemId, uint? Quantity)? Chat(Guid visit, bool sourceIsLocal, IReadOnlyList<uint> itemLinks, string text,
        string? itemName, bool englishClient, string? ownName, long monoMs)
    {
        if (!sourceIsLocal)
            return null;
        var lootText = OwnNameLoot.OwnLine(true, text, ownName) ?? text;
        if (LootChatNotice.Read(itemLinks, lootText, itemName, englishClient) is not { } found)
            return null;
        return pairing.Records(LootPairing.Route.Fallback, visit, found.ItemId, found.Quantity, monoMs) ? found : null;
    }
}
