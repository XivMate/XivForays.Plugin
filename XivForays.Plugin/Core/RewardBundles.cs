using System.Collections.Generic;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The order of the game's messages around a payout (revision 75). A kill's payout messages follow each other with nothing in
/// between, and the message directly in front of them is what paid. A pickup or a "not received" line takes the number of the
/// first payout message of its run, and the number and kind of the message in front. Also the stock of a purse after a
/// payment, so that an amount cut off by a full purse is marked. Numbers only; only the messages the plugin already reads.
/// </summary>
internal sealed class RewardBundles
{
    /// <summary>Messages of one step arrive together (recorded: within a frame). Anything older is not "directly" anything.</summary>
    internal const long GapUs = 100_000;
    private const int Kept = 256;

    private readonly record struct Run(long First, long Last, long? Front, uint? FrontCategory, long? FrontAgeUs);
    private readonly record struct Stock(uint Item, uint Limit, uint Held, long Seq, long TickUs);

    private readonly object gate = new();
    private readonly List<Run> runs = [];
    private readonly List<Stock> stocks = [];
    private (long Seq, long TickUs, uint Category)? other;
    private long paidAtUs;
    private bool open;

    /// <summary>The controls of the own character that carry a payout.</summary>
    public static bool IsPayout(uint category) => category is 12 or 109 or 378 or 517 or 523 or 2101 or 2650;

    /// <summary>Every actor control message the plugin sees, in the order it sees them. <paramref name="own"/>: it is addressed to the player.</summary>
    public void Note(long seq, long tickUs, uint category, bool own, uint a1, uint a2, uint a3, uint a4)
    {
        lock (gate)
        {
            if (!own || !IsPayout(category))
            {
                other = (seq, tickUs, category);
                open = false;
                return;
            }
            // 378 [255, item, limit, new stock]: the purse after a payment.
            if (category == 378 && a1 == 255 && a3 > 0)
                Add(stocks, new Stock(a2, a3, a4, seq, tickUs));
            if (open && tickUs - paidAtUs < GapUs)
                runs[^1] = runs[^1] with { Last = seq };
            else
            {
                var front = other is { } o && tickUs - o.TickUs < GapUs && (runs.Count == 0 || o.Seq > runs[^1].Last) ? other : null;
                Add(runs, new Run(seq, seq, front?.Seq, front?.Category, tickUs - front?.TickUs));
                open = true;
            }
            paidAtUs = tickUs;
        }
    }

    private static void Add<T>(List<T> list, T value)
    {
        if (list.Count == Kept)
            list.RemoveAt(0);
        list.Add(value);
    }

    /// <summary>Adds the fields to a pickup or a line record; every other record goes through as it came.</summary>
    public Observation Stamp(Observation record)
    {
        if (record.Kind is not (ObservationKind.Loot or ObservationKind.Notice) ||
            record.CaptureSession is { } session && session != CaptureKey.SessionId)
            return record;
        lock (gate)
        {
            if (record.PktSeq is { } packet)
            {
                var at = runs.FindLastIndex(r => r.First <= packet && packet <= r.Last);
                if (at >= 0)
                    record = record with
                    {
                        BundleStartSeq = runs[at].First, FrontSeq = runs[at].Front, FrontCategory = runs[at].FrontCategory,
                        FrontAgeUs = runs[at].FrontAgeUs
                    };
            }
            if (record.Kind == ObservationKind.Loot && (record.PktSeq ?? record.CaptureSeq) is { } seq &&
                (record.PktTickUs ?? record.CaptureTickUs) is { } tick)
            {
                var at = stocks.FindLastIndex(s => s.Item == record.GameId && s.Seq < seq && tick - s.TickUs < GapUs);
                if (at >= 0 && stocks[at].Held >= stocks[at].Limit)
                    record = record with { PurseFull = [(int)stocks[at].Held, (int)stocks[at].Limit] };
            }
            return record;
        }
    }
}
