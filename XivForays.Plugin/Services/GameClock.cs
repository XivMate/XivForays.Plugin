using System;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

internal static unsafe class GameClock
{
    /// <summary><see cref="ServerClock.OffsetMs"/> now. Framework thread only. Null when it cannot be read.</summary>
    public static int? ServerOffsetMs()
    {
        var framework = Framework.Instance();
        return framework == null ? null
            : ServerClock.OffsetMs(framework->ClientTime.EorzeaTime, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    /// <summary>
    /// <see cref="Core.PartyKey"/> of the own party. The day is the server's, so all members agree on it. Reads the party's own
    /// number and size, no member. Null when either or the server's time cannot be read.
    /// </summary>
    public static long? PartyKey(IPartyList party, int? serverOffsetMs)
    {
        try
        {
            return serverOffsetMs is { } offset
                ? Core.PartyKey.Of(party.PartyId, party.Length, (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + offset) / 1000)
                : null;
        }
        catch (Exception) { return null; }
    }
}
