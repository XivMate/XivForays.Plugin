using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The fights won in a raid of this visit, and the coffers seen there. The game says that an arena is sealed (LogMessage 2013,
/// place) and no longer sealed (2014, place). A won fight also marks its step as done in the same moment: director message
/// 0x80000016 (step, 1) in Delubrum Reginae, 7 (step) in Castrum Lacus Litore and the Dalriada. An arena that opens without the
/// mark was not won. A coffer belongs to the fight that was won last when it first appeared, however late it is opened.
/// </summary>
internal sealed class RaidFights
{
    public const uint SealedRow = 2013, UnsealedRow = 2014;
    // Recorded: 17 ms before to 36 ms after.
    private const long MarkUs = 1_000_000;
    // Two arenas of one fight open together (recorded: 0.1 ms apart).
    private const long TogetherUs = 100_000;
    // A coffer appears within 0.6 s when the player stands near it (6.4 s when away), or when the next map has loaded.
    private const long AppearUs = 30_000_000;
    private const int FightCap = 32, MarkCap = 32, CofferCap = 256;

    /// <summary>Place of the arena, the lowest one when two opened together, and the moment it opened.</summary>
    internal readonly record struct Fight(uint Place, long TickUs);

    private sealed class Entry(uint place, long tickUs, uint map)
    {
        public uint Place { get; set; } = place;
        public long TickUs { get; } = tickUs;
        public uint Map { get; } = map;
        public long? SealedUs { get; set; }
    }

    private readonly object gate = new();
    private readonly List<Entry> ends = [];
    private readonly List<long> marks = [];
    private readonly Dictionary<(ulong Id, uint BaseId), (long TickUs, uint Map)> coffers = [];
    private Guid visit;

    public static bool IsWin(uint category, uint a1, uint a2, uint a4) =>
        category == 109 && (a1 & 0xFFFF0000) == 0x80040000 && (a2 == 0x80000016 && a4 == 1 || a2 == 7 && a4 == 0);

    public void Won(Guid current, long tickUs)
    {
        lock (gate)
        {
            Follow(current);
            if (marks.Count == MarkCap) marks.RemoveAt(0);
            marks.Add(tickUs);
        }
    }

    public void Row(Guid current, uint row, uint place, uint map, long tickUs)
    {
        lock (gate)
        {
            Follow(current);
            if (row == SealedRow)
            {
                if (ends.Count > 0) ends[^1].SealedUs ??= tickUs;
            }
            else if (row == UnsealedRow)
            {
                if (ends.Count > 0 && ends[^1] is { SealedUs: null } last && tickUs - last.TickUs is >= 0 and <= TogetherUs)
                {
                    // An unreadable place spoils both.
                    last.Place = Math.Min(last.Place, place);
                    return;
                }
                if (ends.Count == FightCap) ends.RemoveAt(0);
                ends.Add(new Entry(place, tickUs, map));
            }
        }
    }

    /// <summary>A coffer in the object table. Only its first sight counts.</summary>
    public void Seen(Guid current, ulong id, uint baseId, uint map, long tickUs)
    {
        lock (gate)
        {
            Follow(current);
            if (coffers.Count < CofferCap) coffers.TryAdd((id, baseId), (tickUs, map));
        }
    }

    /// <summary>The fight won last, until the next arena is sealed.</summary>
    public Fight? Last(Guid current)
    {
        lock (gate)
            return visit == current && ends.Count > 0 && ends[^1].SealedUs == null ? Named(ends[^1]) : null;
    }

    /// <summary>The fight of these coffers. Null when one of them has none, or they belong to different fights.</summary>
    public Fight? Of(Guid current, IReadOnlyCollection<(ulong Id, uint BaseId)> near)
    {
        lock (gate)
        {
            if (visit != current || near.Count == 0) return null;
            Fight? found = null;
            foreach (var key in near)
            {
                if (!coffers.TryGetValue(key, out var seen) ||
                    ends.FindLast(e => e.TickUs <= seen.TickUs) is not { } end || end.SealedUs <= seen.TickUs ||
                    end.Map == seen.Map && seen.TickUs - end.TickUs > AppearUs ||
                    Named(end) is not { } fight || found is { } other && other != fight)
                    return null;
                found = fight;
            }
            return found;
        }
    }

    private Fight? Named(Entry end) =>
        end.Place > 0 && marks.Exists(m => Math.Abs(m - end.TickUs) <= MarkUs) ? new Fight(end.Place, end.TickUs) : null;

    private void Follow(Guid current)
    {
        if (visit == current) return;
        visit = current;
        ends.Clear();
        marks.Clear();
        coffers.Clear();
    }
}

/// <summary>What a raid coffer paid, kept beside a held pickup until it leaves.</summary>
internal sealed record RaidPay(uint Place, long AgeMs, ulong[] Coffers);

/// <summary>
/// Rewards of Castrum Lacus Litore, the Dalriada and Delubrum Reginae. A coffer's items come without an award packet, each
/// kill's has one. An item without one belongs to the fight of the coffers in reach. Nothing here goes by the time since a kill.
/// The Baldesion Arsenal and the Forked Tower are not included: no recording shows how a won fight is marked there.
/// </summary>
internal static class RaidLoot
{
    // An award that waited for its line longer than the pairing allows still shows that no coffer paid.
    private const long AwardUs = 5_000_000;
    // Mettle is paid with the end of the fight, not from its coffer. Recorded: 0.06 ms behind it.
    private const long MettleUs = 1_000_000;

    /// <summary>A mettle gain in Delubrum: a kind 23 record of its own, of the fight won within the second before it, else without a source.</summary>
    public static Observation Mettle(Observation context, uint amount, int[][]? buffs, long tickUs, RaidFights fights) =>
        WonMettle(context, amount, buffs, tickUs, fights) ?? RawMettle(context, amount);

    /// <summary>The same for the mettle of a won fight only. Null when none was won within the second before it.</summary>
    public static Observation? WonMettle(Observation context, uint amount, int[][]? buffs, long tickUs, RaidFights fights) =>
        fights.Last(context.VisitId) is { } fight && tickUs - fight.TickUs is >= 0 and <= MettleUs
            ? RawMettle(context, amount) with
            {
                MettleGain = amount, MettleBuffs = buffs, LootSource = (byte)LootSource.Fight,
                FightPlaceId = fight.Place, FightEndAgeMs = (tickUs - fight.TickUs) / 1000
            }
            : null;

    private static Observation RawMettle(Observation context, uint amount) => context with
    {
        Kind = ObservationKind.Notice, NoticeRow = LogNotices.MettleRow, NoticeParams = [0, checked((int)amount), 0]
    };

    /// <summary>What the coffers in reach paid. Null unless the packets are read, no award packet of the item came, and all are of one won fight.</summary>
    public static RaidPay? Pay(Guid visit, uint item, uint? row, long? tickUs, PacketLedger ledger, RaidFights fights,
        IReadOnlyCollection<(ulong Id, uint BaseId)> near)
    {
        RaidPay? pay = null;
        if (row is not { } itemRow || tickUs is not { } tick || !LogNotices.IsKillDropRow(itemRow))
            return null;
        return ledger.Guard(() =>
        {
            if (ledger.PathState == PacketPath.On &&
                !ledger.Entries.Any(e => e.Category == 517 && (e.A2 == item || e.A3 == item) && tick - e.TickUs is >= 0 and <= AwardUs) &&
                fights.Of(visit, near) is { } fight && tick >= fight.TickUs)
                pay = new RaidPay(fight.Place, (tick - fight.TickUs) / 1000, near.Select(c => c.Id).ToArray());
        }) ? pay : null;
    }

    /// <summary>Names the fight on a pickup that nothing else explains.</summary>
    public static Observation Apply(Observation record, RaidPay? pay) =>
        pay == null || record.PktSeq != null || record.LootSource != (byte)LootSource.NotKnown ? record : record with
        {
            LootSource = (byte)LootSource.Fight, FightPlaceId = pay.Place, FightEndAgeMs = pay.AgeMs,
            ObjectId = pay.Coffers.Length == 1 ? pay.Coffers[0] : null,
            CofferCandidates = pay.Coffers.Length > 1 ? pay.Coffers : null
        };

    /// <summary>Delubrum: an item with an award packet belongs to an enemy only straight behind that enemy's death.</summary>
    public static Observation Stamp(Observation record, uint? row, long? tickUs, PacketLedger ledger, RaidFights fights,
        IReadOnlyCollection<(ulong Id, uint BaseId)> near, Func<Observation, Guid?> ownerTrack)
    {
        var open = record with { LootSource = (byte)LootSource.NotKnown };
        if (row is not { } item || tickUs is not { } tick || !LogNotices.IsKillDropRow(item) || record.GameId is not { } id)
            return open;
        var result = open;
        return ledger.Guard(() =>
        {
            if (ledger.PathState != PacketPath.On) return;
            var stamped = PacketLootRecords.StampRow(open, item, checked((int)id), tick, ledger, ownerTrack);
            result = stamped.PktSeq == null ? Apply(stamped, Pay(record.VisitId, id, row, tickUs, ledger, fights, near)) :
                Straight(stamped, ledger) ? stamped with { LootSource = (byte)LootSource.Enemy } : Open(stamped);
        }) ? result : open;
    }

    private static bool Straight(Observation record, PacketLedger ledger) =>
        record is { PktVerdict: (byte)LinkVerdict.Linked, PktAmbiguous: not true, PktOwnerSeq: { } owner, PktTickUs: { } award } &&
        record.LootOwnerTrackId != null && record.PktOrderDeathSeq == owner &&
        ledger.DeathOf(owner) is { } death && award - death.TickUs is >= 0 and <= DropRule.DirectUs;

    private static Observation Open(Observation record) => record with
    {
        PktVerdict = record.PktVerdict == (byte)LinkVerdict.Linked ? (byte)LinkVerdict.Open : record.PktVerdict,
        PktOwnerSeq = null, LootOwnerTrackId = null
    };
}
