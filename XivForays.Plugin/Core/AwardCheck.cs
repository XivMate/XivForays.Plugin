using System;
using System.Collections.Generic;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Every own item or currency award the game announces has to end as a record or as a counted reason why not. The heartbeat carries
/// the counts, so a loss shows without a second source. Counts only: no item, no kill, nobody's number.
/// </summary>
internal sealed class AwardCheck
{
    /// <summary>An award whose line did not arrive in this time never reached the plugin.</summary>
    public const long LineMs = 3_000;

    private sealed class Tally(Guid visit)
    {
        public readonly Guid Visit = visit;
        public readonly List<(uint Row, long AtMs)> Open = [];
        public int Came, Stored, Unread, Refused;
        public int[]? Counts => Came == 0 ? null : [Came, Stored, Unread, Refused];
    }

    private readonly object gate = new();
    private int version;
    private Tally now = new(Guid.Empty);
    private Tally? left;

    /// <summary>The award messages that make a pickup record.</summary>
    public static bool Counts(uint territory, uint category, uint row) => category == 517 &&
        (LogNotices.IsKillDropRow(row) || ForayZones.IsBozjaField(territory) && row == BozjaPickups.ClusterRow ||
         ForayZones.IsOccultCrescent(territory) && LogNotices.IsOccultPayRow(row));

    /// <summary>
    /// The message of an own mettle gain (Bozja) or elemental EXP gain (Eureka): a director step with the amount. Without an amount
    /// nothing was gained. All 6 mettle gains of 23 and 24 Dec 2026 in the raw files were this one, and no other had an amount.
    /// </summary>
    public static bool IsGain(uint territory, uint category, uint a1, uint a2, uint a5) =>
        category == 109 && a1 >> 16 == 0x8004 && a2 == 0x80000010 && (int)a5 > 0 &&
        (ForayZones.IsEureka(territory) || ForayZones.IsBozjaField(territory) || ForayZones.IsDelubrum(territory));

    public static bool IsGainRow(uint row) => row is LogNotices.MettleRow or FieldworkRows.ExpGainRow;

    /// <summary>The record that holds such a gain. Mettle is on the pickup of the same payout, or has a record of its own.</summary>
    public static bool IsGain(Observation record) => record.Kind switch
    {
        ObservationKind.Loot => record.MettleGain != null,
        ObservationKind.Notice => record.NoticeRow == LogNotices.MettleRow,
        ObservationKind.ElementalExp => record is { NoticeRow: FieldworkRows.ExpGainRow, ExpAmount: > 0 },
        _ => false
    };

    /// <summary>The message came. Asked before any other gate of the recording.</summary>
    public void Came(Guid visit, int recording, uint row, long nowMs)
    {
        lock (gate)
        {
            Follow(visit, recording);
            now.Came++;
            now.Open.Add((row, nowMs));
        }
    }

    /// <summary>Its line was read, so a record is on its way.</summary>
    public void Read(uint row, long nowMs)
    {
        lock (gate)
        {
            Expire(nowMs);
            var at = now.Open.FindIndex(o => o.Row == row);
            if (at >= 0) now.Open.RemoveAt(at);
        }
    }

    /// <summary>A record was handed to the upload queue, or the queue did not take it.</summary>
    public void Sent(Guid visit, bool taken)
    {
        lock (gate)
        {
            if (Of(visit) is not { } tally) return;
            if (taken) tally.Stored++;
            else tally.Refused++;
        }
    }

    /// <summary>
    /// Of this visit: [came, stored, line never read, record not taken]. What is missing in the sum is still held, for a second or
    /// two. Null before the first award.
    /// </summary>
    public int[]? For(Guid visit, int recording, long nowMs)
    {
        lock (gate)
        {
            Follow(visit, recording);
            Expire(nowMs);
            return now.Counts;
        }
    }

    /// <summary>The same for a visit that is over, or ends now: a line that has not come does not come any more.</summary>
    public int[]? Last(Guid visit)
    {
        lock (gate)
        {
            if (Of(visit) is not { } tally) return null;
            tally.Unread += tally.Open.Count;
            tally.Open.Clear();
            return tally.Counts;
        }
    }

    private Tally? Of(Guid visit) => now.Visit == visit ? now : left?.Visit == visit ? left : null;

    private void Expire(long nowMs) => now.Unread += now.Open.RemoveAll(o => nowMs - o.AtMs > LineMs);

    private void Follow(Guid visit, int recording)
    {
        if (now.Visit == visit && version == recording) return;
        if (now.Visit != visit) left = now;
        (now, version) = (new Tally(visit), recording);
    }
}
