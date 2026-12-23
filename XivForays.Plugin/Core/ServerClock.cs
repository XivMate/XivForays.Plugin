using System;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The server's clock against this PC's. The game keeps Eorzea time in step with the server, and one Eorzea second is
/// 7/144 of a real one, so the value moves in steps of about 50 ms. It lags the server's
/// packets by about half a second (measured on one PC), so it lines up two PCs to about a second and orders nothing. Framework.UtcTime cannot: it is the PC's own clock.
/// </summary>
internal static class ServerClock
{
    private const long DayMs = 86_400_000;

    /// <summary>Milliseconds to add to this PC's clock to get the server's. Null without a time, or more than a day apart.</summary>
    public static int? OffsetMs(long? eorzeaSeconds, long pcUnixMs)
    {
        if (eorzeaSeconds is not > 0 || eorzeaSeconds > long.MaxValue / 875)
            return null;
        var offset = eorzeaSeconds.Value * 875 / 18 - pcUnixMs;
        return offset is >= -DayMs and <= DayMs ? (int)offset : null;
    }
}
