using System;
using System.Collections.Generic;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// What the game's own files let NPCs say, and the names of its NPCs. A spoken line is stored with its text only when these files
/// hold that text word for word, so no line with a player's name in it can leave. Only hashes of the texts stay in memory.
/// </summary>
internal sealed class GameLines(IReadOnlySet<ulong> lines, IReadOnlySet<string> speakers)
{
    public IReadOnlySet<string> Speakers { get; } = speakers;
    public int Count => lines.Count;

    public static GameLines Of(IEnumerable<string> lines, params string[] speakers) =>
        new(lines.Select(Hash).OfType<ulong>().ToHashSet(), QuestCapture.SpeakerNames(speakers));

    /// <summary>
    /// The text that may be stored, or null. A line of the game's files is stored as it is: replacing a word in it that happens
    /// to be part of a name would give that name away. Else the own name may be the only thing that the files do not have.
    /// </summary>
    public string? Storable(string text, string ownName)
    {
        if (Known(text)) return QuestCapture.CapDialogue(text);
        const string own = "<player>";
        if (string.IsNullOrWhiteSpace(ownName) || text.Contains(own, StringComparison.Ordinal)) return null;
        var redacted = QuestCapture.Redact(text, ownName, []);
        return redacted != text && Known(redacted.Replace(own, "")) ? QuestCapture.CapDialogue(redacted) : null;
    }

    private bool Known(string text) => Hash(text) is { } hash && lines.Contains(hash);

    // FNV-1a over the letters. Line breaks, spaces and soft hyphens differ between the files and the screen. A text without a letter is no text.
    internal static ulong? Hash(string text)
    {
        var hash = 14695981039346656037UL;
        var letters = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || c == '\u00AD') continue;
            letters |= char.IsLetter(c);
            hash = (hash ^ c) * 1099511628211UL;
        }
        return letters ? hash : null;
    }
}
