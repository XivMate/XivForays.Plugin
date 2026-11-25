using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Kind 25 elemental EXP (field work P1, job 2356P), dependency-free for tests. The notice is the LogMessage row with its
/// integer parameters (no text is read), so the record is the same in every client language. Row ids, parameter indexes,
/// flag bits and thresholds: <see cref="FieldworkRows"/>. Follows kind 22 (<see cref="GainRecords"/>): the notice is
/// remembered at once and finished about <see cref="FieldworkRows.ExpAfterDelayMs"/> later from a 1 s sample.
/// </summary>
internal static class ElementalExpRows
{
    /// <summary>True for the rows kind 25 records (9051, 9052, 9053, 9054, 9061). They never go to the kind 23 net.</summary>
    public static bool IsExpRow(uint row) => FieldworkRows.ExpRows.Contains(row);

    /// <summary>
    /// The typed fields from the raw parameters: amount and bonus percent for 9051 / 9052, level from and to for 9053 /
    /// 9054, nothing for 9061. A parameter that is not there stays null.
    /// </summary>
    public static (int? Amount, int? BonusPercent, int? LevelFrom, int? LevelTo) Parse(uint row, IReadOnlyList<int> parameters)
    {
        int? At(int index) => index >= 0 && index < parameters.Count ? parameters[index] : null;
        return row switch
        {
            FieldworkRows.ExpGainRow or FieldworkRows.ExpLossRow => (At(FieldworkRows.ExpAmountParam), At(FieldworkRows.ExpBonusParam), null, null),
            FieldworkRows.LevelUpRow or FieldworkRows.LevelDownRow => (null, null, At(FieldworkRows.LevelFromParam), At(FieldworkRows.LevelToParam)),
            _ => (null, null, null, null)
        };
    }
}

/// <summary>
/// One defeat notice (kind 13, any category: own, party or someone else) as the kind 25 link needs it. <see cref="Seq"/>
/// is its place in event order and its key: the drop linker carries it to the finished record, so two notices of the
/// same category in the same millisecond stay two entries and each gets its own enemy.
/// <see cref="Resolved"/> is false until the enemy lookup has finished (found or given up), as the kind 9 drop link
/// waits for it (<see cref="DropLinker"/>).
/// </summary>
internal readonly record struct ExpDefeat(
    long Seq, Guid VisitId, long AtMs, byte? DefeatBy, bool Resolved, Guid? TrackId = null, uint? GameId = null, byte? ElementalLevel = null,
    byte? Form = null)
{
    /// <summary>This entry filled in from the kind 13 record as emitted (enemy found, or given up after <see cref="DropLinker.ResolveMs"/>).</summary>
    public ExpDefeat Finish(Observation defeat) =>
        this with { Resolved = true, TrackId = defeat.EnemyTrackId, GameId = defeat.GameId, ElementalLevel = defeat.EnemyElementalLevel, Form = defeat.Form };
}

/// <summary>
/// The recent defeat notices in event order. An EXP notice links to the LATEST (in event order) defeat notice of the same
/// visit that came 0 to <see cref="FieldworkRows.ExpDefeatWindowMs"/> before it, the same choice the kind 9 drop link
/// makes (its last defeat notice), with the shorter EXP window. Any category counts, defeatBy 3 included: an EXP gain
/// after someone else's kill is exactly what the outside-party credit test looks for.
/// </summary>
internal sealed class ExpDefeats
{
    private const int Keep = 32;
    private readonly List<ExpDefeat> defeats = [];
    private long seq;

    /// <summary>A defeat notice as seen at once (enemy not looked up yet). Returns its entry.</summary>
    public ExpDefeat Notice(Observation defeat)
    {
        var entry = new ExpDefeat(++seq, defeat.VisitId, defeat.ObservedAtMs, defeat.DefeatBy, false);
        defeats.Add(entry);
        if (defeats.Count > Keep)
            defeats.RemoveAt(0);
        return entry;
    }

    /// <summary>
    /// The finished kind 13 record of the notice with this key (the drop linker hands the key back): fills that entry and
    /// returns it; null when it is no longer in the list (pushed out by a burst of later defeats).
    /// </summary>
    public ExpDefeat? Finished(long key, Observation defeat)
    {
        var i = defeats.FindIndex(d => d.Seq == key);
        if (i < 0)
            return null;
        defeats[i] = defeats[i].Finish(defeat);
        return defeats[i];
    }

    public void Clear() => defeats.Clear();

    /// <summary>The latest defeat (event order) of <paramref name="visit"/> from 0 to the window before the notice, with its age; null when none.</summary>
    public (ExpDefeat Defeat, uint AgeMs)? Find(Guid visit, long noticeMs)
    {
        (ExpDefeat Defeat, uint AgeMs)? best = null;
        foreach (var d in defeats)
        {
            var age = noticeMs - d.AtMs;
            if (d.VisitId != visit || age < 0 || age > FieldworkRows.ExpDefeatWindowMs)
                continue;
            if (best == null || d.Seq > best.Value.Defeat.Seq)
                best = (d, (uint)age);
        }

        return best;
    }
}

/// <summary>
/// An EXP notice waiting for its "after" read. <see cref="Before"/> (the last sample of the same visit at or before the
/// notice) and <see cref="Defeat"/> (the pinned defeat link) are fixed when the notice arrives; the pinned defeat is
/// followed through its own lookup only. <see cref="After"/> and <see cref="AfterTaken"/> are set by the first sample of
/// the same visit at or past <see cref="DueMs"/>.
/// </summary>
internal sealed record PendingExp(
    long NoticeMs, long DueMs, Observation Context, PlayerContext? Snapshot, uint Row, int[] Params, uint? ChainNumber,
    uint? ChainAgeMs, byte? GroupSize)
{
    public long Seq { get; init; }
    public GainSample? Before { get; init; }
    public (ExpDefeat Defeat, uint AgeMs)? Defeat { get; init; }
    public bool AfterTaken { get; init; }
    public GainSample? After { get; init; }
    public bool SharedAfterWindow { get; init; }
    public FateExpClassifier.Gain? Classification { get; init; }

    /// <summary>Emitted early because the pending list was full, or because its visit ended before the after read (flag 64).</summary>
    public bool Early { get; init; }

    public Guid VisitId => Context.VisitId;
}

/// <summary>
/// The kind 25 bookkeeping, pure so every order of events can be replayed in tests: pending notices, the samples and
/// defeats they link to, and the notice times that decide the shared sample window (bit 128).
/// </summary>
internal sealed class ExpQueue
{
    /// <summary>At most this many notices wait; one more emits the oldest at once with flag 64.</summary>
    public const int MaxPending = FateExpClassifier.MaxPending;

    private const int KeepSamples = 12;
    private const int KeepNotices = 128;

    private readonly ExpDefeats defeats = new();
    private readonly FateExpClassifier classifier = new();
    private readonly List<PendingExp> pending = [];
    private readonly List<(Guid Visit, GainSample Sample)> samples = [];
    private readonly List<(Guid Visit, long AtMs, long Seq)> notices = [];
    private long seq;

    public int PendingCount => pending.Count;

    public void Clear()
    {
        pending.Clear();
        samples.Clear();
        notices.Clear();
        defeats.Clear();
        classifier.Clear();
    }

    public void NoteCompletion(FateExpCompletion completion, long monoMs) => classifier.NoteCompletion(completion, monoMs);

    public void NoteEmptyRewardFront() => classifier.NoteEmptyFront();

    /// <summary>A defeat notice: returns its key (event order), which the drop linker hands back with the finished record.</summary>
    public long DefeatNotice(Observation defeat) => defeats.Notice(defeat).Seq;

    /// <summary>
    /// The finished kind 13 record of the defeat with <paramref name="key"/>: fills its entry and every pending notice
    /// pinned to it (also when the entry itself was pushed out of the list). Matched by key only, never by time and
    /// category, so two same-category defeats in one millisecond finishing in reverse order cannot swap enemies.
    /// </summary>
    public void DefeatFinished(long key, Observation defeat)
    {
        defeats.Finished(key, defeat);
        for (var i = 0; i < pending.Count; i++)
            if (pending[i].Defeat is { } pin && pin.Defeat.Seq == key && !pin.Defeat.Resolved)
                pending[i] = pending[i] with { Defeat = (pin.Defeat.Finish(defeat), pin.AgeMs) };
    }

    /// <summary>
    /// An EXP notice: the before sample and the latest eligible defeat are pinned now. Returns the records that leave at
    /// once (the oldest pending one when the list was full).
    /// </summary>
    public List<Observation> Notice(PendingExp notice, long? monoMs = null)
    {
        var now = monoMs ?? notice.NoticeMs;
        classifier.Advance(now);
        var visit = notice.VisitId;
        GainSample? before = null;
        for (var i = samples.Count - 1; i >= 0; i--)
            if (samples[i].Visit == visit && samples[i].Sample.AtMs <= notice.NoticeMs)
            {
                before = samples[i].Sample;
                break;
            }

        var entry = notice with { Seq = ++seq, Before = before, Defeat = defeats.Find(visit, notice.NoticeMs) };
        notices.Add((visit, entry.NoticeMs, entry.Seq));
        if (notices.Count > KeepNotices)
            notices.RemoveAt(0);
        var output = new List<Observation>();
        while (pending.Count >= MaxPending)
        {
            if (pending[0].Classification is { Result: null } gain)
                classifier.Overflow(gain, now);
            output.Add(Finish(pending[0] with { Early = true }));
            pending.RemoveAt(0);
        }

        if (entry.Row == FieldworkRows.ExpGainRow &&
            ElementalExpRows.Parse(entry.Row, entry.Params).Amount is { } amount && amount > 0)
            entry = entry with { Classification = classifier.Notice(visit, entry.Context.TerritoryId, entry.NoticeMs,
                now, amount, entry.Defeat != null) };
        pending.Add(entry);
        return output;
    }

    /// <summary>
    /// A 1 s sample of <paramref name="visit"/>: the after read of that visit's notices that are due, then the notices
    /// that are ready, in notice order. Notices of other visits never take it.
    /// </summary>
    public List<Observation> Sample(Guid visit, GainSample sample, long nowMs, long? monoMs = null)
    {
        for (var i = 0; i < pending.Count; i++)
        {
            var p = pending[i];
            if (p.VisitId == visit && !p.AfterTaken && sample.AtMs >= p.DueMs)
            {
                p = p with { AfterTaken = true, After = sample };
                pending[i] = p with { SharedAfterWindow = SharesWindow(p) };
            }
        }

        samples.Add((visit, sample));
        if (samples.Count > KeepSamples)
            samples.RemoveAt(0);
        return FinishReady(visit, nowMs, monoMs ?? nowMs, includeOtherRows: true);
    }

    public List<Observation> Tick(Guid visit, long nowMs, long monoMs) => FinishReady(visit, nowMs, monoMs, includeOtherRows: false);

    private List<Observation> FinishReady(Guid visit, long nowMs, long monoMs, bool includeOtherRows)
    {
        classifier.Advance(monoMs);
        var output = new List<Observation>();
        for (var i = 0; i < pending.Count; i++)
        {
            var p = pending[i];
            if (p.VisitId != visit || (!includeOtherRows && p.Classification == null) || !ElementalExp.Ready(p, nowMs))
                continue;
            output.Add(Finish(p));
            pending.RemoveAt(i--);
        }
        return output;
    }

    /// <summary>The visit changed: every notice of another visit leaves now, with the after read it already has (else flag 64).</summary>
    public List<Observation> FlushOtherVisits(Guid current, long monoMs = 0)
    {
        classifier.FlushOtherVisits(current, monoMs);
        var output = new List<Observation>();
        for (var i = 0; i < pending.Count; i++)
        {
            if (pending[i].VisitId == current)
                continue;
            output.Add(Finish(pending[i].AfterTaken ? pending[i] : pending[i] with { Early = true }));
            pending.RemoveAt(i--);
        }

        return output;
    }

    /// <summary>
    /// True when another notice of the same visit came inside this notice's sample window (from the before sample to the
    /// after sample, both ends included): the two reads then cannot tell the notices apart.
    /// </summary>
    public bool SharesWindow(PendingExp p) =>
        p.SharedAfterWindow || p.Before is { } b && p.After is { } a &&
        notices.Exists(n => n.Visit == p.VisitId && n.Seq != p.Seq && n.AtMs >= b.AtMs && n.AtMs <= a.AtMs);

    private Observation Finish(PendingExp p) => ElementalExp.Build(p, SharesWindow(p));
}

/// <summary>Builds the kind 25 record. Pure, so the order of events seen in game can be replayed in tests.</summary>
internal static class ElementalExp
{
    /// <summary>Extra time past <see cref="DropLinker.ResolveMs"/> a notice waits for its defeat's enemy lookup to finish.</summary>
    public const long DefeatGraceMs = 500;

    /// <summary>True when the pending notice can be finished: its after read is taken and its pinned defeat (if any) has finished resolving or timed out.</summary>
    public static bool Ready(PendingExp pending, long nowMs)
    {
        if (!pending.AfterTaken || pending.Classification is { Result: null })
            return false;
        if (pending.Defeat is not { } d || d.Defeat.Resolved)
            return true;
        return nowMs >= d.Defeat.AtMs + DropLinker.ResolveMs + DefeatGraceMs;
    }

    /// <summary>
    /// The ExpFlags bits (<see cref="FieldworkRows"/>) for a finished notice. With <paramref name="shared"/> the before and
    /// after reads also hold another notice, so bit 128 is set and bits 2 and 32 (which compare the reads) are not.
    /// </summary>
    public static int Flags(
        uint territory, uint row, int? amount, GainSample? before, GainSample? after, uint? ownLevel, uint? chainNumber,
        PlayerContext? situation, bool? synced, bool shared = false, bool early = false)
    {
        var flags = 0;
        if (FieldworkRows.ZoneTopLevel(territory) is { } top && ownLevel is { } own && own >= top)
            flags |= FieldworkRows.ExpFlagZoneTop;
        var levelBefore = before?.ElementalLevel;
        var levelAfter = after?.ElementalLevel;
        if (!shared && row == FieldworkRows.ExpGainRow && amount is > 0 && before?.Experience is { } e0 && after?.Experience is { } e1 &&
            e0 == e1 && levelBefore != null && levelBefore == levelAfter)
            flags |= FieldworkRows.ExpFlagCapped;
        if (chainNumber is { } chain && chain >= FieldworkRows.MaxChain)
            flags |= FieldworkRows.ExpFlagChainMax;
        if (PartySpread(situation, ownLevel) is { } spread && spread > FieldworkRows.PartySpreadLevels)
            flags |= FieldworkRows.ExpFlagPartySpread;
        if (synced == true)
            flags |= FieldworkRows.ExpFlagFateSynced;
        if (!shared && levelBefore != null && levelAfter != null && levelBefore != levelAfter)
            flags |= FieldworkRows.ExpFlagLevelChanged;
        // Bit 64 means a read is really missing; a notice flushed early (visit change, queue overflow) that already has
        // both reads keeps them without 64.
        if (before?.Experience == null || after?.Experience == null || levelBefore == null || levelAfter == null)
            flags |= FieldworkRows.ExpFlagReadMissing;
        if (shared)
            flags |= FieldworkRows.ExpFlagSharedWindow;
        return flags;
    }

    /// <summary>
    /// Highest minus lowest elemental level in the party: own level and the forayLevel column (index 3) of each other
    /// member row of the kind 19 snapshot; 0 (not loaded) is left out. Null when fewer than two levels are known.
    /// </summary>
    public static int? PartySpread(PlayerContext? situation, uint? ownLevel)
    {
        var levels = new List<int>();
        if (ownLevel is > 0)
            levels.Add((int)ownLevel.Value);
        if (situation != null)
            foreach (var member in situation.Group)
                if (member.Length > 3 && member[3] > 0)
                    levels.Add(member[3]);
        return levels.Count < 2 ? null : levels.Max() - levels.Min();
    }

    /// <summary>
    /// Builds the kind 25 record: the notice row and raw parameters, the typed fields, the pinned defeat link, the chain
    /// and party, the kind 19 snapshot without the current world, EXP and level before (last sample of the same visit
    /// before the notice) and after (the read about 1 s after), and the flags.
    /// </summary>
    public static Observation Build(PendingExp pending, bool shared = false)
    {
        var before = pending.Before;
        var after = pending.After;
        var (amount, bonus, from, to) = ElementalExpRows.Parse(pending.Row, pending.Params);
        var situation = pending.Snapshot == null ? null : pending.Snapshot with { CurrentWorldId = null };
        var ownLevel = before?.ElementalLevel ?? pending.Context.PlayerElementalLevel;
        var classification = pending.Classification?.Result;
        var record = pending.Context with
        {
            Kind = ObservationKind.ElementalExp,
            ObservedAtMs = pending.NoticeMs,
            NoticeRow = pending.Row,
            NoticeParams = pending.Params.Length == 0 ? null : pending.Params,
            ExpAmount = amount,
            ExpBonusPercent = bonus,
            ExpLevelFrom = from,
            ExpLevelTo = to,
            ChainNumber = pending.ChainNumber,
            ChainAgeMs = pending.ChainAgeMs,
            GroupSize = pending.GroupSize,
            Situation = situation,
            ExpBefore = before?.Experience,
            ExpNeededBefore = before?.ExperienceNeeded,
            ExpLevelBefore = before?.ElementalLevel,
            ExpAfter = after?.Experience,
            ExpNeededAfter = after?.ExperienceNeeded,
            ExpLevelAfter = after?.ElementalLevel,
            ExpSource = classification?.Source ?? ExpSource.Unknown,
            ExpSourceReason = classification?.Reason,
            FateRewardId = classification?.FateId,
            ExpFateGapMs = classification?.EndGapMs,
            ExpFateWindowGapMs = classification?.WindowGapMs,
            ExpFateCandidateCount = classification?.Candidates.Length,
            ExpFateCandidateIds = classification is { Candidates.Length: > 0 } ? classification.Candidates : null,
            ExpFateCandidatesTruncated = classification?.Truncated == true ? (byte)1 : null,
            ExpFlags = Flags(pending.Context.TerritoryId, pending.Row, amount, before, after, ownLevel, pending.ChainNumber, situation,
                pending.Context.PlayerElementalSynced, shared, pending.Early)
        };
        if (pending.Defeat is { } d)
            record = record with
            {
                DefeatTrackId = d.Defeat.TrackId,
                DefeatAgeMs = d.AgeMs,
                DefeatBy = d.Defeat.DefeatBy,
                ExpKillCandidateTrackId = pending.Classification != null ? d.Defeat.TrackId : null,
                ExpKillCandidateAgeMs = pending.Classification != null ? d.AgeMs : null,
                ExpKillCandidateBy = pending.Classification != null ? d.Defeat.DefeatBy : null,
                GameId = d.Defeat.GameId,
                EnemyElementalLevel = d.Defeat.ElementalLevel,
                Form = d.Defeat.Form
            };
        return record;
    }

#if XIVFORAYS_DEV
    /// <summary>The dev-only debug line (numbers only): raw row, every integer parameter, EXP and level before and after.</summary>
    public static string DevLine(Observation o)
    {
        static string N<T>(T? v) where T : struct => v == null ? "-" : Convert.ToString(v, CultureInfo.InvariantCulture) ?? "-";
        return string.Format(CultureInfo.InvariantCulture,
            "[dev fieldwork] exp row {0} params [{1}] amount {2} bonus {3} level {4}>{5} exp {6}>{7} needed {8}>{9} elv {10}>{11} defeat {12} by {13} age {14} chain {15} group {16} flags {17}",
            o.NoticeRow, o.NoticeParams == null ? "" : string.Join(",", o.NoticeParams), N(o.ExpAmount), N(o.ExpBonusPercent),
            N(o.ExpLevelFrom), N(o.ExpLevelTo), N(o.ExpBefore), N(o.ExpAfter), N(o.ExpNeededBefore), N(o.ExpNeededAfter),
            N(o.ExpLevelBefore), N(o.ExpLevelAfter), N(o.GameId), N(o.DefeatBy), N(o.DefeatAgeMs), N(o.ChainNumber), N(o.GroupSize), N(o.ExpFlags)) + ObserverSeq.Stamp();
    }
#endif
}
