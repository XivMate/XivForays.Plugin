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
    /// <param name="ChatOrdinal">When the chat line recorded the pickup first: that record's notice ordinal (null when unknown).</param>
    internal readonly record struct RowResult(bool Record, uint ItemId, uint Quantity, long? ChatOrdinal = null);

    /// <summary>Personal pickup rows are independent of the zone's rules for linking them to kills.</summary>
    public RowResult? Row(Guid visit, uint row, Func<int, int?> parameter, uint territory, long monoMs)
    {
        if (!ForayZones.IsForayTerritory(territory) || ForayZones.IsBozjaField(territory))
            return null;
        var read = ForayZones.IsOccultCrescent(territory) && LogNotices.IsOccultPayRow(row)
            ? LogNotices.OccultPay(row, parameter) : LogNotices.Loot(row, parameter);
        if (read is not { } loot)
            return null;
        var record = pairing.Records(LootPairing.Route.Structured, visit, loot.ItemId, loot.Quantity, monoMs, out var chatOrdinal);
        return new RowResult(record, loot.ItemId, loot.Quantity, chatOrdinal);
    }

    /// <summary>
    /// The chat route made a record: tell the pairing its notice ordinal, so an item row that arrives after the chat line
    /// can enrich that record (the row's kill link, FATE id and row id) before it leaves the burst hold.
    /// </summary>
    public void NoteChatRecord(Guid visit, uint itemId, uint? quantity, long ordinal) =>
        pairing.NoteOrdinal(LootPairing.Route.Fallback, visit, itemId, quantity, ordinal);

    /// <summary>What a loot chat line came to: not taken, taken as a pickup, or the same pickup the row route already recorded.</summary>
    internal enum ChatOutcome : byte
    {
        Refused,
        Taken,
        Paired
    }

    internal readonly record struct ChatResult(ChatOutcome Outcome, uint ItemId, uint? Quantity);

    /// <summary>
    /// A loot channel chat line. Only the local player's own line counts (the game's source tag decides; a party member's
    /// line, or an own line in a form the text rules refuse, is Refused). Paired when the row route already
    /// recorded the pickup. The outcome is explicit because the pairing also prunes expired tokens, so a count never says which.
    /// </summary>
    public ChatResult Chat(Guid visit, bool sourceIsLocal, IReadOnlyList<uint> itemLinks, string text,
        string? itemName, string? ownName, long monoMs)
    {
        var read = ReadChat(sourceIsLocal, itemLinks, text, itemName, ownName);
        if (read.Outcome != ChatOutcome.Taken ||
            pairing.Records(LootPairing.Route.Fallback, visit, read.ItemId, read.Quantity, monoMs))
            return read;
        return read with { Outcome = ChatOutcome.Paired };
    }

    /// <summary>Shared text rules before each route pairs the pickup with a row.</summary>
    public static ChatResult ReadChat(bool sourceIsLocal, IReadOnlyList<uint> itemLinks, string text,
        string? itemName, string? ownName)
    {
        var refused = new ChatResult(ChatOutcome.Refused, 0, null);
        if (!sourceIsLocal)
            return refused;
        var lootText = OwnNameLoot.OwnLine(true, text, ownName) ?? text;
        if (LootChatNotice.Read(itemLinks, lootText, itemName) is not { } found)
            return refused;
        return new ChatResult(ChatOutcome.Taken, found.ItemId, found.Quantity);
    }
}
