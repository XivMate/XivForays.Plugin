using System;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Which fight of Delubrum Reginae was won last. The server marks the step as done (director message 0x80000016, step, 1)
/// and the game then says that the arena is no longer sealed (LogMessage 2014, place). An arena that opens without the
/// mark was not won and pays nothing.
/// </summary>
internal sealed class DelubrumFights
{
    public const uint SealedRow = 2013, UnsealedRow = 2014;
    // Recorded: 7 to 12 ms.
    private const long MarkUs = 1_000_000;

    private readonly object gate = new();
    private Guid visit;
    private (uint Place, long TickUs)? ended;
    private long? markUs;

    public static bool IsWin(uint category, uint a1, uint a2, uint a4) =>
        category == 109 && (a1 & 0xFFFF0000) == 0x80040000 && a2 == 0x80000016 && a4 == 1;

    public void Won(Guid current, long tickUs)
    {
        lock (gate)
        {
            Follow(current);
            markUs = tickUs;
        }
    }

    public void Row(Guid current, uint row, uint place, long tickUs)
    {
        lock (gate)
        {
            Follow(current);
            if (row == SealedRow)
                (ended, markUs) = (null, null);
            else if (row == UnsealedRow)
                ended = place > 0 ? (place, tickUs) : null;
        }
    }

    /// <summary>The won fight whose coffer can be open now: none before the first win, or once the next arena is sealed.</summary>
    public (uint Place, long TickUs)? Last(Guid current)
    {
        lock (gate)
            return visit == current && ended is { } end && markUs is { } mark && Math.Abs(mark - end.TickUs) <= MarkUs ? end : null;
    }

    private void Follow(Guid current)
    {
        if (visit != current)
            (visit, ended, markUs) = (current, null, null);
    }
}

/// <summary>
/// Items of Delubrum Reginae (936, 937), never by time since a kill. An item with an award packet belongs to an enemy only
/// straight behind that enemy's death. The item rows of a fight's coffer come without an award packet and belong to the
/// fight won last. Everything else stays open.
/// </summary>
internal static class DelubrumLoot
{
    // An award that waited for its line longer than the pairing allows still shows that no coffer paid.
    private const long AwardUs = 5_000_000;
    // Mettle is paid with the end of the fight, not from its coffer. Recorded: 0.06 ms behind it.
    private const long MettleUs = 1_000_000;

    /// <summary>A mettle gain: a kind 23 record of its own, of the fight won within the second before it, else without a source.</summary>
    public static Observation Mettle(Observation context, uint amount, int[][]? buffs, long tickUs, DelubrumFights fights)
    {
        var raw = context with
        {
            Kind = ObservationKind.Notice, NoticeRow = LogNotices.MettleRow, NoticeParams = [0, checked((int)amount), 0]
        };
        return fights.Last(context.VisitId) is { } fight && tickUs - fight.TickUs is >= 0 and <= MettleUs
            ? raw with
            {
                MettleGain = amount, MettleBuffs = buffs, LootSource = (byte)LootSource.Fight,
                FightPlaceId = fight.Place, FightEndAgeMs = (tickUs - fight.TickUs) / 1000
            }
            : raw;
    }

    public static Observation Stamp(Observation record, uint? row, long? tickUs, PacketLedger ledger, DelubrumFights fights,
        Func<Observation, Guid?> ownerTrack)
    {
        var open = record with { LootSource = (byte)LootSource.NotKnown };
        if (row is not { } item || tickUs is not { } tick || !LogNotices.IsKillDropRow(item) || record.GameId is not { } id)
            return open;
        var result = open;
        return ledger.Guard(() =>
        {
            if (ledger.PathState != PacketPath.On) return;
            var stamped = PacketLootRecords.StampRow(open, item, checked((int)id), tick, ledger, ownerTrack);
            if (stamped.PktSeq != null)
                result = Straight(stamped, ledger) ? stamped with { LootSource = (byte)LootSource.Enemy } : Open(stamped);
            else if (!ledger.Entries.Any(e => e.Category == 517 && (e.A2 == id || e.A3 == id) && tick - e.TickUs is >= 0 and <= AwardUs) &&
                     fights.Last(record.VisitId) is { } fight && tick >= fight.TickUs)
                result = stamped with
                {
                    LootSource = (byte)LootSource.Fight, FightPlaceId = fight.Place, FightEndAgeMs = (tick - fight.TickUs) / 1000
                };
            else
                result = stamped;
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
