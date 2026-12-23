using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Kind 22 light gain and kind 23 notice net, dependency-free for tests. The light type is the LogMessage row, so no
/// text is read and the mapping is the same in every client language.
/// </summary>
internal static class LightGainRows
{
    public const uint Feeble = 9020, ExplodingStar = 9026, Full = 9027, ForgeConverted = 3743;

    /// <summary>1 feeble, 2 gentle, 3 bright, 4 brilliant, 5 blinding, 6 newborn star, 7 exploding star, 8 kettle full, 9 forge converted; null for any other row.</summary>
    public static byte? Type(uint row) => row switch
    {
        >= Feeble and <= ExplodingStar => (byte)(row - Feeble + 1),
        Full => 8,
        ForgeConverted => 9,
        _ => null
    };

    /// <summary>The kettle exists in Pagos and Pyros only.</summary>
    public static bool InKettleZone(uint territory) => territory is ForayZones.EurekaPagos or ForayZones.EurekaPyros;
}

/// <summary>One kill (own or party) as the light link needs it.</summary>
internal readonly record struct GainKill(long AtMs, uint? GameId, bool? IsMutated, bool? IsAdapted, byte? Form, byte? DefeatBy, Guid? TrackId,
    uint? NameId = null, byte? Level = null)
{
    public static GainKill From(Observation kill, uint? nameId = null) =>
        new(kill.ObservedAtMs, kill.GameId, kill.IsMutated, kill.IsAdapted, kill.Form, kill.DefeatBy, kill.EnemyTrackId, nameId,
            kill.EnemyElementalLevel is > 0 ? kill.EnemyElementalLevel : kill.EnemyCombatLevel);
}

/// <summary>The recent kills, newest last. The link picks the latest kill within the window before a light notice.</summary>
internal sealed class GainKills
{
    /// <summary>A kill counts when it came at most this long before the light notice.</summary>
    public const long WindowMs = 3000;

    private const int Keep = 16;
    private readonly List<GainKill> kills = [];

    public void Add(GainKill kill)
    {
        kills.Add(kill);
        if (kills.Count > Keep)
            kills.RemoveAt(0);
    }

    /// <summary>Adds the kill, or fills in the entry already noted for the same defeat notice (same time and source).</summary>
    public void Upsert(GainKill kill)
    {
        var i = kills.FindIndex(k => k.AtMs == kill.AtMs && k.DefeatBy == kill.DefeatBy);
        if (i < 0)
        {
            Add(kill);
            return;
        }

        kills[i] = kill with { NameId = kill.NameId ?? kills[i].NameId };
    }

    /// <summary>The earliest kill that came 0 to <paramref name="maxMs"/> after the notice (the defeat notice can trail the light notice).</summary>
    public (GainKill Kill, uint GapMs)? FindAfter(long noticeMs, long maxMs)
    {
        foreach (var k in kills)
        {
            var gap = k.AtMs - noticeMs;
            if (gap is > 0 && gap <= maxMs)
                return (k, (uint)gap);
        }

        return null;
    }

    public void Clear() => kills.Clear();

    /// <summary>The latest kill from 0 to 3000 ms before <paramref name="noticeMs"/>, with the gap; null when there is none.</summary>
    public (GainKill Kill, uint GapMs)? Find(long noticeMs)
    {
        for (var i = kills.Count - 1; i >= 0; i--)
        {
            var gap = noticeMs - kills[i].AtMs;
            if (gap is >= 0 and <= WindowMs)
                return (kills[i], (uint)gap);
        }

        return null;
    }
}

/// <summary>One FATE completion as the light link needs it. Rank 1 gold, 2 silver, 3 bronze, 4 critical engagement (from the kind 24 reward window).</summary>
internal readonly record struct GainFate(long AtMs, uint FateId, byte? Rank = null);

/// <summary>
/// FATE completions, newest last. A FATE's light comes with its completion, not with a kill, and the completion is seen by
/// polling (the FATE table once a second, the reward window when it opens), so it can be noted a little before or after
/// the light notice. The window therefore reaches both ways.
/// </summary>
internal sealed class GainFates
{
    /// <summary>A completion counts when it was noted at most this long before the light notice.</summary>
    public const long BeforeMs = 3500;

    /// <summary>A completion counts when it was noted at most this long after the light notice (the 1 s FATE poll and the reward window can trail it).</summary>
    public const long AfterMs = 3000;

    /// <summary>A repeat of the same FATE id this close is the same completion.</summary>
    private const long SameMs = 120_000;

    private const int Keep = 8;
    private readonly List<GainFate> fates = [];

    /// <summary>Adds the completion, or merges into the one already noted for the same FATE (earliest time, rank when known).</summary>
    public void Upsert(GainFate fate)
    {
        var i = fates.FindIndex(f => f.FateId == fate.FateId && Math.Abs(f.AtMs - fate.AtMs) <= SameMs);
        if (i < 0)
        {
            fates.Add(fate);
            if (fates.Count > Keep)
                fates.RemoveAt(0);
            return;
        }

        fates[i] = fates[i] with { AtMs = Math.Min(fates[i].AtMs, fate.AtMs), Rank = fate.Rank ?? fates[i].Rank };
    }

    public void Clear() => fates.Clear();

    /// <summary>The completion nearest in time to the notice; Gap is notice time minus completion time (negative when it was noted after the notice).</summary>
    public (GainFate Fate, long GapMs)? Find(long noticeMs)
    {
        (GainFate Fate, long GapMs)? best = null;
        foreach (var f in fates)
        {
            var gap = noticeMs - f.AtMs;
            if (gap < -AfterMs || gap > BeforeMs)
                continue;
            if (best == null || Math.Abs(gap) <= Math.Abs(best.Value.GapMs))
                best = (f, gap);
        }

        return best;
    }

    /// <summary>The same completion with the rank filled in, when it is already noted.</summary>
    public bool HasRank(uint fateId) => fates.Exists(f => f.FateId == fateId && f.Rank != null);
}

/// <summary>What caused a light gain: <see cref="None"/> 0, a kill 1, a FATE completion 2, or both close together 3 (not guessed).</summary>
internal static class GainSources
{
    public const byte None = 0, Kill = 1, Fate = 2, Both = 3;

    public static byte Of(bool kill, bool fate) => (byte)((kill ? Kill : 0) | (fate ? Fate : 0));

    public static string Name(byte? source) => source switch { Kill => "kill", Fate => "FATE", Both => "kill or FATE", _ => "none" };

    public static string RankName(byte? rank) => rank switch { 1 => "gold", 2 => "silver", 3 => "bronze", 4 => "critical", _ => "" };
}

/// <summary>The EXP chain notices ("EXP chain #n", row 549), newest last, so a light gain gets the chain number of its own kill.</summary>
internal sealed class ChainNotices
{
    public const long WindowMs = 3000;
    private const int Keep = 16;
    private readonly List<(uint Number, long AtMs)> notices = [];

    public void Add(uint number, long atMs)
    {
        notices.Add((number, atMs));
        if (notices.Count > Keep)
            notices.RemoveAt(0);
    }

    public void Clear() => notices.Clear();

    /// <summary>The chain notice nearest in time to <paramref name="aroundMs"/> (the kill, else the light notice) within 3000 ms either way; Gap is notice time minus light notice time.</summary>
    public (uint Number, long GapMs)? Find(long aroundMs, long lightNoticeMs)
    {
        (uint Number, long AtMs)? best = null;
        foreach (var n in notices)
            if (Math.Abs(n.AtMs - aroundMs) <= WindowMs && (best == null || Math.Abs(n.AtMs - aroundMs) <= Math.Abs(best.Value.AtMs - aroundMs)))
                best = n;
        return best is { } b ? (b.Number, b.AtMs - lightNoticeMs) : null;
    }
}

/// <summary>The kettle value and Eureka experience at one 1 s sample. Absent parts are null.</summary>
internal readonly record struct GainSample(
    long AtMs, int? Yield, int? Bar, uint? Experience, uint? ExperienceNeeded, uint? ElementalLevel, uint? EffectiveLevel, bool? Synced);

/// <summary>The last few samples. A light gain's "before" is the newest sample taken at or before the kill (else the notice).</summary>
internal sealed class GainSamples
{
    private const int Keep = 12;
    private readonly List<GainSample> samples = [];

    public void Add(GainSample sample)
    {
        samples.Add(sample);
        if (samples.Count > Keep)
            samples.RemoveAt(0);
    }

    public void Clear() => samples.Clear();

    public GainSample? Before(long cutoffMs)
    {
        for (var i = samples.Count - 1; i >= 0; i--)
            if (samples[i].AtMs <= cutoffMs)
                return samples[i];
        return null;
    }
}

/// <summary>
/// Kind 23: low-rate net of every other LogMessage row id with its integer parameters, so a wrong light row can be found
/// afterwards. A repeat of the same row and parameters inside <see cref="DedupeMs"/> is dropped, and at most
/// <see cref="MaxPerWindow"/> records leave per <see cref="WindowMs"/>. The light rows themselves are kind 22 and the EXP rows kind 25, not kind 23.
/// </summary>
internal sealed class NoticeNet
{
    public const long DedupeMs = 60_000;
    public const long WindowMs = 60_000;
    public const int MaxPerWindow = 12;
    public const int MaxParams = 6;

    private readonly Dictionary<string, long> seen = [];
    private long windowStart;
    private int inWindow;

    public void Clear()
    {
        seen.Clear();
        inWindow = 0;
    }

    public bool BeginFallback(uint territory, long nowMs)
    {
        // The former territory probe stamped a throwaway context, even for rejected rows.
        _ = CaptureKey.Next();
        return ForayZones.IsEureka(territory) && HasBudget(nowMs);
    }

    private bool HasBudget(long nowMs) => inWindow < MaxPerWindow || nowMs - windowStart >= WindowMs;

    public bool Accept(uint row, ReadOnlySpan<int> parameters, long nowMs)
    {
        if (!HasBudget(nowMs) || row == 0 || LightGainRows.Type(row) != null || FieldworkRows.ExpRows.Contains(row) ||
            EurekaQuests.NoticeRows.Contains(row))
            return false;
        var key = row + ":" + string.Join(",", parameters.ToArray());
        if (seen.TryGetValue(key, out var at) && nowMs - at < DedupeMs)
            return false;
        if (nowMs - windowStart >= WindowMs)
        {
            windowStart = nowMs;
            inWindow = 0;
        }

        inWindow++;
        seen[key] = nowMs;
        if (seen.Count > 256)
            foreach (var old in seen.Where(p => nowMs - p.Value >= DedupeMs).Select(p => p.Key).ToList())
                seen.Remove(old);
        return true;
    }
}

/// <summary>
/// Last light gains as name-free one-liners for the Debug tab, plus a local text file (numbers only, one line per gain)
/// in the plugin's own config folder so a session can be read afterwards without any server.
/// </summary>
internal sealed class LightGainLog(string? filePath = null)
{
    private readonly object gate = new();
    private readonly List<string> lines = [];
    public const int Keep = 5;
    private readonly List<LightRow> rows = [];
#if XIVFORAYS_DEV
    private readonly string? csvPath = filePath == null ? null : Path.ChangeExtension(filePath, ".csv");
#endif

    public static readonly string[] TypeNames =
        ["?", "feeble", "gentle", "bright", "brilliant", "blinding", "newborn star", "exploding star", "kettle full", "forge converted"];

    /// <summary>The table rows for the Debug tab, newest first.</summary>
    public LightRow[] Table
    {
        get
        {
            lock (gate)
                return rows.ToArray();
        }
    }

    /// <summary>Adds a finished gain: the text line, the table row and one CSV line (enemy names only, never player names).</summary>
    public void Add(string line, LightRow row)
    {
        lock (gate)
        {
            rows.Insert(0, row);
            if (rows.Count > 8)
                rows.RemoveAt(rows.Count - 1);
#if XIVFORAYS_DEV
            // Dev builds only (job 2318S): release builds have no code that writes light-gains.csv.
            if (csvPath != null)
                try
                {
                    LineAppender.Append(csvPath, row.Csv() + Environment.NewLine, LightRow.CsvHeader + Environment.NewLine);
                }
                catch (Exception)
                {
                    // The local file is a convenience; never let it break recording.
                }
#endif
        }

        Add(line);
    }

    public string Source { get; set; } = "value source: not started";

    public void Add(string line)
    {
        lock (gate)
        {
            lines.Insert(0, line);
            if (lines.Count > Keep)
                lines.RemoveAt(lines.Count - 1);
#if !XIVFORAYS_DEV
            _ = filePath; // release builds keep the table in memory only
#else
            // Dev builds only (job 2318S): release builds have no code that writes light-gains.log.
            if (filePath == null)
                return;
            try
            {
                LineAppender.Append(filePath, DateTimeOffset.UtcNow.ToString("o") + " " + line + Environment.NewLine);
            }
            catch (Exception)
            {
                // The local file is a convenience; never let it break recording.
            }
#endif
        }
    }

    public string[] Recent
    {
        get
        {
            lock (gate)
                return lines.ToArray();
        }
    }

    public static string Line(Observation o)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        static string Num<T>(T? v) where T : struct => v == null ? "-" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "-";
        var gain = KettleLightChain.Gain(
            o.GainBarBefore is { } bb ? new KettleReading(o.GainYieldBefore ?? 0, bb) : null,
            o.GainBarAfter is { } ba ? new KettleReading(o.GainYieldAfter ?? 0, ba) : null, KettleLightChain.BarCap);
        var delta = gain.Amount;
        var buffs = o.Situation is { } s ? string.Join(",", s.Statuses.Select(x => x[0])) : "-";
        long? exp = o.GainExperienceBefore is { } e0 && o.GainExperienceAfter is { } e1 ? (long)e1 - e0 : null;
        return string.Format(inv,
            "light row {0} type {1} amount {2}{15} (bar {3}>{4} yield {5}>{6}) kill {7} gap {8} ms mut {9} adp {10} chain {11} buffs {12} exp {13} group {14} source {16}{17}",
            o.NoticeRow, Num(o.GainType), Num(delta), Num(o.GainBarBefore), Num(o.GainBarAfter), Num(o.GainYieldBefore),
            Num(o.GainYieldAfter), o.GameId == null ? "none" : o.GameId.ToString(), Num(o.GainKillGapMs),
            o.IsMutated == true ? 1 : 0, o.IsAdapted == true ? 1 : 0, Num(o.ChainNumber), buffs, Num(exp),
            o.Situation?.GroupSize ?? 0, gain.AtLeast is { } min ? " (at least " + min + ")" : "",
            o.GainSource is { } src ? GainSources.Name(src) : "-",
            o.FateRewardId is { } fid ? " fate " + fid + (GainSources.RankName(o.GainFateRank) is { Length: > 0 } rn ? " " + rn : "") : "") +
            $" pkt={Num(o.PktAmountKind)}:{Num(o.PktAmountKind == null ? null : o.GainAmount ?? o.GainAtLeast)} old={Num(gain.Amount ?? gain.AtLeast)}";
    }
}

/// <summary>One light gain as the Debug table and light-gains.csv show it. Enemy name only; no player names.</summary>
internal sealed record LightRow(
    DateTimeOffset At, uint? Chain, long? ChainGapMs, byte Type, int? Amount, bool Wrapped, string Enemy, bool Mutated, bool Adapted,
    uint? BnpcId, byte? EnemyLevel, int Party, string Buffs, string StatusIds, int? BarBefore, int? BarAfter, int? YieldBefore,
    int? YieldAfter, uint? ExpBefore, uint? ExpAfter, uint? ExpNeeded, uint? ElementalLevel, long? KillGapMs, uint Row,
    byte Source = 0, uint? FateId = null, byte? FateRank = null, string FateName = "", int? AmountMin = null)
{
    public const string CsvHeader =
        "time_utc,chain,chain_gap_ms,light,amount,wrapped,enemy,mutated,adapted,bnpc_id,enemy_level,party_size,exp_buffs,bar_before,bar_after,yield_before,yield_after,status_ids,exp_before,exp_after,exp_needed,elemental_level,kill_gap_ms,notice_row,source,fate_id,fate_rank,fate_name,amount_min";

    public string LightName => Type < LightGainLog.TypeNames.Length ? LightGainLog.TypeNames[Type] : "?";
    public string AmountText => Amount is { } a ? a.ToString(System.Globalization.CultureInfo.InvariantCulture) : AmountMin is { } m ? ">=" + m.ToString(System.Globalization.CultureInfo.InvariantCulture) : Type == 9 && YieldBefore is { } yb && YieldAfter is { } ya && ya < yb ? "emptied " + yb + ">" + ya : Wrapped ? "wrap?" : "-";

    /// <summary>The kill, the FATE (name and gold, silver or bronze), or both; "none" only when nothing was linked.</summary>
    public string EnemyText
    {
        get
        {
            var kill = Enemy == "" ? "" : Enemy + (Mutated ? " (M)" : "") + (Adapted ? " (A)" : "");
            var fate = FateId == null ? "" : "FATE " + (FateName == "" ? "id " + FateId : FateName) +
                       (GainSources.RankName(FateRank) is { Length: > 0 } rank ? " (" + rank + ")" : "");
            return kill != "" && fate != "" ? kill + " / " + fate : kill != "" ? kill : fate != "" ? fate : "none";
        }
    }

    private static string N<T>(T? v) where T : struct => v == null ? "" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "";

    private static string Q(string s) => s.IndexOfAny([',', '"', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    public string Csv() => string.Join(",", At.ToString("o"), N(Chain), N(ChainGapMs), LightName, N(Amount), Wrapped ? 1 : 0, Q(Enemy),
        Mutated ? 1 : 0, Adapted ? 1 : 0, N(BnpcId), N(EnemyLevel), Party, Q(Buffs), N(BarBefore), N(BarAfter), N(YieldBefore),
        N(YieldAfter), Q(StatusIds), N(ExpBefore), N(ExpAfter), N(ExpNeeded), N(ElementalLevel), N(KillGapMs), Row,
        Source, N(FateId), N(FateRank), Q(FateName), N(AmountMin));
}

/// <summary>A light notice waiting for its kettle value and its cause.</summary>
internal sealed record PendingGain(long NoticeMs, long DueMs, Observation Context, PlayerContext? Snapshot, uint Row, byte Type, int[] Params);

/// <summary>Builds the kind 22 record from a finished notice. Pure, so the order of events seen in game can be replayed in tests.</summary>
internal static class GainRecords
{
    internal const int MaxPending = 256;

    public static void Enqueue(List<PendingGain> pending, PendingGain gain, BufferWarnings warnings)
    {
        if (pending.Count >= MaxPending)
        {
            pending.RemoveAt(0);
            warnings.Dropped("pending light gains");
        }
        pending.Add(gain);
    }

    /// <summary>Builds the kind 22 record from a finished notice: the 3 s kill link, the before sample and the after sample.</summary>
    public static Observation Build(
        PendingGain pending, GainSample? after, (GainKill Kill, uint GapMs)? kill, GainSample? before,
        (GainFate Fate, long GapMs)? fate = null)
    {
        var chain = pending.Snapshot;
        var record = pending.Context with
        {
            Kind = ObservationKind.LightGain,
            ObservedAtMs = pending.NoticeMs,
            NoticeRow = pending.Row,
            GainType = pending.Type,
            NoticeParams = pending.Params.Length == 0 ? null : pending.Params,
            Situation = chain == null ? null : chain with { CurrentWorldId = null },
            GainYieldBefore = before?.Yield,
            GainBarBefore = before?.Bar,
            GainYieldAfter = after?.Yield,
            GainBarAfter = after?.Bar,
            GainElementalLevelBefore = before?.ElementalLevel,
            GainEffectiveLevelBefore = before?.EffectiveLevel,
            GainSyncedBefore = before?.Synced,
            GainExperienceBefore = before?.Experience,
            GainExperienceNeededBefore = before?.ExperienceNeeded,
            GainElementalLevelAfter = after?.ElementalLevel,
            GainEffectiveLevelAfter = after?.EffectiveLevel,
            GainSyncedAfter = after?.Synced,
            GainExperienceAfter = after?.Experience,
            GainExperienceNeededAfter = after?.ExperienceNeeded
        };
        var amount = KettleLightChain.Gain(
            before?.Bar is { } bb ? new KettleReading(before.Value.Yield ?? 0, bb) : null,
            after?.Bar is { } ba ? new KettleReading(after.Value.Yield ?? 0, ba) : null, KettleLightChain.BarCap);
        record = record with
        {
            GainSource = GainSources.Of(kill != null, fate != null),
            GainAmount = amount.Amount,
            GainAtLeast = amount.AtLeast
        };
        if (fate is { } f)
            record = record with
            {
                FateRewardId = f.Fate.FateId,
                GainFateRank = f.Fate.Rank,
                GainFateGapMs = (int)Math.Clamp(f.GapMs, int.MinValue, int.MaxValue)
            };
        if (kill is { } k)
            record = record with
            {
                GameId = k.Kill.GameId,
                IsMutated = k.Kill.IsMutated,
                IsAdapted = k.Kill.IsAdapted,
                Form = k.Kill.Form,
                DefeatBy = k.Kill.DefeatBy,
                DefeatTrackId = k.Kill.TrackId,
                GainKillGapMs = k.GapMs
            };
        return PacketLightRecords.Gain(record, pending.Context);
    }
}
