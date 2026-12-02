#if XIVFORAYS_DEV
using System;
using System.Globalization;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static class ObserverSeq
{
    public static long Next() => CaptureKey.Next();
    public static ObserverEvent Event() => ObserverEvent.Now(Next());
    public static long TickUs() => CaptureKey.TickUs();
    public static string Stamp() => string.Create(CultureInfo.InvariantCulture, $" seq={Next()} tick={TickUs()}");

    internal static void Reset() => CaptureKey.Reset();
}
#endif
