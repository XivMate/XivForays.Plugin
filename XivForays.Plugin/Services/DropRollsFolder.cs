#if XIVFORAYS_ROUTE
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// Reads the loot roll counts of the zone from %LOCALAPPDATA%\XivForays\drop-rolls (docs/DROP_ROLLS.md). Only reads. It has
/// no timer of its own: the overlay's tick asks, a worker looks every 20 seconds and reads the file when it is a new one.
/// </summary>
internal sealed class DropRollsFolder
{
    private const long LookMs = 20_000;

    private sealed record Look(uint Territory, DateTime Written, DropRollsFile? File);

    private Look? found; // Handed over by the worker.
    private int looking;
    private uint zone;
    private long nextLook;

    /// <summary>The newest sound file of this territory, or null. Main thread.</summary>
    public DropRollsFile? Newest(uint territory, long tickMs)
    {
        if (zone != territory)
        {
            zone = territory;
            nextLook = 0;
        }

        var last = Volatile.Read(ref found);
        if (last?.Territory != territory)
            last = null;
        if (tickMs >= nextLook && CoverageFeed.ZoneName(territory) is { } name && Interlocked.Exchange(ref looking, 1) == 0)
        {
            nextLook = tickMs + LookMs;
            _ = Task.Run(() =>
            {
                try
                {
                    Volatile.Write(ref found, Read(territory, name, last));
                }
                finally
                {
                    Volatile.Write(ref looking, 0);
                }
            });
        }

        return last?.File;
    }

    private static Look? Read(uint territory, string name, Look? last)
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XivForays", "drop-rolls",
                $"drops-{name}.json");
            var file = new FileInfo(path);
            if (!file.Exists)
                return new Look(territory, default, null);
            if (last?.File != null && last.Written == file.LastWriteTimeUtc)
                return last;
            // Shared with a writer that puts a new file in its place meanwhile.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return ICoverageStore.ReadBounded(stream, DropRollsFile.MaxBytes) is { } bytes && DropRollsFile.Read(bytes, territory) is { } read
                ? new Look(territory, file.LastWriteTimeUtc, read) : last;
        }
        catch (Exception)
        {
            return last; // Being replaced just now, or not readable: the next look tries again, and an old file shows nothing.
        }
    }
}
#endif
