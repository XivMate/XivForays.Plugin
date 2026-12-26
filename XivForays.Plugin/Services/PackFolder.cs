#if XIVFORAYS_ROUTE
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// Reads the list of the zone, pack-&lt;zone&gt;.json, from %LOCALAPPDATA%\XivForays\drop-rolls (docs/SIGNS.md). Only reads. It has
/// no timer of its own: the overlay's tick asks, a worker looks at once in a new zone and then every 20 seconds, and reads the
/// file only when it is a new one. A file that is gone or broken leaves the last good list in place.
/// </summary>
internal sealed class PackFolder(string? folder = null)
{
    internal const long LookMs = 20_000;

    private readonly string root = folder ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XivForays", "drop-rolls");

    /// <param name="Written">Of the last file looked at, a broken one too, so it isn't read again every time.</param>
    private sealed record Look(uint Territory, bool Test, string Path, DateTime Written, HudPack? Pack, string Error);

    private Look? found; // Handed over by the worker.
    private int looking;
    private uint zone;
    private bool testing;
    private long nextLook;

    /// <summary>Why the newest file isn't used, or "".</summary>
    public string Error { get; private set; } = "";

    /// <summary>The newest sound list of this territory, or null. Main thread.</summary>
    /// <param name="test">pack-test-&lt;zone&gt;.json goes first where there is one.</param>
    public HudPack? Newest(uint territory, bool test, long tickMs)
    {
        if (zone != territory || testing != test)
        {
            (zone, testing) = (territory, test);
            nextLook = 0;
        }

        var last = Volatile.Read(ref found);
        if (last?.Territory != territory || last.Test != test)
            last = null;
        if (tickMs >= nextLook && CoverageFeed.ZoneName(territory) is { } name && Interlocked.Exchange(ref looking, 1) == 0)
        {
            nextLook = tickMs + LookMs;
            _ = Task.Run(() =>
            {
                try
                {
                    Volatile.Write(ref found, Read(territory, name, test, last));
                }
                finally
                {
                    Volatile.Write(ref looking, 0);
                }
            });
        }

        Error = last?.Error ?? "";
        return last?.Pack;
    }

    /// <summary>Tests: a worker is looking.</summary>
    internal bool Looking => Volatile.Read(ref looking) != 0;

    private Look? Read(uint territory, string name, bool test, Look? last)
    {
        try
        {
            var file = new FileInfo(Path.Combine(root, $"pack-{name}.json"));
            if (test && new FileInfo(Path.Combine(root, $"pack-test-{name}.json")) is { Exists: true } trial)
                file = trial;
            if (!file.Exists || last != null && last.Path == file.FullName && last.Written == file.LastWriteTimeUtc)
                return last;
            // Shared with a writer that puts a new file in its place meanwhile.
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var error = "too large";
            var read = ICoverageStore.ReadBounded(stream, HudPack.MaxBytes) is { } bytes ? HudPack.Read(bytes, territory, out error) : null;
            return new Look(territory, test, file.FullName, file.LastWriteTimeUtc, read ?? last?.Pack, read == null ? error : "");
        }
        catch (Exception)
        {
            return last; // Being replaced just now, or not readable: the next look tries again.
        }
    }
}
#endif
