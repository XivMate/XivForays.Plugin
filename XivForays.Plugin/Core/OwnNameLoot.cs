using System;
using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The English item loot chat line of the local player in every name form (job 1432L). The game writes "You obtain ...",
/// but a client whose chat shows the player's own name (a name display setting, or another plugin that rewrites "You"
/// into the name) writes "[own name] obtains ...", with the name in one of the game's display forms: full name
/// ("First Last"), surname abbreviated ("First L."), forename abbreviated ("F. Last") or initials ("F. L."). Such a client
/// recorded gil (a LogMessage row) and no item, because the item pickup has no LogMessage row and the chat fallback took
/// only "You obtain ". The caller still requires the loot channel from the local player; the name is compared in memory
/// only and never stored or sent. Dependency-free for tests.
/// </summary>
internal static class OwnNameLoot
{
    private const string YouObtain = "You obtain ";
    private const string Obtains = " obtains ";

    /// <summary>
    /// The line as "You obtain ..." when it is the local player's own pickup line ("You obtain ..." or "[own name form]
    /// obtains ..."), else null. Another player's name, or a name form that is not the local player's, gives null.
    /// </summary>
    public static string? Normalize(string text, string? ownName)
    {
        if (text.StartsWith(YouObtain, StringComparison.Ordinal))
            return text;
        var at = text.IndexOf(Obtains, StringComparison.Ordinal);
        if (at <= 0 || string.IsNullOrWhiteSpace(ownName))
            return null;
        var subject = text[..at];
        foreach (var form in NameForms(ownName))
            if (string.Equals(subject, form, StringComparison.Ordinal))
                return YouObtain + text[(at + Obtains.Length)..];
        return null;
    }

    /// <summary>The game's four display forms of a two-part name; any other shape gives only the name as written.</summary>
    public static IReadOnlyList<string> NameForms(string ownName)
    {
        var name = ownName.Trim();
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
            return [name];
        var (first, last) = (parts[0], parts[1]);
        return
        [
            $"{first} {last}",
            $"{first} {last[0]}.",
            $"{first[0]}. {last}",
            $"{first[0]}. {last[0]}."
        ];
    }
}
