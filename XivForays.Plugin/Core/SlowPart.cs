using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Names the part of a draw or a tick that held a frame up: <c>using var _ = SlowPart.Draw("main window");</c>. Over the
/// limit, one log line with the time and what the garbage collector did meanwhile. A part that stays slow is told again
/// only after ten seconds. Parts inside each other each get their line. Costs two clock reads when nothing is slow.
/// </summary>
internal readonly struct SlowPart : IDisposable
{
    internal const double DrawLimitMs = 100;
    internal const double TickLimitMs = 50; // where Dalamud warns too, but without the job's name
    private const long QuietMs = 10_000;

    private static readonly Dictionary<string, long> told = new();

    /// <summary>Where the lines go. Null (tests, before the plugin is up): nowhere.</summary>
    internal static Action<string>? Warn { get; set; }

    private readonly string name;
    private readonly double limitMs;
    private readonly long start;
    private readonly int gen0, gen1, gen2;
    private readonly TimeSpan paused;

    private SlowPart(string name, double limitMs)
    {
        this.name = name;
        this.limitMs = limitMs;
        (gen0, gen1, gen2) = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
        paused = GC.GetTotalPauseDuration();
        start = Stopwatch.GetTimestamp();
    }

    internal static SlowPart Draw(string name) => new("draw, " + name, DrawLimitMs);

    internal static SlowPart Tick(string name) => new("tick, " + name, TickLimitMs);

    public void Dispose()
    {
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (ms <= limitMs || Warn is not { } warn)
            return;
        lock (told)
        {
            var now = Environment.TickCount64;
            if (told.TryGetValue(name, out var at) && now - at < QuietMs)
                return;
            told[name] = now;
        }

        warn(Line(name, ms, GC.CollectionCount(0) - gen0, GC.CollectionCount(1) - gen1, GC.CollectionCount(2) - gen2,
            (GC.GetTotalPauseDuration() - paused).TotalMilliseconds));
    }

    internal static string Line(string name, double ms, int gen0, int gen1, int gen2, double pausedMs) =>
        FormattableString.Invariant(
            $"[slow] {name}: {ms:0} ms; collections meanwhile: gen0 {gen0}, gen1 {gen1}, gen2 {gen2}; paused by the collector: {pausedMs:0} ms");
}
