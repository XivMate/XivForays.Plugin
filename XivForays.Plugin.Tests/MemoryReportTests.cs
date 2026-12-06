using System;
using System.Collections.Generic;
using System.Threading;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Job 1756M: the 10-minute memory self-report.</summary>
public class MemoryReportTests
{
    private static MemorySample Sample(long priv) => new(100 << 20, 120 << 20, 200 << 20, 50 << 20, 10 << 20, priv, 8L << 30, 250, 5000, 10, 2);

    [Fact]
    public void A_report_names_managed_native_and_the_change_since_the_first_one()
    {
        long priv = 100L << 30;
        var lines = new List<string>();
        using var report = new MemoryReport("XivForays", lines.Add, () => "extra", () => Sample(priv));
        report.Report();
        priv += 2L << 30;
        var second = report.Report();
        Assert.Equal(2, lines.Count);
        Assert.Contains("process private 104448 MB (+2048 since first report)", second);
        Assert.Contains("native estimate 104248 MB", second);
        Assert.EndsWith("; extra", second);
        Assert.DoesNotContain("—", second);
    }

    [Fact]
    public void Start_reports_at_once_then_per_interval_and_stops_on_dispose()
    {
        var lines = new List<string>();
        var report = new MemoryReport("XivForays", m => { lock (lines) lines.Add(m); }, read: () => Sample(1L << 30));
        report.Start(50);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            lock (lines) if (lines.Count >= 3) break;
            Thread.Sleep(10);
        }
        report.Dispose();
        int n;
        lock (lines) n = lines.Count;
        Assert.True(n >= 3, "lines: " + n);
        Thread.Sleep(250);
        lock (lines) Assert.Equal(n, lines.Count);
    }

    [Fact]
    public void A_real_reading_is_sane()
    {
        var s = MemorySample.Read();
        Assert.True(s.Private > 0 && s.WorkingSet > 0 && s.Threads > 0 && s.ManagedCommitted > 0);
    }
}
