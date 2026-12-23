using System.Globalization;
using System.Threading;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Numbers only, for the Debug tab (job 0022L-2): how many loot channel chat lines reached the plugin, how many it took as an
/// item or gil pickup, and how many it refused. Display only: never uploaded, never written to a file, no text and no ids.
/// </summary>
internal static class LootCounters
{
    private static long seen, taken, refused, notOwn, rowTaken, rowPaired, chatPaired, rowAfterChatGone;
    private static readonly LootInventoryCheck inventory = new();
    private static readonly object inventoryGate = new();

    public static void Seen() => Interlocked.Increment(ref seen);
    public static void Taken() => Interlocked.Increment(ref taken);
    public static void Refused() => Interlocked.Increment(ref refused);

    /// <summary>A refused loot line that the game did not mark as the local player's own (job 1432L: tells a source-tag
    /// refusal apart from a text refusal in the field). Counted inside refused as well.</summary>
    public static void RefusedNotOwn()
    {
        Interlocked.Increment(ref refused);
        Interlocked.Increment(ref notOwn);
    }

    /// <summary>An item row that made a record (job 1508P).</summary>
    public static void RowTaken() => Interlocked.Increment(ref rowTaken);

    /// <summary>An item row whose pickup the chat line had already recorded.</summary>
    public static void RowPaired() => Interlocked.Increment(ref rowPaired);

    /// <summary>An item row whose chat line came first but whose record had already left the burst hold (no enrichment possible).</summary>
    public static void RowAfterChatGone() => Interlocked.Increment(ref rowAfterChatGone);

    /// <summary>A chat line whose pickup the item row had already recorded.</summary>
    public static void ChatPaired() => Interlocked.Increment(ref chatPaired);

    private static long enemy, enemyGroup, skirmish, engagement, unknown, clusters, fragments;

    internal static DebugSummary.Drops BozjaDrops()
    {
        var clusterCount = Interlocked.Read(ref clusters);
        var fragmentCount = Interlocked.Read(ref fragments);
        var total = Interlocked.Read(ref enemy) + Interlocked.Read(ref enemyGroup) + Interlocked.Read(ref skirmish) +
                    Interlocked.Read(ref engagement) + Interlocked.Read(ref unknown);
        return new(clusterCount, fragmentCount, total - clusterCount - fragmentCount);
    }

    /// <summary>A finished loot record of the Bozjan Southern Front or Zadnor: what gave it.</summary>
    public static void BozjaRecord(Models.Observation record, bool fragment)
    {
        if (record.LootSource is not { } source)
            return;
        switch ((LootSource)source)
        {
            case LootSource.Enemy when record.PktVerdict == (byte)LinkVerdict.Linked: Interlocked.Increment(ref enemy); break;
            case LootSource.Enemy: Interlocked.Increment(ref enemyGroup); break;
            case LootSource.Skirmish: Interlocked.Increment(ref skirmish); break;
            case LootSource.CriticalEngagement: Interlocked.Increment(ref engagement); break;
            default: Interlocked.Increment(ref unknown); break;
        }
        if (record.NoticeRow == BozjaPickups.ClusterRow)
            Interlocked.Increment(ref clusters);
        else if (fragment)
            Interlocked.Increment(ref fragments);
    }

    public static string BozjaLine() => string.Create(CultureInfo.InvariantCulture,
        $"Bozja drops: one enemy {Interlocked.Read(ref enemy)}, several enemies at once {Interlocked.Read(ref enemyGroup)}, skirmish {Interlocked.Read(ref skirmish)}, critical engagement {Interlocked.Read(ref engagement)}, not known {Interlocked.Read(ref unknown)} (cluster pickups {Interlocked.Read(ref clusters)})");

    public static void InventoryRow(uint item, long monoMs) { lock (inventoryGate) inventory.NoteRow(item, monoMs); }
    public static void InventoryGain(uint item, long monoMs) { lock (inventoryGate) inventory.NoteGain(item, monoMs); }

    public static string RowsLine()
    {
        int confirmed, total;
        lock (inventoryGate) { confirmed = inventory.Confirmed; total = inventory.Checked; }
        return string.Create(CultureInfo.InvariantCulture,
            $"Loot rows: taken {Interlocked.Read(ref rowTaken) + Interlocked.Read(ref rowPaired)}, paired with chat {Interlocked.Read(ref rowPaired) + Interlocked.Read(ref chatPaired)}, confirmed by inventory {confirmed} of {total}, row after chat, record gone {Interlocked.Read(ref rowAfterChatGone)}");
    }

    public static string Line() => string.Create(CultureInfo.InvariantCulture,
        $"Loot chat lines: seen {Interlocked.Read(ref seen)}, taken {Interlocked.Read(ref taken)}, refused {Interlocked.Read(ref refused)} (not own {Interlocked.Read(ref notOwn)})");
}
