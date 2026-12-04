using System;
using System.Collections.Generic;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum ExpSource : byte
{
    Unknown = 0,
    Kill = 1,
    FateReward = 2,
    Ambiguous = 3,
    Challenge = 4
}

internal enum ExpSourceReason : byte
{
    MatchedUniquely = 1,
    MatchedLateInsideHold = 2,
    NoFateEvidence = 3,
    WindowAfterDeadline = 4,
    AmountMismatch = 5,
    EqualAmounts = 6,
    UnknownCompetingAmount = 7,
    TwoNoticesOneReward = 8,
    QueueOverflow = 9,
    CandidateEvicted = 10,
    IncompleteEvidence = 11,
    VisitChangedWhilePending = 12,
    Interrupted = 13,
    FateRewardAmountUnusable = 14,
    ChallengeCompletion = 15,
    CompetingChallengeGain = 16
}

// One immutable tracker update. A valid native read provides an amount, including explicit zero.
internal readonly record struct FateExpCompletion(
    Guid VisitId, uint TerritoryId, uint FateId, int? StartedAt, long? EndMs, long? WindowMs, bool? Success,
    uint? ElementalExperience);

internal sealed record FateExpResult(
    ExpSource Source, ExpSourceReason Reason, uint[] Candidates, bool Truncated = false,
    uint? FateId = null, long? EndGapMs = null, long? WindowGapMs = null);

internal sealed class FateExpClassifier
{
    public const long LookBackMs = 3_500;
    public const long LookAheadMs = 3_000;
    public const long HoldMs = 3_000;
    public const long RecentEvidenceMs = LookBackMs + LookAheadMs;
    public const long OccurrenceLifetimeMs = FateRewardTracker.PostMs + FateRewardTracker.GraceMs;
    public const int MaxPending = 64;
    public const int MaxCandidates = 8;
    public const int MaxOccurrenceMarkers = 64;
    private const int MaxLossMarkers = 64;

    internal sealed class Gain(Guid visitId, uint territoryId, long noticeMs, long monoMs, int amount, bool hasDefeat)
    {
        public Guid VisitId { get; } = visitId;
        public uint TerritoryId { get; } = territoryId;
        public long NoticeMs { get; } = noticeMs;
        public long NoticeMonoMs { get; } = monoMs;
        public long Deadline { get; } = monoMs + HoldMs;
        public int Amount { get; } = amount;
        public bool HasDefeat { get; } = hasDefeat;
        public FateExpResult? Result { get; set; }
    }

    // A new marker object is the local generation when the server start is unavailable. Keeping the marker after its
    // candidate leaves prevents a refresh from recreating evidence or making a used reward available again.
    private sealed class Occurrence(FateExpCompletion signal, long monoMs)
    {
        public Guid VisitId { get; } = signal.VisitId;
        public uint TerritoryId { get; } = signal.TerritoryId;
        public uint FateId { get; } = signal.FateId;
        public int? StartedAt { get; set; }
        public long? EndMs { get; set; }
        public long EndMonoMs { get; set; }
        public bool EndSucceeded { get; set; }
        public long? WindowMs { get; set; }
        public long WindowMonoMs { get; set; }
        public bool? Success { get; set; }
        public uint? ElementalExperience { get; set; }
        public long LastEvidenceMonoMs { get; set; } = monoMs;
        public long KeepUntil { get; set; } = monoMs + OccurrenceLifetimeMs;
        public bool Lost { get; set; }
        public bool Used { get; set; }
        public bool Contested { get; set; }

        public bool HasPotentialEvidence => ElementalExperience > 0 || EndSucceeded || Success == true;

        public bool HasSuccessfulEndBy(long deadline) => EndSucceeded && EndMonoMs <= deadline;

        public bool SameScope(Guid visit, uint territory) => VisitId == visit && TerritoryId == territory;
    }

    private enum Evidence
    {
        None, Unknown, Zero, Late, Unusable, Used, DifferentAmount, EqualAmount
    }

    private readonly record struct EvidenceLoss(
        Guid VisitId, uint TerritoryId, long FromNoticeMs, long ToNoticeMs, long SeenMonoMs,
        ExpSourceReason Reason, int? Amount = null, bool Truncated = false)
    {
        public bool Affects(Gain gain) => VisitId == gain.VisitId && TerritoryId == gain.TerritoryId &&
            SeenMonoMs <= gain.Deadline && gain.NoticeMs >= FromNoticeMs && gain.NoticeMs <= ToNoticeMs &&
            (Amount == null || Amount == gain.Amount);
    }

    private readonly List<Gain> gains = [];
    private readonly List<Occurrence> occurrences = [];
    private readonly List<Occurrence> candidates = [];
    private readonly List<EvidenceLoss> losses = [];
    private Occurrence? front;
    private uint? frontId;
    private bool frontFenced;
    private bool emptyFrontSeen;
    private long occurrenceOverflowUntil = long.MinValue;
    private long lossOverflowFrom = long.MaxValue;
    private long lossOverflowUntil = long.MinValue;

    public Gain Notice(Guid visitId, uint territoryId, long noticeMs, long monoMs, int amount, bool hasDefeat)
    {
        Advance(monoMs);
        var gain = new Gain(visitId, territoryId, noticeMs, monoMs, amount, hasDefeat);
        if (gains.Count >= MaxPending)
            Overflow(gains[0], monoMs);
        gains.Add(gain);
        return gain;
    }

    public void Overflow(Gain gain, long monoMs)
    {
        var matching = CandidatesFor(gain);
        AddLoss(new EvidenceLoss(gain.VisitId, gain.TerritoryId,
            gain.NoticeMs - RecentEvidenceMs, gain.NoticeMs + RecentEvidenceMs, monoMs, ExpSourceReason.QueueOverflow, gain.Amount));
        gain.Result = Unresolved(ExpSourceReason.QueueOverflow, matching);
        gains.Remove(gain);
    }

    public void NoteEmptyFront()
    {
        front = null;
        frontId = null;
        frontFenced = false;
        emptyFrontSeen = true;
    }

    public void NoteCompletion(FateExpCompletion signal, long monoMs)
    {
        var isWindow = signal.WindowMs != null;
        if (isWindow && frontFenced && (frontId == signal.FateId || (frontId == null && !HasNewEnd(signal))))
        {
            if (frontId == null && (signal.ElementalExperience > 0 || signal.Success == true))
                AddLoss(LostSignal(signal, monoMs, ExpSourceReason.Interrupted));
            frontId = signal.FateId;
            Advance(monoMs);
            return;
        }

        if (isWindow)
        {
            if (frontId != signal.FateId)
                front = null;
            frontId = signal.FateId;
            frontFenced = false;
            emptyFrontSeen = false;
        }

        // Keep the front fence across recorded content, while only Eureka completions can enter the EXP pool.
        if (ForayZones.IsEureka(signal.TerritoryId))
        {
            Prune(monoMs);
            Accept(signal, monoMs);
        }
        Advance(monoMs);
    }

    private bool HasNewEnd(FateExpCompletion signal) => occurrences.Exists(c =>
        c.FateId == signal.FateId && c.SameScope(signal.VisitId, signal.TerritoryId) && c.EndMs is { } end &&
        signal.WindowMs - end is >= 0 and <= RecentEvidenceMs);

    private void Accept(FateExpCompletion signal, long monoMs)
    {
        var occurrence = FindOccurrence(signal);
        if (occurrence == null)
        {
            occurrence = new Occurrence(signal, monoMs);
            if (occurrences.Count < MaxOccurrenceMarkers && monoMs > occurrenceOverflowUntil)
                occurrences.Add(occurrence);
            else
            {
                if (occurrences.Count == MaxOccurrenceMarkers)
                    occurrenceOverflowUntil = monoMs + OccurrenceLifetimeMs;
                occurrence.Lost = true;
            }
        }

        if (signal.WindowMs is { } window)
        {
            front = occurrence;
            if (occurrence.WindowMs != null)
                return;
            occurrence.WindowMs = window;
            occurrence.WindowMonoMs = monoMs;
            occurrence.Success = signal.Success;
            occurrence.ElementalExperience = signal.ElementalExperience;
        }
        else if (signal.EndMs is { } end)
        {
            if (occurrence.EndMs != null)
                return;
            occurrence.StartedAt = signal.StartedAt;
            occurrence.EndMs = end;
            occurrence.EndMonoMs = monoMs;
            occurrence.EndSucceeded = signal.Success == true;
        }

        occurrence.LastEvidenceMonoMs = monoMs;
        occurrence.KeepUntil = monoMs + OccurrenceLifetimeMs;
        if (!occurrence.HasPotentialEvidence)
            return;
        if (occurrence.Lost)
        {
            AddLoss(LostSignal(signal, monoMs, ExpSourceReason.IncompleteEvidence) with { Truncated = true });
            return;
        }

        if (candidates.Contains(occurrence))
            return;
        if (candidates.Count == MaxCandidates)
        {
            var index = candidates.FindIndex(c => !IsReferenced(c));
            if (index < 0)
            {
                LoseCandidate(occurrence, monoMs);
                return;
            }
            LoseCandidate(candidates[index], monoMs);
            candidates.RemoveAt(index);
        }
        candidates.Add(occurrence);
    }

    private Occurrence? FindOccurrence(FateExpCompletion signal)
    {
        bool SameFate(Occurrence c) => c.FateId == signal.FateId && c.SameScope(signal.VisitId, signal.TerritoryId);
        var latest = occurrences.FindLast(SameFate);
        if (signal.WindowMs != null)
            return front != null && SameFate(front) ? front : latest;

        // Kind 7 supplies the server start when known. An accepted end also joins a window-only occurrence.
        var sameEnd = occurrences.FindLast(c => SameFate(c) && c.EndMs != null &&
            (signal.StartedAt is { } start ? c.StartedAt == start : c.EndMs == signal.EndMs));
        return sameEnd ?? (latest?.EndMs == null ? latest : null);
    }

    private bool IsReferenced(Occurrence occurrence) => gains.Exists(g => EvidenceFor(occurrence, g) != Evidence.None);

    private void Prune(long monoMs)
    {
        candidates.RemoveAll(c => monoMs - c.LastEvidenceMonoMs > RecentEvidenceMs && !IsReferenced(c));
        occurrences.RemoveAll(c => monoMs > c.KeepUntil && c != front && !candidates.Contains(c));
        losses.RemoveAll(l => monoMs - l.SeenMonoMs > RecentEvidenceMs && !gains.Exists(l.Affects));
        if (monoMs > lossOverflowUntil && !gains.Exists(g => lossOverflowFrom <= g.Deadline))
            lossOverflowFrom = long.MaxValue;
    }

    private void LoseCandidate(Occurrence occurrence, long monoMs)
    {
        occurrence.Lost = true;
        var anchor = (occurrence.EndMs ?? occurrence.WindowMs)!.Value;
        AddLoss(new EvidenceLoss(occurrence.VisitId, occurrence.TerritoryId,
            anchor - LookAheadMs, anchor + LookBackMs, monoMs, ExpSourceReason.CandidateEvicted, Truncated: true));
    }

    private static EvidenceLoss LostSignal(FateExpCompletion signal, long monoMs, ExpSourceReason reason)
    {
        var anchor = (signal.EndMs ?? signal.WindowMs)!.Value;
        return new EvidenceLoss(signal.VisitId, signal.TerritoryId, anchor - LookAheadMs, anchor + LookBackMs, monoMs, reason);
    }

    private void AddLoss(EvidenceLoss loss)
    {
        if (losses.Count < MaxLossMarkers)
            losses.Add(loss);
        else
        {
            lossOverflowFrom = Math.Min(lossOverflowFrom, loss.SeenMonoMs);
            lossOverflowUntil = loss.SeenMonoMs + RecentEvidenceMs;
        }
    }

    // The endpoint is inclusive. Resolve once that monotonic millisecond has passed, regardless of sample timing.
    public void Advance(long monoMs)
    {
        while (gains.Find(g => g.Deadline < monoMs) is { } due)
            Resolve(due, monoMs, leaving: false);
        Prune(monoMs);
    }

    public void FlushOtherVisits(Guid currentVisit, long monoMs)
    {
        foreach (var gain in gains.Where(g => g.VisitId != currentVisit).ToArray())
            Resolve(gain, monoMs, leaving: true);
        candidates.RemoveAll(c => c.VisitId != currentVisit);
        occurrences.RemoveAll(c => c.VisitId != currentVisit);
        losses.RemoveAll(l => l.VisitId != currentVisit);
        if (front?.VisitId != currentVisit)
            FenceFront();
        occurrenceOverflowUntil = long.MinValue;
        lossOverflowFrom = long.MaxValue;
        lossOverflowUntil = long.MinValue;
    }

    public void Clear()
    {
        gains.Clear();
        candidates.Clear();
        occurrences.Clear();
        losses.Clear();
        occurrenceOverflowUntil = long.MinValue;
        lossOverflowFrom = long.MaxValue;
        lossOverflowUntil = long.MinValue;
        FenceFront();
    }

    private void FenceFront()
    {
        // A queue-front read has no visit or occurrence token of its own. Carry this guard across scope resets.
        front = null;
        frontFenced = frontId != null || !emptyFrontSeen;
    }

    private static Evidence EvidenceFor(Occurrence occurrence, Gain gain)
    {
        if (!occurrence.SameScope(gain.VisitId, gain.TerritoryId))
            return Evidence.None;
        var start = gain.NoticeMs - LookBackMs;
        var end = gain.NoticeMs + LookAheadMs;
        var anchor = occurrence.EndMonoMs <= gain.Deadline ? occurrence.EndMs ?? occurrence.WindowMs : occurrence.WindowMs;
        if (anchor == null || anchor < start || anchor > end)
            return Evidence.None;
        var successfulEnd = occurrence.HasSuccessfulEndBy(gain.Deadline);
        if (occurrence.WindowMs is not { } window)
            return successfulEnd ? Evidence.Unknown : Evidence.None;
        if (window > end || occurrence.WindowMonoMs > gain.Deadline)
        {
            if (occurrence.ElementalExperience > 0)
                return Evidence.Late;
            return successfulEnd ? Evidence.Unknown : Evidence.None;
        }
        if (window < start)
            return successfulEnd ? Evidence.Unknown : Evidence.None;
        var succeeded = successfulEnd || occurrence.Success == true;
        if (occurrence.ElementalExperience == 0)
            return succeeded ? Evidence.Zero : Evidence.None;
        if (occurrence.ElementalExperience == null)
            return succeeded ? Evidence.Unknown : Evidence.None;
        if (occurrence.ElementalExperience != (uint)gain.Amount)
            return Evidence.DifferentAmount;
        if (occurrence.Used)
            return Evidence.Used;
        return occurrence.Success == true ? Evidence.EqualAmount : Evidence.Unusable;
    }

    private (Occurrence Completion, Evidence Evidence)[] CandidatesFor(Gain gain) =>
        candidates.Select(c => (Completion: c, Evidence: EvidenceFor(c, gain))).Where(c => c.Evidence != Evidence.None).ToArray();

    private static FateExpResult Unresolved(ExpSourceReason reason, (Occurrence Completion, Evidence Evidence)[] evidence,
        ExpSource source = ExpSource.Unknown) =>
        new(source, reason, evidence.Select(e => e.Completion.FateId).ToArray());

    private void Resolve(Gain gain, long monoMs, bool leaving)
    {
        var evidence = CandidatesFor(gain);
        var equal = evidence.Where(e => e.Evidence == Evidence.EqualAmount).Select(e => e.Completion).ToArray();
        // Remember contention after the earlier deadline so a later notice cannot claim the reward by itself.
        foreach (var completion in equal)
            if (gains.Exists(other => other != gain && EvidenceFor(completion, other) == Evidence.EqualAmount))
                completion.Contested = true;

        var result = Classify(gain, evidence, equal);
        if (leaving)
            result = result with
            {
                Source = result.Source == ExpSource.Kill ? ExpSource.Unknown : result.Source,
                Reason = ExpSourceReason.VisitChangedWhilePending
            };
        if (result.Source == ExpSource.FateReward)
        {
            equal[0].Used = true;
            equal[0].KeepUntil = Math.Max(equal[0].KeepUntil, monoMs + OccurrenceLifetimeMs);
        }
        gain.Result = result;
        gains.Remove(gain);
    }

    private FateExpResult Classify(Gain gain, (Occurrence Completion, Evidence Evidence)[] evidence, Occurrence[] equal)
    {
        var loss = losses.FindIndex(l => l.Affects(gain));
        if (loss >= 0)
            return Unresolved(losses[loss].Reason, evidence) with { Truncated = losses[loss].Truncated };
        if (lossOverflowFrom <= gain.Deadline)
            return Unresolved(ExpSourceReason.IncompleteEvidence, evidence) with { Truncated = true };
        // A late window leaves a timely successful end without a usable amount at the deadline.
        if (evidence.Length > 0 && evidence.All(e => e.Evidence is Evidence.Unknown or Evidence.Zero ||
                e.Evidence == Evidence.Late && e.Completion.HasSuccessfulEndBy(gain.Deadline)))
            return Unresolved(ExpSourceReason.FateRewardAmountUnusable, evidence, ExpSource.Ambiguous);

        var unknown = evidence.Any(e => e.Evidence == Evidence.Unknown);
        if (unknown && evidence.All(e => e.Evidence is Evidence.Unknown or Evidence.Zero or Evidence.DifferentAmount))
            return Unresolved(ExpSourceReason.AmountMismatch, evidence, ExpSource.Ambiguous);
        if (unknown ||
            equal.Length > 0 && evidence.Any(e => e.Evidence == Evidence.Late))
            return Unresolved(ExpSourceReason.UnknownCompetingAmount, evidence, ExpSource.Ambiguous);
        if (equal.Length > 1)
            return Unresolved(ExpSourceReason.EqualAmounts, evidence, ExpSource.Ambiguous);
        if (equal.Length == 1)
        {
            var match = equal[0];
            if (match.Contested)
                return Unresolved(ExpSourceReason.TwoNoticesOneReward, evidence, ExpSource.Ambiguous);
            if (evidence.Any(e => e.Evidence == Evidence.Unusable))
                return Unresolved(ExpSourceReason.IncompleteEvidence, evidence);
            var window = match.WindowMs!.Value;
            var late = match.WindowMonoMs > gain.NoticeMonoMs ||
                (match.WindowMonoMs == gain.NoticeMonoMs && window > gain.NoticeMs);
            return new FateExpResult(ExpSource.FateReward,
                late ? ExpSourceReason.MatchedLateInsideHold : ExpSourceReason.MatchedUniquely,
                evidence.Select(e => e.Completion.FateId).ToArray(), FateId: match.FateId,
                EndGapMs: match.EndMonoMs <= gain.Deadline ? gain.NoticeMs - match.EndMs : null,
                WindowGapMs: gain.NoticeMs - window);
        }
        if (evidence.Any(e => e.Evidence == Evidence.Late))
            return Unresolved(ExpSourceReason.WindowAfterDeadline, evidence);
        if (evidence.Any(e => e.Evidence is Evidence.Unusable or Evidence.Used))
            return Unresolved(ExpSourceReason.IncompleteEvidence, evidence);
        if (evidence.Length > 0)
            return Unresolved(ExpSourceReason.AmountMismatch, evidence);
        return Unresolved(ExpSourceReason.NoFateEvidence, evidence, gain.HasDefeat ? ExpSource.Kill : ExpSource.Unknown);
    }
}
