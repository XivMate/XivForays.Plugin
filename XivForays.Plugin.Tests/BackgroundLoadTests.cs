using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class BackgroundLoadTests
{
    private static async Task<string?> Until(BackgroundLoad<string> load, long now, Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            if (load.Get(now) is { } result) return result;
            await Task.Delay(10);
        }
        return load.Get(now);
    }

    [Fact]
    public async Task AFailedReadIsTriedAgainAndToldOnce()
    {
        int runs = 0, told = 0;
        var load = new BackgroundLoad<string>(_ => Interlocked.Increment(ref runs) < 3 ? throw new IOException() : "lines", ex =>
        {
            Assert.IsType<IOException>(ex);
            told++;
        });
        Assert.Null(await Until(load, 0, () => told == 1));
        Assert.Null(load.Get(BackgroundLoad<string>.FirstRetryMs - 1));
        Assert.Equal(1, runs);
        // The second failure waits twice as long. Its time counts from when it is seen.
        Assert.Null(load.Get(BackgroundLoad<string>.FirstRetryMs));
        await Until(load, BackgroundLoad<string>.FirstRetryMs, () => Volatile.Read(ref runs) == 2);
        await Task.Delay(100);
        Assert.Null(load.Get(BackgroundLoad<string>.FirstRetryMs));
        Assert.Null(load.Get(3 * BackgroundLoad<string>.FirstRetryMs - 1));
        Assert.Equal(2, runs);
        Assert.Equal("lines", await Until(load, 3 * BackgroundLoad<string>.FirstRetryMs, () => false));
        Assert.Equal((3, 1), (runs, told));
    }

    [Fact]
    public async Task AStopEndsTheReadWithoutAWarningAndTheNextUseStartsAgain()
    {
        var runs = 0;
        var load = new BackgroundLoad<string>(stop =>
        {
            if (Interlocked.Increment(ref runs) > 1) return "lines";
            stop.WaitHandle.WaitOne();
            stop.ThrowIfCancellationRequested();
            return "never";
        }, _ => Assert.Fail("told"));
        Assert.Null(await Until(load, 0, () => Volatile.Read(ref runs) == 1));
        load.Stop();
        Assert.Equal("lines", await Until(load, 1, () => false));
        load.Stop();
        Assert.Equal("lines", load.Get(2));
        Assert.Equal(2, runs);
    }
}
