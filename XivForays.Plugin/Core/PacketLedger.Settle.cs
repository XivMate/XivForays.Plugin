using System;
using System.Collections.Generic;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum Balance : byte { Balanced = 1, Imbalanced = 2, NotCheckable = 3 }
internal sealed record LedgerStats(long UnmatchedNotices, long UnmatchedPackets, long Imbalanced, long Grouped,
    long FateAssociated, long Open, long LateEntries, long SettleLagMsLast, long SettleLagMsMax,
    int LedgerSize, long ForcedSettles, long Overflow, long DeathsWithoutNotice,
    PacketPath Path, PacketPathWhy Why, int UnmatchedLightNotices, int UnmatchedKettlePackets, long QuietPackets)
{
    // Compatibility for the existing numeric debug view; integration of the new counters is a later step.
    public int Size => LedgerSize;
    public long ChainDiffs { get; init; }
}
internal sealed record GroupBalance(long[] PacketSeqs, Balance Light, Balance Exp, Balance Loot, Balance Balance);
internal sealed record SettleReport(bool Forced, string? ForceReason, int SettledEntries, int UnmatchedPackets,
    int UnmatchedNotices, int DeathsWithoutNotice, GroupBalance[] Groups, LedgerStats Stats, long QuietPackets);

internal sealed partial class PacketLedger
{
    internal const long SettleAgeUs = 750_000;
    private readonly HashSet<LedgerEntry> settled = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<LedgerEntry> late = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<long, Balance> balances = [];
    private readonly Dictionary<long, long[]> groupMembers = [];
    private readonly Dictionary<LedgerEntry, Balance> itemWindowResults = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<LedgerEntry> itemAlarmed = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<LedgerEntry> incompleteItems = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<long> lateImbalanced = [];
    private readonly HashSet<long> alarmed = [];
    private readonly HashSet<long> checkedQuantities = [];
    private readonly HashSet<long> rederivedChanges = [];
    private readonly HashSet<long> incompleteBooks = [];
    private readonly List<long> unmatchedPackets = [];
    private readonly List<long> quietPackets = [];
    private enum PacketClassification : byte { None, Alarm, Quiet }
    private readonly Dictionary<LedgerEntry, PacketClassification> countedPackets = new(ReferenceEqualityComparer.Instance);
    private readonly record struct EntryKey(long Seq, long TickUs);
    private sealed record QuietExplanation(EntryKey Evidence, EntryKey? Notice = null);
    // Recipient reservations and evidence consumption have independent eviction lifetimes.
    // Stable keys preserve both through rederivation without retaining expired entry objects.
    private readonly Dictionary<EntryKey, QuietExplanation> explanations = [];
    private readonly HashSet<EntryKey> consumedEvidence = [];
    private readonly Dictionary<(ushort Container, ushort Slot), (uint Item, uint Quantity, long TickUs)> bagSlots = [];
    private static EntryKey Key(LedgerEntry entry) => new(entry.Seq, entry.TickUs);
    private long? settledBoundary;
    private long unmatchedPacketCount, deathsWithoutNotice, imbalanced, grouped, fateAssociated, open;
    private long lateEntries, lagLast, lagMax, forcedSettles, overflow;
    private long chainDiffs;
    private long quietPacketCount;

    public void NoteChainDifference() => Guard(() => chainDiffs++);

    public long[] UnmatchedPackets { get { lock (gate) return unmatchedPackets.ToArray(); } }
    public long[] QuietPackets { get { lock (gate) return quietPackets.ToArray(); } }
    public Balance? BalanceOf(long packetSeq)
    { lock (gate) return balances.TryGetValue(packetSeq, out var b) ? b : null; }

    /// <summary>Loot can query its candidate death capture keys without selecting an owner.</summary>
    public Balance? BalanceOfCandidates(IReadOnlyList<long>? deathSeqs)
    {
        Balance? result = null;
        Guard(() =>
        {
            if (deathSeqs == null || deathSeqs.Count == 0) return;
            var known = deathSeqs.Where(balances.ContainsKey).Select(s => balances[s]).ToArray();
            if (known.Contains(Balance.Imbalanced)) result = Balance.Imbalanced;
            else if (known.Length == deathSeqs.Count) result = Combine(known);
        });
        return result;
    }

    public void NoteInventoryDelta(int item, int delta, long tickUs) => NoteItem(item, delta, tickUs, true);
    public void NoteLoot(int item, int qty, long tickUs) => NoteItem(item, qty, tickUs, false);
    /// <summary>Raw development inventory update, even when the preceding stack was not observed.</summary>
    public void NoteInventoryPacket(long seq, long tickUs, uint item, uint quantity, ushort? container = null,
        bool metadataOnly = false, ushort? slot = null) => Guard(() =>
    {
        if (path != PacketPath.On) return;
        uint? previousItem = null, previousQuantity = null;
        if (container is >= 0 and <= 3 && slot is { } s)
        {
            var key = (container.Value, s);
            // A baseline older than the retention window may be stale (an unseen empty or swap), so it is not trusted.
            if (bagSlots.TryGetValue(key, out var before) && tickUs - before.TickUs <= KeepUs)
            { previousItem = before.Item; previousQuantity = before.Quantity; }
            if (bagSlots.Count >= Capacity && !bagSlots.ContainsKey(key)) bagSlots.Clear();
            // Capture arrival order once. Settlement and rederivation must not rebuild slot baselines.
            bagSlots[key] = (item, quantity, tickUs);
        }
        Append(new LedgerEntry(CaptureKey.SessionId, seq, tickUs, 0, item, quantity, 0, 0, 0, 0)
        { InventoryPacket = true, Container = container, Slot = slot, MetadataOnly = metadataOnly,
            PreviousItem = previousItem, PreviousQuantity = previousQuantity });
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
        lock (gate) return report ?? new SettleReport(force, forceReason, 0, 0, 0, 0, [], StatsCore(), 0);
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
        long quietCount = 0;
        var noticeCount = 0;
        var deathCount = 0;
        var quietEvidence = FindQuietEvidence();
        foreach (var e in batch)
        {
            settled.Add(e);
            if (e.NoticeRow is { } r && IsPairable(r) && noticePairs.GetValueOrDefault(e) == null) noticeCount++;
            if (e.Category == 6 && !pairedPackets.Contains(e.Seq)) { deathsWithoutNotice++; deathCount++; }
            var classification = ClassifyPacket(e, quietEvidence);
            CountPacket(e, classification, quietEvidence);
            if (classification == PacketClassification.Alarm) packetCount++;
            if (classification == PacketClassification.Quiet) quietCount++;
            if (RewardKind(e) == 0) continue;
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
        rederivedChanges.Clear();
        Trim(nowTickUs);
        var report = new SettleReport(force, forceReason, batch.Length, packetCount, noticeCount, deathCount, groups, StatsCore(), quietCount);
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

    private bool IsUnmatchedPacket(LedgerEntry entry) => IsUnmatchedItem(entry) ||
        (RewardKind(entry) != 0 || entry.Kettle?.Kind == AmountKind.Forge) && !pairedPackets.Contains(entry.Seq);

    private bool Nearby(LedgerEntry a, LedgerEntry b) =>
        Within(a.TickUs, b.TickUs, PairUs) || Within(b.TickUs, a.TickUs, PairUs);

    private sealed record QuietEvidence(Dictionary<EntryKey, QuietExplanation> Assignments);

    private static (uint Item, uint Amount)? BagDecrease(LedgerEntry entry)
    {
        if (!entry.InventoryPacket || entry.Container is not (>= 0 and <= 3) || entry.Slot == null ||
            entry.PreviousItem is not > 0 || entry.PreviousQuantity is not > 0) return null;
        if (entry.A1 == 0 || entry.A2 == 0) return (entry.PreviousItem.Value, entry.PreviousQuantity.Value);
        return entry.A1 == entry.PreviousItem && entry.A2 < entry.PreviousQuantity
            ? (entry.A1, entry.PreviousQuantity.Value - entry.A2) : null;
    }

    private static uint BagIncrease(LedgerEntry entry)
    {
        if (!entry.InventoryPacket || entry.Container is not (>= 0 and <= 3) || entry.Slot == null ||
            entry.A1 == 0 || entry.A2 == 0 || entry.PreviousItem == null || entry.PreviousQuantity == null) return 0;
        if (entry.PreviousItem == 0 || entry.PreviousQuantity == 0) return entry.A2;
        return entry.A1 == entry.PreviousItem && entry.A2 > entry.PreviousQuantity
            ? entry.A2 - entry.PreviousQuantity.Value : 0;
    }

    private void ExplainBagMoves(Dictionary<EntryKey, QuietExplanation> assignments)
    {
        var decreases = entries.Where(e => BagDecrease(e) != null && !consumedEvidence.Contains(Key(e))).ToList();
        foreach (var up in entries.Where(e => BagIncrease(e) > 0 && IsUnmatchedItem(e))
                     .OrderBy(e => e.TickUs).ThenBy(e => e.Seq))
        {
            if (assignments.ContainsKey(Key(up))) continue;
            var down = decreases.Where(e => Nearby(up, e) && (e.Container != up.Container || e.Slot != up.Slot) &&
                    BagDecrease(e) is { } change && change.Item == up.A1 && change.Amount == BagIncrease(up))
                .OrderBy(e => Math.Abs((decimal)e.TickUs - up.TickUs)).ThenBy(e => e.Seq).FirstOrDefault();
            if (down == null) continue;
            assignments[Key(up)] = new QuietExplanation(Key(down));
            decreases.Remove(down);
        }
    }

    // Uncounted assignments use retained evidence; counted reservations survive evidence eviction.
    private void ConsumeNearby(IEnumerable<LedgerEntry> recipients, IEnumerable<LedgerEntry> evidence,
        Dictionary<EntryKey, QuietExplanation> assignments, bool bag = false)
    {
        var available = evidence.Where(e => !consumedEvidence.Contains(Key(e))).ToList();
        foreach (var recipient in recipients.OrderBy(e => e.TickUs).ThenBy(e => e.Seq))
        {
            if (explanations.ContainsKey(Key(recipient))) continue;
            var match = available.Where(e => Nearby(recipient, e) && (!bag || e.A2 == recipient.A1))
                .OrderBy(e => Math.Abs((decimal)e.TickUs - recipient.TickUs)).ThenBy(e => e.Seq).FirstOrDefault();
            if (match == null) continue;
            assignments[Key(recipient)] = new QuietExplanation(Key(match), bag ? assignments[Key(match)].Evidence : null);
            available.Remove(match);
        }
    }

    private QuietEvidence FindQuietEvidence()
    {
        var assignments = new Dictionary<EntryKey, QuietExplanation>(explanations);
        var notices = entries.Where(e => e.NoticeRow == 3743).ToArray();
        var carriers = entries.Where(e => e.Category == 517 && e.A1 == 3743).ToArray();
        ConsumeNearby(carriers, notices, assignments);
        ConsumeNearby(entries.Where(e => e.InventoryPacket && e.Container == 2000 &&
                e.A1 == FieldworkRows.GilItemId && !e.MetadataOnly),
            entries.Where(e => e.Category == 517 && LogNotices.GilRows.Contains(e.A1)), assignments);
        var retainedNotices = notices.Select(Key).ToHashSet();
        ConsumeNearby(entries.Where(e => e.InventoryPacket && e.Container is >= 0 and <= 3 && BagDecrease(e) == null),
            carriers.Where(e => assignments.TryGetValue(Key(e), out var explanation) &&
                retainedNotices.Contains(explanation.Evidence)), assignments, bag: true);
        ExplainBagMoves(assignments);
        return new QuietEvidence(assignments);
    }

    private PacketClassification ClassifyPacket(LedgerEntry entry, QuietEvidence evidence)
    {
        if (BagDecrease(entry) != null) return PacketClassification.Quiet;
        if (!IsUnmatchedPacket(entry)) return PacketClassification.None;
        if (evidence.Assignments.ContainsKey(Key(entry))) return PacketClassification.Quiet;
        if (entry.InventoryPacket && entry.MetadataOnly &&
            (entry.Container is 1000 or 2000 or >= 3200 and <= 3599))
            return PacketClassification.Quiet;
        if (entry.Category == 517 && (LogNotices.IsExchange(entry.A1) || LogNotices.GilRows.Contains(entry.A1) ||
            entry.A1 == 2173))
            return PacketClassification.Quiet;
        return PacketClassification.Alarm;
    }

    // Compare with what was counted, not a classification recomputed after new evidence arrived.
    private void CountPacket(LedgerEntry entry, PacketClassification classification, QuietEvidence evidence)
    {
        if (classification == PacketClassification.Quiet && !explanations.ContainsKey(Key(entry)) &&
            evidence.Assignments.TryGetValue(Key(entry), out var explanation))
        {
            // A settled bag also reserves its carrier's notice, even if the carrier has not settled yet.
            if (explanation.Notice is { } notice && !explanations.ContainsKey(explanation.Evidence))
                ReserveExplanation(explanation.Evidence, new QuietExplanation(notice));
            ReserveExplanation(Key(entry), explanation);
        }
        var before = countedPackets.GetValueOrDefault(entry);
        countedPackets[entry] = classification;
        if (before == classification) return;
        if (before == PacketClassification.Alarm) { unmatchedPacketCount--; unmatchedPackets.Remove(entry.Seq); }
        if (before == PacketClassification.Quiet) { quietPacketCount--; quietPackets.Remove(entry.Seq); }
        if (classification == PacketClassification.Alarm)
        {
            unmatchedPacketCount++;
            unmatchedPackets.Add(entry.Seq);
            if (unmatchedPackets.Count > Capacity) unmatchedPackets.RemoveAt(0);
        }
        if (classification == PacketClassification.Quiet)
        {
            quietPacketCount++;
            quietPackets.Add(entry.Seq);
            if (quietPackets.Count > Capacity) quietPackets.RemoveAt(0);
        }
    }

    private void ReserveExplanation(EntryKey recipient, QuietExplanation explanation)
    {
        if (explanations.Count >= Capacity)
            explanations.Remove(explanations.Keys.OrderBy(k => k.TickUs).ThenBy(k => k.Seq).First());
        explanations[recipient] = explanation;
        consumedEvidence.Add(explanation.Evidence);
    }

    private void RefreshCountedPackets()
    {
        var evidence = FindQuietEvidence();
        foreach (var entry in settled)
        {
            var classification = ClassifyPacket(entry, evidence);
            CountPacket(entry, classification, evidence);
        }
    }

    private GroupBalance[] Reconcile(LedgerEntry[] batch, bool rederived = false)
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
            foreach (var key in completeCandidates.GetValueOrDefault(e.Seq, []))
            {
                if (owners.TryGetValue(key, out var other)) parent[Root(e.Seq)] = Root(other);
                else owners[key] = e.Seq;
            }
        }
        var result = new List<GroupBalance>();
        var windows = ItemWindows();
        var associated = new HashSet<LedgerEntry>(ReferenceEqualityComparer.Instance);
        groupMembers.Clear();
        foreach (var component in rewards.GroupBy(e => Root(e.Seq)))
        {
            var all = component.ToArray();
            var book = all.Where(e => settled.Contains(e)).OrderBy(e => e.TickUs).ThenBy(e => e.Seq).ToArray();
            var deaths = all.SelectMany(e => completeCandidates.GetValueOrDefault(e.Seq, [])).Distinct().ToArray();
            var start = entries.Where(e => e.Category == 6 && deaths.Contains(e.Seq)).Select(e => e.TickUs)
                .Concat(all.Select(e => e.TickUs)).Min();
            var end = all.Max(e => e.TickUs);
            var itemWindows = windows.Where(w => w.Any(e =>
                (decimal)e.TickUs >= (decimal)start - PairUs && (decimal)e.TickUs <= (decimal)end + PairUs)).ToArray();
            foreach (var window in itemWindows) associated.Add(window[0]);
            if (book.Length == 0) continue;
            var settledDeaths = entries.Where(e => e.Category == 6 && deaths.Contains(e.Seq) && settled.Contains(e)).Select(e => e.Seq);
            var members = book.Select(e => e.Seq).Concat(settledDeaths).Distinct().ToArray();
            foreach (var seq in members) groupMembers[seq] = members;
            var changed = book.Any(e => batch.Contains(e)) || members.Any(rederivedChanges.Contains);
            var groupLoot = ItemResults(itemWindows.Select(WindowBalance).ToArray());
            changed |= itemWindows.Any(w => w.Any(batch.Contains));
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
            var previousAlarm = members.Any(lateImbalanced.Contains);
            var books = new List<Balance>();
            if (book.Any(e => RewardKind(e) == 3)) books.Add(light);
            if (book.Any(e => RewardKind(e) == 2)) books.Add(exp);
            if (groupLoot != Balance.NotCheckable) books.Add(groupLoot);
            var balance = Combine(books.ToArray());
            if (balance == Balance.Balanced && all.Any(e => incompleteBooks.Contains(e.Seq))) balance = Balance.NotCheckable;
            if (rederived && members.Any(s => balances.TryGetValue(s, out var old) && old != balance))
            {
                foreach (var seq in members) lateImbalanced.Add(seq);
                previousAlarm = true;
            }
            if (previousAlarm) balance = Balance.Imbalanced;
            var balanceChanged = book.Any(e => !balances.TryGetValue(e.Seq, out var old) || old != balance);
            foreach (var seq in members) balances[seq] = balance;
            if (balance == Balance.Imbalanced && !members.Any(alarmed.Contains)) imbalanced++;
            if (balance == Balance.Imbalanced) foreach (var seq in members) alarmed.Add(seq);
            if (changed || balanceChanged)
                result.Add(new GroupBalance(book.Select(e => e.Seq).ToArray(), light, exp, groupLoot, balance));
        }
        foreach (var window in windows)
        {
            var loot = WindowBalance(window);
            var changed = window.Any(batch.Contains) || !itemWindowResults.TryGetValue(window[0], out var old) || old != loot;
            itemWindowResults[window[0]] = loot;
            if (associated.Contains(window[0]) || !window.Any(settled.Contains)) continue;
            if (loot == Balance.Imbalanced && !window.Any(itemAlarmed.Contains))
            {
                imbalanced++;
                foreach (var entry in window) itemAlarmed.Add(entry);
            }
            if (changed) result.Add(new GroupBalance([], Balance.NotCheckable, Balance.NotCheckable, loot, loot));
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
        if (packets.Length == 0 || packets.Any(e => e.A4 == 0) ||
            packets.Select(e => e.A1).Distinct().Count() != 1) return Balance.NotCheckable;
        static bool Before(LedgerEntry a, LedgerEntry b) => a.TickUs < b.TickUs || a.TickUs == b.TickUs && a.Seq < b.Seq;
        long? Step(LedgerEntry previous, LedgerEntry next)
        {
            if (previous.A4 == 0 || next.A4 == 0) return null;
            if (entries.Any(e => e.Gap && Before(previous, e) && Before(e, next))) return null;
            var levels = entries.Where(e => e.NoticeRow is 9053 or 9054 && Before(previous, e) && Before(e, next)).ToArray();
            if (previous.A4 == next.A4)
                return levels.Length == 0 ? (long)next.A3 - previous.A3 : null;
            if (levels.Length != 1) return null;
            var level = levels[0];
            var after = level.Parameters.FirstOrDefaultNullable(FieldworkRows.LevelToParam);
            var before = level.Parameters.FirstOrDefaultNullable(FieldworkRows.LevelFromParam);
            if (after == null || before == null ||
                (long)after.Value - before.Value != (level.NoticeRow == 9053 ? 1 : -1)) return null;
            return level.NoticeRow == 9053 ? (long)previous.A4 - previous.A3 + next.A3 :
                (long)next.A3 - next.A4 - previous.A3;
        }
        var first = packets[0];
        long change = first.A5;
        if (first.A3 < first.A5)
        {
            var prior = entries.Where(e => RewardKind(e) == 2 && e.A1 == first.A1 && Before(e, first))
                .OrderBy(e => e.TickUs).ThenBy(e => e.Seq).LastOrDefault();
            if (prior == null || prior.A4 == first.A4 || Step(prior, first) is not { } initial) return Balance.NotCheckable;
            change = initial;
        }
        for (var i = 1; i < packets.Length; i++)
        {
            if (Step(packets[i - 1], packets[i]) is not { } step) return Balance.NotCheckable;
            change += step;
        }
        return packets.Sum(e => (long)e.A5) == change ? Balance.Balanced : Balance.Imbalanced;
    }

    // Per-item windows use the existing notice window and retained journal, independently of settle cutoffs.
    private LedgerEntry[][] ItemWindows()
    {
        var windows = new List<LedgerEntry[]>();
        foreach (var item in entries.Where(e => e.Item != null).GroupBy(e => e.Item))
        {
            var current = new List<LedgerEntry>();
            foreach (var entry in item.OrderBy(e => e.TickUs).ThenBy(e => e.Seq))
            {
                if (current.Count > 0 && !Within(current[^1].TickUs, entry.TickUs, PairUs))
                { windows.Add(current.ToArray()); current.Clear(); }
                current.Add(entry);
            }
            if (current.Count > 0) windows.Add(current.ToArray());
        }
        return windows.ToArray();
    }

    private Balance WindowBalance(LedgerEntry[] window) => window.All(settled.Contains) && !window.Any(incompleteItems.Contains)
        ? ItemBalance(window) : Balance.NotCheckable;
    private static Balance ItemResults(Balance[] results) => results.Contains(Balance.Imbalanced) ? Balance.Imbalanced :
        results.Contains(Balance.Balanced) ? Balance.Balanced : Balance.NotCheckable;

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
        entries.Count(e => (RewardKind(e) == 3 || e.Kettle?.Kind == AmountKind.Forge) && !pairedPackets.Contains(e.Seq)), quietPacketCount) { ChainDiffs = chainDiffs };

    private void Drop(LedgerEntry[] expired)
    {
        if (expired.Length == 0) return;
        var removed = expired.ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var window in ItemWindows())
            if (window.Any(removed.Contains))
                foreach (var remaining in window.Where(e => !removed.Contains(e))) incompleteItems.Add(remaining);
        var expiredDeaths = expired.Where(e => e.Category == 6).Select(e => e.Seq).ToHashSet();
        foreach (var pair in completeCandidates)
            if (pair.Value.Any(expiredDeaths.Contains)) incompleteBooks.Add(pair.Key);
        entries.RemoveAll(e => removed.Contains(e));
        foreach (var e in expired)
        {
            if (e.Category == 109 && e.A2 == 6 &&
                (!prefixBaselines.TryGetValue(e.A1, out var previous) || previous.Tick <= e.TickUs))
            {
                if (prefixBaselines.Count >= Capacity && !prefixBaselines.ContainsKey(e.A1)) prefixBaselines.Clear();
                prefixBaselines[e.A1] = (checked((int)e.A3), checked((int)e.A4), e.TickUs);
                if (prefixLastKettle == null || prefixLastKettle.Value.Tick <= e.TickUs) prefixLastKettle = (e.A1, e.TickUs);
            }
            settled.Remove(e); late.Remove(e); delivered.Remove(e); noticePairs.Remove(e);
            countedPackets.Remove(e);
            explanations.Remove(Key(e));
            consumedEvidence.Remove(Key(e));
            itemWindowResults.Remove(e); itemAlarmed.Remove(e); incompleteItems.Remove(e); groupMembers.Remove(e.Seq);
            if (e.NoticeRow != null) pairedNotices.Remove(e.Seq);
            else
            {
                pairedPackets.Remove(e.Seq); links.Remove(e.Seq); balances.Remove(e.Seq);
                completeCandidates.Remove(e.Seq);
                lateImbalanced.Remove(e.Seq); alarmed.Remove(e.Seq);
                checkedQuantities.Remove(e.Seq);
                rederivedChanges.Remove(e.Seq); incompleteBooks.Remove(e.Seq);
            }
        }
        var deaths = entries.Where(e => e.Category == 6).Select(e => e.Seq).ToHashSet();
        consumed.RemoveWhere(c => !deaths.Contains(c.Death));
        var retained = entries.Select(e => e.Seq).ToHashSet();
        foreach (var seq in groupMembers.Keys.ToArray()) groupMembers[seq] = groupMembers[seq].Where(retained.Contains).ToArray();
    }

    private void ClearReconciliation()
    {
        links.Clear(); consumed.Clear(); noticePairs.Clear(); delivered.Clear(); settled.Clear(); late.Clear();
        balances.Clear(); groupMembers.Clear(); itemWindowResults.Clear(); itemAlarmed.Clear(); incompleteItems.Clear(); completeCandidates.Clear();
        memoryHistory.Clear(); prefixBaselines.Clear(); prefixLastKettle = null;
        lateImbalanced.Clear(); alarmed.Clear(); checkedQuantities.Clear(); settledBoundary = null;
        rederivedChanges.Clear(); incompleteBooks.Clear();
        countedPackets.Clear();
        explanations.Clear(); consumedEvidence.Clear();
        bagSlots.Clear();
        // Session counters and the bounded alarm and quiet audit lists survive visit resets.
    }
}
