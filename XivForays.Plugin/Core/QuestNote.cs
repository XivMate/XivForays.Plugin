#if XIVFORAYS_DEV
using System;
using System.Collections.Generic;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Why a quest note was or was not recorded.</summary>
internal enum QuestNoteOutcome : byte
{
    Recorded = 1, Empty = 2, NotRecording = 3, Failed = 4
}

/// <summary>A prepared note: the redacted text and whether the raw argument still held the literal target token.</summary>
internal readonly record struct QuestNoteText(string Text, bool HadTargetToken);

/// <summary>
/// Kind 31 quest note: "/xivforays quest &lt;free text&gt;". The text is kept as the plugin received it, except that
/// the local player name becomes &lt;player&gt;, any other player name the client can see (or the player target's name) becomes
/// &lt;other player&gt;, and the text is capped. A literal &lt;t&gt; is kept, so a live test shows whether the game expanded it.
/// Pure so it can be tested.
/// </summary>
internal static class QuestNote
{
    public const string Verb = "quest";
    public const string Usage = "/xivforays quest <short note, no player names>";
    public const string Hint = "Never type player names in a note: a name the plugin does not recognise is sent.";
    public const string TargetToken = "<t>";
    public const int TextLimit = 200;
    private const string TokenGuard = "\u0001\u0002\u0001";

    /// <summary>The note text after the verb: null when the arguments are not a quest command, else the trimmed rest (maybe empty).</summary>
    public static string? Parse(string? args)
    {
        var trimmed = (args ?? "").Trim();
        if (trimmed.Length < Verb.Length || !trimmed.StartsWith(Verb, StringComparison.OrdinalIgnoreCase))
            return null;
        if (trimmed.Length > Verb.Length && !char.IsWhiteSpace(trimmed[Verb.Length]))
            return null;
        return trimmed[Verb.Length..].Trim();
    }

    public static QuestNoteText Prepare(string note, string localName, IEnumerable<string> otherNames)
    {
        var had = note.Contains(TargetToken, StringComparison.OrdinalIgnoreCase);
        var guarded = note.Replace(TargetToken, TokenGuard, StringComparison.OrdinalIgnoreCase);
        var redacted = QuestCapture.Redact(guarded, localName, otherNames.Where(name => !string.IsNullOrWhiteSpace(name)));
        var text = Cap(redacted.Replace(TokenGuard, TargetToken, StringComparison.Ordinal));
        return new QuestNoteText(text, had);
    }

    private static string Cap(string text)
    {
        var length = TextLimit;
        if (text.Length <= length)
            return text;
        if (char.IsHighSurrogate(text[length - 1]))
            length--;
        foreach (var token in new[] { "<player>", "<other player>", TargetToken })
        {
            var start = text.LastIndexOf('<', length - 1);
            if (start >= 0 && start + token.Length > length && text.AsSpan(start).StartsWith(token, StringComparison.Ordinal))
                length = start;
        }
        return text[..length];
    }

    public static string Reply(QuestNoteOutcome outcome) => outcome switch
    {
        QuestNoteOutcome.Recorded => "XivForays: quest note recorded. " + Hint,
        QuestNoteOutcome.Empty => $"XivForays: quest note not recorded, use {Usage}. {Hint}",
        QuestNoteOutcome.NotRecording => "XivForays: quest note not recorded, not recording (sharing is off or this zone is not recorded)",
        _ => "XivForays: quest note not recorded"
    };
}
#endif
