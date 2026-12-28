using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// What goes into dalamud.log. By default only errors, warnings that matter, start, stop, hooks and the memory line once an
/// hour. "Full notes in the log" (Debug tab) brings back the rest. Only the log: nothing recorded or sent depends on it.
/// </summary>
internal static partial class LogNotes
{
    public static volatile bool Full;
}

/// <summary>Slow runs and packet ledger alarms, counted while the log is quiet and told in one line with the hourly memory line.</summary>
internal sealed class QuietSummary(long everyMs = QuietSummary.Hour)
{
    /// <summary>A little under an hour, so that the ten minute timer doesn't slip to 70 minutes.</summary>
    public const long Hour = 59 * 60 * 1000 + 30 * 1000;

    public static readonly QuietSummary Shared = new();

    private readonly object gate = new();
    private readonly Dictionary<string, (int Runs, double Worst)> slow = new();
    private int alarms;
    private long? lastMs;

    public void Slow(string name, double ms)
    {
        lock (gate)
        {
            slow.TryGetValue(name, out var s);
            slow[name] = (s.Runs + 1, Math.Max(s.Worst, ms));
        }
    }

    public void Alarm()
    {
        lock (gate)
            alarms++;
    }

    /// <summary>Whether an hour has passed since the last yes (the first question is a yes).</summary>
    public bool Due(long nowMs)
    {
        lock (gate)
        {
            if (lastMs is { } last && nowMs - last < everyMs)
                return false;
            lastMs = nowMs;
            return true;
        }
    }

    /// <summary>What was held since the last time, and forgotten now. Null when nothing was.</summary>
    public string? Take()
    {
        lock (gate)
        {
            var parts = new List<string>();
            if (slow.Count > 0)
                parts.Add("slow since the last line: " + string.Join(", ", slow.OrderByDescending(s => s.Value.Worst).Select(s =>
                    string.Create(CultureInfo.InvariantCulture, $"{s.Key} {s.Value.Runs}x, worst {s.Value.Worst:0.0} ms"))));
            if (alarms > 0)
                parts.Add($"packet ledger alarm reports: {alarms}");
            slow.Clear();
            alarms = 0;
            return parts.Count == 0 ? null : string.Join("; ", parts);
        }
    }
}
