using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The order of the messages of one payout run (kind 37, fact 8, revision 77): the message in front, every payout message to the
/// player, the message right behind; each as [number, kind, arrival]. A record of its own, so no pickup waits for the message
/// behind. The runs are those of <see cref="RewardBundles"/>. Only messages the plugin already reads, and nothing says who paid.
/// </summary>
internal sealed class PayoutOrder
{
    /// <summary>The message in front or behind is looked for this long. Later, or never: the record goes without it.</summary>
    internal const long WaitUs = 2_000_000;
    /// <summary>A longer run is cut in two, the next payout standing behind the first part (recorded: at most 11).</summary>
    internal const int MaxPaid = 64;

    private sealed class Run(Observation basis, long[]? front)
    {
        public readonly Observation Basis = basis;
        public readonly long[]? Front = front;
        public readonly List<long[]> Paid = [];
        public bool Pays;
    }

    private readonly object gate = new();
    private readonly List<Observation> finished = [];
    private Run? run;
    private Guid visit;
    private long[]? last;

    /// <summary>
    /// Whether the message brings something. A director step (109) does as EXP (1), phantom job EXP (3), kettle light (6), or
    /// mettle or elemental EXP with an amount; the other steps can stand in a run and don't make one.
    /// </summary>
    internal static bool Pays(uint category, uint a2, uint a5) =>
        category != 109 || a2 is 1 or 3 or 6 || a2 == 0x80000010 && (int)a5 > 0;

    /// <summary>
    /// Every message in the order the plugin sees it. <paramref name="basis"/>: given for a payout message to the player, else
    /// null. It is asked for once a run, at its first message.
    /// </summary>
    public void Note(Guid currentVisit, long seq, long tickUs, uint category, uint a2, uint a5, Func<Observation>? basis)
    {
        lock (gate)
        {
            if (visit != currentVisit)
            {
                Finish(null);
                (visit, last) = (currentVisit, null);
            }
            long[] message = [seq, category, tickUs];
            if (run is { } open && (basis == null || tickUs - open.Paid[^1][2] >= RewardBundles.GapUs || open.Paid.Count == MaxPaid))
                Finish(Near(open.Paid[^1], message) ? message : null);
            if (basis != null)
            {
                run ??= new Run(basis(), last is { } before && Near(before, message) ? before : null);
                run.Paid.Add(message);
                run.Pays |= Pays(category, a2, a5);
            }
            last = message;
        }
    }

    /// <summary>The finished runs. One without a message behind is finished when the wait is over or its visit has ended.</summary>
    public List<Observation> Due(Guid currentVisit, long nowUs)
    {
        lock (gate)
        {
            if (run != null && (visit != currentVisit || nowUs - run.Paid[^1][2] >= WaitUs)) Finish(null);
            return Take();
        }
    }

    /// <summary>All of them, waiting or not: the plugin closes.</summary>
    public List<Observation> Flush()
    {
        lock (gate)
        {
            Finish(null);
            return Take();
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            finished.Clear();
            (run, last) = (null, null);
        }
    }

    private static bool Near(long[] before, long[] after) => after[2] - before[2] < WaitUs;

    private List<Observation> Take()
    {
        var due = finished.ToList();
        finished.Clear();
        return due;
    }

    private void Finish(long[]? behind)
    {
        if (run is { Pays: true } done)
            finished.Add(done.Basis with
            {
                Kind = ObservationKind.GameFact, Fact = (byte)GameFact.PayoutRun, PayFront = done.Front, Payouts = done.Paid.ToArray(),
                PayBehind = behind
            });
        run = null;
    }
}
