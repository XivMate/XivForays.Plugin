using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Field receipts and bounded death, award and engagement evidence.
/// Framework thread only, except for <see cref="Gap"/>.
/// </summary>
internal sealed class BozjaPickups(Action<Observation> emit, Func<uint, bool>? mayLeave = null,
    Action<uint, uint, long>? count = null, Func<int>? optOuts = null, Func<long, bool>? reserveDeath = null,
    Func<BozjaParty?>? fieldParty = null, Func<Guid, uint, (uint GameId, uint TypeId, Guid Track)?>? seenActor = null,
    Func<uint, uint?>? ownerOf = null, uint olderRuleZone = 0)
{
    /// <summary>
    /// "You obtain ..." for Bozjan Clusters: quantity first, item second, in the row and in its award packet. The chat line has no
    /// item link.
    /// </summary>
    public const uint ClusterRow = 4576;
    public const uint ClusterItem = 31135;

    /// <summary>A row-made pickup waits this long after its row.</summary>
    public const long RowHoldUs = 1_000_000;

    /// <summary>
    /// Local lines wait this long in running time for a matching row in either order.
    /// </summary>
    public const long PairUs = 3_000_000;

    // Row and chat callbacks for a gain can arrive together even in a burst of equal stacks.
    private const long CallbackPairUs = 10_000;
    // A delayed chat callback can miss the immediate pair but still be isolated within the burst.
    private const long DelayedCallbackUs = 50_000;

    // The longest step of running time between two looks at the clock; the module looks at least every second.
    private const long StepUs = 1_000_000;

    /// <summary>The award packet comes at most this long before its row.</summary>
    public const long AwardUs = 500_000;

    /// <summary>Diagnostic candidates and competing sources keep the ledger's original span.</summary>
    public const long DeathUs = PacketLedger.OwnershipUs;

    /// <summary>A skirmish end this close to its row, either side.</summary>
    public const long EndUs = PacketLootRecords.FateSpanUs;

    /// <summary>A defeat notice follows its death packet within this span.</summary>
    private const long NoticeUs = PacketLedger.DefeatPairUs;

    // Tortured, Sorrowful, Harrowing and Bitter Memory of the Dying.
    private static readonly HashSet<uint> Memories = [31573, 31574, 31575, 31576];

    /// <summary>The longest step between two awards of one engagement reward.</summary>
    private const long BlockUs = 20_000;

    // Southern Front and Zadnor Lockbox, Bozjan, Mythril and Platinum Coin.
    internal static readonly HashSet<uint> EngagementItems = [31357, 33797, 31351, 33886, 33796];

    /// <summary>A death that already paid can own another award only this soon after it. The second rewards in the
    /// 21 and 22 Dec 2026 logs came 655 ms or more after the death, so those stay open.</summary>
    public const long BurstUs = 100_000;

    public const int HoldCapacity = 256, EvidenceCapacity = 512;
    private const long KeepUs = 10_000_000;

    /// <summary>Unbroken packet evidence: one visit, one recording version, no gap.</summary>
    private readonly record struct Stretch(Guid Visit, int Version, int Gaps);

    // Killer and recipient are compared in memory only. Neither enters a pickup record.
    private sealed record Death(Stretch In, long Seq, long TickUs, uint Killer, uint? Local, byte? Membership)
    {
        public bool Party { get; } = Membership == 1 && Killer != Local;
        public BozjaDefeats.PacketActor? Actor;
        public bool Awarded;
        public Guid? LinkedTrack;
        public uint? Base;
        // The packet named no killer. The enemy and the second killer field wait for the defeat notice.
        public bool Quiet => Killer is 0 or 0xE0000000;
        public BozjaDefeats.PacketActor? QuietActor;
        // Whoever killed it: the enemy as last seen before the packet.
        public (uint GameId, Guid Track)? Enemy;
        public byte? SecondBy;
        public long? FragmentUs;
        public HitProof Proof { get; init; }
    }
    private sealed record Award(Stretch In, long Seq, long TickUs, uint Row, uint Item, uint Quantity, uint Recipient);
    private sealed record SkirmishEnd(Stretch In, long Seq, long TickUs, uint Id, uint State);
    private sealed record Notice(Stretch In, long Seq, long TickUs, byte By, uint? GameId, bool Bound);
    private sealed record EncounterEnd(Stretch In, long TickUs, uint Id, bool WasBattle);
    private sealed record Row(Stretch In, long SinceUs, uint Id, uint Item, uint? Quantity, long TickUs, long LastStallUs)
    {
        public bool Broken;
    }
    private readonly Queue<(Stretch In, long TickUs, BozjaDefeats.Pending Defeat)> waiting = [];
    private sealed class Mettle(Stretch in_, long tickUs, uint amount, int[][]? buffs, Observation? context, long sinceUs)
    {
        public Observation? Context { get; } = context;
        public long SinceUs { get; } = sinceUs;
        public bool Settled { get; set; }
        public int[][]? Buffs { get; } = buffs;
        public Stretch In { get; } = in_;
        public long TickUs { get; } = tickUs;
        public uint Amount { get; } = amount;
        public bool Used { get; set; }
    }
    private sealed record Pickup(Observation Record, long HeldUs, long RunUs, Row? Row, int[][]? Buffs = null)
    {
        public BozjaDefeats.Pending? Defeat;
    }

    // Only numeric evidence is used for suppressing a redundant local line. A line
    // can never suppress a row or supply its timestamp, relic quest IDs, quantity or ordinal.
    private sealed record Receipt(bool Chat, uint Item, uint? Quantity, long RunUs, uint[]? Journal);
    private readonly List<Receipt> receipts = [];
    private long truncatedThrough = long.MinValue;
    private int seenOptOuts = optOuts?.Invoke() ?? 0;
    private readonly List<Pickup> held = [];
    private readonly List<Row> rows = [];
    private readonly List<Death> deaths = [];
    private readonly List<Award> awards = [];
    private readonly List<SkirmishEnd> skirmishes = [];
    private readonly List<EncounterEnd> engagements = [];
    private readonly List<Mettle> mettles = [];
    private readonly List<Notice> notices = [];
    private sealed record LevelExp(Stretch In, long TickUs, long SinceUs, Observation Notice);
    private readonly List<LevelExp> levelExps = [];
    // Those already decided, and the chain lines, still speak against a neighbour.
    private sealed record Mark(Stretch In, long TickUs);
    private readonly List<Mark> levelExpTicks = [], chainTicks = [];
    private (Guid Visit, int Version)? scope;
    private Stretch? stretch;
    private long sinceUs;
    private int gaps;
    private long? lastUs;
    private long runUs;

    // Evidence up to this tick had to be dropped for space.
    private long lostUs = long.MinValue;
    private long lastStallUs = long.MinValue;

    public int PendingCount => held.Count + waiting.Count;

    public static bool Reads(uint territory, uint category) =>
        ForayZones.IsBozjaField(territory) && category is 6 or 517 or 2357;

    /// <summary>Only single-item templates imply one. An absent stack size stays unknown.</summary>
    public static (uint ItemId, uint? Quantity)? Loot(uint row, Func<int, int?> parameter)
    {
        if (row == ClusterRow)
            return parameter(1) is int item && item > 0 ? ((uint)item, Positive(parameter(0))) : null;
        if (LogNotices.Loot(row, parameter) is not { } loot)
            return null;
        return (loot.ItemId, row is 1232 or 2071 ? 1u : Positive(parameter(row is 1233 or 2072 ? 1 : 0)));
    }

    private static uint? Positive(int? value) => value is > 0 ? (uint)value.Value : null;

    /// <summary>A packet was missed. Evidence from before is never joined with a row after it, or the other way round.</summary>
    public void Gap() => System.Threading.Interlocked.Increment(ref gaps);

    public void Packet(Guid visit, uint territory, int version, long seq, long tickUs, uint entity, uint category, uint a1,
        uint a2, uint a3, Observation? deathPacket = null, HitProof proof = HitProof.NotAsked)
    {
        if (!Reads(territory, category))
            return;
        Observe(tickUs);
        var now = Touch(visit, version, tickUs);
        switch (category)
        {
            // Battle NPC entity ids only (0x40000000 range): the death of a player is never evidence and is not kept.
            case 6 when DeathPackets.IsBattleNpc(entity):
                var party = fieldParty?.Invoke();
                // A summoned creature's kill is its owner's. Read it now: the creature can be gone before the reward.
                var killer = a1 is 0 or 0xE0000000 ? a1 : ownerOf?.Invoke(a1) ?? a1;
                var death = new Death(now, seq, tickUs, killer, party?.Local, party?.ContainsKiller(killer)) { Proof = proof };
                // Keep even an unresolved death as a barrier. A later roster or reused entity cannot supply evidence.
                Add(deaths, death);
                if (seenActor?.Invoke(visit, entity) is { GameId: > 0 } seen && seen.Track != Guid.Empty &&
                    (deathPacket?.GameId == null || deathPacket.GameId == seen.GameId))
                    death.Enemy = (seen.GameId, seen.Track);
                if (death.Quiet && seenActor?.Invoke(visit, entity) is { GameId: > 0 } quiet && quiet.Track != Guid.Empty &&
                    (deathPacket?.GameId == null || deathPacket.GameId == quiet.GameId))
                {
                    death.QuietActor = new(quiet.Track, quiet.GameId, quiet.TypeId, 0);
                    death.SecondBy = deathPacket?.DeathPacketSecondBy;
                }
                if ((death.Party || LogNotices.IsOwnOrParty(deathPacket?.DeathPacketDefeatBy)) &&
                    seenActor?.Invoke(visit, entity) is { GameId: > 0 } actor && actor.Track != Guid.Empty &&
                    (deathPacket?.GameId == null || deathPacket.GameId == actor.GameId))
                {
                    if (deathPacket?.DeathPacketDefeatBy is { } by)
                        death.Actor = new(actor.Track, actor.GameId, actor.TypeId, by);
                    if (death.Party)
                    {
                        death.LinkedTrack = actor.Track;
                        death.Base = actor.GameId;
                    }
                }
                break;
            case 517 when a1 is 1232 or 1233:
                Add(awards, new Award(now, seq, tickUs, a1, a2, a1 == 1232 ? 1u : a3, entity));
                break;
            case 517 when a1 == ClusterRow:
                Add(awards, new Award(now, seq, tickUs, a1, a3, a2, entity));
                break;
            case 2357:
                Add(skirmishes, new SkirmishEnd(now, seq, tickUs, a1, a2));
                break;
        }
    }

    /// <summary>
    /// A scope change releases eligible numeric rows without packet diagnostics.
    /// Redundant-line checks can span a recording change within the same visit.
    /// </summary>
    public void Follow(Guid visit, int version, long nowUs)
    {
        Observe(nowUs);
        if (optOuts != null && optOuts() != seenOptOuts)
            Drop();
        if (scope == (visit, version))
            return;
        if (scope is { } before && before.Visit == visit)
        {
            Drop();
            Send(p => p.Row != null, nowUs, forced: true);
            SendMettle(nowUs, forced: true);
            SendLevelExp(nowUs, forced: true);
            Forget();
        }
        else
            Flush(nowUs);
        scope = (visit, version);
        // The route can be listening well before the first death of a visit.
        Touch(visit, version, nowUs);
    }

    /// <summary>Decides and sends everything held (drops it when nothing may leave), then clears the rest of the old scope.</summary>
    public void Flush(long nowUs)
    {
        Observe(nowUs);
        Drop();
        Send(_ => true, nowUs, forced: true);
        SendMettle(nowUs, forced: true);
        SendLevelExp(nowUs, forced: true);
        receipts.Clear();
        truncatedThrough = long.MinValue;
        Forget();
        scope = null;
    }

    /// <summary>What is held for an area that may send nothing any more is dropped.</summary>
    private void Drop()
    {
        // Unticked and ticked again before this look: what was held at that moment stays dropped.
        var now = optOuts?.Invoke() ?? 0;
        if (now != seenOptOuts)
        {
            held.Clear();
            waiting.Clear();
            receipts.Clear();
            mettles.Clear();
            levelExps.Clear();
            Gap();
        }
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
        mettles.RemoveAll(e => Old(e.In));
        notices.RemoveAll(e => Old(e.In));
        levelExpTicks.RemoveAll(e => Old(e.In));
        chainTicks.RemoveAll(e => Old(e.In));
        if (stretch is { } now && Old(now))
            stretch = null;
    }

    // Count all inactive edges, including cancelled registrations, as competitors.
    internal void NoteEncounterEnd(Observation end, Observation previous, int version, long tickUs)
    {
        if (!ForayZones.IsBozjaField(end.TerritoryId) || end.Kind != ObservationKind.CriticalEncounter ||
            end.State != 0 || end.GameId is not > 0 || scope != (end.VisitId, version))
            return;
        Observe(tickUs);
        var wasBattle = previous.Kind == end.Kind && previous.GameId == end.GameId && previous.State == 3 &&
            previous.VisitId == end.VisitId && previous.TerritoryId == end.TerritoryId;
        Add(engagements, new EncounterEnd(Touch(end.VisitId, version, tickUs), tickUs, end.GameId.Value, wasBattle));
    }

    // The ledger supplies the scoped notice window. Use the type and killer frozen at that packet.
    internal BozjaDefeats.PacketActor? ActorAtDeath(LedgerDeath packet)
    {
        if (stretch is not { } current || current.Gaps != System.Threading.Volatile.Read(ref gaps)) return null;
        return deaths.FindLast(d => d.In == current && d.Seq == packet.Seq && d.TickUs == packet.TickUs)?.Actor;
    }

    // Attach ownership to the original packet, never to the next receipt or a reused entity.
    internal void NoteDefeat(Observation notice)
    {
        if (notice.EnemyMatch != (byte)EnemyMatch.ActorDeath || notice.DefeatBy != (byte)ObjectCategory.Self ||
            notice.EnemyTrackId is not { } track || notice.PacketPath != (byte)PacketPath.On ||
            notice.PktSeq is not { } seq || stretch is not { } current || current.Visit != notice.VisitId)
            return;
        var death = deaths.Find(d => d.In == current && d.Seq == seq && d.TickUs == notice.PktTickUs);
        if (death == null || death.Party) return;
        death.LinkedTrack = track;
        death.Base = notice.GameId;
    }

    /// <summary>The ledger keeps the raw killer id. A notice gets the owner read at the death, as the pickup does.</summary>
    internal IReadOnlyList<LedgerDeath>? WithOwners(IReadOnlyList<LedgerDeath>? packets) =>
        packets?.Select(p => WithOwner(p)!).ToArray();

    internal LedgerDeath? WithOwner(LedgerDeath? packet) =>
        packet != null && deaths.FindLast(d => d.Seq == packet.Seq && d.TickUs == packet.TickUs) is { } death
            ? packet with { KillerEntity = death.Killer } : packet;

    /// <summary>Every defeat notice of a player, also another player's, so a tick kill's own one can be told apart.</summary>
    internal void NoteNotice(Observation notice, long tickUs)
    {
        if (notice.CaptureSeq is not { } seq || notice.NoticeRow != LogNotices.DefeatRow) return;
        var now = Touch(notice.VisitId, notice.VisitId == scope?.Visit ? scope.Value.Version : 0, tickUs);
        Add(notices, new Notice(now, seq, tickUs, notice.NoticeDefeatBy ?? 0, notice.GameId, notice.EnemyTrackId != null));
    }

    internal void HoldDefeat(BozjaDefeats.Pending defeat, long tickUs)
    {
        if (mayLeave?.Invoke(defeat.Notice.TerritoryId) == false) return;
        if (stretch is not { } current || current.Visit != defeat.Notice.VisitId || waiting.Count == HoldCapacity)
        {
            emit(defeat.Notice);
            return;
        }
        waiting.Enqueue((current, tickUs, defeat));
    }

    private void ReleaseWaiting(long nowUs, bool forced)
    {
        while (waiting.TryPeek(out var next) && (forced || next.In != stretch || nowUs - next.TickUs > AwardUs))
        {
            waiting.Dequeue();
            if (mayLeave?.Invoke(next.Defeat.Notice.TerritoryId) != false)
                emit(next.Defeat.Notice);
        }
    }

    public void TakeRow(Observation record, uint row, uint itemId, uint? quantity, long tickUs, int groupSize = 0,
        BozjaParty? party = null, int[][]? buffs = null)
    {
        var now = Touch(record.VisitId, record.VisitId == scope?.Visit ? scope.Value.Version : 0, tickUs);
        var entry = new Row(now, sinceUs, row, itemId, quantity, tickUs, lastStallUs);
        Add(rows, entry);
        Remember(new Receipt(false, itemId, quantity, runUs, record.ActiveRelicQuests));
        if (quantity is > 0 && !IsKeyItem(itemId))
            count?.Invoke(itemId, quantity.Value, tickUs);
        var pickup = new Pickup(record with
        {
            GameId = itemId, Quantity = quantity, NoticeRow = row,
            PartySize = party?.Size ?? (groupSize is >= 1 and <= 8 ? (byte)groupSize : null)
        }, tickUs, runUs, entry, buffs);
        ReleaseWaiting(tickUs, false);
        if (row is 1232 or 1233 or ClusterRow && waiting.TryDequeue(out var next))
            pickup.Defeat = next.Defeat;
        Hold(pickup);
    }

    /// <summary>The mettle gain row of a skirmish or critical engagement completion.</summary>
    public void NoteMettle(uint amount, long tickUs, int[][]? buffs = null, Observation? context = null)
    {
        Observe(tickUs);
        var now = Touch(scope?.Visit ?? Guid.Empty, scope?.Version ?? 0, tickUs);
        Add(mettles, new Mettle(now, tickUs, amount, buffs, context?.VisitId == now.Visit ? context : null, sinceUs));
    }

    public void TakeChat(Observation record, uint itemId, uint? quantity, long nowUs)
    {
        Remember(new Receipt(true, itemId, quantity, runUs, record.ActiveRelicQuests));
        Hold(new Pickup(record with { GameId = itemId, Quantity = quantity, NoticeRow = null }, nowUs, runUs, null));
    }

    private void Remember(Receipt receipt)
    {
        // Retain competitors on the far side of a row until the last possible line settles.
        receipts.RemoveAll(r => runUs - r.RunUs > 3 * PairUs);
        if (receipts.Count == EvidenceCapacity)
        {
            truncatedThrough = receipts[0].RunUs;
            receipts.RemoveAt(0);
        }
        receipts.Add(receipt);
    }

    private bool RedundantLine(Pickup line, long spanUs)
    {
        if (line.Record.Quantity is not > 0 || line.RunUs - 2 * PairUs <= truncatedThrough)
            return false;
        bool CompatibleItem(Receipt r) => BaseItem(r.Item) == BaseItem(line.Record.GameId!.Value) &&
            (r.Quantity == null || r.Quantity == line.Record.Quantity);
        bool Same(Receipt r) => r.Item == line.Record.GameId && r.Quantity == line.Record.Quantity &&
            SameJournal(r.Journal, line.Record.ActiveRelicQuests);
        var matches = receipts.Where(r => !r.Chat && Math.Abs(r.RunUs - line.RunUs) <= spanUs && CompatibleItem(r)).ToArray();
        if (matches.Length == 0 || !matches.All(Same)) return false;
        if (matches.Length == 1)
            return receipts.Count(r => r.Chat && Math.Abs(r.RunUs - matches[0].RunUs) <= spanUs && CompatibleItem(r)) == 1;

        // Equal stacks can deliver several rows before their chat copies. Pair the whole
        // group in callback order only when each line follows its own identical row.
        var copies = receipts.Where(r => r.Chat && r.RunUs >= matches[0].RunUs - spanUs &&
            r.RunUs <= matches[^1].RunUs + spanUs && CompatibleItem(r)).ToArray();
        if (copies.Length != matches.Length || !copies.All(Same)) return false;
        for (var i = 0; i < copies.Length; i++)
            if (!Before(matches[i].RunUs, copies[i].RunUs, spanUs)) return false;
        return true;
    }

    private static bool SameJournal(uint[]? row, uint[]? line) =>
        row == null || line == null ? row == line : row.ToHashSet().SetEquals(line);

    /// <summary>Sends every pickup whose wait is over. Call <see cref="Follow"/> first.</summary>
    public void Drain(long nowUs)
    {
        Observe(nowUs);
        Send(p => p.Row == null ? runUs - p.RunUs > PairUs : nowUs - p.HeldUs > RowHoldUs, nowUs);
        receipts.RemoveAll(r => runUs - r.RunUs > 3 * PairUs);
        SendMettle(nowUs);
        SendLevelExp(nowUs);
    }

    /// <summary>
    /// A line with EXP for the job's level, held until the end of an engagement can be known. It always leaves with its numbers,
    /// and names the engagement only on the terms of <see cref="SendLevelExp"/>.
    /// </summary>
    public void NoteLevelExp(Observation notice, long tickUs)
    {
        Observe(tickUs);
        if (scope is not { } now || now.Visit != notice.VisitId || levelExps.Count == HoldCapacity)
        {
            emit(notice);
            return;
        }
        var current = Touch(now.Visit, now.Version, tickUs);
        levelExps.Add(new LevelExp(current, tickUs, sinceUs, notice));
        Add(levelExpTicks, new Mark(current, tickUs));
    }

    /// <summary>An EXP chain line: the EXP beside it is a kill's.</summary>
    public void NoteChain(long tickUs)
    {
        Observe(tickUs);
        if (scope is { } now) Add(chainTicks, new Mark(Touch(now.Visit, now.Version, tickUs), tickUs));
    }

    // The EXP of an engagement or duel is printed in one go with its mettle, lockbox or coin. The terms are those of an engagement's
    // item: one end after battle within a second, nothing else ending, no death just before. A kill prints the same line, so a second
    // EXP line or a chain line in the same moment leaves it open as well.
    private void SendLevelExp(long nowUs, bool forced = false)
    {
        foreach (var exp in levelExps.Where(e => forced || nowUs - e.TickUs > RowHoldUs + EndUs).ToArray())
        {
            levelExps.Remove(exp);
            if (mayLeave?.Invoke(exp.Notice.TerritoryId) == false)
                continue;
            bool Near(Stretch s, long tickUs, long spanUs) => s == exp.In && Math.Abs(tickUs - exp.TickUs) <= spanUs;
            var paid = mettles.Any(m => Near(m.In, m.TickUs, BlockUs)) ||
                rows.Any(r => Near(r.In, r.TickUs, BlockUs) && r.Id is 1232 or 1233 && EngagementItems.Contains(r.Item));
            var known = !forced && exp.In == stretch && exp.In.Gaps == System.Threading.Volatile.Read(ref gaps) &&
                exp.TickUs - RowHoldUs >= exp.SinceUs && exp.TickUs - RowHoldUs > lostUs && lastStallUs <= exp.TickUs;
            if (!known || !paid || levelExpTicks.Count(e => Near(e.In, e.TickUs, BlockUs)) != 1 ||
                chainTicks.Any(c => Near(c.In, c.TickUs, BlockUs)) ||
                deaths.Any(d => d.In == exp.In && Before(d.TickUs, exp.TickUs, DeathUs)) ||
                skirmishes.Any(e => Near(e.In, e.TickUs, RowHoldUs)) ||
                engagements.Where(e => Near(e.In, e.TickUs, RowHoldUs)).Take(2).ToArray() is not [{ WasBattle: true } end])
            {
                emit(exp.Notice);
                continue;
            }
            emit(exp.Notice with { LootSource = (byte)LootSource.CriticalEngagement, EncounterId = end.Id });
        }
    }

    // An engagement can pay mettle and no item. Its gain is then a record of its own (kind 23), on the terms of an item: one
    // end after battle within a second, nothing else ending. Runs after every pickup that could still take the mettle.
    // Any other gain that no pickup took is kept raw, without a source, so it can be told from the zone's ends later.
    private void SendMettle(long nowUs, bool forced = false)
    {
        foreach (var mettle in mettles.Where(m => !m.Settled && (forced || nowUs - m.TickUs > RowHoldUs + EndUs)).ToArray())
        {
            mettle.Settled = true;
            if (mettle.Used || mettle.Context is not { } context || mayLeave?.Invoke(context.TerritoryId) == false)
                continue;
            var raw = context with
            {
                Kind = ObservationKind.Notice, NoticeRow = LogNotices.MettleRow, NoticeParams = [0, checked((int)mettle.Amount), 0]
            };
            if (forced || mettle.In != stretch || mettle.In.Gaps != System.Threading.Volatile.Read(ref gaps) ||
                mettle.TickUs - RowHoldUs < mettle.SinceUs || mettle.TickUs - RowHoldUs <= lostUs || lastStallUs > mettle.TickUs)
            {
                emit(raw);
                continue;
            }
            bool Near(Stretch s, long tickUs, long spanUs) => s == mettle.In && Math.Abs(tickUs - mettle.TickUs) <= spanUs;
            // An item beside it, credited or not, already tells of this payout.
            if (rows.Any(r => Near(r.In, r.TickUs, EndUs) && r.Id is 1232 or 1233 or 2071 or 2072) ||
                mettles.Any(m => m != mettle && Near(m.In, m.TickUs, RowHoldUs)) ||
                skirmishes.Any(e => Near(e.In, e.TickUs, RowHoldUs)) ||
                engagements.Where(e => Near(e.In, e.TickUs, RowHoldUs)).Take(2).ToArray() is not [{ WasBattle: true } end])
            {
                emit(raw);
                continue;
            }
            emit(raw with
            {
                MettleGain = mettle.Amount, MettleBuffs = mettle.Buffs,
                LootSource = (byte)LootSource.CriticalEngagement, EncounterId = end.Id
            });
        }
    }

    private void Hold(Pickup pickup)
    {
        if (held.Count == HoldCapacity)
        {
            var oldest = held[0];
            held.RemoveAt(0);
            SendOne(oldest, pickup.HeldUs, forced: true);
        }
        held.Add(pickup);
    }

    private void Send(Func<Pickup, bool> due, long nowUs, bool forced = false)
    {
        ReleaseWaiting(nowUs, forced);
        for (var i = 0; i < held.Count; i++)
        {
            var pickup = held[i];
            if (!due(pickup))
                continue;
            held.RemoveAt(i--);
            SendOne(pickup, nowUs, forced);
        }
    }

    private void SendOne(Pickup pickup, long nowUs, bool forced)
    {
        if (mayLeave?.Invoke(pickup.Record.TerritoryId) == false) return;
        if (pickup.Row == null && (RedundantLine(pickup, CallbackPairUs) ||
            RedundantLine(pickup, DelayedCallbackUs) || RedundantLine(pickup, PairUs)))
            return;
        var result = RaidLoot.Apply(forced ? Open(pickup.Record) : WithMettle(Decide(pickup, nowUs), pickup), pickup.Record.RaidPay);
        if (pickup.Defeat is { } open) emit(open.Notice);
        emit(result);
    }

    // Mettle belongs to the completion the pickup is credited to. Exactly one unused mettle row at the item's moment, and only
    // the first credited pickup of the block takes it, so a sum over pickups never counts it twice.
    // The buffs were read in the receipt's or the mettle row's own callback, before the hold. A failed read stays unknown.
    private Observation WithMettle(Observation record, Pickup pickup)
    {
        if (pickup.Row is not { } row ||
            record.LootSource is not ((byte)LootSource.Skirmish or (byte)LootSource.CriticalEngagement))
            return record;
        record = record with { MettleBuffs = pickup.Buffs };
        var near = mettles.Where(m => m.In == row.In && Math.Abs(m.TickUs - row.TickUs) <= EndUs).Take(2).ToArray();
        if (near.Length != 1 || near[0].Used)
            return record;
        near[0].Used = true;
        return record with { MettleGain = near[0].Amount, MettleBuffs = near[0].Buffs ?? record.MettleBuffs };
    }

    // ---- the one decision ----

    private static Observation Open(Observation record) => record with
    {
        LootSource = (byte)LootSource.NotKnown, ExpLinkMethod = (byte)ExpLinkMethod.Open
    };

    // Final guard under the ledger lock, after any packet fallback was restored.
    internal static Observation AtEnqueue(Observation record)
    {
        var clean = WithoutOwner(record);
        // A raid coffer's item. The packets must still be read, or a missing award packet proves nothing.
        if (record is { LootSource: (byte)LootSource.Fight, FightPlaceId: > 0, NoticeRow: 1232 or 1233, PktSeq: null } &&
            record.PacketPath is null or (byte)PacketPath.On)
            return clean with { LootSource = record.LootSource };
        clean = clean with { FightPlaceId = null, FightEndAgeMs = null, ObjectId = null, CofferCandidates = null };
        if (record is { NoticeRow: LogNotices.GilRow, ChallengeLogEntry: > 0 })
            return clean with { LootSource = (byte)LootSource.ChallengeLog };
        if (record.NoticeRow is 2071 or 2072 && record.LootSource == (byte)LootSource.Skirmish &&
            record.FateRewardId is > 0 && record.PktAmbiguous == false && record.PktFateIds is [var fate] &&
            fate == record.FateRewardId && record.PktSeq == null && record.PktOrderDeathSeq == null &&
            record.PktOwnerSeq == null && record.DefeatTrackId == null)
            return clean with { LootSource = record.LootSource, FateRewardId = record.FateRewardId, MettleGain = record.MettleGain };
        // Every answer except a link stands on its own. A link's answer returns only with the checked link below.
        if (record.NoticeRow is 1232 or 1233 or ClusterRow && record.PacketPath == (byte)PacketPath.On &&
            record.PktSeq != null && record.DropAnswer is >= (byte)DropRule.Answer.Likely and <= (byte)DropRule.Answer.Event)
            clean = clean with { DropAnswer = record.DropAnswer };
        if (record.NoticeRow is not (1232 or 1233 or ClusterRow) || record.PacketPath != (byte)PacketPath.On ||
            record.PktAmbiguous != false || record.PktSeq is not { } award || record.Quantity is not > 0)
            return clean;
        if (record.NoticeRow is 1232 or 1233 && record.LootSource == (byte)LootSource.CriticalEngagement &&
            record.EncounterId is > 0 && record.PktVerdict == (byte)LinkVerdict.Open && record.PktCandidates == null &&
            record.PktOrderDeathSeq == null && record.PktOwnerSeq == null && record.DefeatTrackId == null)
            return clean with
            {
                LootSource = record.LootSource, EncounterId = record.EncounterId, MettleGain = record.MettleGain
            };
        if (record.LootSource != (byte)LootSource.Enemy || record.EncounterId != null ||
            record.LinkRule is not (LinkRule.V3 or LinkRule.V4) ||
            record.FieldLootDeath is not { } death || record.LinkKind != (byte)death.Kind ||
            (record.LinkRule == LinkRule.V4
                ? record.DropAnswer != (byte)DropRule.Answer.Linked ||
                  death.Kind is not (LinkRule.Kind.Own or LinkRule.Kind.Party or LinkRule.Kind.Other or LinkRule.Kind.NotNamed) ||
                  death.Kind == LinkRule.Kind.Other && record.KillerInParty != 0
                : record.DropAnswer != null || death.Kind is not (LinkRule.Kind.Own or LinkRule.Kind.Party)) ||
            record.NoticeRow == ClusterRow && record.GameId != ClusterItem ||
            death.Kind == LinkRule.Kind.Party && record.KillerInParty != 1 ||
            death.Seq >= award || record.PktOrderDeathSeq != death.Seq ||
            record.PktOwnerSeq != death.Seq || record.PktTickUs is not { } tick || !LinkRule.InWindow(tick, death.TickUs) ||
            (tick - death.TickUs <= DeathUs && record.PktCandidates is not { Length: > 0 }) || record.GameId is not { } item ||
            record.PktVerdict != (byte)LinkVerdict.Linked || record.LootOwnerTrackId is not { } track ||
            track != record.DefeatTrackId)
            return clean;
        var table = record.LinkRule == LinkRule.V4 ? RuledTable(death.Base, item, record.ActiveRelicQuests) :
            DropTable.Embedded.Check(death.Base, item, record.ActiveRelicQuests);
        // The drop rule links against the list only at once behind the death. The record says so with linkTable 3.
        if (table == LinkRule.TableVerdict.Disagrees &&
                (record.LinkRule != LinkRule.V4 || tick - death.TickUs > DropRule.AtOnceUs) ||
            record.LinkTable != (byte)table)
            return clean;
        return Linked(clean, track, death.Seq, table, death.Kind, tick - death.TickUs) with
        {
            KillerFromNotice = record.KillerFromNotice, LinkRule = record.LinkRule, DropAnswer = record.DropAnswer
        };
    }

    private static Observation Linked(Observation record, Guid track, long death, LinkRule.TableVerdict table,
        LinkRule.Kind kind, long gapUs) => record with
    {
        // Death packet to award packet, rounded up. Processing leaves long gaps out of the rates (review 1826-B4, finding 3).
        DefeatAgeMs = (uint)((gapUs + 999) / 1000),
        LootSource = (byte)LootSource.Enemy, DefeatTrackId = track, ExpLinkMethod = (byte)ExpLinkMethod.SoleCandidate,
        PktVerdict = (byte)LinkVerdict.Linked, PktOwnerSeq = death, PktAmbiguous = false,
        LinkRule = LinkRule.V3, LinkTable = (byte)table, LinkKind = (byte)kind
    };

    private static Observation WithoutOwner(Observation record) => DamageRecords.WithoutAttribution(Open(record)) with
    {
        DefeatTrackId = null, DefeatBy = null, DefeatAgeMs = null, PktOwnerSeq = null,
        LinkRule = null, LinkTable = null, LinkKind = null, FieldLootDeath = null, KillerFromNotice = null,
        DropAnswer = null,
        LootOwnerTrackId = null, PacketOwnerTrackId = null, EnemyTrackId = null,
        ExpLinkCandidateOrdinals = null, ExpLinkProposedOrdinal = null, ExpLinkCandidates = null,
        PktVerdict = record.PktVerdict.HasValue ? (byte)LinkVerdict.Open : null,
        ChainNumber = null, ChainAgeMs = null, PktChainNumber = null, PktChainSecondsX100 = null,
        LootKillChainNumber = null, LootChainTierCrossed = null,
        EncounterId = null, EncounterNumber = null, EncounterGapUs = null,
        FateRewardId = null, FateRewardCandidateId = null, MettleGain = null
    };

    private Observation Decide(Pickup pickup, long nowUs)
    {
        var record = Open(pickup.Record);
        if (pickup.Row is not { } heldRow || heldRow.Broken || heldRow.In != stretch ||
            heldRow.In.Gaps != System.Threading.Volatile.Read(ref gaps) || nowUs - heldRow.TickUs <= RowHoldUs)
            return record;
        return pickup.Row switch
        {
            { Id: 2071 or 2072 } row => FromSkirmish(record, row, nowUs),
            { Id: 1232 or 1233 or ClusterRow } row => Proven(Unmixed(FromAward(record, row, pickup), row), row),
            _ => record
        };
    }

    // An enemy that neither the player nor the party hit or killed paid them nothing. The kill stays on the record as its
    // candidate, and it stays spent, so no other pickup changes.
    private Observation Proven(Observation result, Row row)
    {
        if (result.LootSource != (byte)LootSource.Enemy || result.PktOwnerSeq is not { } owner ||
            deaths.FindLast(d => d.In == row.In && d.Seq == owner) is not { Proof: not HitProof.NotAsked } death)
            return result;
        var proof = ProofOf(death);
        if (HitRule.Links(proof))
            return result with { HitProof = (byte)proof };
        return Unlinked(result, owner) with { HitProof = (byte)proof };
    }

    // No link after all. The kill it would have gone to stays on the record as its candidate, and it stays spent.
    private static Observation Unlinked(Observation result, long owner) => Open(result) with
    {
        DefeatTrackId = null, DefeatAgeMs = null, PktVerdict = (byte)LinkVerdict.Open, PktOwnerSeq = null,
        PktOrderDeathSeq = owner, LinkRule = null, LinkTable = null, LinkKind = null, FieldLootDeath = null,
        KillerFromNotice = null, LootOwnerTrackId = null,
        DropAnswer = result.DropAnswer == null ? null : (byte)DropRule.Answer.Open
    };

    // Whatever linked it: a kill with another killer's kill within 20 ms is never sure, and not likely either. Asked when the
    // row has been held, so the deaths behind it are in too. Deaths of every killer count, whether they paid anything or not.
    private Observation Unmixed(Observation result, Row row)
    {
        var owner = result.PktOwnerSeq ??
            (result.DropAnswer == (byte)DropRule.Answer.Likely ? result.PktOrderDeathSeq : null);
        return owner is { } seq && deaths.FindLast(d => d.In == row.In && d.Seq == seq) is { } death && Mixed(death)
            ? Unlinked(result, seq) with { DropMixed = 1 }
            : result;
    }

    private bool Mixed(Death death) => deaths.Any(d => d.In == death.In && d.Seq != death.Seq &&
        Math.Abs(d.TickUs - death.TickUs) <= DropRule.MixedUs && !DropRule.OneKiller(d.Killer, death.Killer));

    // The roster and the summon's owner read for this route name the killer as well as the hook does.
    private static HitProof ProofOf(Death death) =>
        HitRule.Links(death.Proof) || !(death.Killer == death.Local && !death.Quiet || death.Membership == 1)
            ? death.Proof : HitProof.Killer;

    private Observation FromSkirmish(Observation record, Row row, long nowUs)
    {
        // A broadcast end and a listed item do not bind this receipt to that run.
        if (row.TickUs - EndUs < row.SinceUs || row.TickUs - EndUs <= lostUs || nowUs < row.TickUs + EndUs)
            return record;
        var ends = skirmishes.Where(e => e.In == row.In && Math.Abs(e.TickUs - row.TickUs) <= EndUs).Take(8).ToArray();
        return ends.Length == 0 ? record : record with
        {
            PacketPath = (byte)PacketPath.Degraded, PacketPathWhy = (byte)PacketPathWhy.Unpaired,
            PktVerdict = (byte)LinkVerdict.Open, PktAmbiguous = ends.Length > 1,
            PktFateSeqs = ends.Select(e => e.Seq).ToArray(), PktFateTicksUs = ends.Select(e => e.TickUs).ToArray(),
            PktFateCategories = ends.Select(_ => (ushort)2357).ToArray(),
            PktFateIds = ends.Select(e => e.Id).ToArray(), PktFateStates = ends.Select(e => e.State).ToArray(),
            // One distinct skirmish end beside the row: the reward is credited to it. Two or more: evidence only.
            LootSource = ends.Length == 1 ? (byte)LootSource.Skirmish : record.LootSource,
            FateRewardId = ends.Length == 1 ? ends[0].Id : null
        };
    }

    private static bool Compatible(Row row, Award award) =>
        row.Id == award.Row && BaseItem(row.Item) == BaseItem(award.Item) &&
        (row.Quantity == null || award.Quantity == 0 || row.Quantity == award.Quantity) &&
        Before(award.TickUs, row.TickUs, AwardUs);

    private Award? PairAward(Row row, Award[] possible)
    {
        if (row.Quantity is not > 0) return null;
        if (possible.Length == 1 && !rows.Any(r => !ReferenceEquals(r, row) && Compatible(r, possible[0])))
        {
            var only = possible[0];
            return only.Item == row.Item && only.Quantity == row.Quantity && only.TickUs < row.TickUs ? only : null;
        }

        // Follow overlaps in both directions. A later row can share an award with this
        // row and also have a second match outside this row's window. Include both.
        var group = new HashSet<Row>(ReferenceEqualityComparer.Instance) { row };
        var packets = new HashSet<Award>(possible, ReferenceEqualityComparer.Instance);
        var pending = new Queue<Award>(possible);
        while (pending.TryDequeue(out var packet))
        {
            if (packet.In != row.In || packet.Item != row.Item || packet.Quantity != row.Quantity ||
                packet.TickUs - DeathUs < row.SinceUs || packet.TickUs - DeathUs <= lostUs)
                return null;
            foreach (var other in rows)
            {
                if (!Compatible(other, packet) || !group.Add(other)) continue;
                if (other.Broken || other.In != row.In || other.Item != row.Item || other.Quantity != row.Quantity ||
                    other.TickUs - AwardUs < other.SinceUs || other.TickUs - AwardUs <= lostUs)
                    return null;
                foreach (var award in awards)
                    if (Compatible(other, award) && packets.Add(award))
                        pending.Enqueue(award);
            }
        }

        if (group.Count != packets.Count) return null;
        // Equal rows can even share a tick. Keep their distinct callback positions.
        var ordered = packets.OrderBy(a => a.Seq).ToArray();
        Award? match = null;
        var index = 0;
        foreach (var member in rows.Where(group.Contains))
        {
            var award = ordered[index];
            if (index > 0 && ordered[index - 1].Seq == award.Seq ||
                !Compatible(member, award) || award.TickUs >= member.TickUs || award.TickUs < member.LastStallUs)
                return null;
            if (ReferenceEquals(member, row)) match = award;
            index++;
        }
        return match;
    }

    /// <summary>An engagement pays its lockbox and coin in one run of awards (6.5 ms at most in the 16 to 22 Dec 2026
    /// logs), with one mettle row beside the item rows. No kill gives any of them.</summary>
    private bool InRewardBlock(Row row, Award award)
    {
        if (mettles.Any(m => m.In == row.In && Math.Abs(m.TickUs - row.TickUs) <= BlockUs))
            return true;
        var run = awards.Where(a => a.In == row.In && a.Row != ClusterRow).OrderBy(a => a.Seq).ToArray();
        var at = Array.FindIndex(run, a => a.Seq == award.Seq);
        if (at < 0) return false;
        var from = at;
        while (from > 0 && Before(run[from - 1].TickUs, run[from].TickUs, BlockUs)) from--;
        var to = at;
        while (to < run.Length - 1 && Before(run[to].TickUs, run[to + 1].TickUs, BlockUs)) to++;
        return run[from..(to + 1)].Any(a => EngagementItems.Contains(a.Item));
    }

    // A damage-over-time kill leaves the packet's first killer field empty. The second field agreed with the notice in all
    // 256 kills checked (Dec 2026 logs), yet it only vetoes here. The conditions are those of processing (rule D74), so both
    // sides give the same answer: one death, one notice that can only mean it, everybody near, no payout near.
    private Notice? NoticeOf(Observation result, Row row, Award award, Death death)
    {
        if (death.QuietActor is not { } enemy || death.TickUs <= lostUs || !Before(death.TickUs, award.TickUs, DeathUs) ||
            death.Local is not { } local || award.Recipient != local ||
            result.PartyTotal is not { } total || result.PartyWithin30 is not { } near || total >= 2 && near < total - 1)
            return null;
        var said = notices.Where(n => n.In == row.In && Before(death.TickUs, n.TickUs, NoticeUs)).Take(2).ToArray();
        if (said is not [{ Bound: false } notice] || !LogNotices.IsOwnOrParty(notice.By) || notice.GameId != enemy.GameId ||
            award.Seq >= notice.Seq || award.TickUs > notice.TickUs || notice.TickUs - NoticeUs <= lostUs ||
            deaths.Any(d => d.In == row.In && d.Seq != death.Seq && Before(d.TickUs, notice.TickUs, NoticeUs)) ||
            death.SecondBy is > 0 and { } second && second != notice.By)
            return null;
        if (skirmishes.Any(e => e.In == row.In && Math.Abs(e.TickUs - row.TickUs) <= RowHoldUs) ||
            engagements.Any(e => e.In == row.In && Math.Abs(e.TickUs - row.TickUs) <= RowHoldUs) ||
            mettles.Any(m => m.In == row.In && Math.Abs(m.TickUs - row.TickUs) <= RowHoldUs))
            return null;
        return notice;
    }

    // Zadnor, and items outside the drop rule.
    private Observation FromQuietDeath(Observation result, Row row, Award award, Death death)
    {
        if (NoticeOf(result, row, award, death) is not { } notice || death.QuietActor is not { } enemy ||
            result.PartyTotal is not { } total)
            return result;
        var table = DropTable.Embedded.Check(enemy.GameId, row.Item, result.ActiveRelicQuests);
        var fragment = row.Item is >= 30884 and <= 30899;
        // The table cannot vote on a memory or a cluster: in a party it needs this kill's own fragment before it (D71).
        if (fragment ? table != LinkRule.TableVerdict.Agrees :
            row.Item != ClusterItem && !Memories.Contains(row.Item) || table == LinkRule.TableVerdict.Disagrees ||
            total >= 2 && death.FragmentUs == null)
            return result;
        if (death.FragmentUs is { } first && !Before(first, award.TickUs, BurstUs))
            return result;
        if (fragment) death.FragmentUs ??= award.TickUs;
        var kind = notice.By == (byte)ObjectCategory.Self ? LinkRule.Kind.Own : LinkRule.Kind.Party;
        return Linked(result, enemy.Track, death.Seq, table, kind, award.TickUs - death.TickUs) with
        {
            PktOrderDeathSeq = death.Seq, KillerFromNotice = 1, LootOwnerTrackId = enemy.Track,
            KillerInParty = (byte)(kind == LinkRule.Kind.Party || total > 1 ? 1 : 0),
            FieldLootDeath = (death.Seq, death.TickUs, enemy.GameId, kind)
        };
    }

    private Observation FromAward(Observation record, Row row, Pickup pickup)
    {
        // Unknown quantities and normalized variants compete but cannot win.
        if (row.TickUs - AwardUs <= lostUs || row.TickUs - AwardUs < row.SinceUs)
            return record;
        var possible = awards.Where(a => Compatible(row, a)).ToArray();
        if (possible.Length == 0 || possible.Any(a => a.In != row.In || a.TickUs < row.LastStallUs ||
            a.TickUs - DeathUs < row.SinceUs || a.TickUs - DeathUs <= lostUs))
            return record;
        var paired = PairAward(row, possible);

        // Keep competing deaths for diagnostics. Membership is independent of ownership.
        var died = deaths.Where(d => d.In == row.In && (paired != null
                ? Before(d.TickUs, paired.TickUs, DeathUs)
                : possible.Any(a => Before(d.TickUs, a.TickUs, DeathUs))))
            .OrderBy(d => d.Seq).ToArray();
        var ordered = paired == null ? null : died.LastOrDefault(d => d.Seq < paired.Seq);
        var result = record with
        {
            PacketPath = paired != null ? (byte)PacketPath.On : (byte)PacketPath.Degraded,
            PacketPathWhy = paired != null ? (byte)PacketPathWhy.None : (byte)PacketPathWhy.PairedAmbiguous,
            PktSeq = paired?.Seq, PktTickUs = paired?.TickUs,
            PktVerdict = (byte)LinkVerdict.Open, PktAmbiguous = paired == null || died.Length > 1,
            PktCandidates = died.Length == 0 ? null : died.Take(8).Select(d => d.Seq).ToArray(),
            PktCandidateTicksUs = died.Length == 0 ? null : died.Take(8).Select(d => d.TickUs).ToArray(),
            PktOrderDeathSeq = ordered?.Seq,
            KillerInParty = ordered?.Membership
        };
        // The hold covers the entire forward half of the CE window, so an end found after the item row counts too.
        // Skirmish items arrive on rows 2071 and 2072. An end anywhere in the zone says nothing about a kill drop on
        // 1232 or 1233 (job 2017K). It still blocks clusters, which no table can vote on, and the CE route.
        var skirmishEnd = skirmishes.Any(e => e.In == row.In && Math.Abs(e.TickUs - row.TickUs) <= EndUs);
        // Fragments, memories and clusters of both fields. Everything else keeps link-v3, and so does a zone set back to it.
        var ruled = record.TerritoryId != olderRuleZone && DropRule.SortOf(row.Item) != DropRule.Sort.None;
        if (paired == null || row.Id == ClusterRow && row.Item != ClusterItem ||
            lastStallUs > row.TickUs || row.TickUs - RowHoldUs < row.SinceUs || row.TickUs - RowHoldUs <= lostUs ||
            skirmishEnd && row.Id == ClusterRow && !ruled)
            return result;
        var ends = engagements.Where(e => e.In == row.In && Math.Abs(e.TickUs - row.TickUs) <= RowHoldUs).Take(2).ToArray();
        // An engagement ending anywhere in the zone proves nothing without its own reward beside this item. Clusters
        // stay open near one.
        if (ends.Length != 0 && (row.Id == ClusterRow && !ruled || InRewardBlock(row, paired)))
        {
            if (ruled) result = result with { DropAnswer = (byte)DropRule.Answer.Event };
            if (row.Id is 1232 or 1233 && !skirmishEnd && died.Length == 0 && ends is [{ WasBattle: true } end] &&
                Math.Abs(end.TickUs - paired.TickUs) <= RowHoldUs)
                return result with { LootSource = (byte)LootSource.CriticalEngagement, EncounterId = end.Id };
            return result;
        }
        if (!ruled && died is [{ Quiet: true } quiet] && ordered == quiet)
            return FromQuietDeath(result, row, paired, quiet);
        // Publish the self defeat first. Only a successful enqueue calls NoteDefeat and enables own credit.
        if (pickup.Defeat is { } pending && result.PktOrderDeathSeq is { } seq && ordered is { LinkedTrack: null } &&
            reserveDeath != null)
        {
            pickup.Defeat = null;
            emit(BozjaDefeats.ByPickup(pending, seq, ordered.TickUs, ordered.Killer, paired.Recipient, paired.Item,
                reserveDeath, record.ActiveRelicQuests,
                straight: ruled && paired.TickUs - ordered.TickUs <= DropRule.AtOnceUs && !Mixed(ordered)));
        }
        if (ruled)
            return Ruled(result, row, paired, died);
        // A notice and an award have independent claims. Only a successful award spends its death. A spent death
        // stays in the history: like every other killer it blocks the deaths before it (review 1826-B4, finding 1).
        var history = deaths.Where(d => d.In == row.In);
        var link = LinkRule.Evaluate(paired.TickUs, paired.Seq, paired.Recipient, paired.Item,
            history.Select(d => new LinkRule.Death(d.TickUs, d.Killer, d.Base, d.Seq, d.Party)),
            DropTable.Embedded, record.ActiveRelicQuests);
        if (link.Kind is not { } kind || link.DeathSeq is not { } owner ||
            (result.PktOrderDeathSeq is { } order && order != owner))
            return result;
        var preceding = history.First(d => d.Seq == owner);
        if (preceding.Awarded && paired.TickUs - preceding.TickUs > BurstUs)
            return result;
        if (preceding.LinkedTrack is not { } track || preceding.TickUs <= lostUs ||
            preceding.Local is { } local && paired.Recipient != local)
            return result;
        preceding.Awarded = true;
        return Linked(result, track, preceding.Seq, link.Table, kind, paired.TickUs - preceding.TickUs) with
        {
            PktOrderDeathSeq = preceding.Seq, KillerInParty = preceding.Membership,
            LootOwnerTrackId = track, FieldLootDeath = (preceding.Seq, preceding.TickUs, preceding.Base, kind)
        };
    }

    /// <summary>The drop rule names the kill, the death packet or its one defeat notice names whose it was.</summary>
    private Observation Ruled(Observation result, Row row, Award award, Death[] died)
    {
        var history = deaths.Where(d => d.In == row.In).ToArray();
        // A missing or incomplete roster reading cannot show that everyone was near.
        var away = result.PartyTotal is not { } total || result.PartyWithin30 is not { } near || near < total - 1;
        var evidence = history.Select(d => new DropRule.Entry(d.Seq, d.TickUs, d.Killer == award.Recipient,
                d.Enemy?.GameId ?? d.Base, 0, HitRule.Links(ProofOf(d))))
            .Concat(awards.Where(a => a.In == row.In).Select(a =>
                new DropRule.Entry(a.Seq, a.TickUs, a.Recipient == award.Recipient, null, a.Item)));
        var front = died.LastOrDefault(d => d.Seq < award.Seq);
        var between = front != null && (skirmishes.Any(e => e.In == row.In && e.Seq > front.Seq && e.Seq < award.Seq) ||
            engagements.Any(e => e.In == row.In && e.TickUs >= front.TickUs && e.TickUs <= award.TickUs));
        if (DropRule.Evaluate(evidence, award.Seq, away, DropTable.Embedded, between) is not { } rule)
            return result;
        var open = result with { DropAnswer = (byte)DropRule.Answer.Open };
        if (rule.DeathSeq is not { } owner)
            return result with { DropAnswer = (byte)rule.Answer };
        var death = history.First(d => d.Seq == owner);
        var table = RuledTable(death.Enemy?.GameId ?? death.Base, row.Item, result.ActiveRelicQuests);
        // What the rule does not ask, and can only take a link away: the enemy was seen, one identity, and the reward is the
        // recorder's.
        if (death.TickUs <= lostUs ||
            (death.Enemy?.Track ?? death.LinkedTrack) is not { } track ||
            death.LinkedTrack is { } linked && linked != track || death.Local is { } local && award.Recipient != local)
            return open;
        if (rule.Answer != DropRule.Answer.Linked)
            return result with
            {
                DropAnswer = (byte)rule.Answer, PktOrderDeathSeq = death.Seq,
                HitProof = ProofOf(death) is not HitProof.NotAsked and var proof ? (byte)proof : null
            };
        death.Awarded = true;
        var notice = death.Quiet && died is [var only] && only == death ? NoticeOf(result, row, award, death) : null;
        var kind = notice != null
            ? notice.By == (byte)ObjectCategory.Self ? LinkRule.Kind.Own : LinkRule.Kind.Party
            : death.Quiet ? LinkRule.Kind.NotNamed
            : death.Killer == award.Recipient ? LinkRule.Kind.Own
            : death.Membership switch { 1 => LinkRule.Kind.Party, 0 => LinkRule.Kind.Other, _ => LinkRule.Kind.NotNamed };
        return Linked(result, track, death.Seq, table, kind, award.TickUs - death.TickUs) with
        {
            LinkRule = LinkRule.V4, DropAnswer = (byte)DropRule.Answer.Linked, PktOrderDeathSeq = death.Seq,
            KillerFromNotice = notice != null ? (byte)1 : null, LootOwnerTrackId = track,
            KillerInParty = notice == null ? death.Membership :
                (byte)(kind == LinkRule.Kind.Party || result.PartyTotal > 1 ? 1 : 0),
            FieldLootDeath = (death.Seq, death.TickUs, death.Enemy?.GameId ?? death.Base, kind)
        };
    }

    // The table lists no memory or cluster for most enemies, so only a fragment can speak against a kill.
    private static LinkRule.TableVerdict RuledTable(uint? enemy, uint item, uint[]? quests)
    {
        var table = DropTable.Embedded.Check(enemy, item, quests);
        return table == LinkRule.TableVerdict.Disagrees && DropRule.SortOf(item) != DropRule.Sort.Fragment
            ? LinkRule.TableVerdict.TableUnknown : table;
    }

    // ---- evidence ----

    /// <summary>
    /// Advance the line clock by at most StepUs. A stall during a packet window invalidates its diagnostics.
    /// </summary>
    private void Observe(long nowUs)
    {
        if (lastUs is { } last)
        {
            if (nowUs < last) Gap();
            if (nowUs <= last)
                return;
            runUs += Math.Min(nowUs - last, StepUs);
            if (nowUs - last > EndUs)
            {
                lastStallUs = nowUs;
                foreach (var pickup in held)
                    if (pickup.Row is { } row && last < row.TickUs + AwardUs)
                        row.Broken = true;
            }
        }
        lastUs = nowUs;
    }

    private Stretch Touch(Guid visit, int version, long tickUs)
    {
        var now = new Stretch(visit, version, System.Threading.Volatile.Read(ref gaps));
        if (stretch == now)
            return now;
        stretch = now;
        sinceUs = tickUs;
        return now;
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
        Death e => e.TickUs, Notice e => e.TickUs, Mettle e => e.TickUs, Award e => e.TickUs, SkirmishEnd e => e.TickUs, EncounterEnd e => e.TickUs, Row e => e.TickUs, Mark e => e.TickUs,
        _ => 0
    };

    private static bool Before(long earlier, long later, long span) => later - earlier >= 0 && later - earlier <= span;
    public static bool IsKeyItem(uint item) => item >= 2_000_000;
    private static uint BaseItem(uint item) => IsKeyItem(item) ? item : item % 500_000;
}
