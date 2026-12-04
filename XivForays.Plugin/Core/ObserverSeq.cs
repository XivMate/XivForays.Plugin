#if XIVFORAYS_DEV
using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static class ObserverSeq
{
    private static readonly long Start = Stopwatch.GetTimestamp();
    private static long sequence;

    public static long Next() => Interlocked.Increment(ref sequence);
    public static ObserverEvent Event() => ObserverEvent.Now(Next());
    public static long TickUs() => Stopwatch.GetElapsedTime(Start).Ticks / 10;
    public static string Stamp() => string.Create(CultureInfo.InvariantCulture, $" seq={Next()} tick={TickUs()}");

    internal static void Reset() => Interlocked.Exchange(ref sequence, 0);
}
#endif
