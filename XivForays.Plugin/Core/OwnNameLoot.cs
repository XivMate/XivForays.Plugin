using System;
using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The English item loot chat line of the local player in every name form (job 1432L). The game writes "You obtain ...",
/// but a client whose chat shows the player's own name (a name display setting, or another plugin that rewrites "You"
/// into the name when the line is formatted) writes "[own name] obtains ...", with the name in one of the game's display
/// forms: full name ("First Last"), surname abbreviated ("First L."), forename abbreviated ("F. Last") or initials
/// ("F. L."). Such a client recorded gil (a LogMessage row) and no item, because the item pickup has no LogMessage row and
/// the chat fallback took only "You obtain ". The caller still requires the loot channel from the local player; the name
/// is compared in memory only and never stored or sent. Dependency-free for tests.
/// </summary>
internal static class OwnNameLoot
{
    private const string YouObtain = "You obtain ";
    private static readonly string[] Verbs = [" obtains ", " obtain "];

    /// <summary>
    /// The chat fallback's decision for one loot channel line: the line as "You obtain ..." only when the game tagged it as
    /// the local player's own (the chat source tag) and its text is "You obtain ..." or an own name form; else null. The
    /// source tag is what separates our pickup from a party member's whose abbreviated name or initials equal ours: the
    /// game sets it from the acting entity, not from the text.
    /// </summary>
    public static string? OwnLine(bool sourceIsLocalPlayer, string text, string? ownName) =>
        sourceIsLocalPlayer ? Normalize(text, ownName) : null;

    /// <summary>
    /// The line as "You obtain ..." when it is the local player's own pickup line ("You obtain ..." or "[own name form]
    /// obtains ..."), else null. Another player's name, or a name form that is not the local player's, gives null.
    /// </summary>
    public static string? Normalize(string text, string? ownName)
    {
        // A non-breaking space (Lumina extracts its payload as U+00A0) counts as a space, in the line and in the name.
        text = Spaces(text);
        if (text.StartsWith(YouObtain, StringComparison.Ordinal))
            return text;
        if (string.IsNullOrWhiteSpace(ownName))
            return null;
        var forms = NameForms(ownName);
        foreach (var verb in Verbs)
        {
            var at = text.IndexOf(verb, StringComparison.Ordinal);
            if (at <= 0)
                continue;
            // Icon glyphs the game can put before a name (party slot, cross-world mark) are private-use characters.
            var subject = SkipLeadingIcons(text[..at]);
            foreach (var form in forms)
                if (string.Equals(subject, form, StringComparison.Ordinal))
                    return YouObtain + text[(at + verb.Length)..];
        }

        return null;
    }

    /// <summary>The game's four display forms of a two-part name; any other shape gives only the name as written.</summary>
    public static IReadOnlyList<string> NameForms(string ownName)
    {
        var name = Spaces(ownName).Trim();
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

    private static string Spaces(string value) => value.Replace(' ', ' ').Replace(' ', ' ');

    private static string SkipLeadingIcons(string value)
    {
        var i = 0;
        while (i < value.Length && (value[i] is >= '' and <= '' || char.IsWhiteSpace(value[i])))
            i++;
        return value[i..];
    }
}
