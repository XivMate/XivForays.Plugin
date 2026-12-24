using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>The forgotten fragments and what an appraiser can make of each, from the item descriptions of the game.</summary>
internal static class Fragments
{
    private static readonly Dictionary<uint, uint[]> Results = new()
    {
        [30884] = [30902, 30904, 30908, 30909, 30925, 30927, 30930],
        [30885] = [30934, 30939],
        [30886] = [30940, 30941, 30942, 30943, 30944],
        [30887] = [30900, 30901, 30903, 30905, 30906, 30907],
        [30888] = [30935, 30936, 30937],
        [30889] = [30945, 30946, 30947, 30948, 30949, 30950, 30951],
        [30890] = [30910, 30911, 30912],
        [30891] = [30913, 30917, 30918],
        [30892] = [30919, 30920, 30921, 30922, 30923, 30924],
        [30893] = [30926, 30928, 30929, 30938],
        [30894] = [30952, 30953, 30954],
        [30895] = [30955, 30956, 30957, 30958, 30959],
        [30896] = [30914, 30915, 30916],
        [30897] = [30960, 30961, 30962, 30963, 30964, 30965, 30966],
        [30898] = [30967, 30968, 30969],
        [30899] = [30931, 30932, 30933],
        [32162] = [32166],
        [32163] = [32168],
        [32164] = [32167],
        [32165] = [32169, 32174],
        [32831] = [32170, 32175],
        [32832] = [32171, 32178],
        [32833] = [32172, 32177],
        [32834] = [32173, 32176],
        [33768] = [33780],
        [33769] = [33781, 33782],
        [33770] = [33781, 33783],
        [33771] = [33784],
        [33772] = [33785],
        [33773] = [33786, 33787],
        [33774] = [33788, 33789],
        [33775] = [33790],
        [33776] = [33791],
        [33777] = [33792, 33795],
        [33778] = [33793, 33795],
        [33779] = [33794, 33795]
    };

    private static readonly HashSet<uint> AnyResult = Results.Values.SelectMany(r => r).ToHashSet();

    public static IEnumerable<uint> All => Results.Keys;
    public static bool Is(uint item) => Results.ContainsKey(item);
    public static bool IsResult(uint item) => AnyResult.Contains(item);
    public static bool Gives(uint fragment, uint result) => Results.TryGetValue(fragment, out var all) && Array.IndexOf(all, result) >= 0;
}

/// <summary>
/// Kind 38: every appraisal of a forgotten fragment, one record each. The game first says when it throws the result away, then
/// takes one fragment from the bags, then shows the result, all within 2 ms, and the chat line follows. All of it is joined
/// here, in any order. A fragment that comes in is never one that went, and nothing but a fragment makes a record.
/// </summary>
internal sealed class Appraisals
{
    /// <summary>The scene of an appraiser that shows a result: result item, amount, and nine more numbers.</summary>
    public const uint EventType = 0x34;
    public const short ResultScene = 2000;
    public const int ResultNumbers = 11;

    /// <summary>What belongs together comes within 12 ms. This leaves room for a slow frame, not for the next appraisal.</summary>
    public const long PairMs = 100;
    /// <summary>How long a record waits for the rest of it.</summary>
    public const long HoldMs = 1_500;

    private sealed class Entry
    {
        public required Observation Basis;
        public uint? Fragment, Result, Amount;
        public int? Stock;
        public long AtMs;
        public bool Taken, Shown, Read, LineSaid, PacketSaid;
        public bool Said => LineSaid || PacketSaid;
        /// <summary>Only the discard was said, so far.</summary>
        public bool Loose => !Taken && !Shown;
        public bool Is(uint fragment, uint result) => Fragment == fragment && Result == result;
    }

    private sealed class Tally(Guid visit)
    {
        public readonly Guid Visit = visit;
        public int Number, Gone, Results, Stored, Refused;
        public int[]? Counts => Gone == 0 && Results == 0 ? null : [Gone, Results, Stored, Refused];
    }

    private readonly object gate = new();
    private readonly List<Entry> open = [];
    private long otherUsedAtMs = long.MinValue / 2;
    private Tally now = new(Guid.Empty);
    private Tally? left;

    /// <summary>One bag slot as the game changes it. <paramref name="stock"/> is what the bags hold of that item afterwards.</summary>
    public void Slot(Func<Observation> basis, uint itemBefore, uint before, uint itemAfter, uint after, Func<uint, int?> stock, long nowMs)
    {
        var emptied = itemAfter == 0 || after == 0;
        if (itemBefore != 0 && before > 0 && (emptied ? before == 1 : itemAfter == itemBefore && before - 1 == after))
        {
            lock (gate)
            {
                if (Fragments.Is(itemBefore))
                {
                    var entry = open.Find(e => e.Fragment == itemBefore && !e.Taken && nowMs - e.AtMs <= PairMs);
                    if (entry == null)
                        open.Add(entry = new Entry { Basis = basis(), Fragment = itemBefore, AtMs = nowMs });
                    (entry.Taken, entry.Stock) = (true, stock(itemBefore));
                }
                else
                {
                    otherUsedAtMs = nowMs;
                }
            }
        }
        else if (Fragments.Is(itemAfter) && after == (itemBefore == itemAfter ? before : 0) + 1)
        {
            // One that only moved to another slot was not used up.
            lock (gate)
            {
                var at = open.FindLastIndex(e => e.Fragment == itemAfter && e is { Taken: true, Result: null } && nowMs - e.AtMs <= HoldMs);
                if (at >= 0) open.RemoveAt(at);
            }
        }
    }

    public static bool IsResultScene(uint eventId, short scene, int numbers) =>
        eventId >> 16 == EventType && scene == ResultScene && numbers == ResultNumbers;

    /// <summary>
    /// An appraiser showed a result. Without its fragment it is kept too, with the fragment open. <paramref name="read"/>: the message
    /// that a result was thrown away was being read at that moment, so its absence means the result was kept.
    /// </summary>
    public void Shown(Func<Observation> basis, uint result, uint amount, bool read, long nowMs)
    {
        if (!Fragments.IsResult(result))
            return;
        lock (gate)
        {
            var fits = open.Where(e => !e.Shown && nowMs - e.AtMs <= HoldMs && Fragments.Gives(e.Fragment!.Value, result) &&
                                       (e.Result ?? result) == result).ToList();
            var entry = fits.Find(e => nowMs - e.AtMs <= PairMs) ?? (fits.Count == 1 ? fits[0] : null);
            if (entry == null)
            {
                if (nowMs - otherUsedAtMs <= PairMs) // Something else was handed in for it.
                    return;
                open.Add(entry = new Entry { Basis = basis(), AtMs = nowMs });
            }
            (entry.Shown, entry.Read, entry.Result, entry.Amount) = (true, read, result, amount);
            Follow(entry.Basis.VisitId).Results++;
        }
    }

    /// <summary>
    /// The game said that it threw a result away: in its message, or in the chat line that follows from it. Each says it once per
    /// result. True when it is about a fragment, so that the line needs no record of its own.
    /// </summary>
    public bool Discarded(Func<Observation> basis, uint fragment, uint result, bool packet, long nowMs)
    {
        if (!Fragments.Gives(fragment, result))
            return false;
        lock (gate)
        {
            // The message comes before the rest of its appraisal, so it always starts one. The line belongs to its message.
            var entry = packet ? null
                : open.Find(e => e.PacketSaid && !e.LineSaid && e.Is(fragment, result) && nowMs - e.AtMs <= HoldMs) ??
                  open.FindLast(e => !e.Said && nowMs - e.AtMs <= PairMs && (e.Fragment ?? fragment) == fragment && (e.Result ?? result) == result);
            if (entry == null)
                open.Add(entry = new Entry { Basis = basis(), AtMs = nowMs });
            (entry.Fragment, entry.Result) = (fragment, result);
            if (packet) entry.PacketSaid = true;
            else entry.LineSaid = true;
            return true;
        }
    }

    /// <summary>Fragments that left the bags, by comparing the bags themselves. Not from the messages the records are made of.</summary>
    public void Gone(Guid visit, IEnumerable<SlotChange> changes)
    {
        var net = new Dictionary<uint, int>();
        foreach (var c in changes)
        {
            if (Fragments.Is(c.ItemBefore)) net[c.ItemBefore] = net.GetValueOrDefault(c.ItemBefore) - c.QuantityBefore;
            if (Fragments.Is(c.ItemAfter)) net[c.ItemAfter] = net.GetValueOrDefault(c.ItemAfter) + c.QuantityAfter;
        }
        var gone = -net.Values.Where(n => n < 0).Sum();
        if (gone == 0) return;
        lock (gate) Follow(visit).Gone += gone;
    }

    /// <summary>
    /// The finished records, oldest first. Those of a visit that is over do not wait.
    /// </summary>
    public List<Observation> Due(Guid visit, long nowMs, bool all = false)
    {
        var due = new List<Observation>();
        lock (gate)
        {
            foreach (var e in open.Where(e => all || e.Basis.VisitId != visit || nowMs - e.AtMs > HoldMs).ToList())
            {
                if (!open.Remove(e)) continue; // It was the discard of one before it.
                // A discard that came after its appraisal is still loose. It is not a second one.
                if (e.Result is { } result && (e.Loose || !e.Said) &&
                    open.Find(o => o.Loose != e.Loose && (o.Loose || !o.Said) && Math.Abs(o.AtMs - e.AtMs) <= PairMs && o.Result == result &&
                                   (o.Fragment ?? e.Fragment) == (e.Fragment ?? o.Fragment)) is { } same)
                {
                    if (e.Loose)
                    {
                        (same.PacketSaid, same.Fragment) = (true, e.Fragment);
                        continue;
                    }
                    open.Remove(same);
                    (e.PacketSaid, e.Fragment) = (true, same.Fragment);
                }
                due.Add(AppraisalRecords.Build(e.Basis, e.Fragment, e.Result, e.Amount,
                    e.Result == null ? null : e.Said ? true : e.Read ? false : null,
                    e.Stock, ++Follow(e.Basis.VisitId).Number));
            }
        }
        return due;
    }

    /// <summary>A record was handed to the upload queue, or the queue did not take it.</summary>
    public void Sent(Guid visit, bool taken)
    {
        lock (gate)
        {
            var tally = Follow(visit);
            if (taken) tally.Stored++;
            else tally.Refused++;
        }
    }

    /// <summary>Of this visit: [fragments gone from the bags, results shown, stored, record not taken]. Null before the first.</summary>
    public int[]? Counts(Guid visit)
    {
        lock (gate) return now.Visit == visit ? now.Counts : left?.Visit == visit ? left.Counts : null;
    }

    /// <summary>A Record in tick moved: what is not finished is forgotten. The visit's numbers and counts go on.</summary>
    public void DropOpen()
    {
        lock (gate) open.Clear();
    }

    public void Clear()
    {
        lock (gate)
        {
            open.Clear();
            (now, left) = (new(Guid.Empty), null);
        }
    }

    private Tally Follow(Guid visit)
    {
        if (now.Visit == visit) return now;
        if (left?.Visit == visit) return left;
        left = now;
        return now = new Tally(visit);
    }
}

/// <summary>
/// The payload of kind 38, the same at every appraiser: time, visit, zone, map and the appraisal. No position and nothing about
/// the player. In Gangos, which is not a field zone, this is the only record there is.
/// </summary>
internal static class AppraisalRecords
{
    public static Observation Build(Observation basis, uint? fragment, uint? result, uint? amount, bool? discarded, int? stock, int number) => new()
    {
        Kind = ObservationKind.Appraisal,
        ObservedAtMs = basis.ObservedAtMs,
        VisitId = basis.VisitId,
        TerritoryId = basis.TerritoryId,
        MapId = basis.MapId,
        FragmentId = fragment,
        AppraisalResultId = result,
        Quantity = amount,
        AppraisalDiscarded = discarded,
        FragmentsLeft = stock,
        AppraisalNumber = number
    };

    /// <summary>The upload queue gate for Gangos: exactly the fields above, and a fragment or a result of one.</summary>
    public static bool IsAllowed(Observation o) =>
        o is { Kind: ObservationKind.Appraisal, AppraisalNumber: { } number } &&
        (o.FragmentId is { } fragment ? Fragments.Is(fragment) : o.AppraisalResultId != null) &&
        (o.AppraisalResultId is not { } result || Fragments.IsResult(result)) &&
        o == Build(o, o.FragmentId, o.AppraisalResultId, o.Quantity, o.AppraisalDiscarded, o.FragmentsLeft, number);
}
