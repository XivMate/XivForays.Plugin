using System.Globalization;
using System.Threading;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Numbers only, for the Debug tab (job 0022L-2): how many loot channel chat lines reached the plugin, how many it took as an
/// item or gil pickup, and how many it refused. Display only: never uploaded, never written to a file, no text and no ids.
/// </summary>
internal static class LootCounters
{
    private static long seen, taken, refused;

    public static void Seen() => Interlocked.Increment(ref seen);
    public static void Taken() => Interlocked.Increment(ref taken);
    public static void Refused() => Interlocked.Increment(ref refused);

    public static string Line() => string.Create(CultureInfo.InvariantCulture,
        $"Loot chat lines: seen {Interlocked.Read(ref seen)}, taken {Interlocked.Read(ref taken)}, refused {Interlocked.Read(ref refused)}");
}
