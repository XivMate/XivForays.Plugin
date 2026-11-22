using System.Threading;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The zone server id from the last zone-in packet (job 2318S): the first two bytes of InitZone, then the territory id,
/// read by Services.ZoneServerHook (dev builds only, XIVFORAYS_DEV). Players in the same instance are expected to see
/// the same number (EurekaHelper's "Server ID"); a two-client test must confirm it per instance before release builds
/// get the hook (docs/INSTANCE_MATCHING.md). A server number, not a person. Pure and thread safe.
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

    public static void Clear() => Interlocked.Exchange(ref packed, 0);
}
