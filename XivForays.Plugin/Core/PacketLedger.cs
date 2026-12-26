using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum PacketPath : byte { Off = 0, On = 1, Degraded = 2 }
internal enum PacketPathWhy : byte { None = 0, Hook = 1, Gap = 2, Unpaired = 3, Guard = 4, PairedAmbiguous = 5 }
internal enum AmountKind : byte { Exact = 1, AtLeast = 2, Unknown = 3, Forge = 4, Full = 5 }
internal enum KettleWhy : byte { None = 0, NoBaseline = 1, ContinuityLost = 2, Forge = 3, FullKettle = 4, PathOff = 5, UnclassifiedA5 = 6 }
internal enum LinkVerdict : byte { None = 0, Linked = 1, GroupedSeveralDeaths = 2, GroupedDeathAndFate = 3, FateAssociated = 4, Open = 5 }

// Runtime entities never leave this process.
internal sealed record PacketLink(long PacketSeq, long PacketTickUs, LinkVerdict Verdict, long? OwnerDeathSeq,
    long[] CandidateDeathSeqs, long[] FateSeqs, bool PairingAmbiguous)
{
    [JsonIgnore] internal uint? OwnerDeathEntity { get; init; }
    [JsonIgnore] internal LedgerFate[] Fates { get; init; } = [];
    /// <summary>Kind 4 only: the death packet directly before the award in capture order, within the ownership span.</summary>
    internal long? OrderDeathSeq { get; init; }
    /// <summary>The evidence of the only death in the span, whether or not it could own the award.</summary>
    internal HitProof Proof { get; init; }
}

internal sealed record KettleAmount(AmountKind Kind, int? Amount, KettleWhy Why, int Yield, int Bar, uint A5,
    int? BaseYield, int? BaseBar, bool BaselineFromMemory, bool BaselineCarried = false);
internal sealed record LightPairing(long PacketSeq, long PacketTickUs, KettleAmount Amount, bool PairingAmbiguous,
    PacketLink? Link = null) : PacketLedger.NoticePairing(PacketSeq, PacketTickUs, Link, PairingAmbiguous);

/// <summary>Immutable raw ingredients. Trimming removes only the oldest entries; pairing never rewrites them.</summary>
internal sealed record LedgerEntry(long SessionId, long Seq, long TickUs, uint Category, uint A1, uint A2,
    uint A3, uint A4, uint A5, uint A6, uint? NoticeRow = null, KettleAmount? Kettle = null)
{
    [JsonIgnore] internal uint Entity { get; init; }
    internal IReadOnlyList<int> Parameters { get; init; } = Array.AsReadOnly(Array.Empty<int>());
    internal int? Item { get; init; }
    internal int Delta { get; init; }
    internal bool Inventory { get; init; }
    internal bool InventoryPacket { get; init; }
    internal ushort? Container { get; init; }
    internal ushort? Slot { get; init; }
    internal uint? PreviousItem { get; init; }
    internal uint? PreviousQuantity { get; init; }
    internal bool MetadataOnly { get; init; }
    internal bool Gap { get; init; }
    /// <summary>An Occult Crescent payout packet (517), which gives the amount before the item.</summary>
    internal bool OccultPay { get; init; }
    /// <summary>A Eureka or Delubrum Reginae item award (517, rows 1232 and 1233). It goes to the death straight before it.</summary>
    internal bool ByOrder { get; init; }
    /// <summary>A death packet: whether this enemy can have paid the player.</summary>
    internal HitProof Proof { get; init; }
    /// <summary>The item of an award packet 517.</summary>
    internal uint AwardItem => OccultPay ? A3 : A2;
}

/// <summary>A bounded, session-local packet and notice journal. One lock protects entries and derived amount state.</summary>
internal sealed partial class PacketLedger
{
    internal record NoticePairing(long PacketSeq, long PacketTickUs, PacketLink? Link, bool PairingAmbiguous);
    // Retain at most 2048 entries and 30 s of settled history to reconcile split bursts without a disk queue.
    internal const int Capacity = 2048;
    internal const long KeepUs = 30_000_000, PairUs = 500_000;
    private readonly object gate = new();
    private readonly List<LedgerEntry> entries = [];
    private readonly List<(long TickUs, uint Item)> itemUses = [];
    private readonly HashSet<long> pairedPackets = [];
    private readonly HashSet<long> pairedNotices = [];
    private readonly Dictionary<uint, (int Yield, int Bar)> baselines = [];
    private readonly Dictionary<(uint Territory, uint Director), (int Yield, int Bar)> carried = [];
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
    private readonly List<(Guid Visit, long TickUs, uint Id)> fateEnds = [];
    private readonly List<(long Seq, long TickUs, uint Entity)> openings = [];
    private readonly List<(long TickUs, uint Object, bool Own)> openers = [];
    private readonly List<JobExp> jobExp = [];
    private readonly List<(long Seq, long TickUs, uint Entry, uint Gil)> challenges = [];
    private readonly HashSet<long> gilTaken = [];

    /// <summary>Recent FATE end packets (2357) kept for loot rows, at most this many (job 1508P).</summary>
    public const int FateEndCapacity = 64;

    /// <summary>A FATE end packet is forgotten this long after the newest one (microseconds).</summary>
    public const long FateEndKeepUs = 30_000_000;

    public PacketLedger(Action? warning = null) => this.warning = warning;
    public bool Disabled { get { lock (gate) return disabled; } }
    public PacketPath PathState { get { lock (gate) return path; } }
    public PacketPathWhy Why { get { lock (gate) return why; } }

    public LedgerEntry[] Entries { get { lock (gate) return entries.ToArray(); } }

    /// <summary>Integration receives every settle, including automatic scope resets and overflow, before history is removed.</summary>
    public event Action<SettleReport>? Settled;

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

    public void Reset(string reason) => Guard(() => ResetCore(reason));

    /// <summary>Expire the raw window on the signal tick even when no packet or valid memory reading arrives.</summary>
    public void Advance(long tickUs) => Guard(() => Trim(tickUs));

    // Checked at hook entry as well as at notices/ticks, so the first packet cannot be erased by a later signal tick.
    public void EnsureScope(Guid currentVisit, uint currentTerritory, int recordingVersion) => Guard(() =>
    {
        if (visit != currentVisit || territory != currentTerritory || version != recordingVersion)
        {
            ResetCore(visit != currentVisit ? "visit" : territory != currentTerritory ? "territory" : "recording",
                keepKettle: version == recordingVersion);
            visit = currentVisit;
            territory = currentTerritory;
            version = recordingVersion;
        }
    });

    public void MarkGap(string reason) => Guard(() =>
    {
        Append(new LedgerEntry(CaptureKey.SessionId, CaptureKey.Next(), newestTick, 0, 0, 0, 0, 0, 0, 0) { Gap = true });
        ClearBaselines();
        path = PacketPath.Off;
        if (!disabled) why = PacketPathWhy.Gap;
    });

    private void ResetCore(string reason = "reset", bool keepKettle = false)
    {
        if (entries.Count > 0) SettleCore(newestTick, true, reason);
        entries.Clear();
        openings.Clear();
        openers.Clear();
        jobExp.Clear();
        levelExp.Clear();
        notReceived.Clear();
        challenges.Clear();
        gilTaken.Clear();
        pairedPackets.Clear();
        pairedNotices.Clear();
        ClearReconciliation();
        Dictionary<(uint Territory, uint Director), (int Yield, int Bar)>? kept = null;
        if (keepKettle)
        {
            kept = new(carried);
            foreach (var p in baselines) kept[(territory, p.Key)] = p.Value;
            if (kept.Count > 64) kept.Clear();
        }
        ClearBaselines();
        if (kept != null)
            foreach (var p in kept) carried[p.Key] = p.Value;
        newestTick = 0;
        visit = null;
        if (!disabled) { path = PacketPath.On; why = PacketPathWhy.None; }
    }

    private void ClearBaselines() { baselines.Clear(); carried.Clear(); memory = null; lastKettle = null; }

    public static bool AcceptsPacket(uint category, uint a1, uint a2) => category is 6 or 12 or 517 or 2353 or 2357 ||
        category == 109 && (a1 & 0xFFFF0000) == 0x80040000 && a2 is 1 or 6 or 0x80000010;
    /// <summary>
    /// Eureka and the Occult Crescent pair rows 1232 and 1233 in this ledger, the Occult Crescent also its payout rows.
    /// Other forays read the same receipts separately.
    /// </summary>
    public static bool AcceptsNotice(uint row, bool inEureka, bool inOccult = false) =>
        inOccult && LogNotices.IsOccultPayRow(row) || AcceptsNotice(row) && (inEureka || inOccult || row is not (1232 or 1233));

    /// <summary>The server's message that an object plays its opening, which names the object. Kept beside the journal.</summary>
    public static bool IsOpening(uint category, uint a1, uint a2) => category == 413 && a1 == 16 && a2 == 32;

    public void NoteOpening(long seq, long tickUs, uint entity) => Guard(() =>
    {
        if (path != PacketPath.On) return;
        openings.RemoveAll(o => OlderThan(tickUs, o.TickUs, KeepUs));
        if (openings.Count == 64) openings.RemoveAt(0);
        openings.Add((seq, tickUs, entity));
    });

    /// <summary>
    /// The server's message that a player has used an object: the entity is the player, the target the object. Recorded beside
    /// 168 of 168 own coffer openings with loot, and with another player for every stranger's opening that had one.
    /// </summary>
    public static bool IsUse(uint category, uint a1, uint a2) => category == 3 && a1 == 0 && a2 == 21;

    public void NoteUse(long tickUs, uint used, bool own) => Guard(() =>
    {
        if (path != PacketPath.On || used is 0 or 0xE0000000) return;
        openers.RemoveAll(o => OlderThan(tickUs, o.TickUs, KeepUs));
        if (openers.Count == 64) openers.RemoveAt(0);
        openers.Add((tickUs, used, own));
    });

    /// <summary>The server's phantom job EXP message: job, amount, bonus percent. Row 10953 repeats the three numbers.</summary>
    public static bool IsJobExp(uint category, uint a1, uint a2) => category == 109 && (a1 & 0xFFFF0000) == 0x80040000 && a2 == 3;

    public void NoteJobExp(long seq, long tickUs, uint job, uint amount, uint bonus) => Guard(() =>
    {
        if (path != PacketPath.On) return;
        jobExp.RemoveAll(e => OlderThan(tickUs, e.TickUs, KeepUs));
        if (jobExp.Count == 64) jobExp.RemoveAt(0);
        jobExp.Add(new JobExp(seq, tickUs, job, amount, bonus));
    });

    /// <summary>
    /// The server's Challenge Log reward: entry number, 0, gil. The gil's own award (517, row 1258) follows straight behind it.
    /// Both can stand between a death and that kill's item (recorded: 4 of 4), so they never end or join a kill's items.
    /// </summary>
    public static bool IsChallenge(uint category, uint territory) =>
        category == 523 && (ForayZones.IsEureka(territory) || ForayZones.IsBozjaField(territory));

    public void NoteChallenge(long seq, long tickUs, uint entry, uint gil) => Guard(() =>
    {
        if (path != PacketPath.On || entry == 0 || gil == 0) return;
        challenges.RemoveAll(c => OlderThan(tickUs, c.TickUs, KeepUs));
        if (challenges.Count == 64) challenges.RemoveAt(0);
        challenges.Add((seq, tickUs, entry, gil));
    });

    public static bool AcceptsNotice(uint row) => row is >= 9020 and <= 9027 or 3743 or 549 or 9051 or 9053 or 9054 or 557 or 1232 or 1233;

    private bool AcceptsRow(uint row) =>
        AcceptsNotice(row) || LogNotices.IsOccultPayRow(row) && ForayZones.IsOccultCrescent(territory);

    public void Add(long seq, long tickUs, uint entity, uint category, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6,
        HitProof proof = HitProof.NotAsked) => Guard(() =>
    {
        if (path != PacketPath.On || !AcceptsPacket(category, a1, a2)) return;
        var entry = new LedgerEntry(CaptureKey.SessionId, seq, tickUs, category, a1, a2, a3, a4, a5, a6)
        {
            Entity = entity, Proof = proof,
            OccultPay = category == 517 && LogNotices.IsOccultPayRow(a1) && ForayZones.IsOccultCrescent(territory),
            ByOrder = category == 517 && LogNotices.IsKillDropRow(a1) && (ForayZones.IsEureka(territory) || ForayZones.IsDelubrum(territory))
        };
        if (category == 2357) NoteFateEnd(tickUs, a1);
        Append(entry);
    });

    public void AddNotice(uint row, long tickUs, int[] parameters) => Guard(() =>
    {
        if (AcceptsRow(row) && path == PacketPath.On) AddNotice(CaptureKey.Next(), row, tickUs, parameters);
    });

    /// <summary>Replay supplies the original line's sequence, without allocating another capture key.</summary>
    public void AddNotice(long seq, uint row, long tickUs, int[] parameters) => Guard(() =>
    {
        if (path != PacketPath.On || !AcceptsRow(row)) return;
        var entry = new LedgerEntry(CaptureKey.SessionId, seq, tickUs, 0, 0, 0, 0, 0, 0, 0, row)
        { Parameters = Array.AsReadOnly(parameters == null ? [] : (int[])parameters.Clone()) };
        Append(entry);
    });

    /// <summary>
    /// The small list of recent FATE end packets (visit, tick, FATE id). A scope reset does not clear it, so a loot row still
    /// finds its FATE id after the ledger has moved to another visit.
    /// </summary>
    private void NoteFateEnd(long tickUs, uint id)
    {
        fateEnds.RemoveAll(f => tickUs - f.TickUs > FateEndKeepUs);
        fateEnds.Add((visit ?? Guid.Empty, tickUs, id));
        // At the cap, drop the oldest re-delivery of a FATE id that has another entry first, so a burst of resends of one FATE
        // cannot push a different FATE id out; only then drop the oldest entry.
        while (fateEnds.Count > FateEndCapacity)
        {
            var dup = fateEnds.FindIndex(f => fateEnds.Count(g => g.Id == f.Id && g.Visit == f.Visit) > 1);
            fateEnds.RemoveAt(dup >= 0 ? dup : 0);
        }
    }

    private void Append(LedgerEntry entry)
    {
        var reordered = entries.Any(e => e.TickUs > entry.TickUs || e.TickUs == entry.TickUs && e.Seq > entry.Seq);
        Trim(entry.TickUs);
        if (entries.Count >= Capacity)
        {
            overflow++;
            SettleCore(Math.Max(newestTick, entry.TickUs), true, "overflow");
            Drop(entries.Take(entries.Count - Capacity + 1).ToArray());
        }
        if (reordered || settledBoundary is { } boundary && entry.TickUs < boundary)
        {
            lateEntries++;
            late.Add(entry);
        }
        entries.Add(entry);
        if (reordered) Rederive();
        else
        {
            if (entry.Category == 109 && entry.A2 == 6)
            {
                var updated = entry with { Kettle = ComputeAmount(entry.A1, entry.A3, entry.A4, entry.A5, entry.TickUs) };
                if (late.Remove(entry)) late.Add(updated);
                entries[^1] = entry = updated;
            }
            if (RewardKind(entry) != 0) ComputeLink(entry);
            if (entry.NoticeRow != null) PairNotice(entry);
            if (entry.Category == 517 || entry.InventoryPacket || entry.NoticeRow != null || entry.Item != null && !entry.Inventory)
                RefreshCountedPackets();
        }
    }

    private void Trim(long tickUs)
    {
        newestTick = Math.Max(newestTick, tickUs);
        itemUses.RemoveAll(use => OlderThan(newestTick, use.TickUs, KeepUs));
        Drop(entries.Where(e => settled.Contains(e) && OlderThan(newestTick, e.TickUs, KeepUs)).ToArray());
    }

    /// <summary>Own item-use evidence stays outside the packet journal and never establishes a loot gain.</summary>
    public void NoteItemUse(long seq, long tickUs, uint item) => Guard(() =>
    {
        if (path != PacketPath.On) return;
        item = item >= 1_000_000 ? item - 1_000_000 : item;
        if (item == 0) return;
        Trim(tickUs);
        if (OlderThan(newestTick, tickUs, KeepUs)) return;
        var index = itemUses.FindIndex(use => use.TickUs > tickUs);
        if (index < 0) itemUses.Add((tickUs, item));
        else itemUses.Insert(index, (tickUs, item));
        if (itemUses.Count > 256) itemUses.RemoveAt(0);
        RefreshCountedPackets();
    });

    public void NoteMemoryBaseline(Guid currentVisit, int yield, int bar, long tickUs) => Guard(() =>
    {
        if (path != PacketPath.On || yield is < 0 or > 9 || bar is < 0 or > 100) return;
        if (visit != null && visit != currentVisit) ResetCore(keepKettle: true);
        visit = currentVisit;
        memoryHistory.Add((yield, bar, tickUs));
        if (memoryHistory.Count > Capacity) memoryHistory.RemoveAt(0);
        if (memory == null || tickUs >= memory.Value.Tick) memory = (yield, bar, tickUs);
        Trim(tickUs);
    });

    private KettleAmount ComputeAmount(uint director, uint yield, uint bar, uint a5, long tickUs)
    {
        var fromMemory = false;
        var fromCarried = false;
        (int Yield, int Bar)? baseline = baselines.TryGetValue(director, out var prior) ? prior : null;
        var earlierMemory = memory;
        if (baseline == null && earlierMemory is { } latest && latest.Tick >= tickUs)
        {
            // A same-tick or later reading must not hide an eligible earlier baseline.
            earlierMemory = null;
            foreach (var reading in memoryHistory)
                if (reading.Tick < tickUs && (earlierMemory == null || reading.Tick >= earlierMemory.Value.Tick))
                    earlierMemory = reading;
        }
        if (baseline == null && earlierMemory is { } m && m.Tick < tickUs &&
            (lastKettle == null || lastKettle.Value.Director == director || m.Tick > lastKettle.Value.Tick))
        { baseline = (m.Yield, m.Bar); fromMemory = true; }
        if (baseline == null && carried.TryGetValue((territory, director), out var saved))
        { baseline = saved; fromCarried = true; }
        var y = checked((int)yield);
        var b = checked((int)bar);
        var kind = AmountKind.Unknown;
        var reason = KettleWhy.NoBaseline;
        int? amount = null;
        // A full-kettle notification carries no value update, even when its full baseline is unavailable.
        if (a5 == 0 && y == 0 && b == 0)
        {
            var full = baseline is { Yield: 9, Bar: 100 };
            return new KettleAmount(full ? AmountKind.Full : AmountKind.Unknown, null,
                full ? KettleWhy.FullKettle : KettleWhy.UnclassifiedA5,
                y, b, a5, baseline?.Yield, baseline?.Bar, fromMemory, fromCarried);
        }
        if (a5 == 255) { kind = AmountKind.Forge; reason = KettleWhy.Forge; }
        else if (a5 is not (1 or 2 or 3)) reason = KettleWhy.UnclassifiedA5;
        else if (baseline is { } first)
        {
            var delta = checked((y - first.Yield) * 100 + b - first.Bar);
            if (delta < 0) reason = KettleWhy.ContinuityLost;
            else
            {
                amount = delta;
                kind = y == 9 && b == 100 ? AmountKind.AtLeast : AmountKind.Exact;
                // Reaching yield 9 sets the bar to 100 whatever was left over, so a newly filled kettle only proves the
                // gain was at least what it took to roll into the last yield. An already full kettle stays at 0.
                if (kind == AmountKind.AtLeast && !(first.Yield == 9 && first.Bar == 100))
                    amount = (y - first.Yield) * 100 - first.Bar;
                reason = kind == AmountKind.AtLeast ? KettleWhy.FullKettle : KettleWhy.None;
            }
        }
        if (baselines.Count >= Capacity && !baselines.ContainsKey(director)) baselines.Clear();
        baselines[director] = (y, b);
        lastKettle = (director, tickUs);
        return new KettleAmount(kind, amount, reason, y, b, a5, baseline?.Yield, baseline?.Bar, fromMemory, fromCarried);
    }

}
