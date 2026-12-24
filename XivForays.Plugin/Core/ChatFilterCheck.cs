namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// API 15 exposes LogTabFilter0 to LogTabFilter3 as integers without a channel mapping.
/// LogFilterConfig exposes no channel flags. Instead, compare local awards and kills with
/// incoming notices on the framework thread. Silence can also mean a missed callback.
/// This checks channel activity, not individual drops. One notice clears a whole burst.
/// </summary>
internal sealed class ChatFilterCheck
{
    internal const long WindowMs = 3_000;

    internal readonly record struct Status(bool? LootHidden, bool? DefeatHidden)
    {
        internal string? Warning => (LootHidden, DefeatHidden) switch
        {
            (true, true) => "Loot and defeat lines are missing. Enable item and defeat messages in Character Configuration > Log Filters.",
            (true, _) => "Loot lines are missing. Enable item messages in Character Configuration > Log Filters or drops may go unrecorded.",
            (_, true) => "Defeat lines are missing. Enable defeat messages in Character Configuration > Log Filters or kills may go unrecorded.",
            _ => null
        };
    }

    private sealed class Channel
    {
        private long? pendingSince;
        private bool heard;

        // The packet hook runs before the game can raise a synchronous notice.
        // A stream of packets must not keep pushing the deadline back.
        internal void Expect(long nowMs) => pendingSince ??= nowMs;

        internal void Notice()
        {
            heard = true;
            pendingSince = null;
        }

        internal bool? Silent(long nowMs) =>
            pendingSince is { } start && nowMs - start >= WindowMs ? true : heard ? false : null;
    }

    private readonly Channel loot = new();
    private readonly Channel defeat = new();

    internal void Packet(uint category, uint entity, uint firstArgument, uint local, long nowMs, bool loading = false)
    {
        // Chat lines are not read while the screen loads, so none is expected.
        if (loading || local is 0 or 0xE0000000)
            return;
        if (category == 517 && entity == local &&
            (LogNotices.IsKillDropRow(firstArgument) || firstArgument == BozjaPickups.ClusterRow))
            loot.Expect(nowMs);
        else if (category == 6 && entity >> 28 == 4 && firstArgument == local)
            defeat.Expect(nowMs);
    }

    internal void LootNotice() => loot.Notice();

    internal void DefeatNotice(uint row, byte by)
    {
        if (row == LogNotices.DefeatRow && by == (byte)ObjectCategory.Self)
            defeat.Notice();
    }

    internal Status Read(long nowMs) => new(loot.Silent(nowMs), defeat.Silent(nowMs));
}
