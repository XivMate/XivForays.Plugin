#if XIVFORAYS_DEV
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Developer builds only: how long our packet hooks and message handlers, the wait for the record lock, the overlay and the object scans take,
/// which the scheduler's timing does not show. Numbers only.</summary>
internal static class HookMeter
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (long Runs, long Ticks, long Worst, int Slow, long Second, long InSecond, long WorstSecond)> Totals = [];

    public static long Start() => Stopwatch.GetTimestamp();

    public static void Stop(string name, long start)
    {
        var took = Stopwatch.GetTimestamp() - start;
        lock (Gate)
        {
            var t = Totals.GetValueOrDefault(name);
            var second = start / Stopwatch.Frequency;
            var inSecond = (second == t.Second ? t.InSecond : 0) + took;
            Totals[name] = (t.Runs + 1, t.Ticks + took, Math.Max(t.Worst, took), t.Slow + (took * 1000 > 2 * Stopwatch.Frequency ? 1 : 0),
                second, inSecond, Math.Max(t.WorstSecond, inSecond));
        }
    }

    /// <summary>One text for the ten-minute report, then it starts again: runs, total, worst run, most in one second, and runs over 2 ms.</summary>
    public static string Take()
    {
        lock (Gate)
        {
            static string Ms(long ticks) => (ticks * 1000.0 / Stopwatch.Frequency).ToString("0.0", CultureInfo.InvariantCulture);
            var text = string.Join(", ", Totals.OrderByDescending(t => t.Value.Ticks).Select(t =>
                $"{t.Key} {t.Value.Runs}x {Ms(t.Value.Ticks)} ms worst {Ms(t.Value.Worst)} worst second {Ms(t.Value.WorstSecond)} over2ms {t.Value.Slow}"));
            Totals.Clear();
            return text.Length == 0 ? "" : "hooks since the last report: " + text;
        }
    }
}
#endif
