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
    byte Cause, uint? Number, float LastRemaining, float LastMax, long LastEvidenceMs, long SeenEndedMs, long EndAtMs,
    bool BoundarySupported);

/// <summary>
/// Chain end (field work P2, job 2356P). Fed with the chain timer (UIState.Chain.RemainingTime / MaxTime) on each
/// signal sample and with every chain notice. A chain is followed from its first evidence: a running timer sample
/// (above <see cref="FieldworkRows.ChainEndedAtSeconds"/>) or a chain notice. Each piece of evidence also updates the
/// estimated expiry: a sample's time plus its remaining seconds, or a notice's time plus its seconds left (the last
/// timer maximum when the notice gives none). The end is recorded:
/// <list type="bullet">
/// <item>on the first sample where the timer no longer runs after it ran (after a notice alone: once the estimated
/// expiry, or <see cref="FieldworkRows.ChainNoticeGraceMs"/> when there is none, has passed);</item>
/// <item>on a notice that starts a new chain (a lower number, or #1 after #1): the old chain ended between samples;</item>
/// <item>on a visit change: cause 3 while the chain could still run, else cause 1 or 2 at the estimated expiry.</item>
/// </list>
/// The end time is the estimated expiry, never earlier than the last evidence and never later than the moment that saw
/// the end. "Maximum" is only the structured signal (a notice with 0 seconds left). Pure so it can be tested.
/// </summary>
internal sealed class ChainEndDetector
{
    private Observation? lastEvidence;
    private bool timerSeen;
    private long? expiryMs;
    private bool expirySupported;
    private float lastRemaining, lastMax;
    private uint? number;
    private bool maximum;

    /// <summary>The visit the detector is following (Guid.Empty before the first sample or notice).</summary>
    public Guid VisitId { get; private set; }

    /// <summary>True while a chain is followed (a running timer sample or a chain notice, no end yet).</summary>
    public bool Running => lastEvidence != null;

    /// <summary>The raw values of the last end produced (dev debug line).</summary>
    public ChainEndTrace? LastTrace { get; private set; }

    public static bool IsRunning(float remaining) => float.IsFinite(remaining) && remaining > FieldworkRows.ChainEndedAtSeconds;

    /// <summary>One timer sample. Returns the chain end record (kind 10, chainEvent 2) when this sample saw the end.</summary>
    public Observation? Sample(Observation context, float remaining, float max)
    {
        var now = context.ObservedAtMs;
        var moved = Follow(context.VisitId, now);
        if (float.IsFinite(max) && max > 0)
            lastMax = max;
        if (IsRunning(remaining))
        {
            lastEvidence = context;
            timerSeen = true;
            lastRemaining = remaining;
            expiryMs = now + Ms(remaining);
            expirySupported = true;
            return moved;
        }

        if (moved != null || lastEvidence is not { } last)
            return moved;
        // After a notice alone the timer may not show the chain yet: wait for the notice's own expiry.
        if (!timerSeen && now < (expiryMs ?? last.ObservedAtMs + FieldworkRows.ChainNoticeGraceMs))
            return null;
        return End(context, EndCause(), now);
    }

    /// <summary>
    /// A chain notice: <paramref name="secondsLeft"/> as the structured row gives it (0 = maximum chain), null when
    /// unknown (the English fallback, or the parameter missing). Returns the end of the previous chain when this notice
    /// starts a new one.
    /// </summary>
    public Observation? Notice(Observation context, uint chainNumber, uint? secondsLeft)
    {
        var now = context.ObservedAtMs;
        var ended = Follow(context.VisitId, now);
        // The followed chain ended before this notice when the number restarts (a lower number, or #1 after #1), or,
        // for a chain known only from the timer (no notice number to compare), when its estimated expiry has passed.
        // A numbered chain is not closed on the estimate alone: a refresh notice can arrive a moment after it.
        if (ended == null && lastEvidence != null &&
            (number is { } previous
                ? chainNumber < previous || chainNumber == 1 && previous == 1
                : expiryMs is { } expiry && expiry <= now))
            ended = End(context, EndCause(), now);

        lastEvidence = context;
        // A refresh moves the expiry on; without seconds (maximum or unknown) the last timer maximum is the best guess.
        var seconds = secondsLeft is > 0 ? secondsLeft.Value : lastMax > 0 ? lastMax : (float?)null;
        expirySupported = secondsLeft is > 0;
        if (seconds is { } s)
        {
            lastRemaining = s;
            expiryMs = now + Ms(s);
        }

        number = chainNumber;
        maximum |= secondsLeft == 0;
        return ended;
    }

    /// <summary>
    /// The visit seen now (<paramref name="seenMs"/>). On a change, the followed chain ends: cause 3 when it could still
    /// run when the change was seen, else cause 1 or 2 at its estimated expiry (the timer ran out first). The record
    /// keeps the old visit's context. The detector then follows the new visit.
    /// </summary>
    public Observation? Follow(Guid visit, long seenMs)
    {
        if (visit == VisitId)
            return null;
        Observation? ended = null;
        if (lastEvidence is { } last)
            ended = expiryMs is { } expiry && expiry <= seenMs
                ? End(last, EndCause(), seenMs)
                : End(last, ChainEvents.VisitChanged, last.ObservedAtMs);
        Clear();
        VisitId = visit;
        return ended;
    }

    public void Clear()
    {
        ResetChain();
        lastMax = 0;
        VisitId = Guid.Empty;
    }

    private byte EndCause() => maximum ? ChainEvents.MaximumExpired : ChainEvents.TimedOut;

    private static long Ms(float seconds) => (long)Math.Round(Math.Max(0, seconds) * 1000.0);

    /// <summary>Forgets the chain; the timer maximum is kept (it belongs to the visit, not to one chain).</summary>
    private void ResetChain()
    {
        lastEvidence = null;
        timerSeen = false;
        expiryMs = null;
        expirySupported = false;
        lastRemaining = 0;
        number = null;
        maximum = false;
    }

    private Observation End(Observation context, byte cause, long seenMs)
    {
        var lastMs = lastEvidence!.ObservedAtMs;
        var endAt = Math.Max(lastMs, Math.Min(expiryMs ?? seenMs, seenMs));
        LastTrace = new ChainEndTrace(cause, number, lastRemaining, lastMax, lastMs, seenMs, endAt,
            expirySupported && expiryMs is { } expiry && expiry <= seenMs);
        var record = context with
        {
            Kind = ObservationKind.Chain,
            ObservedAtMs = endAt,
            ChainEvent = ChainEvents.End,
            ChainEndCause = cause,
            ChainNumber = number,
            ChainSecondsLeft = null,
            NoticeRow = null,
            NoticeOrdinal = null,
            NoticeMonoMs = 0
        };
        ResetChain();
        return record;
    }
}
