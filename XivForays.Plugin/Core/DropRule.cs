using System;
using System.Collections.Generic;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Drop rule version 2 (job 2027R, frozen 22 Dec 2026) for the Bozjan Southern Front, from capture revision 49 also for Zadnor. A direct port of its reference
/// scorer: change neither alone. It reads only deaths and rewards, their packet order and time, the killer and whether a
/// party member was away. The item gives the sort only and never chooses between kills.
/// Capture revision 49 adds one certainty to step 6 and changes no other answer: an award straight behind its death.
/// Capture revision 58 lets one death pay two different items straight behind it if the table lists both for that enemy.
/// The length of "straight behind" is <see cref="LootGap"/>. Longer than <see cref="AtOnceUs"/> it links only what no other death could have paid.
/// Capture revision 78: which fragments an enemy is listed with no longer speaks against an award straight behind its death.
/// </summary>
internal static class DropRule
{
    public enum Answer : byte
    {
        /// <summary>The kill it came from is certain under the rule. The only answer that makes a link.</summary>
        Linked = 1,
        /// <summary>A kill fits, but it may have paid nothing while a party member was away. Never a link.</summary>
        Likely = 2,
        /// <summary>Two or more kills could have paid it.</summary>
        Open = 3,
        /// <summary>No kill in view could have paid it.</summary>
        OutOfSight = 4,
        /// <summary>Part of a critical engagement payout, no kill.</summary>
        Event = 5
    }

    public enum Sort : byte { None, Fragment, Memory, Cluster }

    /// <summary>A death (<see cref="Item"/> 0) or a reward. Own: the recorder's kill, or a reward to the recorder.
    /// Hit: the recorder or the party hit or killed this enemy.</summary>
    public readonly record struct Entry(long Seq, long TickUs, bool Own, uint? Enemy, uint Item, bool Hit = false)
    {
        public bool IsDeath => Item == 0;
    }

    public readonly record struct Result(Answer Answer, long? DeathSeq);

    /// <summary>A reward straight behind its death, or behind that death's previous reward.</summary>
    public const long StepUs = 12_000;
    public const long LateUs = 100_000;
    /// <summary>An award this soon behind its death, with nothing between, is that death's also while a member is away. Of 841
    /// fragments and clusters within 12 ms of a death (832 within this span) none spoke against that enemy. One award came
    /// 59 ms behind a death that was not its own, so the span stays short.</summary>
    public static long DirectUs => LootGap.DirectUs;
    /// <summary>Loot this soon needs no look at the deaths further in front. Almost all of it comes this fast, so a death that
    /// has nothing yet by then will most likely stay without. Later than this it could be that death's, only late.
    /// Eureka and the raids use this span too: a longer <see cref="DirectUs"/> was measured in the Bozja fields only.</summary>
    public const long AtOnceUs = 2_000;
    public const long PayoutUs = 20_000;
    /// <summary>
    /// A kill of another killer this close, before or behind, and a drop of this kill is 'mixed': never linked, never likely
    /// (job 1450-C). The drop message names no enemy, so with two killers at once the order can mislead. The counter on the PC
    /// (tools/far-rolls, MIXED_US) has the same rule: change neither alone.
    /// </summary>
    public const long MixedUs = 20_000;
    private const int LookBack = 60;

    /// <summary>Did the two kills have one killer? An unknown one (0 or none named) is always another one.</summary>
    public static bool OneKiller(uint a, uint b) => a == b && a is not (0 or 0xE0000000);

    // Paid a fragment on every own kill up to 22 Dec 2026, 21:20 UTC. The list may only shrink.
    private static readonly HashSet<uint> alwaysPays =
    [
        11803, 11812, 11813, 11814, 11815, 11816, 11827, 11845, 11849, 11851, 11852, 11853, 11869, 11875, 11876, 11877
    ];

    public static Sort SortOf(uint item) =>
        item == BozjaPickups.ClusterItem ? Sort.Cluster :
        DropTable.MemoryItems.Contains(item) ? Sort.Memory :
        item is >= 30884 and <= 30899 and not 30892 or >= 33768 and <= 33776 ? Sort.Fragment : Sort.None;

    /// <summary>The answer for one reward of the recorder, or null when the evidence does not hold it.</summary>
    /// <param name="eventBetween">A skirmish or an engagement ended between the last death and the award.</param>
    /// <param name="gap">Another length of "straight behind" than the file's, for tests.</param>
    public static Result? Evaluate(IEnumerable<Entry> evidence, long awardSeq, bool memberAway, DropTable table,
        bool eventBetween = false, long? gap = null)
    {
        var all = evidence.OrderBy(e => e.Seq).ToArray();
        var payout = Payouts(all);
        var directUs = gap ?? DirectUs;
        // Other players' rewards and items of no sort count for a payout only.
        var events = all.Where(e => e.IsDeath || e.Own && SortOf(e.Item) != Sort.None).ToArray();
        var target = Array.FindIndex(events, e => !e.IsDeath && e.Seq == awardSeq);
        if (target < 0) return null;

        Sort Of(int i) => SortOf(events[i].Item);
        bool CanPay(int death, Sort sort) => sort == Sort.Memory || table.PaysSort(events[death].Enemy) is var pays &&
            (pays == Sort.None || pays == sort);
        bool Always(int death) => events[death].Enemy is { } enemy && alwaysPays.Contains(enemy);
        bool Within(int from, int to, long span) => events[to].TickUs - events[from].TickUs <= span;

        var paid = new Dictionary<int, List<int>>();
        List<int> Paid(int death) => paid.TryGetValue(death, out var list) ? list : paid[death] = [];
        var links = new int?[events.Length];
        var answers = new Answer?[events.Length];
        // Every earlier one still has its link, no item comes twice, and the table lists each of them for this enemy.
        bool Together(int death, int[] earlier, int item) =>
            earlier.All(j => links[j] == death && events[j].Item != events[item].Item) &&
            earlier.Append(item).All(i => Within(death, i, AtOnceUs) &&
                table.Check(events[death].Enemy, events[i].Item) == LinkRule.TableVerdict.Agrees);
        var wait = Math.Max(LateUs, directUs);
        bool Unpaid(int death, Sort sort) => events[death].IsDeath && CanPay(death, sort) &&
            !Paid(death).Any(k => Of(k) == Sort.Memory == (sort == Sort.Memory));
        // An award later than at once is this death's only when no other death still without one could have paid it.
        bool Alone(int death, int item) => Within(death, item, AtOnceUs) || !Enumerable.Range(0, item).Any(j =>
            j != death && Within(j, item, wait) && Unpaid(j, Of(item)));
        // The message right in front of the award, of all of them, is the death of an enemy that was hit.
        bool RightBehind(int death, int item) => Within(death, item, directUs) && events[death].Hit &&
            Array.FindIndex(all, e => e.Seq == events[item].Seq) is > 0 and var at && all[at - 1].Seq == events[death].Seq;
        var loose = new List<int>();
        var late = new HashSet<int>();
        int? front = null;
        long lastUs = 0;
        for (var i = 0; i < events.Length; i++)
        {
            if (events[i].IsDeath)
            {
                front = i;
                lastUs = events[i].TickUs;
                continue;
            }
            // 1. Event payout.
            if (payout.Contains(events[i].Seq))
            {
                answers[i] = Answer.Event;
                continue;
            }
            // 2. Straight behind.
            if (front != null && events[i].TickUs - lastUs > StepUs) front = null;
            if (front is not { } death)
            {
                loose.Add(i);
                continue;
            }
            lastUs = events[i].TickUs;
            var sort = Of(i);
            if (!CanPay(death, sort))
            {
                loose.Add(i);
                continue;
            }
            // 3a. The death already has one of this sort in this run. Fragment and cluster are one sort here.
            var same = Paid(death).Where(j => Of(j) == Sort.Memory == (sort == Sort.Memory)).ToArray();
            // 3b. Another enemy that could have paid died just before, with no reward in between.
            var twin = death > 0 && events[death - 1].IsDeath && Within(death - 1, death, StepUs) && CanPay(death - 1, sort);
            // 3c. An own kill that always pays still waits for its fragment.
            var owed = sort == Sort.Fragment && Enumerable.Range(0, death).Skip(death - LookBack).Any(j =>
                events[j].IsDeath && events[j].Own && Always(j) && Within(j, i, LateUs) && Paid(j).All(k => Of(k) != Sort.Fragment));
            // 3d. Two different items right behind one death are both its own when this enemy is listed with both. The same
            // item twice, a later one or one the table does not list for it can be another kill's: all stay open.
            var open = twin || owed || same.Length != 0 && !Together(death, same, i);
            if (open) answers[i] = Answer.Open;
            else links[i] = death;
            foreach (var j in open ? same : [])
            {
                answers[j] = Answer.Open;
                links[j] = null;
            }
            Paid(death).Add(i);
        }

        // 4. Late, and 5. nothing found.
        foreach (var i in loose)
        {
            var sort = Of(i);
            var could = new List<int>();
            for (var j = i - 1; j >= 0 && Within(j, i, wait); j--)
                if (Unpaid(j, sort))
                    could.Add(j);
            if (could is [var only] && sort == Sort.Fragment && events[only].Own && Always(only) &&
                loose.Count(k => Of(k) == Sort.Fragment && k > only && Within(only, k, LateUs)) == 1)
                links[i] = only;
            // Later than a step but still straight behind: the only death that could, and the only award behind it.
            else if (could is [var near] && RightBehind(near, i) &&
                loose.Count(k => Of(k) == Sort.Memory == (sort == Sort.Memory) && k > near && Within(near, k, wait)) == 1)
            {
                links[i] = near;
                late.Add(i);
            }
            else
                answers[i] = could.Count == 0 ? Answer.OutOfSight : Answer.Open;
        }

        if (links[target] is not { } owner)
            return new(answers[target]!.Value, null);
        // 6. Sure or likely.
        bool Proof(int i) => links[i] == owner && Of(i) == Sort.Fragment && Always(owner);
        // Nothing between: no other death, no other item block of anybody, no event end. Items of step 3d count as one block;
        // an own item that is not this death's, like a cluster of another kill, still stands between.
        bool Partner(long seq) => Array.FindIndex(events, e => e.Seq == seq) is >= 0 and var i && links[i] == owner &&
            Of(i) == Sort.Memory == (Of(target) == Sort.Memory);
        bool Direct()
        {
            var end = Array.FindIndex(all, e => e.Seq == awardSeq);
            var at = end;
            while (at > 0 && Partner(all[at - 1].Seq)) at--;
            return !eventBetween && at > 0 && all[at - 1] is { IsDeath: true, Hit: true } death && death.Seq == events[owner].Seq &&
                   all[end].TickUs - death.TickUs is >= 0 and var after && after <= directUs && Alone(owner, target);
        }
        if (late.Contains(target) && !Direct())
            return new(Answer.Open, null);
        // 7. The list of fragments can be old or wrong, so it speaks only where the order of the messages leaves a doubt. An award
        // that came later than at once leaves one: of far kills' fragments put at random moments most that hit a kill are not on its list.
        if (Of(target) == Sort.Fragment && !(Direct() && Within(owner, target, AtOnceUs)) &&
            table.Check(events[owner].Enemy, events[target].Item) == LinkRule.TableVerdict.Disagrees)
            return new(Answer.Open, null);
        var sure = !memberAway || Proof(target) || Direct() ||
            Of(target) == Sort.Memory && Enumerable.Range(owner, target - owner).Any(Proof);
        return new(sure ? Answer.Linked : Answer.Likely, events[owner].Seq);
    }

    private static HashSet<long> Payouts(Entry[] all)
    {
        var payouts = new HashSet<long>();
        var run = new List<Entry>();
        void Close()
        {
            if (run.Any(e => BozjaPickups.EngagementItems.Contains(e.Item))) payouts.UnionWith(run.Select(e => e.Seq));
            run.Clear();
        }
        foreach (var reward in all.Where(e => !e.IsDeath))
        {
            if (run.Count != 0 && reward.TickUs - run[^1].TickUs > PayoutUs) Close();
            run.Add(reward);
        }
        Close();
        return payouts;
    }
}
