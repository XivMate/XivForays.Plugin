#if XIVFORAYS_DEV
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum ObserverTrigger { Periodic, OwnKill, PartyKill, Loot, Exp, OwnKo, PartyKo }

internal sealed class ObserverThrottle
{
    private readonly long[] next = new long[Enum.GetValues<ObserverTrigger>().Length];

    public bool Take(ObserverTrigger trigger, long now)
    {
        ref var due = ref next[(int)trigger];
        if (now < due)
            return false;
        due = now + (trigger == ObserverTrigger.Periodic ? 1000 : 100);
        return true;
    }

    public void Clear() => Array.Clear(next);
}

internal sealed class ObserverPartyIndex
{
    // Local player is always zero. Content IDs are used in memory only.
    private readonly Dictionary<ulong, int> indices = new();

    public int? Get(ulong contentId)
    {
        if (contentId == 0)
            return null;
        if (!indices.TryGetValue(contentId, out var index))
            indices.Add(contentId, index = indices.Count + 1);
        return index;
    }
}

internal readonly record struct ObserverObject(ulong Id, uint Base, byte Kind, uint? NameId,
    float X, float Y, float Z, byte? Level, uint? Hp, byte? Claim = null);

internal sealed class ObserverObjectDiff
{
    private Dictionary<ulong, ObserverObject> previous = new();
    private Dictionary<ulong, ObserverObject> current = new();

    public void Add(ObserverObject sample) => current[sample.Id] = sample;

    public void Finish(Action<ObserverObject, bool> edge, Action<ObserverObject, ObserverObject>? hpTransition = null)
    {
        foreach (var (id, item) in previous)
            if (!current.TryGetValue(id, out var other) || !SameIdentity(other, item))
                edge(item, false);
        foreach (var (id, item) in current)
            if (!previous.TryGetValue(id, out var other) || !SameIdentity(other, item))
                edge(item, true);
            else if (item.Hp.HasValue && other.Hp.HasValue && (item.Hp == 0) != (other.Hp == 0))
                hpTransition?.Invoke(other, item);
        (previous, current) = (current, previous);
        current.Clear();
    }

    private static bool SameIdentity(ObserverObject a, ObserverObject b) =>
        a.Base == b.Base && a.Kind == b.Kind && a.NameId == b.NameId;

    public void Clear()
    {
        current.Clear();
        previous.Clear();
    }
}

internal readonly record struct ObserverAlias(string Name, string Replacement);

internal static partial class ObserverChat
{
    // Only these fixed words, numbers, placeholders and punctuation can reach disk. Free text can contain a player
    // outside the visible object table, so withhold the whole line's words when its template cannot be confirmed.
    private const string Person = @"(?:<player>|<other>|<party:[0-9]+>)";
    private const string Actor = "(?:" + Person + "|<redacted>)";
    private const string Amount = @"[0-9][0-9,]*";

    [GeneratedRegex(@"\A(?:You (?:are defeated[.!]|discover a treasure coffer!|gain " + Amount +
        @"(?:\(\+[0-9]+%\))? (?:elemental )?(?:experience points|EXP)[.!]|(?:defeat|obtain) " + Actor +
        @"[.!])|" + Actor + @" defeats? " + Actor + @"[.!]|EXP chain #[0-9]+! Chain expires in [0-9]+ seconds\.|" +
        @"Maximum chain \([0-9]+\) achieved!)\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeTemplate();

    [GeneratedRegex(Person + @"|[0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex SafeFragments();

    public static string Sanitize(string text, IReadOnlyList<ObserverAlias> aliases)
    {
        var redacted = RedactKnown(text, aliases);
        if (SafeTemplate().IsMatch(redacted))
            return redacted;

        var safe = new StringBuilder("<redacted>");
        foreach (Match match in SafeFragments().Matches(redacted))
            safe.Append(' ').Append(match.ValueSpan);
        return safe.ToString();
    }

    internal static string RedactKnown(string text, IReadOnlyList<ObserverAlias> aliases)
    {
        var result = new StringBuilder(text.Length);
        for (var pos = 0; pos < text.Length;)
        {
            ObserverAlias? match = null;
            if (pos == 0 || !NamePart(text[pos - 1]))
            {
                foreach (var alias in aliases)
                {
                    var end = pos + alias.Name.Length;
                    if (alias.Name.Length <= (match?.Name.Length ?? 0) || end > text.Length ||
                        (end < text.Length && NamePart(text[end])) ||
                        !text.AsSpan(pos, alias.Name.Length).Equals(alias.Name, StringComparison.OrdinalIgnoreCase))
                        continue;
                    match = alias;
                }
            }

            if (match is { } name)
            {
                result.Append(name.Replacement);
                pos += name.Name.Length;
            }
            else
            {
                result.Append(text[pos++]);
            }
        }

        return result.ToString();
    }

    private static bool NamePart(char value) => char.IsLetterOrDigit(value) || value is '-' or '\'' or '_' or '\u2019'
        || char.GetUnicodeCategory(value) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
}
#endif
