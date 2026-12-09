using System;
using System.Collections.Generic;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal sealed partial class PacketLedger
{
    private readonly List<(int Yield, int Bar, long Tick)> memoryHistory = [];
    private readonly Dictionary<uint, (int Yield, int Bar, long Tick)> prefixBaselines = [];
    private (uint Director, long Tick)? prefixLastKettle;

    private static bool SameLink(PacketLink? a, PacketLink? b) => a == null ? b == null : b != null &&
        a.Verdict == b.Verdict && a.OwnerDeathSeq == b.OwnerDeathSeq &&
        a.PairingAmbiguous == b.PairingAmbiguous && a.OrderDeathSeq == b.OrderDeathSeq && a.CandidateDeathSeqs.SequenceEqual(b.CandidateDeathSeqs) &&
        a.FateSeqs.SequenceEqual(b.FateSeqs);

    private static bool SamePair(NoticePairing? a, NoticePairing? b) => a == null ? b == null : b != null &&
        a.PacketSeq == b.PacketSeq && a.PairingAmbiguous == b.PairingAmbiguous && SameLink(a.Link, b.Link) &&
        (a as LightPairing)?.Amount == (b as LightPairing)?.Amount;

    // Derivation has no callbacks, capture-key allocation or external inputs. Raw snapshots stay immutable.
    private void Rederive()
    {
        var derived = new PacketLedger { territory = territory };
        foreach (var p in carried) derived.carried[p.Key] = p.Value;
        derived.itemUses.AddRange(itemUses);
        foreach (var p in explanations) derived.explanations[p.Key] = p.Value;
        derived.consumedEvidence.UnionWith(consumedEvidence);
        var ordered = entries.OrderBy(e => e.TickUs).ThenBy(e => e.Seq).ToArray();
        var samples = memoryHistory.OrderBy(m => m.Tick).ToArray();
        var sampleIndex = 0;
        derived.lastKettle = prefixLastKettle;
        var replacements = new Dictionary<LedgerEntry, LedgerEntry>(ReferenceEqualityComparer.Instance);
        foreach (var original in ordered)
        {
            while (sampleIndex < samples.Length && samples[sampleIndex].Tick < original.TickUs)
                derived.memory = samples[sampleIndex++];
            if (original.Gap) derived.ClearBaselines();
            var entry = original;
            if (entry.Category == 109 && entry.A2 == 6)
            {
                if (!derived.baselines.ContainsKey(entry.A1) && prefixBaselines.TryGetValue(entry.A1, out var seed) && seed.Tick < entry.TickUs)
                    derived.baselines[entry.A1] = (seed.Yield, seed.Bar);
                entry = entry with { Kettle = derived.ComputeAmount(entry.A1, entry.A3, entry.A4, entry.A5, entry.TickUs) };
            }
            replacements[original] = entry;
            derived.entries.Add(entry);
            if (RewardKind(entry) != 0) derived.ComputeLink(entry);
            if (entry.NoticeRow != null) derived.PairNotice(entry);
        }
        // A changed result belonging to a settled group is an alarm even if its new quantities balance.
        void Alarm(long seq)
        {
            if (groupMembers.TryGetValue(seq, out var members))
            {
                foreach (var member in members) lateImbalanced.Add(member);
                // Preserve the settled group's alarm identity even if the new links split its members.
                if (!members.Any(alarmed.Contains)) imbalanced++;
                alarmed.UnionWith(members);
            }
            else if (settled.Any(e => e.Seq == seq)) lateImbalanced.Add(seq);
        }
        foreach (var old in entries)
        {
            var current = replacements[old];
            if (!SameLink(links.GetValueOrDefault(old.Seq), derived.links.GetValueOrDefault(old.Seq)) ||
                old.Kettle != current.Kettle ||
                !completeCandidates.GetValueOrDefault(old.Seq, []).SequenceEqual(derived.completeCandidates.GetValueOrDefault(old.Seq, [])))
                Alarm(old.Seq);
            var oldPair = noticePairs.GetValueOrDefault(old);
            var newPair = derived.noticePairs.GetValueOrDefault(current);
            if (!SamePair(oldPair, newPair))
            {
                if (oldPair != null) Alarm(oldPair.PacketSeq);
                if (newPair != null) Alarm(newPair.PacketSeq);
            }
        }
        // Correct retained contributions while preserving counters and audit rows for expired history.
        unmatchedNoticeCount += derived.unmatchedNoticeCount - noticePairs.Count(p => p.Value == null);
        unmatchedNotices.RemoveAll(n => entries.Any(e => e.NoticeRow == n.Row && e.Seq == n.Seq && e.TickUs == n.TickUs));
        unmatchedNotices.AddRange(derived.unmatchedNotices);
        if (unmatchedNotices.Count > Capacity) unmatchedNotices.RemoveRange(0, unmatchedNotices.Count - Capacity);
        var quietEvidence = derived.FindQuietEvidence();
        foreach (var old in settled)
        {
            var current = replacements[old];
            CountPacket(old, derived.ClassifyPacket(current, quietEvidence), quietEvidence);
            if (old.Category == 6)
                deathsWithoutNotice += (derived.pairedPackets.Contains(old.Seq) ? 0 : 1) - (pairedPackets.Contains(old.Seq) ? 0 : 1);
            var before = links.GetValueOrDefault(old.Seq)?.Verdict;
            var after = derived.links.GetValueOrDefault(old.Seq)?.Verdict;
            static int Grouped(LinkVerdict? v) => v is LinkVerdict.GroupedSeveralDeaths or LinkVerdict.GroupedDeathAndFate ? 1 : 0;
            grouped += Grouped(after) - Grouped(before);
            fateAssociated += (after == LinkVerdict.FateAssociated ? 1 : 0) - (before == LinkVerdict.FateAssociated ? 1 : 0);
            open += (after == LinkVerdict.Open ? 1 : 0) - (before == LinkVerdict.Open ? 1 : 0);
        }
        var remappedCounts = countedPackets.Select(p => (Entry: replacements[p.Key], p.Value)).ToArray();
        countedPackets.Clear();
        foreach (var p in remappedCounts) countedPackets[p.Entry] = p.Value;
        void Remap(HashSet<LedgerEntry> set)
        {
            var updated = set.Select(e => replacements[e]).ToArray();
            set.Clear();
            set.UnionWith(updated);
        }
        Remap(settled); Remap(late); Remap(delivered);
        entries.Clear(); entries.AddRange(derived.entries);
        links.Clear(); foreach (var p in derived.links) links[p.Key] = p.Value;
        completeCandidates.Clear(); foreach (var p in derived.completeCandidates) completeCandidates[p.Key] = p.Value;
        consumed.Clear(); consumed.UnionWith(derived.consumed);
        pairedPackets.Clear(); pairedPackets.UnionWith(derived.pairedPackets);
        pairedNotices.Clear(); pairedNotices.UnionWith(derived.pairedNotices);
        noticePairs.Clear(); foreach (var p in derived.noticePairs) noticePairs[p.Key] = p.Value;
        baselines.Clear(); foreach (var p in derived.baselines) baselines[p.Key] = p.Value;
        foreach (var p in prefixBaselines)
            if (!baselines.ContainsKey(p.Key) && p.Value.Tick < newestTick)
                baselines[p.Key] = (p.Value.Yield, p.Value.Bar);
        lastKettle = derived.lastKettle;
        foreach (var group in Reconcile([], rederived: true))
            rederivedChanges.UnionWith(group.PacketSeqs);
    }
}
