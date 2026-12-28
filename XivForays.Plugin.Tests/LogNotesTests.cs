namespace XivForays.Plugin.Tests;

using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using Settings = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

public class LogNotesTests
{
    [Fact]
    public void Full_notes_are_off_unless_ticked()
    {
        Assert.False(new Settings().FullLogNotes);
        Assert.False(LogNotes.Full);
    }

    [Fact]
    public void Quiet_holds_slow_runs_and_alarms_for_one_line()
    {
        long clock = 0;
        var lines = new List<string>();
        var held = new QuietSummary();
        var timer = new HandlerTimer(lines.Add, clock: () => clock, quiet: held);
        timer.Report("A.Tick", 1.0);
        Assert.Null(held.Take());
        for (var i = 0; i < 100; i++)
        {
            clock += 11_000;
            timer.Report("A.Tick", 3.0 + i % 5);
        }
        held.Alarm();
        Assert.Empty(lines);
        Assert.Equal("slow since the last line: A.Tick 100x, worst 7.0 ms; packet ledger alarm reports: 1", held.Take());
        Assert.Null(held.Take());
    }

    [Fact]
    public void The_line_comes_once_an_hour()
    {
        var held = new QuietSummary();
        // The memory report reads every ten minutes; three hours of it.
        var written = Enumerable.Range(0, 19).Where(i => held.Due(i * MemoryReport.IntervalMs)).ToArray();
        Assert.Equal([0, 6, 12, 18], written);
    }
}
