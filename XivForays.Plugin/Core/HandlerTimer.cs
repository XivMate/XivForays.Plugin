using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// A cheap per-handler timing log: Measure(name, work) runs the work and, when it took more than the threshold
/// (2 ms by default), warns once per quiet period per handler, counting the slow runs it held back. Numbers only.
/// </summary>
internal sealed class HandlerTimer(Action<string> warn, double thresholdMs = 2.0, double quietSeconds = 10.0, Func<long>? clock = null,
    QuietSummary? quiet = null)
{
    private readonly Func<long> now = clock ?? Stopwatch.GetTimestamp;
    private readonly double frequency = clock is null ? Stopwatch.Frequency : 1000.0; // a test clock counts milliseconds
    private readonly Dictionary<string, (long Last, int Held, double Worst)> state = new();

    public void Measure(string name, Action work)
    {
        var start = now();
        try
        {
            work();
        }
        finally
        {
            Report(name, (now() - start) * 1000.0 / frequency);
        }
    }

    public void Report(string name, double ms)
    {
        if (ms <= thresholdMs)
            return;
        if (quiet is not null && !LogNotes.Full)
        {
            quiet.Slow(name, ms);
            return;
        }
        lock (state)
        {
            state.TryGetValue(name, out var s);
            var t = now();
            s.Worst = Math.Max(s.Worst, ms);
            if (s.Last != 0 && (t - s.Last) / frequency < quietSeconds)
            {
                s.Held++;
                state[name] = s;
                return;
            }

            warn($"[perf] {name} took {ms:0.0} ms (over {thresholdMs:0.#} ms)" +
                 (s.Held > 0 ? $"; {s.Held} more slow run(s) since the last line, worst {s.Worst:0.0} ms" : ""));
            state[name] = (t, 0, 0);
        }
    }

    /// <summary>A readable handler name: the declaring type and method of a delegate (a local function shows its parent).</summary>
    public static string NameOf(Delegate action)
    {
        var method = action.Method;
        var type = method.DeclaringType;
        while (type is { IsNested: true } && type.Name.Contains('<'))
            type = type.DeclaringType;
        var name = method.Name;
        var open = name.IndexOf('<');
        var close = name.IndexOf('>');
        if (open >= 0 && close > open)
            name = name.Substring(open + 1, close - open - 1);
        return (type?.Name ?? "?") + "." + name;
    }
}
