using System.Threading;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Last permitted ZoneInitPacket.ServerId, scoped to its TerritoryTypeId. Instance uniqueness
/// still needs the two-client check in docs/INSTANCE_MATCHING.md.
/// </summary>
internal static class ZoneServer
{
    // (serverId << 16 | zoneId) + 1, 0 = nothing seen.
    private static long packed;

    /// <summary>Called by the hook on the game thread for every zone-in packet.</summary>
    public static void Note(ushort serverId, ushort zoneId) => Interlocked.Exchange(ref packed, ((long)serverId << 16 | zoneId) + 1);

    /// <summary>The server id for this territory: null when none was seen, it was 0, or the last zone-in was another territory.</summary>
    public static ushort? For(uint territory)
    {
        var p = Interlocked.Read(ref packed);
        if (p == 0)
            return null;
        p -= 1;
        var zone = (ushort)(p & 0xFFFF);
        var server = (ushort)(p >> 16);
        return zone == territory && server != 0 ? server : null;
    }

    // The client's current territory can still be the old one during a transfer.
    public static void Retain(UploadScope scope)
    {
        var p = Interlocked.Read(ref packed);
        if (p != 0 && !scope.Allows((uint)((p - 1) & 0xFFFF)))
            Interlocked.CompareExchange(ref packed, 0, p);
    }

    public static void Clear() => Interlocked.Exchange(ref packed, 0);
}
