using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Fallback for a local loot notice. One item link supplies the ID on every client.
/// Text can supply a quantity or reject a recognizable non-pickup. A linkless gil
/// fallback still needs the exact receipt format.
/// </summary>
internal static partial class LootChatNotice
{
    public static (uint ItemId, uint? Quantity)? Read(IReadOnlyList<uint> itemLinks, string text, string? itemName)
    {
        if (itemLinks.Count == 1 && itemLinks[0] != 0)
        {
            if (EnglishNotices.IsLoot(text))
                return (itemLinks[0], EnglishNotices.LootQuantity(text));
            // OwnNameLoot already normalized accepted own-name forms. Keep rejecting
            // other subjects and non-pickups such as discards and lot rolls.
            if (text.StartsWith("You ", StringComparison.Ordinal) || text.StartsWith("Your ", StringComparison.Ordinal) ||
                text.Contains(" obtains ", StringComparison.Ordinal) || text.Contains(" obtain ", StringComparison.Ordinal))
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
