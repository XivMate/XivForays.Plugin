using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Diagnostic only (job 1508P): does a same-item bag gain (containers 0 to 3) come within <see cref="WindowMs"/> of an item
/// loot row, before or after it? Counts rows checked and rows confirmed. Never changes a record and is never uploaded.
/// </summary>
internal sealed class LootInventoryCheck
{
    public const long WindowMs = 500;
    private const int Keep = 64;
    private readonly List<(uint Item, long At, bool Confirmed)> rows = [];
    private readonly List<(uint Item, long At)> gains = [];

    public int Checked { get; private set; }
    public int Confirmed { get; private set; }

    private static uint Base(uint id) => id % 500_000;

    public void NoteRow(uint item, long monoMs)
    {
        Prune(monoMs);
        item = Base(item);
        Checked++;
        var confirmed = gains.Exists(g => g.Item == item && monoMs - g.At <= WindowMs);
        if (confirmed)
            Confirmed++;
        rows.Add((item, monoMs, confirmed));
        if (rows.Count > Keep)
            rows.RemoveAt(0);
    }

    /// <summary>A bag stack that grew (or a new stack) for this item.</summary>
    public void NoteGain(uint item, long monoMs)
    {
        Prune(monoMs);
        item = Base(item);
        gains.Add((item, monoMs));
        if (gains.Count > Keep)
            gains.RemoveAt(0);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Confirmed || row.Item != item || monoMs - row.At > WindowMs)
                continue;
            rows[i] = row with { Confirmed = true };
            Confirmed++;
            return;
        }
    }

    private void Prune(long monoMs)
    {
        rows.RemoveAll(r => monoMs - r.At > WindowMs);
        gains.RemoveAll(g => monoMs - g.At > WindowMs);
    }

    public void Clear()
    {
        rows.Clear();
        gains.Clear();
    }
}
