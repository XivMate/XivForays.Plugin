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
    LatestOwnOrParty = 4
}

internal readonly record struct DefeatLink<T>(T Defeat, uint AgeMs, ExpLinkMethod Method, int Candidates);

/// <summary>One consumer of defeat notices. Chain and elemental EXP use independent instances.</summary>
internal sealed class DefeatPairing<T> where T : class
{
    private const int Capacity = 32;
    private readonly List<Candidate> ownOrParty = [];
    private Candidate? latestOther;
    private (Guid Visit, long At)? lastEvicted;
    private long sequence;

    internal sealed record Candidate(T Defeat, Guid Visit, long At, long Seq)
    {
        public bool Consumed { get; set; }

        public bool InWindow(Guid visit, long at) =>
            Visit == visit && at - At is >= 0 and <= FieldworkRows.ExpDefeatWindowMs;
    }

    // The notice sees only defeats already recorded at its arrival. Shared entries track consumption while EXP waits.
    internal readonly record struct Window(long At, Candidate[] OwnOrParty, Candidate? Other, bool Incomplete)
    {
        public T? LatestEvidence => Latest?.Defeat;
        private Candidate? Latest => Other is { } other && (OwnOrParty.Length == 0 || other.Seq > OwnOrParty[^1].Seq)
            ? other : OwnOrParty.LastOrDefault();

        public DefeatLink<T>? Pair()
        {
            if (Incomplete)
                return null;

            Candidate? oldest = null;
            var count = 0;
            foreach (var candidate in OwnOrParty)
            {
                if (candidate.Consumed)
                    continue;
                oldest ??= candidate;
                count++;
            }

            if (oldest == null)
                return Other is { } other
                    ? new(other.Defeat, (uint)(At - other.At), ExpLinkMethod.LatestOtherPlayer, 0) : null;

            oldest.Consumed = true;
            return new(oldest.Defeat, (uint)(At - oldest.At),
                count == 1 ? ExpLinkMethod.SoleCandidate : ExpLinkMethod.InOrder, count);
        }

        public DefeatLink<T>? PairLatest()
        {
            if (Incomplete)
                return null;

            Candidate? newest = null;
            var count = 0;
            foreach (var candidate in OwnOrParty)
            {
                if (candidate.Consumed)
                    continue;
                if (newest == null || candidate.At >= newest.At)
                    newest = candidate;
                count++;
            }

            if (newest == null)
                return Other is { } other
                    ? new(other.Defeat, (uint)(At - other.At), ExpLinkMethod.LatestOtherPlayer, 0) : null;

            newest.Consumed = true;
            return new(newest.Defeat, (uint)(At - newest.At),
                count == 1 ? ExpLinkMethod.SoleCandidate : ExpLinkMethod.LatestOwnOrParty, count);
        }
    }

    public void Add(Observation record, T defeat)
    {
        var candidate = new Candidate(defeat, record.VisitId, record.ObservedAtMs, ++sequence);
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

    public void Clear()
    {
        ownOrParty.Clear();
        latestOther = null;
        lastEvicted = null;
    }
}
