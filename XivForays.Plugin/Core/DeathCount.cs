using System;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// How many enemy death packets reached the plugin in this visit, counted before any of them is recorded. Fewer kind 36 records
/// than this means some were lost on the way. Only a complete set can show that an enemy did not die.
/// </summary>
internal sealed class DeathCount
{
    private readonly object gate = new();
    private Guid visit;
    private int count;

    public void Seen(Guid current)
    {
        lock (gate)
        {
            if (visit != current)
                (visit, count) = (current, 0);
            count++;
        }
    }

    public int For(Guid current)
    {
        lock (gate)
            return visit == current ? count : 0;
    }
}
