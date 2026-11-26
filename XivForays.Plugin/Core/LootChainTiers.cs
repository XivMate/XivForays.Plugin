using System;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static class LootChainTiers
{
    public static bool? Crossed(uint? killChain, uint? receiptChain) =>
        killChain is { } kill && receiptChain is { } receipt && Tier(kill) != Tier(receipt) ? true : null;

    private static uint Tier(uint number) => Math.Min(number / 10, 3u);
}
