using System;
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
}
