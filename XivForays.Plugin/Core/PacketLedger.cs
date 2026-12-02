using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum PacketPath : byte { Off = 0, On = 1, Degraded = 2 }
internal enum PacketPathWhy : byte { None = 0, Hook = 1, Gap = 2, Unpaired = 3, Guard = 4 }
internal enum AmountKind : byte { Exact = 1, AtLeast = 2, Unknown = 3, Forge = 4 }
internal enum KettleWhy : byte { None = 0, NoBaseline = 1, ContinuityLost = 2, Forge = 3, FullKettle = 4, PathOff = 5 }
internal enum LinkVerdict : byte { None = 0, Linked = 1, GroupedSeveralDeaths = 2, GroupedDeathAndFate = 3, FateAssociated = 4, Open = 5 }

// Ownership is deliberately left to the next step. Runtime entities never leave this process.
internal sealed record PacketLink(long PacketSeq, long PacketTickUs, LinkVerdict Verdict, long? OwnerDeathSeq,
    long[] CandidateDeathSeqs, long[] FateSeqs, bool PairingAmbiguous)
{
    [JsonIgnore] internal uint? OwnerDeathEntity { get; init; }
}

internal sealed record KettleAmount(AmountKind Kind, int? Amount, KettleWhy Why, int Yield, int Bar, uint A5,
    int? BaseYield, int? BaseBar, bool BaselineFromMemory);
internal sealed record LightPairing(long PacketSeq, long PacketTickUs, KettleAmount Amount, bool PairingAmbiguous);
internal sealed record LedgerStats(int Size, PacketPath Path, PacketPathWhy Why, int UnmatchedLightNotices, int UnmatchedKettlePackets);

/// <summary>Immutable raw ingredients. Trimming removes only the oldest entries; pairing never rewrites them.</summary>
internal sealed record LedgerEntry(long SessionId, long Seq, long TickUs, uint Category, uint A1, uint A2,
    uint A3, uint A4, uint A5, uint A6, uint? NoticeRow = null, KettleAmount? Kettle = null)
{
    [JsonIgnore] internal uint Entity { get; init; }
    internal IReadOnlyList<int> Parameters { get; init; } = Array.AsReadOnly(Array.Empty<int>());
}

/// <summary>A bounded, session-local packet and notice journal. One lock protects entries and derived amount state.</summary>
internal sealed class PacketLedger
{
    internal const int Capacity = 256;
    internal const long KeepUs = 10_000_000, PairUs = 500_000;
    private readonly object gate = new();
    private readonly List<LedgerEntry> entries = [];
    private readonly HashSet<long> pairedPackets = [];
    private readonly HashSet<long> pairedNotices = [];
    private readonly Dictionary<uint, (int Yield, int Bar)> baselines = [];
    private readonly Action? warning;
    private (int Yield, int Bar, long Tick)? memory;
    private (uint Director, long Tick)? lastKettle;
    private Guid? visit;
    private uint territory;
    private int version;
    private long newestTick;
    private bool disabled;
    private PacketPath path = PacketPath.On;
    private PacketPathWhy why;

    public PacketLedger(Action? warning = null) => this.warning = warning;
    public bool Disabled { get { lock (gate) return disabled; } }
    public PacketPath PathState { get { lock (gate) return path; } }
    public PacketPathWhy Why { get { lock (gate) return why; } }
    public LedgerEntry[] Entries { get { lock (gate) return entries.ToArray(); } }

    /// <summary>All integration work may use this guard. One failure disables the path until plugin reload.</summary>
    public bool Guard(Action action)
    {
        try { lock (gate) action(); return true; }
        catch (Exception) { Disable("guard"); return false; }
    }

    public void Disable(string reason)
    {
        lock (gate)
        {
            if (disabled) return;
            disabled = true;
            path = PacketPath.Off;
            why = reason == "hook" ? PacketPathWhy.Hook : PacketPathWhy.Guard;
            ClearBaselines();
            try { warning?.Invoke(); } catch (Exception) { }
        }
    }

    public void Reset(string reason) => Guard(() => ResetCore());

    /// <summary>Expire the raw window on the signal tick even when no packet or valid memory reading arrives.</summary>
    public void Advance(long tickUs) => Guard(() => Trim(tickUs));

    // Checked at hook entry as well as at notices/ticks, so the first packet cannot be erased by a later signal tick.
    public void EnsureScope(Guid currentVisit, uint currentTerritory, int recordingVersion) => Guard(() =>
    {
        if (visit != currentVisit || territory != currentTerritory || version != recordingVersion)
        {
            ResetCore();
            visit = currentVisit;
            territory = currentTerritory;
            version = recordingVersion;
        }
    });

    public void MarkGap(string reason) => Guard(() =>
    {
        ClearBaselines();
        path = PacketPath.Off;
        if (!disabled) why = PacketPathWhy.Gap;
    });

    private void ResetCore()
    {
        entries.Clear();
        pairedPackets.Clear();
        pairedNotices.Clear();
        ClearBaselines();
        newestTick = 0;
        visit = null;
        if (!disabled) { path = PacketPath.On; why = PacketPathWhy.None; }
    }

    private void ClearBaselines() { baselines.Clear(); memory = null; lastKettle = null; }

    public static bool AcceptsPacket(uint category, uint a1, uint a2) => category is 6 or 12 or 2353 or 2357 ||
        category == 109 && (a1 & 0xFFFF0000) == 0x80040000 && a2 is 6 or 0x80000010;
    public static bool AcceptsNotice(uint row) => row is >= 9020 and <= 9027 or 3743 or 549 or 9051 or 9053 or 9054 or 557;

    public void Add(long seq, long tickUs, uint entity, uint category, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6) => Guard(() =>
    {
        if (path != PacketPath.On || !AcceptsPacket(category, a1, a2)) return;
        var amount = category == 109 && a2 == 6 ? ComputeAmount(a1, a3, a4, a5, tickUs) : null;
        Append(new LedgerEntry(CaptureKey.SessionId, seq, tickUs, category, a1, a2, a3, a4, a5, a6, Kettle: amount) { Entity = entity });
    });

    public void AddNotice(uint row, long tickUs, int[] parameters) => Guard(() =>
    {
        if (AcceptsNotice(row) && path == PacketPath.On) AddNotice(CaptureKey.Next(), row, tickUs, parameters);
    });

    /// <summary>Replay supplies the original line's sequence, without allocating another capture key.</summary>
    public void AddNotice(long seq, uint row, long tickUs, int[] parameters) => Guard(() =>
    {
        if (path != PacketPath.On || !AcceptsNotice(row)) return;
        Append(new LedgerEntry(CaptureKey.SessionId, seq, tickUs, 0, 0, 0, 0, 0, 0, 0, row)
        { Parameters = Array.AsReadOnly(parameters == null ? [] : (int[])parameters.Clone()) });
    });

    private void Append(LedgerEntry entry)
    {
        entries.Add(entry);
        Trim(entry.TickUs);
    }

    private void Trim(long tickUs)
    {
        newestTick = Math.Max(newestTick, tickUs);
        entries.RemoveAll(e => e.TickUs < newestTick - KeepUs);
        if (entries.Count > Capacity) entries.RemoveRange(0, entries.Count - Capacity);
        pairedPackets.RemoveWhere(s => !entries.Exists(e => e.Seq == s));
        pairedNotices.RemoveWhere(s => !entries.Exists(e => e.Seq == s));
    }

    public void NoteMemoryBaseline(Guid currentVisit, int yield, int bar, long tickUs) => Guard(() =>
    {
        if (path != PacketPath.On || yield is < 0 or > 9 || bar is < 0 or > 100) return;
        if (visit != null && visit != currentVisit) ResetCore();
        visit = currentVisit;
        if (memory == null || tickUs >= memory.Value.Tick) memory = (yield, bar, tickUs);
        Trim(tickUs);
    });

    private KettleAmount ComputeAmount(uint director, uint yield, uint bar, uint a5, long tickUs)
    {
        var fromMemory = false;
        (int Yield, int Bar)? baseline = baselines.TryGetValue(director, out var prior) ? prior : null;
        if (baseline == null && memory is { } m && m.Tick < tickUs &&
            (lastKettle == null || lastKettle.Value.Director == director || m.Tick > lastKettle.Value.Tick))
        { baseline = (m.Yield, m.Bar); fromMemory = true; }
        var y = checked((int)yield);
        var b = checked((int)bar);
        var kind = AmountKind.Unknown;
        var reason = KettleWhy.NoBaseline;
        int? amount = null;
        if (a5 == 255) { kind = AmountKind.Forge; reason = KettleWhy.Forge; }
        else if (baseline is { } first)
        {
            var delta = checked((y - first.Yield) * 100 + b - first.Bar);
            if (delta < 0) reason = KettleWhy.ContinuityLost;
            else
            {
                amount = delta;
                kind = y == 9 && b == 100 ? AmountKind.AtLeast : AmountKind.Exact;
                reason = kind == AmountKind.AtLeast ? KettleWhy.FullKettle : KettleWhy.None;
            }
        }
        if (baselines.Count >= Capacity && !baselines.ContainsKey(director)) baselines.Clear();
        baselines[director] = (y, b);
        lastKettle = (director, tickUs);
        return new KettleAmount(kind, amount, reason, y, b, a5, baseline?.Yield, baseline?.Bar, fromMemory);
    }

    public LightPairing? PairLight(bool forge, long tickUs)
    {
        LightPairing? result = null;
        Guard(() =>
        {
            Trim(tickUs);
            if (path != PacketPath.On) return;
            var candidates = entries.Where(e => e.Kettle != null && (e.A5 == 255) == forge &&
                !pairedPackets.Contains(e.Seq) && e.TickUs <= tickUs && tickUs - e.TickUs <= PairUs).OrderBy(e => e.Seq).ToArray();
            if (candidates.Length == 0) return;
            var packet = candidates[0];
            pairedPackets.Add(packet.Seq);
            var notice = entries.FirstOrDefault(e => e.NoticeRow is { } r && LightGainRows.Type(r) != null &&
                (r == 3743) == forge && e.TickUs == tickUs && !pairedNotices.Contains(e.Seq));
            if (notice != null) pairedNotices.Add(notice.Seq);
            result = new LightPairing(packet.Seq, packet.TickUs, packet.Kettle!, candidates.Length > 1);
        });
        return result;
    }

    public LedgerStats Stats
    {
        get
        {
            lock (gate) return new LedgerStats(entries.Count, path, why,
                entries.Count(e => e.NoticeRow is { } r && LightGainRows.Type(r) != null && !pairedNotices.Contains(e.Seq)),
                entries.Count(e => e.Kettle != null && !pairedPackets.Contains(e.Seq)));
        }
    }
}
