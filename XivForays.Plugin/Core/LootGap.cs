using System;
using System.Text.Json;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// How long after a death its loot may come and still count as straight behind it, in the Bozjan Southern Front and Zadnor.
/// The one number is in Resources/loot-gap.json. The processing holds the same file, so both sides can be compared.
/// </summary>
internal static class LootGap
{
    public static long DirectUs { get; } = Load();

    /// <summary>0 for a file that is missing, unreadable or beyond the deaths a pickup looks back on: nothing is straight then.</summary>
    internal static long Read(System.IO.Stream? json)
    {
        if (json == null) return 0;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.GetProperty("directUs").GetInt64() is >= 0 and <= BozjaPickups.DeathUs and var us ? us : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static long Load()
    {
        using var stream = typeof(LootGap).Assembly.GetManifestResourceStream("loot-gap.json");
        return Read(stream);
    }
}
