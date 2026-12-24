using System;
using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Every own item or currency award the game announces has to end as a record or as a counted reason why not. The heartbeat carries
/// the counts, so a loss shows without a second source. Counts only: no item, no kill, nobody's number.
/// </summary>
internal sealed class AwardCheck
{
    /// <summary>An award whose line did not arrive in this time never reached the plugin.</summary>
    public const long LineMs = 3_000;

    private readonly object gate = new();
    private readonly List<(uint Row, long AtMs)> open = [];
    private (Guid Visit, int Version) scope;
    private int came, stored, unread, refused;

    /// <summary>The award messages that make a pickup record.</summary>
    public static bool Counts(uint territory, uint category, uint row) => category == 517 &&
        (LogNotices.IsKillDropRow(row) || ForayZones.IsBozjaField(territory) && row == BozjaPickups.ClusterRow ||
         ForayZones.IsOccultCrescent(territory) && LogNotices.IsOccultPayRow(row));

    /// <summary>The message came. Asked before any other gate of the recording.</summary>
    public void Came(Guid visit, int version, uint row, long nowMs)
    {
        lock (gate)
        {
            Follow(visit, version);
            came++;
            open.Add((row, nowMs));
        }
    }

    /// <summary>Its line was read, so a record is on its way.</summary>
    public void Read(uint row, long nowMs)
    {
        lock (gate)
        {
            Expire(nowMs);
            var at = open.FindIndex(o => o.Row == row);
            if (at >= 0) open.RemoveAt(at);
        }
    }

    /// <summary>A pickup record was handed to the upload queue, or the queue did not take it.</summary>
    public void Sent(Guid visit, bool taken)
    {
        lock (gate)
        {
            if (visit != scope.Visit) return;
            if (taken) stored++;
            else refused++;
        }
    }

    /// <summary>
    /// Of this visit: [came, stored, line never read, record not taken]. What is missing in the sum is still held, for a second or
    /// two. Null before the first award.
    /// </summary>
    public int[]? For(Guid visit, int version, long nowMs)
    {
        lock (gate)
        {
            Follow(visit, version);
            Expire(nowMs);
            return came == 0 ? null : [came, stored, unread, refused];
        }
    }

    private void Expire(long nowMs) => unread += open.RemoveAll(o => nowMs - o.AtMs > LineMs);

    private void Follow(Guid visit, int version)
    {
        if (scope == (visit, version)) return;
        scope = (visit, version);
        open.Clear();
        came = stored = unread = refused = 0;
    }
}
