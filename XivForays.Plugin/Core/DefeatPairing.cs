using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum ExpLinkMethod : byte
{
    SoleCandidate = 1,
    InOrder = 2,
    LatestOtherPlayer = 3,
    LatestOwnOrParty = 4,
    Open = 5
}

internal readonly record struct DefeatLink<T>(T? Defeat, uint AgeMs, ExpLinkMethod Method, int Candidates)
    where T : class
{
    public long? ProposedOrdinal { get; init; }
    public T? ProposedDefeat { get; init; }
    public bool HasProposal { get; init; }
    public long[]? CandidateOrdinals { get; init; }

    public Observation Annotate(Observation record) => record with
    {
        ExpLinkMethod = (byte)Method,
        ExpLinkCandidates = Candidates,
        ExpLinkCandidateOrdinals = CandidateOrdinals,
        ExpLinkProposedOrdinal = ProposedOrdinal
    };
}

/// <summary>One consumer of defeat notices. Chain and elemental EXP use independent instances.</summary>
internal sealed class DefeatPairing<T> where T : class
{
    private const int Capacity = 32;
    private readonly List<Candidate> history = [];
    private readonly Func<T, byte?>? category;
    private readonly Func<T, bool>? resolved;
    private (Guid Visit, long At)? lastEvicted;
    private long sequence;

    public DefeatPairing(Func<T, byte?>? category = null, Func<T, bool>? resolved = null)
    {
        this.category = category;
        this.resolved = resolved;
    }

    internal sealed record Candidate(T Defeat, Guid Visit, long At, long Seq, long? Ordinal, byte? NoticeCategory)
    {
        public bool Consumed { get; set; }
        public bool Skipped { get; set; }
        public bool Proposed { get; set; }
        public bool Contested { get; set; }

        public bool InWindow(Guid visit, long at) =>
            Visit == visit && at - At is >= 0 and <= FieldworkRows.ExpDefeatWindowMs;
    }

    // The notice sees only defeats already recorded at its arrival. Shared entries track consumption while EXP waits.
    internal readonly record struct Window(long At, Candidate[] History, bool Incomplete, bool Boundary,
        Func<T, byte?>? Category, Func<T, bool>? Resolved)
    {
        public T? LatestEvidence => History.LastOrDefault()?.Defeat;
        public bool Waiting => Resolved is { } resolved && History.Any(c => !c.Consumed && !resolved(c.Defeat));

        public DefeatLink<T>? PairLatest(bool takeSlot = true, long blockMs = FieldworkRows.ExpDefeatWindowMs,
            bool noticeSkipped = false, bool creditSupported = true, bool rememberProposal = true)
        {
            var category = Category;
            bool Other(Candidate c) => (category?.Invoke(c.Defeat) ?? c.NoticeCategory) == (byte)ObjectCategory.OtherPlayer;
            var candidates = History.Where(c => !c.Consumed).Reverse().OrderBy(Other).ToList();
            if (candidates.Count == 0 && !Incomplete && !noticeSkipped)
                return null;

            var at = At;
            var newest = candidates.Find(c => !c.Skipped && !c.Proposed && at - c.At <= blockMs);
            var hasProposal = takeSlot && !Incomplete && newest != null;
            var open = noticeSkipped || !hasProposal || candidates.Count != 1 || !creditSupported ||
                       Boundary || newest!.Contested;
            if (hasProposal && rememberProposal)
            {
                newest!.Proposed = true;
                newest.Consumed = !open;
                foreach (var candidate in candidates)
                {
                    candidate.Contested |= open;
                    if (candidate.Seq < newest.Seq)
                        candidate.Skipped = true;
                }
            }

            return new DefeatLink<T>(open ? null : newest!.Defeat, newest == null ? 0 : (uint)(At - newest.At),
                open ? ExpLinkMethod.Open : Other(newest!) ? ExpLinkMethod.LatestOtherPlayer : ExpLinkMethod.SoleCandidate,
                candidates.Count)
            {
                HasProposal = hasProposal,
                ProposedOrdinal = hasProposal ? newest?.Ordinal : null,
                ProposedDefeat = hasProposal ? newest?.Defeat : null,
                CandidateOrdinals = candidates.Select(c => c.Ordinal).OfType<long>().ToArray()
            };
        }
    }

    public void Add(Observation record, T defeat)
    {
        if (!LogNotices.IsOwnOrParty(record.DefeatBy) && record.DefeatBy != (byte)ObjectCategory.OtherPlayer)
            return;
        Prune(record.VisitId, record.ObservedAtMs);
        if (history.Count == Capacity)
        {
            var oldest = history[0];
            lastEvicted = (oldest.Visit, oldest.At);
            history.RemoveAt(0);
        }
        history.Add(new Candidate(defeat, record.VisitId, record.ObservedAtMs, ++sequence, record.NoticeOrdinal,
            record.DefeatBy));
    }

    public Window At(Guid visit, long at)
    {
        Prune(visit, at);
        var candidates = history.Where(c => c.InWindow(visit, at)).ToArray();
        return new(at, candidates,
            lastEvicted is { } lost && lost.Visit == visit && at - lost.At is >= 0 and <= FieldworkRows.ExpDefeatWindowMs,
            boundary is { } uncertain && uncertain.Visit == visit &&
                candidates.Any(c => !c.Consumed && c.At <= uncertain.At), category, resolved);
    }

    private (Guid Visit, long At)? boundary;

    private void Prune(Guid visit, long at) =>
        history.RemoveAll(c => c.Consumed || c.Visit == visit && at - c.At > FieldworkRows.ExpDefeatWindowMs);

    public void FlushOtherVisits(Guid visit)
    {
        history.RemoveAll(c => c.Visit != visit);
        if (boundary?.Visit != visit)
            boundary = null;
        if (lastEvicted?.Visit != visit)
            lastEvicted = null;
    }

    public void ClearThrough(Guid visit, long at)
    {
        history.RemoveAll(c => c.Visit == visit && c.At <= at);
        boundary = null;
        if (lastEvicted is { } lost && lost.Visit == visit && lost.At <= at)
            lastEvicted = null;
    }

    public void MarkBoundary(Guid visit, long at) => boundary = (visit, at);

    public void Clear()
    {
        history.Clear();
        boundary = null;
        lastEvicted = null;
    }
}
