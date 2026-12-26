using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal sealed record LedgerDeath(long Seq, long TickUs)
{
    [JsonIgnore] internal uint Entity { get; init; }
    [JsonIgnore] internal uint KillerEntity { get; init; }
}
internal sealed record ChainReward(long PacketSeq, uint Number, uint SecondsX100);
internal sealed record ExpReward(long PacketSeq, uint TotalAfter, uint ToNext, uint Amount, uint Bonus);
internal sealed record DeathRewards(ChainReward? Chain, ExpReward? Exp, long? KettlePacketSeq);
internal sealed record UnmatchedNotice(long Seq, uint Row, long TickUs);
internal sealed record LedgerFate(long Seq, long TickUs, ushort Category, uint Id, uint State);

/// <summary>One phantom job EXP message of the Occult Crescent.</summary>
internal sealed record JobExp(long Seq, long TickUs, uint Job, uint Amount, uint Bonus)
{
    internal bool Taken { get; set; }
}

/// <summary>What the packets around an award say about a field coffer (PacketLedger.FieldAwardOf).</summary>
internal enum FieldAward : byte { Event, Kill, Coffer, Unclear }

internal sealed partial class PacketLedger
{
    internal const long OwnershipUs = 150_000, DefeatPairUs = 60_000;
    private readonly Dictionary<long, PacketLink> links = [];
    private readonly Dictionary<long, long[]> completeCandidates = [];
    private readonly HashSet<(long Death, int Kind)> consumed = [];
    private readonly Dictionary<LedgerEntry, NoticePairing?> noticePairs = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<LedgerEntry> delivered = new(ReferenceEqualityComparer.Instance);
    private readonly List<UnmatchedNotice> unmatchedNotices = [];
    private long unmatchedNoticeCount;

    // Decimal arithmetic also accepts extreme synthetic ticks without overflowing a subtraction.
    private static bool Within(long before, long after, long window) =>
        before <= after && (decimal)after - before <= window;
    private static bool OlderThan(long now, long tick, long age) => (decimal)now - tick > age;
    private static int RewardKind(LedgerEntry e) => e.NoticeRow != null ? 0 :
        e.Category == 12 && e.A1 > 0 ? 1 : e.Category == 109 && e.A2 == 0x80000010 ? 2 :
        e.Category == 109 && e.A2 == 6 && (e.A5 is 1 or 2 or 3 || e.Kettle?.Kind == AmountKind.Full) ? 3 :
        e.Category == 517 && e.A1 is 1232 or 1233 || e.OccultPay ? 4 : 0;
    /// <summary>
    /// A FATE paying out: its broadcast 2353 with state 7, just before every Occult Crescent payout, or its end 2357, which
    /// comes before or after the payout.
    /// </summary>
    internal static bool PaysOut(ushort category, uint state) => category == 2357 || category == 2353 && state == 7;
    private static PacketLink Copy(PacketLink link) => link with
    {
        CandidateDeathSeqs = (long[])link.CandidateDeathSeqs.Clone(), FateSeqs = (long[])link.FateSeqs.Clone(),
        Fates = (LedgerFate[])link.Fates.Clone()
    };

    private void ComputeLink(LedgerEntry packet)
    {
        var kind = RewardKind(packet);
        var deaths = entries.Where(e => e.Category == 6 && Within(e.TickUs, packet.TickUs, OwnershipUs) && !consumed.Contains((e.Seq, kind)))
            .OrderBy(e => e.Seq).ToArray();
        var fates = entries.Where(e => e.Category is 2353 or 2357 && Within(e.TickUs, packet.TickUs, OwnershipUs))
            .OrderBy(e => e.Seq).Select(e => new LedgerFate(e.Seq, e.TickUs, (ushort)e.Category, e.A1, e.A2)).ToArray();
        var verdict = deaths.Length > 1 ? LinkVerdict.GroupedSeveralDeaths : deaths.Length == 1 ?
            (fates.Length == 0 || kind == 4 && !(packet.OccultPay && fates.Any(f => PaysOut(f.Category, f.State))) ? LinkVerdict.Linked : LinkVerdict.GroupedDeathAndFate) :
            fates.Length > 0 ? LinkVerdict.FateAssociated : LinkVerdict.Open;
        // An enemy that neither the player nor the party hit or killed gave them no item, silver or gold. The award stays open
        // and the death stays listed as its candidate. Chain, EXP and light keep their own rules.
        var proof = kind == 4 && deaths.Length == 1 ? deaths[0].Proof : HitProof.NotAsked;
        if (verdict == LinkVerdict.Linked && !HitRule.Links(proof)) verdict = LinkVerdict.Open;
        var owner = verdict == LinkVerdict.Linked ? deaths[0] : null;
        if (packet.ByOrder && deaths.Length > 0)
        {
            owner = OwnerByOrder(packet, deaths);
            if (owner != null) { verdict = LinkVerdict.Linked; proof = owner.Proof; }
            else if (verdict == LinkVerdict.Linked) verdict = LinkVerdict.Open;
        }
        completeCandidates[packet.Seq] = deaths.Select(e => e.Seq).ToArray();
        // Kind 4 (item award 517 of a kill drop): exactly one death in the span owns it even when a FATE broadcast (2353, 2357)
        // is also in the span (the FATE packets stay listed); chain, EXP and kettle awards keep GroupedDeathAndFate.
        // An Occult Crescent payout can come from the FATE itself, so a FATE paying out in the span leaves it grouped.
        // The death packet directly before it in capture order, if it is in the span.
        long? orderDeath = null;
        if (kind == 4)
        {
            var prior = entries.Where(e => e.Category == 6 && e.Seq < packet.Seq).MaxBy(e => e.Seq);
            if (prior != null && deaths.Any(d => d.Seq == prior.Seq)) orderDeath = prior.Seq;
        }
        links[packet.Seq] = new PacketLink(packet.Seq, packet.TickUs, verdict,
            owner?.Seq, deaths.Take(8).Select(e => e.Seq).ToArray(),
            fates.Select(f => f.Seq).ToArray(), false)
        { OwnerDeathEntity = owner?.Entity, Fates = fates, OrderDeathSeq = orderDeath, Proof = proof };
        // Kind 4 never consumes a death: several award lines of one kill (crystal, logogram) all link to it.
        if (verdict == LinkVerdict.Linked && kind != 4) consumed.Add((deaths[0].Seq, kind));
    }

    /// <summary>
    /// Eureka: an item belongs to the death straight before it, also when others died in the same moment. Those in front that
    /// already have their item behind them are out. One without an item keeps this open when it stands together with this death
    /// (12 ms), and keeps a second item behind this death open.
    /// A first item may come late (recorded: up to 125 ms) when only one enemy died. A further one behind a finished kill must
    /// follow at once, or it is from a kill the game did not send. Gil and other messages in between do not count.
    /// </summary>
    private LedgerEntry? OwnerByOrder(LedgerEntry award, LedgerEntry[] deaths)
    {
        var death = deaths.LastOrDefault(d => d.Seq < award.Seq);
        if (death == null || !HitRule.Links(death.Proof)) return null;
        var awards = entries.Where(e => e.ByOrder && e.Seq < award.Seq).ToArray();
        var last = awards.Where(e => e.Seq > death.Seq).MaxBy(e => e.Seq);
        var direct = Within((last ?? death).TickUs, award.TickUs, DropRule.AtOnceUs);
        if (deaths.Length == 1) return last == null || direct ? death : null;
        if (!direct || entries.Any(e => PaysOut((ushort)e.Category, e.A2) && e.Seq > death.Seq && e.Seq < award.Seq)) return null;
        for (var i = 0; i < deaths.Length && deaths[i].Seq != death.Seq; i++)
        {
            var next = deaths[i + 1].Seq;
            if (!awards.Any(e => e.Seq > deaths[i].Seq && e.Seq < next) &&
                (last != null || Within(deaths[i].TickUs, death.TickUs, DropRule.StepUs)))
                return null;
        }
        return death;
    }

    /// <summary>
    /// The Challenge Log entry that paid a gil line (row 1258), or null. Each gil award answers one line, in order. Two unanswered
    /// awards of the same amount with different sources leave it open. The entry's message names the amount and stands before the
    /// gil (recorded: 62 of 62, at most 11 ms).
    /// </summary>
    internal uint? ChallengeOf(uint gil, long noticeUs)
    {
        lock (gate)
        {
            if (path != PacketPath.On || challenges.Count == 0) return null;
            var same = entries.Where(e => e.Category == 517 && e.A1 == LogNotices.GilRow && e.A2 == gil && !gilTaken.Contains(e.Seq) &&
                Within(e.TickUs, noticeUs, PairUs)).OrderBy(e => e.Seq).ToArray();
            if (same.Length == 0) return null;
            gilTaken.Add(same[0].Seq);
            var entry = same.Select(EntryOf).ToArray();
            return entry.Any(e => e == null) ? null : entry[0];
        }
    }

    private uint? EntryOf(LedgerEntry gil)
    {
        var named = challenges.Where(c => c.Seq < gil.Seq && Within(c.TickUs, gil.TickUs, DropRule.LateUs)).OrderBy(c => c.Seq).ToArray();
        return named is [.., var (seq, _, entry, amount)] && amount == gil.A2 &&
               !entries.Any(e => e.Category == 517 && e.A1 == LogNotices.GilRow && e.Seq > seq && e.Seq < gil.Seq) ? entry : null;
    }

    public PacketLink? LinkOf(long packetSeq)
    { lock (gate) return links.TryGetValue(packetSeq, out var link) ? Copy(link) : null; }

    public LedgerDeath? DeathOf(long seq)
    {
        lock (gate)
        {
            var e = entries.FirstOrDefault(e => e.Seq == seq && e.Category == 6);
            return e == null ? null : new LedgerDeath(e.Seq, e.TickUs) { Entity = e.Entity, KillerEntity = e.A1 };
        }
    }

    // Do not use PairDefeat here. It consumes in order and can hide a second death.
    internal LedgerDeath? SoleFieldDeath(Guid currentVisit, uint zone, int recordingVersion, long noticeUs)
    {
        lock (gate)
        {
            if (path != PacketPath.On || visit != currentVisit || territory != zone || version != recordingVersion ||
                !ForayZones.IsBozjaField(zone) || newestTick > noticeUs ||
                entries.Count == Capacity && Within(entries[0].TickUs, noticeUs, DefeatPairUs))
                return null;
            LedgerEntry? only = null;
            foreach (var entry in entries)
            {
                if (entry.Category != 6 || !Within(entry.TickUs, noticeUs, DefeatPairUs)) continue;
                if (only != null) return null;
                only = entry;
            }
            return only == null ? null : new LedgerDeath(only.Seq, only.TickUs)
                { Entity = only.Entity, KillerEntity = only.A1 };
        }
    }

    // Read every nearby battle NPC death without consuming any packet or choosing a track.
    internal IReadOnlyList<LedgerDeath>? FieldDeathsNear(Guid currentVisit, uint zone, int recordingVersion, long noticeUs)
    {
        lock (gate)
        {
            if (path != PacketPath.On || visit != currentVisit || territory != zone || version != recordingVersion ||
                !ForayZones.IsBozjaField(zone) || newestTick > noticeUs ||
                entries.Count == Capacity && Within(entries[0].TickUs, noticeUs, DefeatPairUs))
                return null;

            var deaths = new List<LedgerDeath>();
            foreach (var entry in entries)
            {
                if (entry.Category == 6 && entry.Entity >> 28 == 4 && Within(entry.TickUs, noticeUs, DefeatPairUs))
                    deaths.Add(new LedgerDeath(entry.Seq, entry.TickUs) { Entity = entry.Entity, KillerEntity = entry.A1 });
            }
            return deaths;
        }
    }

    /// <summary>Numeric FATE ingredients only, without runtime identities or decoded state claims.</summary>
    public LedgerFate? FateOf(long seq)
    {
        lock (gate)
        {
            var e = entries.FirstOrDefault(e => e.Seq == seq && e.Category is 2353 or 2357);
            return e == null ? null : new LedgerFate(e.Seq, e.TickUs, (ushort)e.Category, e.A1, e.A2);
        }
    }

    /// <summary>
    /// The distinct FATE ids of the FATE end packets (2357) of one visit within <paramref name="spanUs"/> either side of a
    /// tick. Read from the small recent list, which a scope reset does not clear.
    /// </summary>
    public uint[] FateEndIdsNear(Guid visit, long tickUs, long spanUs)
    {
        lock (gate)
            return fateEnds.Where(e => e.Visit == visit && Math.Abs((decimal)e.TickUs - tickUs) <= spanUs)
                .Select(e => e.Id).Distinct().OrderBy(id => id).ToArray();
    }

    public DeathRewards RewardsOf(long deathSeq)
    {
        lock (gate)
        {
            var packets = entries.Where(e => links.TryGetValue(e.Seq, out var l) && l.OwnerDeathSeq == deathSeq).ToArray();
            var c = packets.FirstOrDefault(e => RewardKind(e) == 1);
            var x = packets.FirstOrDefault(e => RewardKind(e) == 2);
            return new DeathRewards(c == null ? null : new ChainReward(c.Seq, c.A1, c.A2),
                x == null ? null : new ExpReward(x.Seq, x.A3, x.A4, x.A5, x.A6),
                packets.FirstOrDefault(e => RewardKind(e) == 3)?.Seq);
        }
    }

    /// <summary>Display ownership includes chain zero, which has no chain notice. No journal state is changed.</summary>
    public ChainReward? ChainForDisplay(long deathSeq)
    {
        lock (gate)
        {
            if (path != PacketPath.On) return null;
            var used = new HashSet<long>();
            foreach (var packet in entries.Where(e => e.NoticeRow == null && e.Category == 12)
                         .OrderBy(e => e.TickUs).ThenBy(e => e.Seq))
            {
                var deaths = entries.Where(e => e.Category == 6 && !used.Contains(e.Seq) &&
                    Within(e.TickUs, packet.TickUs, OwnershipUs)).ToArray();
                if (deaths.Length != 1 || entries.Any(e => e.Category is 2353 or 2357 &&
                        Within(e.TickUs, packet.TickUs, OwnershipUs))) continue;
                used.Add(deaths[0].Seq);
                if (deaths[0].Seq == deathSeq) return new ChainReward(packet.Seq, packet.A1, packet.A2);
            }
            return null;
        }
    }

    private static bool IsPairable(uint row) => row is 557 or 549 or 9051 or >= 9020 and <= 9027 or 3743 or 1232 or 1233 || LogNotices.IsOccultPayRow(row);
    private static uint BaseItem(uint item) => item % 500_000;
    private static bool Matches(LedgerEntry p, uint row, int? discriminator) => row switch
    {
        557 => p.Category == 6,
        549 => RewardKind(p) == 1 && discriminator is >= 0 && p.A1 == (uint)discriminator.Value,
        9051 => RewardKind(p) == 2 && discriminator is >= 0 && p.A5 == (uint)discriminator.Value,
        3743 => p.Kettle != null && p.A5 == 255,
        >= 9020 and <= 9027 => RewardKind(p) == 3,
        1232 or 1233 => RewardKind(p) == 4 && p.A1 == row && discriminator is > 0 && BaseItem(p.A2) == BaseItem((uint)discriminator.Value),
        4592 or 4593 or 2164 or 2165 => p.OccultPay && p.A1 == row && discriminator is > 0 && p.A3 == (uint)discriminator.Value,
        _ => false
    };
    private static int? Discriminator(LedgerEntry n) => n.NoticeRow == 549 ? n.Parameters.FirstOrDefaultNullable(0) :
        n.NoticeRow == 9051 ? n.Parameters.FirstOrDefaultNullable(1) :
        n.NoticeRow is 1232 or 1233 ? n.Parameters.FirstOrDefaultNullable(0) :
        n.NoticeRow is { } pay && LogNotices.IsOccultPayRow(pay) ? n.Parameters.FirstOrDefaultNullable(1) : null;

    // The in-order fast path pairs on append; reordered evidence replays these same rules.
    private void PairNotice(LedgerEntry notice)
    {
        var row = notice.NoticeRow!.Value;
        if (!IsPairable(row)) return;
        var candidates = entries.Where(e => Matches(e, row, Discriminator(notice)) && !pairedPackets.Contains(e.Seq) &&
            Within(e.TickUs, notice.TickUs, row == 557 ? DefeatPairUs : PairUs)).OrderBy(e => e.Seq).ToArray();
        NoticePairing? pair = null;
        if (candidates.Length > 0)
        {
            var p = candidates[0];
            var ambiguous = candidates.Length > 1;
            var link = links.GetValueOrDefault(p.Seq);
            if (link != null)
            {
                links[p.Seq] = link with { PairingAmbiguous = ambiguous };
                link = Copy(links[p.Seq]);
            }
            pair = p.Kettle is { } amount ? new LightPairing(p.Seq, p.TickUs, amount, ambiguous, link) :
                new NoticePairing(p.Seq, p.TickUs, link, ambiguous);
            pairedPackets.Add(p.Seq);
            pairedNotices.Add(notice.Seq);
        }
        else
        {
            unmatchedNoticeCount++;
            unmatchedNotices.Add(new UnmatchedNotice(notice.Seq, row, notice.TickUs));
            if (unmatchedNotices.Count > Capacity) unmatchedNotices.RemoveAt(0);
        }
        noticePairs[notice] = pair;
    }

    private NoticePairing? Pair(uint row, int? discriminator, long tickUs)
    {
        NoticePairing? result = null;
        Guard(() =>
        {
            if (path != PacketPath.On) return;
            var n = entries.FirstOrDefault(e => e.NoticeRow == row && e.TickUs == tickUs &&
                Discriminator(e) == discriminator && !delivered.Contains(e));
            if (n == null)
            {
                // Standalone callers need not append a notice first. Do not retry an already consumed notice.
                if (entries.Any(e => e.NoticeRow == row && e.TickUs == tickUs && Discriminator(e) == discriminator)) return;
                var parameters = row == 549 ? new[] { discriminator ?? -1 } : row == 9051 ? new[] { 0, discriminator ?? -1 } :
                    row is 1232 or 1233 ? new[] { discriminator ?? -1, 0 } :
                    LogNotices.IsOccultPayRow(row) ? new[] { 0, discriminator ?? -1 } : Array.Empty<int>();
                AddNotice(CaptureKey.Next(), row, tickUs, parameters);
                n = entries.LastOrDefault(e => e.NoticeRow == row && e.TickUs == tickUs);
            }
            if (n == null) return;
            var pair = noticePairs.GetValueOrDefault(n);
            if (pair != null) delivered.Add(n);
            result = pair == null ? null : pair with { Link = pair.Link == null ? null : Copy(pair.Link) };
        });
        return result;
    }

    public NoticePairing? PairChain(int number, long tickUs) => Pair(549, number, tickUs);
    public NoticePairing? PairExp(int amount, long tickUs) => Pair(9051, amount, tickUs);
    public NoticePairing? PairDefeat(long tickUs) => Pair(557, null, tickUs);
    /// <summary>
    /// The item award packet (517) of a kill drop row 1232 or 1233, or of an Occult Crescent payout row, by row and item.
    /// </summary>
    public NoticePairing? PairLoot(uint row, int item, long tickUs) => row is 1232 or 1233 || LogNotices.IsOccultPayRow(row) ? Pair(row, item, tickUs) : null;
    /// <summary>Current derived pairing without consuming a notice or recalling an emitted record.</summary>
    public NoticePairing? PairingOf(long noticeSeq)
    {
        lock (gate)
        {
            var notice = entries.FirstOrDefault(e => e.NoticeRow != null && e.Seq == noticeSeq);
            var pair = notice == null ? null : noticePairs.GetValueOrDefault(notice);
            return pair == null ? null : pair with { Link = pair.Link == null ? null : Copy(pair.Link) };
        }
    }
    public LightPairing? PairLight(bool forge, long tickUs)
    {
        if (forge) return Pair(3743, null, tickUs) as LightPairing;
        uint row;
        lock (gate) row = entries.FirstOrDefault(e => e.NoticeRow is >= 9020 and <= 9027 &&
            e.TickUs == tickUs && !delivered.Contains(e))?.NoticeRow ?? 9020;
        return Pair(row, null, tickUs) as LightPairing;
    }

    /// <summary>The Occult Crescent award packet with this item and amount just before a notice, or null.</summary>
    internal LedgerEntry? NotReceivedAward(uint row, int[] parameters, long noticeUs)
    {
        lock (gate)
        {
            if (path != PacketPath.On) return null;
            var item = parameters.Length > 0 ? parameters[0] : 0;
            var award = entries.Where(e => e.Category == 517 && e.A1 == row && (item <= 0 || e.A2 == (uint)item) &&
                    !notReceived.Contains(e.Seq) && Within(e.TickUs, noticeUs, PairUs))
                .OrderBy(e => e.Seq).FirstOrDefault();
            if (award != null) notReceived.Add(award.Seq);
            return award;
        }
    }

    private readonly HashSet<long> notReceived = [];

    internal LedgerEntry? RepeatedPay(int[] parameters, long noticeUs)
    {
        lock (gate)
            return path == PacketPath.On && parameters is [> 0 and var item, > 0 and var amount, ..]
                ? entries.LastOrDefault(e => e.OccultPay && e.A2 == (uint)amount && e.A3 == (uint)item && Within(e.TickUs, noticeUs, PairUs))
                : null;
    }

    /// <summary>
    /// The message behind a phantom job EXP row (10953), when silver or tomestones were awarded right behind it and neither a
    /// death nor a paying FATE is near: an engagement's payout, if one ended. Null otherwise. Each message answers one row.
    /// </summary>
    internal JobExp? EventJobExp(int[] parameters, long noticeUs)
    {
        lock (gate)
        {
            if (path != PacketPath.On || parameters is not [> 0 and var job, > 0 and var amount, >= 0 and var bonus, ..]) return null;
            var same = jobExp.Where(e => !e.Taken && e.Job == job && e.Amount == amount && e.Bonus == bonus &&
                Within(e.TickUs, noticeUs, PairUs)).OrderBy(e => e.Seq).ToArray();
            if (same.Length == 0) return null;
            var exp = same[0];
            exp.Taken = true;
            var paid = entries.Any(e => e.OccultPay && !OccultRewards.IsGold(e.A3) && e.Seq > exp.Seq &&
                Within(exp.TickUs, e.TickUs, OccultRewards.AwardBlockUs));
            var other = entries.Any(e => (e.Category == 6 || PaysOut((ushort)e.Category, e.A2)) &&
                (Within(e.TickUs, exp.TickUs, OwnershipUs) || Within(exp.TickUs, e.TickUs, OccultRewards.AwardBlockUs) && e.Category != 6));
            return same.Length == 1 && paid && !other ? exp : null;
        }
    }

    /// <summary>The lines of one event payout come this close to its award messages (recorded for row 10953: 27 ms).</summary>
    internal const long LevelExpUs = 50_000;

    private readonly List<long> levelExp = [];

    /// <summary>A line with EXP for the job's level in the Occult Crescent: its message is not known, so only its time counts.</summary>
    public void NoteLevelExp(long tickUs) => Guard(() =>
    {
        levelExp.RemoveAll(t => OlderThan(tickUs, t, KeepUs));
        if (levelExp.Count == 64) levelExp.RemoveAt(0);
        levelExp.Add(tickUs);
    });

    /// <summary>
    /// Whether an event paid the EXP line read at this tick, on the terms of <see cref="EventJobExp"/>: silver or tomestones beside
    /// it, no death just before it, no paying FATE near and no second EXP line. A kill prints the same line and gives neither.
    /// </summary>
    internal bool IsEventLevelExp(long tickUs)
    {
        lock (gate)
        {
            bool Near(long other, long span) => Math.Abs((decimal)other - tickUs) <= span;
            return path == PacketPath.On && levelExp.Count(t => Near(t, LevelExpUs)) == 1 &&
                entries.Any(e => e.OccultPay && !OccultRewards.IsGold(e.A3) && Near(e.TickUs, LevelExpUs)) &&
                !entries.Any(e => e.Category == 6 && Within(e.TickUs, tickUs, OwnershipUs) ||
                    PaysOut((ushort)e.Category, e.A2) && Near(e.TickUs, OwnershipUs));
        }
    }

    /// <summary>A kill's award follows its death packet this closely (recorded: 0.3 to 0.8 ms).</summary>
    private const long KillAwardUs = 5_000;

    /// <summary>
    /// Whether a FATE's or an engagement's payout holds this award. Each has a phantom job EXP message or tomestones in front of
    /// its one silver, also at the tomestone cap (row 2175), or for a FATE at least its own broadcast. A coffer's awards have
    /// none of it. True when the award is not in the journal any more.
    /// </summary>
    internal bool IsEventAward(long packetSeq)
    {
        lock (gate)
            return entries.FirstOrDefault(e => e.Seq == packetSeq) is not { } award || IsEventAward(award);
    }

    private static bool IsTomestones(LedgerEntry e) => e.Category == 517 && e.A1 is (2164 or 2165 or 2175);

    private bool IsEventAward(LedgerEntry award)
    {
        if (IsTomestones(award)) return true;
        bool Near(long tickUs) => Math.Abs((decimal)tickUs - award.TickUs) <= OccultRewards.AwardBlockUs;
        var marks = jobExp.Where(e => Near(e.TickUs)).Select(e => e.Seq).Concat(entries.Where(e => Near(e.TickUs) &&
            (IsTomestones(e) || PaysOut((ushort)e.Category, e.A2) && e.Seq < award.Seq && Within(e.TickUs, award.TickUs, KillAwardUs)))
            .Select(e => e.Seq)).ToArray();
        if (marks.Length == 0) return false;
        // Silver or gold that is not a kill's and not the event's one silver: a coffer paid in the same moment.
        var pays = entries.Where(e => e.OccultPay && !IsTomestones(e) && Near(e.TickUs) &&
            !(OccultRewards.IsGold(e.A3) && entries.Any(d => d.Category == 6 && d.Seq < e.Seq && Within(d.TickUs, e.TickUs, KillAwardUs))))
            .OrderBy(e => e.Seq).ToArray();
        if (pays.Length <= 1 && !pays.Any(e => OccultRewards.IsGold(e.A3))) return true;
        return award.OccultPay && !OccultRewards.IsGold(award.A3) &&
               marks.Any(m => m < award.Seq && !pays.Any(e => e.Seq > m && e.Seq < award.Seq));
    }

    /// <summary>
    /// Who can have paid an award while a field coffer is in reach. The server names no object for a
    /// field coffer, so everything else that pays must be ruled out. The amount is the award's own.
    /// </summary>
    internal (FieldAward Payer, uint Amount)? FieldAwardOf(long packetSeq)
    {
        lock (gate)
        {
            if (path != PacketPath.On || entries.FirstOrDefault(e => e.Seq == packetSeq && e.Category == 517) is not { } award)
                return null;
            var amount = award.OccultPay ? award.A2 : award.A1 == 1233 ? award.A3 : 1;
            var gold = award.OccultPay && OccultRewards.IsGold(award.A3);
            var death = entries.Where(e => e.Category == 6 && e.Seq < award.Seq && Within(e.TickUs, award.TickUs, OwnershipUs)).MaxBy(e => e.Seq);
            // A kill gives its gold once, right behind its death. A coffer opened just after it also gives gold.
            if (death != null)
                return (Within(death.TickUs, award.TickUs, KillAwardUs) && !(award.OccultPay && !gold) &&
                        !entries.Any(e => e.OccultPay && e.Seq > death.Seq && e.Seq < award.Seq) ? FieldAward.Kill : FieldAward.Unclear, amount);
            if (IsEventAward(award))
                return (FieldAward.Event, amount);
            var other = jobExp.Any(e => Math.Abs((decimal)e.TickUs - award.TickUs) <= CofferBlockUs) ||
                        entries.Any(e => IsTomestones(e) && Math.Abs((decimal)e.TickUs - award.TickUs) <= CofferBlockUs) ||
                        openings.Any(o => Math.Abs((decimal)o.TickUs - award.TickUs) <= CofferBlockUs) ||
                        entries.Any(e => PaysOut((ushort)e.Category, e.A2) &&
                            (Within(e.TickUs, award.TickUs, OwnershipUs) || Within(award.TickUs, e.TickUs, OccultRewards.AwardBlockUs)));
            // Every recorded one held silver or gold. An awarded item alone is not known from a field coffer.
            var pays = entries.Any(e => e.OccultPay && Math.Abs((decimal)e.TickUs - award.TickUs) <= CofferBlockUs);
            return (other || !pays ? FieldAward.Unclear : FieldAward.Coffer, amount);
        }
    }

    /// <summary>The awards of a pot coffer and its opening lie this close together (recorded: up to 6.6 ms).</summary>
    internal const long CofferBlockUs = 20_000;

    /// <summary>The use message comes this close to the opening (recorded: at most 58 ms).</summary>
    internal const long UseUs = 100_000;

    // True: the player opened it. False: only somebody else did. Null: no message names anybody.
    private bool? OwnUse(uint coffer, long openingUs)
    {
        var uses = openers.FindAll(o => o.Object == coffer && Math.Abs((decimal)o.TickUs - openingUs) <= UseUs);
        return uses.Count == 0 ? null : uses.Exists(o => o.Own);
    }

    /// <summary>
    /// A purse that is full: "you can't take any more" (row 4577, item) comes where the silver or gold award would. It holds
    /// that award's place in a coffer's block. It is no amount and no pickup.
    /// </summary>
    private bool IsFullPurse(LedgerEntry e) => e.Category == 517 && e.A1 == 4577 && e.A2 is 45043 or 45044 or 51975 or 51976 &&
        ForayZones.IsOccultCrescent(territory);

    private static uint Coin(LedgerEntry pay) => pay.OccultPay ? pay.A3 : pay.A2;

    /// <summary>
    /// The object whose opening closes the award block this packet is in: items, silver, gold, then the opening. Null when it
    /// is in no such block, so a kill's gold in front of it is not. <c>Only</c> is false when another payout or another
    /// opened object lies in the same span.
    /// </summary>
    internal (uint Entity, bool Only, uint Amount, bool? Own, long TickUs)? CofferBlockOf(long packetSeq)
    {
        lock (gate)
        {
            if (path != PacketPath.On || entries.FirstOrDefault(e => e.Seq == packetSeq && e.Category == 517) is not { } award)
                return null;
            foreach (var opening in openings.OrderBy(o => o.Seq))
            {
                if (opening.Seq < award.Seq || !Within(award.TickUs, opening.TickUs, CofferBlockUs)) continue;
                var pays = entries.Where(e => (e.OccultPay || IsFullPurse(e)) && e.Seq < opening.Seq &&
                        Within(e.TickUs, opening.TickUs, CofferBlockUs)).OrderBy(e => e.Seq).ToArray();
                if (pays.Length < 2 || !OccultRewards.IsGold(Coin(pays[^1])) || OccultRewards.IsGold(Coin(pays[^2]))) continue;
                var silver = pays[^2];
                if (award.Seq != silver.Seq && award.Seq != pays[^1].Seq && !(award.A1 is 1232 or 1233 && award.Seq < silver.Seq))
                    continue;
                return (opening.Entity, pays.Length == 2 && openings.All(o =>
                    o.Entity == opening.Entity || Math.Abs((decimal)o.TickUs - opening.TickUs) > CofferBlockUs),
                    award.OccultPay ? award.A2 : award.A1 == 1233 ? award.A3 : 1,
                    OwnUse(opening.Entity, opening.TickUs), opening.TickUs);
            }
            return null;
        }
    }

    public UnmatchedNotice[] UnmatchedNotices { get { lock (gate) return unmatchedNotices.ToArray(); } }
}

internal static class LedgerParameters
{
    internal static int? FirstOrDefaultNullable(this IReadOnlyList<int> values, int index) => index < values.Count ? values[index] : null;
}
