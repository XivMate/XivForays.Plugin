using System;
using System.Collections.Generic;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>What was typed after /xivforays. Only what this build can do is here, so <c>Plugin.OnCommand</c>, which answers each of them, does not compile when one has no answer.</summary>
internal enum PluginCommand : byte
{
    /// <summary>Nothing typed: the main window.</summary>
    Main,
    /// <summary>A word no command knows.</summary>
    Unknown,
    Config,
    Checklist,
    Mark,
    Tracker,
#if XIVFORAYS_OWN
    // A typed note can hold any player's name, and a name the plugin does not know stays in it: never in the friends' build.
    Quest,
#endif
#if XIVFORAYS_DEV
    Observer,
#endif
}

/// <summary>The commands of this build: one list for reading what was typed, for the help and for the answer to a wrong word.</summary>
internal static class PluginCommands
{
    /// <summary>Each command with what is typed after its word, and its help. With nothing after it, the word has to stand alone.</summary>
    public static readonly IReadOnlyList<(PluginCommand Command, string Word, string After, string Help)> Known =
    [
        (PluginCommand.Config, "config", "", "opens the settings."),
        (PluginCommand.Checklist, "checklist", "", "opens Data capturing 1 to 60."),
        (PluginCommand.Mark, FieldMark.Verb, "<experiment> <step>",
            $"records a field test mark (two whole numbers, {FieldworkRows.MarkMin} to {FieldworkRows.MarkMax}) while recording."),
        (PluginCommand.Tracker, "tracker", "", "opens the live tracker."),
#if XIVFORAYS_OWN
        (PluginCommand.Quest, QuestNote.Verb, "<note>", "records a short quest note while recording. " + QuestNote.Hint),
#endif
#if XIVFORAYS_DEV
        (PluginCommand.Observer, "observer", "[on|off]", "reports or sets the local observer state."),
#endif
    ];

    public static PluginCommand Read(string? args)
    {
        var words = (args ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return PluginCommand.Main;
        foreach (var known in Known)
            if (known.Word.Equals(words[0], StringComparison.OrdinalIgnoreCase) && (words.Length == 1 || known.After.Length > 0))
                return known.Command;
        return PluginCommand.Unknown;
    }

    public static string Help => string.Join(" ", Known.Select(k => $"{Typed(k.Word, k.After)} {k.Help}").Prepend("Open XivForays main window."));

    /// <summary>The one local chat line after a word no command knows.</summary>
    public static string UnknownReply => "XivForays: no such command. There is " + string.Join(", ", Known.Select(k => Typed(k.Word, k.After))) + ".";

    private static string Typed(string word, string after) => ("/xivforays " + word + " " + after).TrimEnd();
}
