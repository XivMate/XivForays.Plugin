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
/// A defeat shared by the EXP notices whose windows include it. The drop linker finishes it by notice key.
/// </summary>
internal sealed class ExpDefeat(Observation record)
{
    public Observation Record { get; private set; } = record;
    public bool Resolved { get; private set; }

    public void Finish(Observation defeat)
    {
        Record = defeat;
        Resolved = true;
    }
}

/// <summary>
/// An EXP notice waiting for its "after" read. <see cref="Before"/> (the last sample of the same visit at or before the
/// notice) and <see cref="DefeatWindow"/> are captured at arrival. The actual pair waits for source classification.
/// <see cref="After"/> and <see cref="AfterTaken"/> are set by the first sample of
/// the same visit at or past <see cref="DueMs"/>.
/// </summary>
internal sealed record PendingExp(
    long NoticeMs, long DueMs, Observation Context, PlayerContext? Snapshot, uint Row, int[] Params, uint? ChainNumber,
    uint? ChainAgeMs, byte? GroupSize)
{
    public long Seq { get; init; }
    public GainSample? Before { get; init; }
    public DefeatPairing<ExpDefeat>.Window? DefeatWindow { get; init; }
    public DefeatLink<ExpDefeat>? Defeat { get; init; }
    public ExpDefeat? DiagnosticDefeat { get; init; }
    public bool AfterTaken { get; init; }
    public GainSample? After { get; init; }
    public bool SharedAfterWindow { get; init; }
    public FateExpClassifier.Gain? Classification { get; init; }
    public ExpSource? ChallengeSource { get; init; }

    /// <summary>Emitted early because the pending list was full, or because its visit ended before the after read (flag 64).</summary>
    public bool Early { get; init; }

    /// <summary>It came while the screen loaded, where a FATE's end is not seen: never put down to a kill.</summary>
    public bool Blind { get; init; }

    public Guid VisitId => Context.VisitId;
}

/// <summary>
/// The kind 25 bookkeeping, pure so every order of events can be replayed in tests: pending notices, the samples and
/// defeats they link to, and the notice times that decide the shared sample window (bit 128).
/// </summary>
internal sealed class ExpQueue(BufferWarnings? warnings = null)
{
    /// <summary>At most this many notices wait; one more emits the oldest at once with flag 64.</summary>
    public const int MaxPending = FateExpClassifier.MaxPending;

    private const int KeepSamples = 12;
    private const int KeepNotices = 128;

    private readonly DefeatPairing<ExpDefeat> defeats = new(d => d.Record.DefeatBy, d => d.Resolved);
    // A new key exists before the linker can complete its oldest pending defeat. Allow that handoff
    // and spare room for missed callbacks. Removing a key never fabricates a resolved enemy.
    internal const int MaxUnresolved = 2 * DropLinker.MaxPending;
    internal const long UnresolvedLifetimeMs = 60_000;
    private readonly OrderedDictionary<long, ExpDefeat> unresolved = new();
    internal int UnresolvedCount => unresolved.Count;
    private readonly FateExpClassifier classifier = new();
    private readonly List<PendingExp> pending = [];
    private readonly List<(Guid Visit, GainSample Sample)> samples = [];
    private readonly List<(Guid Visit, long AtMs, long Seq)> notices = [];
    private long seq;
    private long defeatKey;
    private readonly List<(Guid Visit, long At)> challenges = [];
    private readonly List<(FateExpClassifier.Gain Gain, ExpDefeat? Latest, int? BonusPercent)> gains = [];
    private long challengeEvidenceLostUntil = long.MinValue;

    public int PendingCount => pending.Count;

    public void Clear()
    {
        pending.Clear();
        samples.Clear();
        notices.Clear();
        defeats.Clear();
        unresolved.Clear();
        classifier.Clear();
        challenges.Clear();
        gains.Clear();
        challengeEvidenceLostUntil = long.MinValue;
    }

    public void NoteChallenge(Guid visit, long monoMs)
    {
        challenges.RemoveAll(c => monoMs - c.At > 2 * FateExpClassifier.HoldMs);
        if (challenges.Count == MaxPending)
        {
            challengeEvidenceLostUntil = challenges[0].At + FieldworkRows.ChallengeAwardMs;
            challenges.RemoveAt(0);
        }
        challenges.Add((visit, monoMs));
    }

    public void NoteCompletion(FateExpCompletion completion, long monoMs) => classifier.NoteCompletion(completion, monoMs);

    public void NoteEmptyRewardFront() => classifier.NoteEmptyFront();

    /// <summary>A defeat notice: returns its key (event order), which the drop linker hands back with the finished record.</summary>
    public long DefeatNotice(Observation defeat)
    {
        var entry = new ExpDefeat(defeat);
        defeats.Add(defeat, entry);
        var key = ++defeatKey;
        if (unresolved.Count >= MaxUnresolved)
        {
            unresolved.RemoveAt(0);
            warnings?.Dropped("unresolved EXP defeats");
        }
        unresolved.Add(key, entry);
        return key;
    }

    public void ExpireDefeats(long nowMs)
    {
        while (unresolved.Count > 0 &&
               nowMs - unresolved.GetAt(0).Value.Record.ObservedAtMs >= UnresolvedLifetimeMs)
        {
            unresolved.RemoveAt(0);
            warnings?.Dropped("unresolved EXP defeats");
        }
    }

    /// <summary>
    /// Updates the shared defeat even if it has aged out of the queue while a notice still references it.
    /// </summary>
    public void DefeatFinished(long key, Observation defeat)
    {
        if (unresolved.Remove(key, out var entry))
            entry.Finish(defeat);
    }

    /// <summary>
    /// An EXP notice: the before sample and the eligible defeat window are captured now. Returns the records that leave at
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

        var entry = notice with { Seq = ++seq, Before = before };
        notices.Add((visit, entry.NoticeMs, entry.Seq));
        if (notices.Count > KeepNotices)
            notices.RemoveAt(0);
        var output = new List<Observation>();
        while (pending.Count >= MaxPending)
        {
            if (pending[0].Classification is { Result: null } gain)
                classifier.Overflow(gain, now);
            output.Add(Finish(Pair(pending[0]) with { Early = true }));
            pending.RemoveAt(0);
        }

        if (entry.Row == FieldworkRows.ExpGainRow &&
            ElementalExpRows.Parse(entry.Row, entry.Params).Amount is { } amount && amount > 0)
        {
            PairClassified(visit, entry.NoticeMs);
            var window = defeats.At(visit, entry.NoticeMs);
            var gain = classifier.Notice(visit, entry.Context.TerritoryId, entry.NoticeMs, now, amount, window.LatestEvidence != null);
            gains.RemoveAll(g => now - g.Gain.NoticeMonoMs > 2 * FateExpClassifier.HoldMs);
            if (gains.Count == KeepNotices)
            {
                challengeEvidenceLostUntil = Math.Max(challengeEvidenceLostUntil,
                    gains[0].Gain.NoticeMonoMs + 2 * FieldworkRows.ChallengeAwardMs);
                gains.RemoveAt(0);
            }
            gains.Add((gain, window.LatestEvidence, ElementalExpRows.Parse(entry.Row, entry.Params).BonusPercent));
            entry = entry with { DefeatWindow = window, Classification = gain };
        }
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
        PairClassified(visit, nowMs);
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
            var p = Pair(pending[i]);
            output.Add(Finish(p.AfterTaken ? p : p with { Early = true }));
            pending.RemoveAt(i--);
        }
        defeats.FlushOtherVisits(current);
        for (var i = unresolved.Count - 1; i >= 0; i--)
            if (unresolved.GetAt(i).Value.Record.VisitId != current)
                unresolved.RemoveAt(i);
        challenges.RemoveAll(c => c.Visit != current);
        gains.RemoveAll(g => g.Gain.VisitId != current);

        return output;
    }

    /// <summary>
    /// True when another notice of the same visit came inside this notice's sample window (from the before sample to the
    /// after sample, both ends included): the two reads then cannot tell the notices apart.
    /// </summary>
    public bool SharesWindow(PendingExp p) =>
        p.SharedAfterWindow || p.Before is { } b && p.After is { } a &&
        notices.Exists(n => n.Visit == p.VisitId && n.Seq != p.Seq && n.AtMs >= b.AtMs && n.AtMs <= a.AtMs);

    private void PairClassified(Guid visit, long nowMs)
    {
        for (var i = 0; i < pending.Count; i++)
        {
            var p = pending[i];
            if (p.VisitId != visit || p.DefeatWindow == null)
                continue;
            if (p.Classification?.Result == null ||
                p.DefeatWindow.Value.Waiting && nowMs < p.NoticeMs + DropLinker.ResolveMs + ElementalExp.DefeatGraceMs)
                break;
            pending[i] = Pair(p);
        }
    }

    private PendingExp Pair(PendingExp p)
    {
        if (p.DefeatWindow is not { } window)
            return p;

        var challenge = ChallengeSource(p.Classification, window.LatestEvidence,
            ElementalExpRows.Parse(p.Row, p.Params).BonusPercent == 0);
        var kill = p.Classification?.Result?.Source == ExpSource.Kill && challenge == null && !p.Blind;
        var diagnosticProposal = challenge == ExpSource.Ambiguous && p.Classification is { } gain &&
            window.LatestEvidence is { } latest && !gains.TakeWhile(g => g.Gain != gain)
                .Any(g => g.Latest == latest && CouldBeChallenge(g.Gain) && InCreditBlock(g.Gain, latest));
        var pair = window.PairLatest(kill || diagnosticProposal, FieldworkRows.CreditBlockMs, creditSupported: false,
            rememberProposal: kill);
        return p with
        {
            DefeatWindow = null, Defeat = pair, ChallengeSource = challenge,
            DiagnosticDefeat = pair?.Defeat == null ? pair?.ProposedDefeat ?? window.LatestEvidence : null
        };
    }

    private ExpSource? ChallengeSource(FateExpClassifier.Gain? gain, ExpDefeat? latest, bool bonusZero)
    {
        if (gain?.Result?.Source is not (ExpSource.Kill or ExpSource.Unknown) || gain == null)
            return null;
        var at = gain.NoticeMonoMs;
        var visit = gain.VisitId;
        const long window = FieldworkRows.ChallengeAwardMs;
        if (at <= challengeEvidenceLostUntil)
            return ExpSource.Ambiguous;

        var markers = challenges.Where(c => c.Visit == visit && Math.Abs(c.At - at) <= window).ToArray();
        // Job 0022L-2: a gain that printed a bonus of 0 next to a challenge marker is not competing with a kill gain that
        // printed a bonus above 0 (a kill in a chain; the real pattern is 341 to 368 within 60 ms). Two bonus 0 gains still compete.
        var skipChained = bonusZero && markers.Length > 0;
        var competing = gains.Any(other => other.Gain != gain && other.Gain.VisitId == visit && CouldBeChallenge(other.Gain) &&
            !(skipChained && other.BonusPercent is > 0) &&
            (markers.Any(c => Math.Abs(c.At - other.Gain.NoticeMonoMs) <= window) ||
             latest != null && latest == other.Latest && InCreditBlock(gain, latest) && InCreditBlock(other.Gain, latest)));
        if (competing)
            return ExpSource.Ambiguous;
        // Job 0022L: one challenge completion marker in the same second and a printed bonus of 0 (a challenge reward has
        // no chain bonus) is a challenge gain even when a kill is in the window; with a bonus the kill could be its source.
        // The same marker delivered twice at one instant is one marker (seen in the 6 Dec upload).
        if (bonusZero && markers.Select(m => m.At).Distinct().Count() == 1)
            return ExpSource.Challenge;
        if (markers.Length > 0 && latest != null)
            return ExpSource.Ambiguous;
        return markers.Length == 1 ? ExpSource.Challenge : null;
    }

    private static bool CouldBeChallenge(FateExpClassifier.Gain gain) =>
        gain.Result?.Source is null or ExpSource.Kill or ExpSource.Unknown;

    private static bool InCreditBlock(FateExpClassifier.Gain gain, ExpDefeat defeat) =>
        gain.NoticeMs - defeat.Record.ObservedAtMs is >= 0 and <= FieldworkRows.CreditBlockMs;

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
        if (!pending.AfterTaken || pending.DefeatWindow != null || pending.Classification is { Result: null })
            return false;
        var defeat = pending.Defeat?.Defeat ?? pending.DiagnosticDefeat;
        if (defeat == null || defeat.Resolved)
            return true;
        return nowMs >= defeat.Record.ObservedAtMs + DropLinker.ResolveMs + DefeatGraceMs;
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
        var source = pending.ChallengeSource ?? classification?.Source ?? ExpSource.Unknown;
        if (source == ExpSource.Kill && pending.Defeat?.HasProposal != true)
            source = ExpSource.Unknown;
        var candidate = (pending.Defeat?.Defeat ?? pending.DiagnosticDefeat)?.Record;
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
            ExpSource = source,
            ExpSourceReason = pending.ChallengeSource switch
            {
                ExpSource.Challenge => ExpSourceReason.ChallengeCompletion,
                ExpSource.Ambiguous => ExpSourceReason.CompetingChallengeGain,
                _ => classification?.Reason
            },
            FateRewardId = classification?.FateId,
            ExpFateGapMs = classification?.EndGapMs,
            ExpFateWindowGapMs = classification?.WindowGapMs,
            ExpFateCandidateCount = classification?.Candidates.Length,
            ExpFateCandidateIds = classification is { Candidates.Length: > 0 } ? classification.Candidates : null,
            ExpFateCandidatesTruncated = classification?.Truncated == true ? (byte)1 : null,
            ExpKillCandidateTrackId = candidate?.EnemyTrackId,
            ExpKillCandidateAgeMs = candidate is null ? null : (uint)(pending.NoticeMs - candidate.ObservedAtMs),
            ExpKillCandidateBy = candidate?.DefeatBy,
            ExpFlags = Flags(pending.Context.TerritoryId, pending.Row, amount, before, after, ownLevel, pending.ChainNumber, situation,
                pending.Context.PlayerElementalSynced, shared, pending.Early)
        };
        if (pending.Defeat is { } link)
            record = link.Annotate(record);
        if (pending.Defeat is { Defeat: { } defeat } d)
            record = record with
            {
                DefeatTrackId = defeat.Record.EnemyTrackId,
                DefeatAgeMs = d.AgeMs,
                DefeatBy = defeat.Record.DefeatBy,
                GameId = defeat.Record.GameId,
                EnemyElementalLevel = defeat.Record.EnemyElementalLevel,
                Form = defeat.Record.Form
            };
        return record;
    }

#if XIVFORAYS_DEV
    /// <summary>The dev-only debug line (numbers only): raw row, every integer parameter, EXP and level before and after.</summary>
    public static string DevLine(Observation o)
    {
        static string N<T>(T? v) where T : struct => v == null ? "-" : Convert.ToString(v, CultureInfo.InvariantCulture) ?? "-";
        return string.Format(CultureInfo.InvariantCulture,
            "[dev fieldwork] exp row {0} params [{1}] amount {2} bonus {3} level {4}>{5} exp {6}>{7} needed {8}>{9} elv {10}>{11} defeat {12} by {13} age {14} chain {15} group {16} flags {17} link {18} candidates {19}",
            o.NoticeRow, o.NoticeParams == null ? "" : string.Join(",", o.NoticeParams), N(o.ExpAmount), N(o.ExpBonusPercent),
            N(o.ExpLevelFrom), N(o.ExpLevelTo), N(o.ExpBefore), N(o.ExpAfter), N(o.ExpNeededBefore), N(o.ExpNeededAfter),
            N(o.ExpLevelBefore), N(o.ExpLevelAfter), N(o.GameId), N(o.DefeatBy), N(o.DefeatAgeMs), N(o.ChainNumber), N(o.GroupSize),
            N(o.ExpFlags), N(o.ExpLinkMethod), N(o.ExpLinkCandidates)) + ObserverSeq.Stamp();
    }
#endif
}
