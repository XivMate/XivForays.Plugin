using System;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Kind 10 <c>chainEvent</c>: 1 the "EXP chain #n" notice, 2 the chain ended (field work P2).</summary>
internal static class ChainEvents
{
    public const byte Notice = 1, End = 2;

    /// <summary>Kind 10 <c>chainEndCause</c>: 1 timed out, 2 the maximum chain was reached and then expired, 3 the visit changed while a chain ran.</summary>
    public const byte TimedOut = 1, MaximumExpired = 2, VisitChanged = 3;
}

/// <summary>The raw values behind one chain end (dev debug line only): numbers only.</summary>
internal readonly record struct ChainEndTrace(
    byte Cause, uint? Number, float LastRemaining, float LastMax, long LastRunningMs, long SeenEndedMs, long EndAtMs);

/// <summary>
/// Chain end (field work P2, job 2356P). Fed with the chain timer (UIState.Chain.RemainingTime / MaxTime) on each
/// signal sample and with every chain notice. The chain counts as running while the timer reads above
/// <see cref="FieldworkRows.ChainEndedAtSeconds"/>; the end is the first sample where it no longer runs after it ran.
/// The end time is the last running sample's time plus its remaining seconds, never later than the sample (or notice)
/// that saw the end, so it is close to exact even with a 1 s sample interval. A notice with a lower number than the
/// last one (or chain #1 after chain #1) while the timer ran means the old chain ended between two samples; that end is
/// recorded before the new chain. Pure (no Dalamud types) so it can be tested.
/// </summary>
internal sealed class ChainEndDetector
{
    private Observation? lastRunning;
    private float lastRemaining, lastMax;
    private uint? number;
    private bool maximum;

    /// <summary>The visit the detector is following (Guid.Empty before the first sample or notice).</summary>
    public Guid VisitId { get; private set; }

    /// <summary>True while the last timer sample saw a running chain.</summary>
    public bool Running => lastRunning != null;

    /// <summary>The raw values of the last end produced (dev debug line).</summary>
    public ChainEndTrace? LastTrace { get; private set; }

    public static bool IsRunning(float remaining) => float.IsFinite(remaining) && remaining > FieldworkRows.ChainEndedAtSeconds;

    /// <summary>One timer sample. Returns the chain end record (kind 10, chainEvent 2) when this sample saw the end.</summary>
    public Observation? Sample(Observation context, float remaining, float max)
    {
        var moved = Follow(context.VisitId);
        if (IsRunning(remaining))
        {
            lastRunning = context;
            lastRemaining = remaining;
            lastMax = float.IsFinite(max) ? max : 0;
            return moved;
        }

        if (moved != null || lastRunning == null)
            return moved;
        return End(context, maximum ? ChainEvents.MaximumExpired : ChainEvents.TimedOut, context.ObservedAtMs);
    }

    /// <summary>
    /// A chain notice (the structured row or the English fallback; <paramref name="secondsLeft"/> 0 = maximum chain,
    /// null when unknown). Returns the end of the previous chain when this notice starts a new one.
    /// </summary>
    public Observation? Notice(Observation context, uint chainNumber, uint? secondsLeft)
    {
        var ended = Follow(context.VisitId);
        if (ended == null && lastRunning != null && number is { } previous &&
            (chainNumber < previous || chainNumber == 1 && previous == 1))
        {
            ended = End(context, maximum ? ChainEvents.MaximumExpired : ChainEvents.TimedOut, context.ObservedAtMs);
            // The new chain runs from this notice on; the next sample refreshes the timer values.
            lastRunning = context;
            lastRemaining = secondsLeft is > 0 ? secondsLeft.Value : lastMax;
        }

        number = chainNumber;
        maximum |= secondsLeft == 0 || chainNumber >= FieldworkRows.MaxChain;
        return ended;
    }

    /// <summary>The visit changed (zone change): the running chain's end (cause 3), else null. The detector then follows the new visit.</summary>
    public Observation? Follow(Guid visit)
    {
        if (visit == VisitId)
            return null;
        var ended = lastRunning is { } last ? End(last, ChainEvents.VisitChanged, last.ObservedAtMs) : null;
        Clear();
        VisitId = visit;
        return ended;
    }

    public void Clear()
    {
        lastRunning = null;
        lastRemaining = lastMax = 0;
        number = null;
        maximum = false;
        VisitId = Guid.Empty;
    }

    private Observation End(Observation context, byte cause, long seenMs)
    {
        var last = lastRunning!;
        var estimate = last.ObservedAtMs + (long)Math.Round(Math.Max(0, lastRemaining) * 1000.0);
        var endAt = Math.Max(last.ObservedAtMs, Math.Min(estimate, seenMs));
        LastTrace = new ChainEndTrace(cause, number, lastRemaining, lastMax, last.ObservedAtMs, seenMs, endAt);
        var record = context with
        {
            Kind = ObservationKind.Chain,
            ObservedAtMs = endAt,
            ChainEvent = ChainEvents.End,
            ChainEndCause = cause,
            ChainNumber = number,
            ChainSecondsLeft = null
        };
        lastRunning = null;
        lastRemaining = lastMax = 0;
        number = null;
        maximum = false;
        return record;
    }
}
