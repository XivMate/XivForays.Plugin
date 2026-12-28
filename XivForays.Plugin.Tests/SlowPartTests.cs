using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class SlowPartTests
{
    [Fact]
    public void TheLineSaysThePartTheTimeAndTheCollector() =>
        Assert.Equal("[slow] draw, main window: 935 ms; collections meanwhile: gen0 2, gen1 1, gen2 1; paused by the collector: 610 ms",
            SlowPart.Line("draw, main window", 934.8, 2, 1, 1, 610.2));

    [Fact]
    public void OnlyASlowPartIsToldAndNotAgainAtOnce()
    {
        var lines = new List<string>();
        SlowPart.Warn = lines.Add;
        try
        {
            using (SlowPart.Draw("quick test part"))
            {
            }

            for (var i = 0; i < 2; i++)
                using (SlowPart.Tick("slow test part"))
                    Thread.Sleep((int)SlowPart.TickLimitMs + 30);
        }
        finally
        {
            SlowPart.Warn = null;
        }

        Assert.Single(lines, l => l.Contains("test part"));
    }
}
