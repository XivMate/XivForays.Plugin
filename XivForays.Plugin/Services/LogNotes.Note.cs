using Dalamud.Plugin.Services;

// The half that needs the game's log, kept out of Core so the tests can take Core alone.
namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static partial class LogNotes
{
    /// <summary>A note that is only for someone reading along.</summary>
    public static void Note(IPluginLog log, string line)
    {
        if (Full)
            log.Information(line);
    }
}
