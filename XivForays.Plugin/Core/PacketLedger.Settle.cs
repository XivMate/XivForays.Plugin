using System;
using System.Collections.Generic;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum Balance : byte { Balanced = 1, Imbalanced = 2, NotCheckable = 3 }
internal sealed record LedgerStats(long UnmatchedNotices, long UnmatchedPackets, long Imbalanced, long Grouped,
    long FateAssociated, long Open, long LateEntries, long SettleLagMsLast, long SettleLagMsMax,
    int LedgerSize, long ForcedSettles, long Overflow, long DeathsWithoutNotice,
    PacketPath Path, PacketPathWhy Why, int UnmatchedLightNotices, int UnmatchedKettlePackets)
{
    // Compatibility for the existing numeric debug view; integration of the new counters is a later step.
    public int Size => LedgerSize;
    public long ChainDiffs { get; init; }
}
internal sealed record GroupBalance(long[] PacketSeqs, Balance Light, Balance Exp, Balance Loot, Balance Balance);
internal sealed record SettleReport(bool Forced, string? ForceReason, int SettledEntries, int UnmatchedPackets,
    int UnmatchedNotices, int DeathsWithoutNotice, GroupBalance[] Groups, LedgerStats Stats);

internal sealed partial class PacketLedger
{
    internal const long SettleAgeUs = 750_000;
    private readonly HashSet<LedgerEntry> settled = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<LedgerEntry> late = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<long, Balance> balances = [];
    private readonly Dictionary<long, Balance> lootBalances = [];
    private readonly HashSet<long> lateImbalanced = [];
    private readonly HashSet<long> alarmed = [];
    private readonly HashSet<long> checkedQuantities = [];
    private readonly List<long> unmatchedPackets = [];
    private long? settledBoundary;
    private long unmatchedPacketCount, deathsWithoutNotice, imbalanced, grouped, fateAssociated, open;
    private long lateEntries, lagLast, lagMax, forcedSettles, overflow;
    private long chainDiffs;

    public void NoteChainDifference() => Guard(() => chainDiffs++);

    public long[] UnmatchedPackets { get { lock (gate) return unmatchedPackets.ToArray(); } }
    public Balance? BalanceOf(long packetSeq)
    { lock (gate) return balances.TryGetValue(packetSeq, out var b) ? b : null; }

    public void NoteInventoryDelta(int item, int delta, long tickUs) => NoteItem(item, delta, tickUs, true);
    public void NoteLoot(int item, int qty, long tickUs) => NoteItem(item, qty, tickUs, false);
    /// <summary>Raw development inventory update, even when the preceding stack was not observed.</summary>
    public void NoteInventoryPacket(long seq, long tickUs, uint item, uint quantity) => Guard(() =>
    {
        if (path == PacketPath.On)
            Append(new LedgerEntry(CaptureKey.SessionId, seq, tickUs, 0, item, quantity, 0, 0, 0, 0)
                { InventoryPacket = true });
    });
    private void NoteItem(int item, int delta, long tickUs, bool inventory) => Guard(() =>
    {
        if (path != PacketPath.On) return;
        Append(new LedgerEntry(CaptureKey.SessionId, CaptureKey.Next(), tickUs, 0, 0, 0, 0, 0, 0, 0)
        { Item = item, Delta = delta, Inventory = inventory });
    });

    public SettleReport Settle(long nowTickUs, bool force = false, string? forceReason = null)
    {
        SettleReport? report = null;
        Guard(() => report = SettleCore(nowTickUs, force, forceReason));
        lock (gate) return report ?? new SettleReport(force, forceReason, 0, 0, 0, 0, [], StatsCore());
    }

    private SettleReport SettleCore(long nowTickUs, bool force, string? forceReason)
    {
        if (force) forcedSettles++;
        var pending = entries.Where(e => !settled.Contains(e)).ToArray();
        lagLast = pending.Length == 0 ? 0 : (long)Math.Min(long.MaxValue,
            Math.Max(0, ((decimal)nowTickUs - pending.Min(e => e.TickUs)) / 1000));
        lagMax = Math.Max(lagMax, lagLast);
        var batch = pending.Where(e => force || OlderThan(nowTickUs, e.TickUs, SettleAgeUs)).ToArray();
        var packetCount = 0;
        var noticeCount = 0;
        var deathCount = 0;
        foreach (var e in batch)
        {
            settled.Add(e);
            if (e.NoticeRow is { } r && IsPairable(r) && noticePairs.GetValueOrDefault(e) == null) noticeCount++;
            if (e.Category == 6 && !pairedPackets.Contains(e.Seq)) { deathsWithoutNotice++; deathCount++; }
            if (IsUnmatchedItem(e))
            {
                unmatchedPacketCount++; packetCount++;
                unmatchedPackets.Add(e.Seq);
                if (unmatchedPackets.Count > Capacity) unmatchedPackets.RemoveAt(0);
            }
            if (RewardKind(e) == 0) continue;
            if (!pairedPackets.Contains(e.Seq))
            {
                unmatchedPacketCount++; packetCount++;
                unmatchedPackets.Add(e.Seq);
                if (unmatchedPackets.Count > Capacity) unmatchedPackets.RemoveAt(0);
            }
            switch (links.GetValueOrDefault(e.Seq)?.Verdict)
            {
                case LinkVerdict.GroupedSeveralDeaths: case LinkVerdict.GroupedDeathAndFate: grouped++; break;
                case LinkVerdict.FateAssociated: fateAssociated++; break;
                case LinkVerdict.Open: open++; break;
            }
        }
        var boundary = force ? Math.Max(nowTickUs, newestTick) :
            (long)Math.Max(long.MinValue, (decimal)nowTickUs - SettleAgeUs);
        settledBoundary = settledBoundary == null ? boundary : Math.Max(settledBoundary.Value, boundary);
        // Reconcile connected components over retained history, not just this batch. This preserves books
        // when the age cutoff falls inside a burst; each entry's unmatched counters are still taken once.
        var groups = Reconcile(batch);
        Trim(nowTickUs);
        var report = new SettleReport(force, forceReason, batch.Length, packetCount, noticeCount, deathCount, groups, StatsCore());
        Settled?.Invoke(report);
        return report;
    }

    // Raw item evidence never participates in death ownership. Both award routes can describe the same notice.
    private bool IsUnmatchedItem(LedgerEntry entry)
    {
        var item = entry.Category == 517 ? (long?)entry.A2 :
            entry is { Category: 109, A2: 1 } ? entry.A3 : entry.InventoryPacket ? entry.A1 : null;
        if (item == null) return false;
        return !entries.Any(n => n.Item == item && !n.Inventory &&
            (Within(entry.TickUs, n.TickUs, PairUs) || Within(n.TickUs, entry.TickUs, PairUs)));
    }

    private GroupBalance[] Reconcile(LedgerEntry[] batch)
    {
        var rewards = entries.Where(e => RewardKind(e) != 0 && links.ContainsKey(e.Seq)).ToArray();
        var parent = rewards.ToDictionary(e => e.Seq, e => e.Seq);
        long Root(long s)
        {
            while (parent[s] != s) { parent[s] = parent[parent[s]]; s = parent[s]; }
            return s;
        }
        var owners = new Dictionary<long, long>();
        foreach (var e in rewards)
        {
            var link = links[e.Seq];
            foreach (var key in link.CandidateDeathSeqs)
            {
                if (owners.TryGetValue(key, out var other)) parent[Root(e.Seq)] = Root(other);
                else owners[key] = e.Seq;
            }
        }
        var result = new List<GroupBalance>();
        // The item hooks deliberately provide batch totals only, with no invented death ownership.
        var items = batch.Where(e => e.Item != null).ToArray();
        var loot = ItemBalance(items);
        foreach (var component in rewards.GroupBy(e => Root(e.Seq)))
        {
            var all = component.ToArray();
            var book = all.Where(e => settled.Contains(e)).OrderBy(e => e.Seq).ToArray();
            if (book.Length == 0) continue;
            var changed = book.Any(e => batch.Contains(e));
            var groupLoot = book.Select(e => lootBalances.GetValueOrDefault(e.Seq, Balance.NotCheckable))
                .FirstOrDefault(b => b != Balance.NotCheckable, Balance.NotCheckable);
            if (changed && items.Length > 0) groupLoot = loot;
            foreach (var e in book) lootBalances[e.Seq] = groupLoot;
            var expWasChecked = book.Any(e => RewardKind(e) == 2 && checkedQuantities.Contains(e.Seq));
            var lightWasChecked = book.Any(e => RewardKind(e) == 3 && checkedQuantities.Contains(e.Seq));
            if (book.Any(e => batch.Contains(e) && late.Contains(e) &&
                (RewardKind(e) == 2 && e.A5 != 0 && expWasChecked || RewardKind(e) == 3 && lightWasChecked)))
                foreach (var e in book) lateImbalanced.Add(e.Seq);
            var light = LightBalance(book);
            var exp = ExpBalance(book);
            foreach (var e in book)
                if (RewardKind(e) == 2 && exp != Balance.NotCheckable || RewardKind(e) == 3 && light != Balance.NotCheckable)
                    checkedQuantities.Add(e.Seq);
            var previousLootAlarm = book.Any(e => lateImbalanced.Contains(e.Seq));
            var books = new List<Balance>();
            if (book.Any(e => RewardKind(e) == 3)) books.Add(light);
            if (book.Any(e => RewardKind(e) == 2)) books.Add(exp);
            if (groupLoot != Balance.NotCheckable) books.Add(groupLoot);
            var balance = Combine(books.ToArray());
            if (previousLootAlarm) balance = Balance.Imbalanced;
            if (groupLoot == Balance.Imbalanced)
                foreach (var e in book) lateImbalanced.Add(e.Seq);
            var balanceChanged = book.Any(e => !balances.TryGetValue(e.Seq, out var old) || old != balance);
            foreach (var e in book) balances[e.Seq] = balance;
            if (balance == Balance.Imbalanced && !book.Any(e => alarmed.Contains(e.Seq))) imbalanced++;
            if (balance == Balance.Imbalanced) foreach (var e in book) alarmed.Add(e.Seq);
            if (changed || balanceChanged)
                result.Add(new GroupBalance(book.Select(e => e.Seq).ToArray(), light, exp, groupLoot, balance));
        }
        // Item-only batches still expose their check in the report.
        if (result.Count == 0 && items.Length > 0)
        {
            if (loot == Balance.Imbalanced) imbalanced++;
            result.Add(new GroupBalance([], Balance.NotCheckable, Balance.NotCheckable, loot, loot));
        }
        return result.ToArray();
    }

    private static Balance Combine(params Balance[] books) => books.Contains(Balance.Imbalanced) ? Balance.Imbalanced :
        books.Length == 0 || books.Contains(Balance.NotCheckable) ? Balance.NotCheckable : Balance.Balanced;

    private Balance LightBalance(LedgerEntry[] book)
    {
        var packets = book.Where(e => RewardKind(e) == 3).ToArray();
        if (packets.Length == 0 || packets.Select(e => e.A1).Distinct().Count() != 1 ||
            packets.Any(e => e.Kettle!.Kind != AmountKind.Exact)) return Balance.NotCheckable;
        var first = packets[0]; var last = packets[^1];
        if (entries.Any(e => (e.Gap || e.Kettle?.Kind == AmountKind.Forge) &&
            e.TickUs >= first.TickUs && e.TickUs <= last.TickUs)) return Balance.NotCheckable;
        var baseline = first.Kettle!;
        if (baseline.BaseYield == null || baseline.BaseBar == null) return Balance.NotCheckable;
        var change = (long)last.A3 * 100 + last.A4 - ((long)baseline.BaseYield.Value * 100 + baseline.BaseBar.Value);
        return packets.Sum(e => (long)e.Kettle!.Amount!.Value) == change ? Balance.Balanced : Balance.Imbalanced;
    }

    private Balance ExpBalance(LedgerEntry[] book)
    {
        var packets = book.Where(e => RewardKind(e) == 2).ToArray();
        if (packets.Length == 0 || packets.Select(e => e.A4).Distinct().Count() != 1) return Balance.NotCheckable;
        var first = packets[0]; var last = packets[^1];
        if (entries.Any(e => e.NoticeRow is 9053 or 9054 && e.TickUs >= first.TickUs && e.TickUs <= last.TickUs))
            return Balance.NotCheckable;
        var change = (long)last.A3 - ((long)first.A3 - first.A5);
        return packets.Sum(e => (long)e.A5) == change ? Balance.Balanced : Balance.Imbalanced;
    }

    private static Balance ItemBalance(LedgerEntry[] items)
    {
        var checkable = false;
        foreach (var item in items.GroupBy(e => e.Item))
        {
            if (!item.Any(e => e.Inventory) || !item.Any(e => !e.Inventory)) continue;
            checkable = true;
            if (item.Where(e => e.Inventory).Sum(e => (long)e.Delta) != item.Where(e => !e.Inventory).Sum(e => (long)e.Delta))
                return Balance.Imbalanced;
        }
        return checkable ? Balance.Balanced : Balance.NotCheckable;
    }

    public LedgerStats Stats { get { lock (gate) return StatsCore(); } }
    private LedgerStats StatsCore() => new(unmatchedNoticeCount, unmatchedPacketCount, imbalanced, grouped,
        fateAssociated, open, lateEntries, lagLast, lagMax, entries.Count, forcedSettles, overflow, deathsWithoutNotice,
        path, why, entries.Count(e => e.NoticeRow is { } r && LightGainRows.Type(r) != null && noticePairs.GetValueOrDefault(e) == null),
        entries.Count(e => e.Kettle != null && !pairedPackets.Contains(e.Seq))) { ChainDiffs = chainDiffs };

    private void Drop(LedgerEntry[] expired)
    {
        if (expired.Length == 0) return;
        var removed = expired.ToHashSet(ReferenceEqualityComparer.Instance);
        entries.RemoveAll(e => removed.Contains(e));
        foreach (var e in expired)
        {
            settled.Remove(e); late.Remove(e); delivered.Remove(e); noticePairs.Remove(e);
            if (e.NoticeRow != null) pairedNotices.Remove(e.Seq);
            else
            {
                pairedPackets.Remove(e.Seq); links.Remove(e.Seq); balances.Remove(e.Seq);
                lootBalances.Remove(e.Seq);
                lateImbalanced.Remove(e.Seq); alarmed.Remove(e.Seq);
                checkedQuantities.Remove(e.Seq);
            }
        }
        var deaths = entries.Where(e => e.Category == 6).Select(e => e.Seq).ToHashSet();
        consumed.RemoveWhere(c => !deaths.Contains(c.Death));
    }

    private void ClearReconciliation()
    {
        links.Clear(); consumed.Clear(); noticePairs.Clear(); delivered.Clear(); settled.Clear(); late.Clear();
        balances.Clear(); lootBalances.Clear(); lateImbalanced.Clear(); alarmed.Clear(); checkedQuantities.Clear(); settledBoundary = null;
        // Session counters and the bounded unmatched audit lists survive visit resets.
    }
}
