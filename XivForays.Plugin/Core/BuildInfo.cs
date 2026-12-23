using System;
using System.Globalization;
using System.Reflection;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Job 1240L: the build identity stamped on every upload batch envelope as numbers only (<c>buildCommit</c>: the first
/// 8 hex digits of the git commit as a number, 0 when unknown; <c>buildDev</c>: true for a developer build). All records
/// of a batch share its BatchId and the server keeps the envelope on the batch's first document, so each stored record
/// says which exact build made it, not only the version number (a dev build shares the number of the release before it).
/// </summary>
internal static class BuildInfo
{
    public static uint Commit { get; } = ParseCommit(
        typeof(BuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    public static bool Dev { get; } =
#if XIVFORAYS_DEV
        true;
#else
        false;
#endif

    /// <summary>The commit in "0.0.0.27+abc12345" or "0.0.0.27+0-abc12345-dirty" style versions; 0 when none can be read.</summary>
    public static uint ParseCommit(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion)) return 0;
        var plus = informationalVersion.IndexOf('+');
        if (plus < 0) return 0;
        foreach (var part in informationalVersion[(plus + 1)..].Split('-', '.'))
        {
            var hex = part.StartsWith('g') ? part[1..] : part;
            if (hex.Length >= 7 && hex.Length <= 40 &&
                uint.TryParse(hex.AsSpan(0, 8 > hex.Length ? hex.Length : 8), NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out var value))
                return value;
        }
        return 0;
    }
}
