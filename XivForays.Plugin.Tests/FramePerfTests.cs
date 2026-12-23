using System;
using System.Collections.Generic;
using System.IO;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Job 1350F: the handler timing log and the off-thread file appends.</summary>
public class FramePerfTests
{
    [Fact]
    public void A_handler_under_two_ms_is_silent_and_a_slow_one_is_named_once_per_quiet_period()
    {
        long clock = 1000;
        var lines = new List<string>();
        var timer = new HandlerTimer(lines.Add, clock: () => clock);
        timer.Measure("Fast.Tick", () => clock += 1);
        Assert.Empty(lines);
        for (var i = 0; i < 4; i++)
            timer.Measure("Slow.Tick", () => clock += 6);
        var line = Assert.Single(lines);
        Assert.Contains("Slow.Tick took 6.0 ms", line);
        clock += 11_000;
        timer.Measure("Slow.Tick", () => clock += 8);
        Assert.Equal(2, lines.Count);
        Assert.Contains("3 more slow run(s)", lines[1]);
        Assert.Contains("worst 8.0 ms", lines[1]);
    }

    [Fact]
    public void Handler_names_are_readable()
    {
        Action a = NameProbe.Instance.Run;
        Assert.Equal("NameProbe.Run", HandlerTimer.NameOf(a));
    }

#if XIVFORAYS_DEV
    [Fact]
    public void Appends_land_in_order_on_a_worker_thread()
    {
        var path = Path.Combine(Path.GetTempPath(), "frame-perf-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            for (var i = 0; i < 200; i++)
                LineAppender.Append(path, i + Environment.NewLine);
            Assert.True(LineAppender.Flush());
            var lines = File.ReadAllLines(path);
            Assert.Equal(200, lines.Length);
            Assert.Equal("0", lines[0]);
            Assert.Equal("199", lines[^1]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RotationCountsUtf8BytesAndRecreatesTheHeader()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            LineAppender.Write(path, "é", "H", 4);
            LineAppender.Write(path, "12", "H", 4);
            Assert.Equal("Hé", File.ReadAllText(path + ".1"));
            Assert.Equal("H12", File.ReadAllText(path));
            LineAppender.Write(path, "34", "H", 4);
            Assert.Equal("H12", File.ReadAllText(path + ".1"));
            Assert.Equal("H34", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".1");
        }
    }
#endif

    private sealed class NameProbe
    {
        public static readonly NameProbe Instance = new();
        public void Run() { }
    }
}
