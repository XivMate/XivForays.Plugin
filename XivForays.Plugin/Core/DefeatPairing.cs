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
    private readonly List<Candidate> ownOrParty = [];
    private Candidate? latestOther;
    private (Guid Visit, long At)? lastEvicted;
    private long sequence;

    internal sealed record Candidate(T Defeat, Guid Visit, long At, long Seq, long? Ordinal, bool Other)
    {
        public bool Consumed { get; set; }
        public bool Skipped { get; set; }

        public bool InWindow(Guid visit, long at) =>
            Visit == visit && at - At is >= 0 and <= FieldworkRows.ExpDefeatWindowMs;
    }

    // The notice sees only defeats already recorded at its arrival. Shared entries track consumption while EXP waits.
    internal readonly record struct Window(long At, Candidate[] OwnOrParty, Candidate? Other, bool Incomplete)
    {
        public T? LatestEvidence => Latest?.Defeat;
        private Candidate? Latest => Other is { } other && (OwnOrParty.Length == 0 || other.Seq > OwnOrParty[^1].Seq)
            ? other : OwnOrParty.LastOrDefault();

        public DefeatLink<T>? PairLatest(bool takeSlot = true, long blockMs = FieldworkRows.ExpDefeatWindowMs,
            bool noticeSkipped = false)
        {
            var candidates = OwnOrParty.Where(c => !c.Consumed).Reverse().ToList();
            if (Other is { Consumed: false } other)
                candidates.Add(other);
            if (candidates.Count == 0 && !Incomplete && !noticeSkipped)
                return null;

            var at = At;
            var newest = candidates.Find(c => !c.Skipped && at - c.At <= blockMs);
            var hasProposal = takeSlot && !Incomplete && newest != null;
            var open = noticeSkipped || !hasProposal || candidates.Count != 1;
            if (hasProposal)
            {
                newest!.Consumed = true;
                // This credit has passed older defeats. Keep them as evidence of a skip, never as the next owner.
                foreach (var candidate in candidates)
                    candidate.Skipped |= candidate.Seq < newest.Seq;
            }

            return new DefeatLink<T>(open ? null : newest!.Defeat, newest == null ? 0 : (uint)(At - newest.At),
                open ? ExpLinkMethod.Open : newest!.Other ? ExpLinkMethod.LatestOtherPlayer : ExpLinkMethod.SoleCandidate,
                candidates.Count)
            {
                HasProposal = hasProposal,
                ProposedOrdinal = hasProposal ? newest?.Ordinal : null,
                CandidateOrdinals = candidates.Select(c => c.Ordinal).OfType<long>().ToArray()
            };
        }
    }

    public void Add(Observation record, T defeat)
    {
        var candidate = new Candidate(defeat, record.VisitId, record.ObservedAtMs, ++sequence, record.NoticeOrdinal,
            record.DefeatBy == (byte)ObjectCategory.OtherPlayer);
        if (record.DefeatBy == (byte)ObjectCategory.OtherPlayer)
            latestOther = candidate;
        else if (LogNotices.IsOwnOrParty(record.DefeatBy))
        {
            Prune(record.VisitId, record.ObservedAtMs);
            if (ownOrParty.Count == Capacity)
            {
                var oldest = ownOrParty[0];
                lastEvicted = (oldest.Visit, oldest.At);
                ownOrParty.RemoveAt(0);
            }
            ownOrParty.Add(candidate);
        }
    }

    public Window At(Guid visit, long at)
    {
        Prune(visit, at);
        return new(at, ownOrParty.Where(c => c.InWindow(visit, at)).ToArray(),
            latestOther is { } other && other.InWindow(visit, at) ? other : null,
            lastEvicted is { } lost && lost.Visit == visit && at - lost.At is >= 0 and <= FieldworkRows.ExpDefeatWindowMs);
    }

    private void Prune(Guid visit, long at) =>
        ownOrParty.RemoveAll(c => c.Consumed || c.Visit == visit && at - c.At > FieldworkRows.ExpDefeatWindowMs);

    public void FlushOtherVisits(Guid visit)
    {
        ownOrParty.RemoveAll(c => c.Visit != visit);
        if (latestOther?.Visit != visit)
            latestOther = null;
        if (lastEvicted?.Visit != visit)
            lastEvicted = null;
    }

    public void ClearThrough(Guid visit, long at)
    {
        ownOrParty.RemoveAll(c => c.Visit == visit && c.At <= at);
        if (latestOther is { } other && other.Visit == visit && other.At <= at)
            latestOther = null;
        if (lastEvicted is { } lost && lost.Visit == visit && lost.At <= at)
            lastEvicted = null;
    }

    public void Clear()
    {
        ownOrParty.Clear();
        latestOther = null;
        lastEvicted = null;
    }
}
