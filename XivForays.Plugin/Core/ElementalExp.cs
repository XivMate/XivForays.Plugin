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
/// One defeat notice (kind 13, own or party) as the kind 25 link needs it. <see cref="Resolved"/> is false until the
/// enemy lookup has finished (found or given up), as the kind 9 drop link waits for it (<see cref="DropLinker"/>).
/// </summary>
internal readonly record struct ExpDefeat(
    Guid VisitId, long AtMs, byte? DefeatBy, bool Resolved, Guid? TrackId = null, uint? GameId = null, byte? ElementalLevel = null,
    byte? Form = null)
{
    /// <summary>The defeat notice as seen at once (enemy not looked up yet).</summary>
    public static ExpDefeat Notice(Observation defeat) => new(defeat.VisitId, defeat.ObservedAtMs, defeat.DefeatBy, false);

    /// <summary>The kind 13 record as emitted (enemy found, or given up after <see cref="DropLinker.ResolveMs"/>).</summary>
    public static ExpDefeat Finished(Observation defeat) =>
        new(defeat.VisitId, defeat.ObservedAtMs, defeat.DefeatBy, true, defeat.EnemyTrackId, defeat.GameId, defeat.EnemyElementalLevel, defeat.Form);
}

/// <summary>
/// The recent defeat notices, newest last. An EXP notice links to the LATEST defeat notice of the same visit that came
/// 0 to <see cref="FieldworkRows.ExpDefeatWindowMs"/> before it, the same choice the kind 9 drop link makes (the last
/// defeat notice), with the shorter EXP window.
/// </summary>
internal sealed class ExpDefeats
{
    private const int Keep = 16;
    private readonly List<ExpDefeat> defeats = [];

    /// <summary>Adds the defeat, or fills in the entry already noted for the same notice (same visit, time and source).</summary>
    public void Upsert(ExpDefeat defeat)
    {
        var i = defeats.FindIndex(d => d.VisitId == defeat.VisitId && d.AtMs == defeat.AtMs && d.DefeatBy == defeat.DefeatBy);
        if (i >= 0)
        {
            // A finished record never goes back to "not looked up yet".
            if (defeat.Resolved || !defeats[i].Resolved)
                defeats[i] = defeat;
            return;
        }

        defeats.Add(defeat);
        defeats.Sort((a, b) => a.AtMs.CompareTo(b.AtMs));
        if (defeats.Count > Keep)
            defeats.RemoveAt(0);
    }

    public void Clear() => defeats.Clear();

    /// <summary>The latest defeat of <paramref name="visit"/> from 0 to the window before the notice, with its age; null when none.</summary>
    public (ExpDefeat Defeat, uint AgeMs)? Find(Guid visit, long noticeMs)
    {
        for (var i = defeats.Count - 1; i >= 0; i--)
        {
            var d = defeats[i];
            if (d.VisitId != visit)
                continue;
            var age = noticeMs - d.AtMs;
            if (age < 0)
                continue;
            if (age > FieldworkRows.ExpDefeatWindowMs)
                return null;
            return (d, (uint)age);
        }

        return null;
    }
}

/// <summary>
/// An EXP notice waiting for its "after" read. <see cref="After"/> and <see cref="AfterTaken"/> are set by the first
/// sample at or past <see cref="DueMs"/>; the record is finished then, or a little later when its defeat is still being
/// looked up (<see cref="ElementalExp.Ready"/>).
/// </summary>
internal sealed record PendingExp(
    long NoticeMs, long DueMs, Observation Context, PlayerContext? Snapshot, uint Row, int[] Params, uint? ChainNumber,
    uint? ChainAgeMs, byte? GroupSize)
{
    public bool AfterTaken { get; init; }
    public GainSample? After { get; init; }
}

/// <summary>Builds the kind 25 record. Pure, so the order of events seen in game can be replayed in tests.</summary>
internal static class ElementalExp
{
    /// <summary>Extra time past <see cref="DropLinker.ResolveMs"/> a notice waits for its defeat's enemy lookup to finish.</summary>
    public const long DefeatGraceMs = 500;

    /// <summary>True when the pending notice can be finished: its after read is taken and its defeat (if any) has finished resolving or timed out.</summary>
    public static bool Ready(PendingExp pending, (ExpDefeat Defeat, uint AgeMs)? defeat, long nowMs)
    {
        if (!pending.AfterTaken)
            return false;
        if (defeat is not { } d || d.Defeat.Resolved)
            return true;
        return nowMs >= d.Defeat.AtMs + DropLinker.ResolveMs + DefeatGraceMs;
    }

    /// <summary>The ExpFlags bits (<see cref="FieldworkRows"/>) for a finished notice.</summary>
    public static int Flags(
        uint territory, uint row, int? amount, GainSample? before, GainSample? after, uint? ownLevel, uint? chainNumber,
        PlayerContext? situation, bool? synced)
    {
        var flags = 0;
        if (FieldworkRows.ZoneTopLevel(territory) is { } top && ownLevel is { } own && own >= top)
            flags |= FieldworkRows.ExpFlagZoneTop;
        var levelBefore = before?.ElementalLevel;
        var levelAfter = after?.ElementalLevel;
        if (row == FieldworkRows.ExpGainRow && amount is > 0 && before?.Experience is { } e0 && after?.Experience is { } e1 &&
            e0 == e1 && levelBefore != null && levelBefore == levelAfter)
            flags |= FieldworkRows.ExpFlagCapped;
        if (chainNumber is { } chain && chain >= FieldworkRows.MaxChain)
            flags |= FieldworkRows.ExpFlagChainMax;
        if (PartySpread(situation, ownLevel) is { } spread && spread > FieldworkRows.PartySpreadLevels)
            flags |= FieldworkRows.ExpFlagPartySpread;
        if (synced == true)
            flags |= FieldworkRows.ExpFlagFateSynced;
        if (levelBefore != null && levelAfter != null && levelBefore != levelAfter)
            flags |= FieldworkRows.ExpFlagLevelChanged;
        if (before?.Experience == null || after?.Experience == null || levelBefore == null || levelAfter == null)
            flags |= FieldworkRows.ExpFlagReadMissing;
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
    /// Builds the kind 25 record: the notice row and raw parameters, the typed fields, the defeat link, the chain and
    /// party, the kind 19 snapshot without the current world, EXP and level before (last sample before the notice) and
    /// after (the read about 1 s after), and the flags.
    /// </summary>
    public static Observation Build(PendingExp pending, GainSample? before, (ExpDefeat Defeat, uint AgeMs)? defeat)
    {
        var after = pending.After;
        var (amount, bonus, from, to) = ElementalExpRows.Parse(pending.Row, pending.Params);
        var situation = pending.Snapshot == null ? null : pending.Snapshot with { CurrentWorldId = null };
        var ownLevel = before?.ElementalLevel ?? pending.Context.PlayerElementalLevel;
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
            ExpFlags = Flags(pending.Context.TerritoryId, pending.Row, amount, before, after, ownLevel, pending.ChainNumber, situation,
                pending.Context.PlayerElementalSynced)
        };
        if (defeat is { } d)
            record = record with
            {
                DefeatTrackId = d.Defeat.TrackId,
                DefeatAgeMs = d.AgeMs,
                DefeatBy = d.Defeat.DefeatBy,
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
            "[dev fieldwork] exp row {0} params [{1}] amount {2} bonus {3} level {4}>{5} exp {6}>{7} needed {8}>{9} elv {10}>{11} defeat {12} age {13} chain {14} group {15} flags {16}",
            o.NoticeRow, o.NoticeParams == null ? "" : string.Join(",", o.NoticeParams), N(o.ExpAmount), N(o.ExpBonusPercent),
            N(o.ExpLevelFrom), N(o.ExpLevelTo), N(o.ExpBefore), N(o.ExpAfter), N(o.ExpNeededBefore), N(o.ExpNeededAfter),
            N(o.ExpLevelBefore), N(o.ExpLevelAfter), N(o.GameId), N(o.DefeatAgeMs), N(o.ChainNumber), N(o.GroupSize), N(o.ExpFlags));
    }
#endif
}
