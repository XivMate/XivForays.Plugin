using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The player's own pickups (kind 9) in the Bozjan Southern Front and Zadnor, from the message row or the chat line to the
/// finished record. A pickup is held with no source at all; its source is decided once, in <see cref="Decide"/>, when it leaves
/// the hold, from this class's own numeric packet evidence. Anything missing, interrupted or fitting two sources gives "not
/// known". Nothing here is shared with the capture of other zones. Framework thread only, except <see cref="Gap"/>.
/// </summary>
/// <param name="emit">Takes a decided record.</param>
/// <param name="enemyTrack">The enemy track of a dying entity; null or an exception when it cannot be looked up.</param>
/// <param name="mayLeave">False once the player stopped sharing or unticked the area: what is held is then dropped, never sent.</param>
/// <param name="count">Item, quantity and tick for the local inventory check, excluding key items.</param>
/// <param name="optOuts">Rises each time the player unticks the area, also when it is ticked again at once.</param>
internal sealed class BozjaPickups(Action<Observation> emit, Func<uint, Guid?> enemyTrack, Func<uint, bool>? mayLeave = null,
    Action<uint, uint, long>? count = null, Func<int>? optOuts = null)
{
    /// <summary>
    /// "You obtain ..." for Bozjan Clusters: quantity first, item second, in the row and in its award packet. The chat line has no
    /// item link.
    /// </summary>
    public const uint ClusterRow = 4576;

    /// <summary>A row-made pickup waits this long after its row.</summary>
    public const long RowHoldUs = 1_000_000;

    /// <summary>
    /// A row and its chat line pair this far apart, whichever comes first. Measured in running time (<see cref="Observe"/>), so a game
    /// that stood still between the two does not part them. A chat-made pickup waits as long for its row.
    /// </summary>
    public const long PairUs = 3_000_000;

    // The longest step of running time between two looks at the clock; the module looks at least every second.
    private const long StepUs = 1_000_000;

    /// <summary>The award packet comes at most this long before its row.</summary>
    public const long AwardUs = 500_000;

    /// <summary>An enemy death comes at most this long before the award packet (the span Eureka uses).</summary>
    public const long DeathUs = PacketLedger.OwnershipUs;

    /// <summary>The end of the own engagement at most this long before the award; a skirmish end this close to its row, either side.</summary>
    public const long EndUs = PacketLootRecords.FateSpanUs;

    public const int HoldCapacity = 256, EvidenceCapacity = 512;
    private const long KeepUs = 10_000_000;

    // The content director packet (ActorControl 109) of the player's own engagement: a3 is a number at its start, 0 at its end.
    private const uint DirectorCategory = 109, OwnEngagement = 0x80000014;
    private const uint SouthernFrontDirector = 0x8004001B, ZadnorDirector = 0x80040021;

    /// <summary>Unbroken packet evidence: one visit, one recording version, no gap.</summary>
    private readonly record struct Stretch(Guid Visit, int Version, int Gaps);

    private sealed record Death(Stretch In, long Seq, long TickUs, uint Entity) { public Guid? Track; }
    private sealed record Award(Stretch In, long Seq, long TickUs, uint Row, uint Item, uint Quantity);
    private sealed record SkirmishEnd(Stretch In, long TickUs, uint Id);
    private sealed record EngagementEnd(Stretch In, long TickUs, uint? Number, uint? Id);
    private sealed record Row(Stretch In, long SinceUs, uint Id, uint Item, uint Quantity, long TickUs) { public bool Broken; }
    private sealed record Pickup(Observation Record, long HeldUs, long RunUs, Row? Row);

    /// <summary>A row whose chat line has not come yet. It outlives the pickup and a recording change, never the visit.</summary>
    private sealed record ChatDue(Guid Visit, uint Item, uint Quantity, long RunUs);

    private int seenOptOuts = optOuts?.Invoke() ?? 0;
    private readonly List<ChatDue> chatDue = [];
    private readonly List<Pickup> held = [];
    private readonly List<Row> rows = [];
    private readonly List<Death> deaths = [];
    private readonly List<Award> awards = [];
    private readonly List<SkirmishEnd> skirmishes = [];
    private readonly List<EngagementEnd> engagements = [];
    private (Guid Visit, int Version)? scope;
    private Stretch? stretch;
    private long sinceUs;
    private int gaps;
    private long? lastUs;
    private long runUs;

    // Evidence up to this tick had to be dropped for space.
    private long lostUs = long.MinValue;

    private uint? runNumber, runId;
    private bool runIdConflict;

    public int PendingCount => held.Count;

    /// <summary>The packets this class reads: deaths, awards, skirmish ends and the zone's own engagement marker.</summary>
    public static bool Reads(uint territory, uint category, uint a1, uint a2) =>
        ForayZones.IsBozjaField(territory) && (category is 6 or 517 or 2357 || IsOwnEngagement(territory, category, a1, a2));

    private static bool IsOwnEngagement(uint territory, uint category, uint a1, uint a2) =>
        category == DirectorCategory && a2 == OwnEngagement &&
        a1 == (territory == ForayZones.Zadnor ? ZadnorDirector : SouthernFrontDirector);

    /// <summary>A loot message row of the two zones: item and quantity; null for every other row.</summary>
    public static (uint ItemId, uint Quantity)? Loot(uint row, Func<int, int?> parameter) => row != ClusterRow
        ? LogNotices.Loot(row, parameter)
        : parameter(1) is { } item && item > 0 ? ((uint)item, parameter(0) is { } q && q > 0 ? (uint)q : 1) : null;

    /// <summary>A packet was missed. Evidence from before is never joined with a row after it, or the other way round.</summary>
    public void Gap() => System.Threading.Interlocked.Increment(ref gaps);

    public void Packet(Guid visit, uint territory, int version, long seq, long tickUs, uint entity, uint category, uint a1,
        uint a2, uint a3)
    {
        if (!Reads(territory, category, a1, a2))
            return;
        Observe(tickUs);
        var now = Touch(visit, version, tickUs);
        switch (category)
        {
            // Battle NPC entity ids only (0x40000000 range): the death of a player is never evidence and is not kept.
            case 6 when entity >> 28 == 4:
                Add(deaths, new Death(now, seq, tickUs, entity));
                break;
            case 517 when a1 is 1232 or 1233:
                Add(awards, new Award(now, seq, tickUs, a1, BaseItem(a2), a1 == 1232 ? 1 : Math.Max(1, a3)));
                break;
            case 517 when a1 == ClusterRow:
                Add(awards, new Award(now, seq, tickUs, a1, BaseItem(a3), Math.Max(1, a2)));
                break;
            case 2357:
                Add(skirmishes, new SkirmishEnd(now, tickUs, a1));
                break;
            case DirectorCategory when a3 != 0:
                NewRun(a3);
                break;
            case DirectorCategory:
                Add(engagements, new EngagementEnd(now, tickUs, runNumber, runIdConflict ? null : runId));
                NewRun(null);
                break;
        }
    }

    /// <summary>Only the current uninterrupted run can supply the player's engagement at a kill.</summary>
    public uint? CurrentEngagementId(Guid visit, int version) =>
        runNumber != null && !runIdConflict && stretch == new Stretch(visit, version, gaps) ? runId : null;

    /// <summary>The engagement the game names as the player's own, sampled while one runs. Two different ids name none.</summary>
    public void EngagementId(Guid visit, int version, uint id)
    {
        if (runNumber == null || stretch is not { } s || s.Visit != visit || s.Version != version || s.Gaps != gaps)
            return;
        runIdConflict |= runId is { } other && other != id;
        runId = id;
    }

    /// <summary>
    /// Follows the visit and the recording version. On a change what is held is decided with what is known and sent, and the
    /// evidence from before is cleared. In the same visit a chat-made pickup keeps waiting for its row and a row for its chat line:
    /// neither holds evidence, and parting them would save the pickup twice. Once nothing may leave, all of it is dropped.
    /// </summary>
    public void Follow(Guid visit, int version, long nowUs)
    {
        Observe(nowUs);
        if (scope == (visit, version))
            return;
        if (scope is { } before && before.Visit == visit)
        {
            Drop();
            Send(p => p.Row != null, nowUs);
            Forget();
        }
        else
            Flush(nowUs);
        scope = (visit, version);
    }

    /// <summary>Decides and sends everything held (drops it when nothing may leave), then clears the rest of the old scope.</summary>
    public void Flush(long nowUs)
    {
        Observe(nowUs);
        Drop();
        Send(_ => true, nowUs);
        chatDue.Clear();
        Forget();
        scope = null;
    }

    /// <summary>What is held for an area that may send nothing any more is dropped.</summary>
    private void Drop()
    {
        // Unticked and ticked again before this look: what was held at that moment stays dropped.
        var now = optOuts?.Invoke() ?? 0;
        if (now != seenOptOuts)
            held.Clear();
        seenOptOuts = now;
        held.RemoveAll(p => mayLeave?.Invoke(p.Record.TerritoryId) == false);
    }

    private void Forget()
    {
        rows.Clear();
        // Packets of the new scope can be here already: the packet hook runs before the first row or tick of a visit.
        bool Old(Stretch s) => scope is not { } o || (s.Visit, s.Version) == o;
        deaths.RemoveAll(e => Old(e.In));
        awards.RemoveAll(e => Old(e.In));
        skirmishes.RemoveAll(e => Old(e.In));
        engagements.RemoveAll(e => Old(e.In));
        if (stretch is { } now && Old(now))
        {
            stretch = null;
            NewRun(null);
        }
    }

    /// <summary>
    /// A loot message row, after <see cref="Follow"/>. <paramref name="record"/> is the bare record (no link of any kind). When the
    /// chat line came first, its held record takes the row, the item and the quantity of the row; then false: no new record.
    /// </summary>
    public bool TakeRow(Observation record, uint row, uint itemId, uint quantity, long tickUs)
    {
        var now = Touch(record.VisitId, record.VisitId == scope?.Visit ? scope.Value.Version : 0, tickUs);
        var entry = new Row(now, sinceUs, row, BaseItem(itemId), quantity, tickUs);
        Add(rows, entry);
        // The enemy is looked up now, while its body is there and the visit is current; whether it is the source is decided later.
        foreach (var death in deaths)
            if (death.Track == null && tickUs - death.TickUs is >= 0 and <= AwardUs + DeathUs)
                death.Track = TrackOf(death.Entity);
        // The chat line came first: its held pickup takes the row, the item and the quantity.
        var at = held.FindIndex(p => p.Row == null && runUs - p.RunUs <= PairUs && p.Record.VisitId == record.VisitId &&
                                     BaseItem(p.Record.GameId!.Value) == entry.Item && (p.Record.Quantity is not { } q || q == quantity));
        if (at >= 0)
        {
            var counted = held[at].Record.Quantity ?? 1;
            if (quantity > counted)
                CountInventory(itemId, quantity - counted, tickUs);
            held[at] = new Pickup(held[at].Record with { GameId = itemId, Quantity = quantity, NoticeRow = row }, tickUs, runUs, entry);
            return false;
        }
        if (chatDue.Count == EvidenceCapacity)
            chatDue.RemoveAt(0);
        chatDue.Add(new ChatDue(record.VisitId, entry.Item, quantity, runUs));
        CountInventory(itemId, quantity, tickUs);
        Hold(new Pickup(record with { GameId = itemId, Quantity = quantity, NoticeRow = row }, tickUs, runUs, entry), tickUs);
        return true;
    }

    private Guid? TrackOf(uint entity)
    {
        try
        {
            return enemyTrack(entity);
        }
        catch (Exception)
        {
            // The pickup is saved all the same, with no known source.
            return null;
        }
    }

    /// <summary>A loot chat line, after <see cref="Follow"/>: what it comes to. The caller gives a taken one to <see cref="TakeChat"/>.</summary>
    public LootIntake.ChatResult Chat(Guid visit, bool sourceIsLocal, IReadOnlyList<uint> itemLinks, string text, string? itemName,
        bool englishClient, string? ownName, long nowUs)
    {
        var read = LootIntake.ReadChat(sourceIsLocal, itemLinks, text, itemName, englishClient, ownName);
        if (read.Outcome != LootIntake.ChatOutcome.Taken)
            return read;
        Observe(nowUs);
        chatDue.RemoveAll(d => runUs - d.RunUs > PairUs);
        var at = chatDue.FindIndex(d => d.Visit == visit && d.Item == BaseItem(read.ItemId) &&
                                        (read.Quantity is not { } q || q == d.Quantity));
        if (at < 0)
            return read;
        chatDue.RemoveAt(at);
        return read with { Outcome = LootIntake.ChatOutcome.Paired };
    }

    public void TakeChat(Observation record, uint itemId, uint? quantity, long nowUs)
    {
        CountInventory(itemId, quantity ?? 1, nowUs);
        Hold(new Pickup(record with { GameId = itemId, Quantity = quantity }, nowUs, runUs, null), nowUs);
    }

    /// <summary>Sends every pickup whose wait is over. Call <see cref="Follow"/> first.</summary>
    public void Drain(long nowUs)
    {
        Observe(nowUs);
        Send(p => p.Row == null ? runUs - p.RunUs > PairUs : nowUs - p.HeldUs > RowHoldUs, nowUs);
    }

    private void Hold(Pickup pickup, long nowUs)
    {
        if (held.Count == HoldCapacity)
        {
            var oldest = held[0];
            held.RemoveAt(0);
            if (mayLeave?.Invoke(oldest.Record.TerritoryId) != false)
                emit(Decide(oldest, nowUs));
        }
        held.Add(pickup);
    }

    private void Send(Func<Pickup, bool> due, long nowUs)
    {
        for (var i = 0; i < held.Count; i++)
        {
            var pickup = held[i];
            if (!due(pickup))
                continue;
            held.RemoveAt(i--);
            if (mayLeave?.Invoke(pickup.Record.TerritoryId) != false)
                emit(Decide(pickup, nowUs));
        }
    }

    // ---- the one decision ----

    private Observation Decide(Pickup pickup, long nowUs)
    {
        // Open: nothing is ever linked by time here.
        var record = pickup.Record with { LootSource = (byte)LootSource.NotKnown, ExpLinkMethod = (byte)ExpLinkMethod.Open };
        return pickup.Row switch
        {
            { Id: 2071 or 2072 } row => FromSkirmish(record, row, nowUs),
            { Id: 1232 or 1233 or ClusterRow } row => FromAward(record, row),
            _ => record
        };
    }

    private Observation FromSkirmish(Observation record, Row row, long nowUs)
    {
        // The span must be over and unbroken: a second end in it would leave the skirmish open.
        if (row.Broken || row.TickUs - EndUs < row.SinceUs || row.TickUs - EndUs <= lostUs || nowUs < row.TickUs + EndUs ||
            gaps != row.In.Gaps)
            return record;
        var ends = skirmishes.Where(e => Math.Abs(e.TickUs - row.TickUs) <= EndUs).ToArray();
        return ends.Length > 0 && ends.All(e => e.In == row.In && e.Id == ends[0].Id)
            ? record with { LootSource = (byte)LootSource.Skirmish, FateRewardId = ends[0].Id }
            : record;
    }

    private Observation FromAward(Observation record, Row row)
    {
        if (AwardOf(row) is not { } award || award.TickUs - EndUs < row.SinceUs || award.TickUs - EndUs <= lostUs)
            return record;
        var died = deaths.Where(d => Before(d.TickUs, award.TickUs, DeathUs)).OrderBy(d => d.Seq).ToArray();
        var ended = engagements.Where(e => Before(e.TickUs, award.TickUs, EndUs)).ToArray();
        if (died.Any(d => d.In != row.In) || ended.Any(e => e.In != row.In) || died.Length > 0 == ended.Length > 0 ||
            died.Length == 1 && died[0].Track == null)
            return record;
        record = record with { PacketPath = 1, PacketPathWhy = 0, PktSeq = award.Seq, PktTickUs = award.TickUs };
        if (ended.Length > 0)
            return ended.Length > 1 ? record : record with
            {
                LootSource = (byte)LootSource.CriticalEngagement, PktVerdict = (byte)LinkVerdict.Open,
                EncounterId = ended[0].Id, EncounterNumber = ended[0].Number, EncounterGapUs = award.TickUs - ended[0].TickUs
            };
        record = record with
        {
            LootSource = (byte)LootSource.Enemy,
            PktCandidates = died.Take(8).Select(d => d.Seq).ToArray(),
            PktCandidateTicksUs = died.Take(8).Select(d => d.TickUs).ToArray(),
            PktOrderDeathSeq = died.LastOrDefault(d => d.Seq < award.Seq)?.Seq
        };
        return died.Length > 1
            ? record with { PktVerdict = (byte)LinkVerdict.GroupedSeveralDeaths }
            : record with { PktVerdict = (byte)LinkVerdict.Linked, PktOwnerSeq = died[0].Seq, DefeatTrackId = died[0].Track };
    }

    /// <summary>
    /// The award packet of a row: same row, item and quantity, within <see cref="AwardUs"/> before it. Equal pickups close together
    /// are taken as one group and matched in order, only when every row of the group has its award; else none.
    /// </summary>
    private Award? AwardOf(Row row)
    {
        bool Same(uint id, uint item, uint quantity) => (id, item, quantity) == (row.Id, row.Item, row.Quantity);
        var allRows = rows.Where(r => Same(r.Id, r.Item, r.Quantity)).ToArray();
        var allAwards = awards.Where(a => Same(a.Row, a.Item, a.Quantity)).ToArray();
        var rowGroup = new HashSet<Row>(ReferenceEqualityComparer.Instance) { row };
        var awardGroup = new HashSet<Award>(ReferenceEqualityComparer.Instance);
        for (var size = 0; size != rowGroup.Count + awardGroup.Count;)
        {
            size = rowGroup.Count + awardGroup.Count;
            awardGroup.UnionWith(allAwards.Where(a => rowGroup.Any(r => Before(a.TickUs, r.TickUs, AwardUs))));
            rowGroup.UnionWith(allRows.Where(r => awardGroup.Any(a => Before(a.TickUs, r.TickUs, AwardUs))));
        }
        if (awardGroup.Count != rowGroup.Count || awardGroup.Any(a => a.In != row.In) || rowGroup.Any(r => r.In != row.In))
            return null;
        // The lists are in arrival order.
        var inRows = allRows.Where(rowGroup.Contains).ToArray();
        var inAwards = allAwards.Where(awardGroup.Contains).ToArray();
        if (inRows[0].TickUs - AwardUs <= lostUs || inRows.Where((r, i) => !Before(inAwards[i].TickUs, r.TickUs, AwardUs)).Any())
            return null;
        return inAwards[Array.FindIndex(inRows, r => ReferenceEquals(r, row))];
    }

    // ---- evidence ----

    /// <summary>
    /// Every look at the clock. Running time grows by at most <see cref="StepUs"/> a look. When nothing was looked at for longer than the
    /// span of a held skirmish row, the real end may have come outside it: that row is broken.
    /// </summary>
    private void Observe(long nowUs)
    {
        if (lastUs is { } last)
        {
            if (nowUs <= last)
                return;
            runUs += Math.Min(nowUs - last, StepUs);
            if (nowUs - last > EndUs)
                foreach (var pickup in held)
                    if (pickup.Row is { } row && last < row.TickUs + EndUs)
                        row.Broken = true;
        }
        lastUs = nowUs;
    }

    private Stretch Touch(Guid visit, int version, long tickUs)
    {
        var now = new Stretch(visit, version, gaps);
        if (stretch == now)
            return now;
        stretch = now;
        sinceUs = tickUs;
        NewRun(null);
        return now;
    }

    private void NewRun(uint? number)
    {
        runNumber = number;
        runId = null;
        runIdConflict = false;
    }

    private void Add<T>(List<T> list, T entry) where T : class
    {
        // Evidence stays as long as a pickup that may need it is held, also when the game stood still between two ticks.
        var from = held.Count == 0 ? Tick(entry) : Math.Min(Tick(entry), held.Min(p => p.HeldUs));
        list.RemoveAll(e => from - Tick(e) > KeepUs);
        if (list.Count == EvidenceCapacity)
        {
            // Evidence is lost: nothing whose span reaches back to it gets a source.
            lostUs = Math.Max(lostUs, Tick(list[0]));
            list.RemoveAt(0);
        }
        list.Add(entry);
    }

    private static long Tick(object entry) => entry switch
    {
        Death e => e.TickUs, Award e => e.TickUs, SkirmishEnd e => e.TickUs, EngagementEnd e => e.TickUs, Row e => e.TickUs,
        _ => 0
    };

    private static bool Before(long earlier, long later, long span) => later - earlier >= 0 && later - earlier <= span;
    public static bool IsKeyItem(uint item) => item >= 2_000_000;
    private static uint BaseItem(uint item) => IsKeyItem(item) ? item : item % 500_000;

    private void CountInventory(uint item, uint quantity, long tickUs)
    {
        if (!IsKeyItem(item))
            count?.Invoke(item, quantity, tickUs);
    }

    // ---- the finished record ----

    /// <summary>
    /// The last step before a decided pickup is queued: damage and kill chain only when exactly one enemy gave it, and the FATE
    /// reward record is told of skirmish reward rows and chat-only pickups, never of an enemy or engagement award.
    /// </summary>
    public static Observation Finish(Observation record, PacketLedger ledger, FateRewardTracker tracker,
        Func<long, DamageTotals?> damageAtDeath, byte damageWhy, bool visitIsCurrent)
    {
        if (record is { LootSource: (byte)LootSource.Enemy, PktVerdict: (byte)LinkVerdict.Linked, PktOwnerSeq: { } owner })
        {
            var plain = record;
            if (!ledger.Guard(() => record = DamageRecords.Apply(PacketChainRecords.Apply(plain, ledger, NoDefeats),
                    visitIsCurrent ? damageAtDeath(owner) : null, visitIsCurrent ? damageWhy : (byte)3)))
                record = plain;
        }
        if (record.NoticeRow is null or 2071 or 2072 && FateRewardTracker.IsRewardLoot(record))
            tracker.NoteLoot(record);
        return record;
    }

    private static readonly Dictionary<long, long> NoDefeats = [];
}
