using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The item loot chat notice (job 0022L). The game sends an item pickup only as a chat line of the loot channel with an
/// item link; there is no LogMessage row for it, so this is the only route to an item loot record (kind 9). The first
/// release read only English text ("You obtain ..."), so a client in another language recorded gil (row 1258) and no
/// items. The decision is now: the loot channel, from the local player, with exactly one item link is an item pickup in
/// any language. The quantity is the number printed outside the item's name, else 1. Only the item id and the quantity
/// leave this class; no text is kept or sent. Dependency-free for tests.
/// </summary>
internal static partial class LootChatNotice
{
    /// <param name="englishClient">True when the game client language is English: the 0.0.0.21 rule exactly (the text must start
    /// "You obtain "). Any other client language takes a loot channel line with one item link by its channel.</param>
    public static (uint ItemId, uint? Quantity)? Read(IReadOnlyList<uint> itemLinks, string text, string? itemName, bool englishClient = false)
    {
        if (itemLinks.Count == 1 && itemLinks[0] != 0)
        {
            if (englishClient)
                return EnglishNotices.IsLoot(text) ? (itemLinks[0], EnglishNotices.LootQuantity(text)) : null;
            // Defensive for a client that reports another language but prints English: "You ..." that is not a pickup is refused.
            if (EnglishNotices.IsLoot(text))
                return (itemLinks[0], EnglishNotices.LootQuantity(text));
            if (text.StartsWith("You ", StringComparison.Ordinal))
                return null;
            return (itemLinks[0], Quantity(text, itemName) ?? 1);
        }

        if (itemLinks.Count == 0 && EnglishNotices.IsLoot(text) && EnglishNotices.GilAmount(text) is { } amount)
            return (FieldworkRows.GilItemId, amount);
        return null;
    }

    /// <summary>The first number in the text once the item's name is taken out (the name can hold digits).</summary>
    public static uint? Quantity(string text, string? itemName)
    {
        if (!string.IsNullOrEmpty(itemName))
            text = text.Replace(itemName, " ", StringComparison.OrdinalIgnoreCase);
        var match = Number().Match(text);
        if (!match.Success)
            return null;
        var digits = Separators().Replace(match.Value, "");
        return uint.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;
    }

    [GeneratedRegex(@"[0-9]+(?:[,.  ][0-9]{3})*", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    [GeneratedRegex(@"[,.  ]", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();
}
