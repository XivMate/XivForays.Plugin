using System;
using System.Diagnostics;
using System.Threading;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>One numeric capture session and sequence space for records and local observer events.</summary>
internal static class CaptureKey
{
    private static long sessionId = NewSession();
    private static long sequence;
    private static long start = Stopwatch.GetTimestamp();

    public static long SessionId => Interlocked.Read(ref sessionId);
#if XIVFORAYS_DEV
    /// <summary>The last number handed out. Reading it does not use one up.</summary>
    public static long Last => Interlocked.Read(ref sequence);
#endif
    public static long Next() => Interlocked.Increment(ref sequence);
    public static long TickUs() => Stopwatch.GetElapsedTime(Interlocked.Read(ref start)).Ticks / 10;

    /// <summary>Fill missing capture fields once, retaining keys copied from an event's context.</summary>
    public static Observation Stamp(Observation observation) =>
        observation is { CaptureSession: not null, CaptureSeq: not null, CaptureTickUs: not null }
            ? observation
            : observation with
            {
                CaptureSession = observation.CaptureSession ?? SessionId,
                CaptureSeq = observation.CaptureSeq ?? Next(),
                CaptureTickUs = observation.CaptureTickUs ?? TickUs()
            };

    // Tests call Reset only when no capture producers are running.
    internal static void Reset(long? session = null)
    {
        Interlocked.Exchange(ref sessionId, session is > 0 ? session.Value : NewSession());
        Interlocked.Exchange(ref sequence, 0);
        Interlocked.Exchange(ref start, Stopwatch.GetTimestamp());
    }

    private static long NewSession() => Random.Shared.NextInt64(1, long.MaxValue);
}
