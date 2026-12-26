using System;
using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Which map markers are shown when there are more than the limit: the nearest to the player. A marker that is shown stays
/// until another one is clearly nearer, so nothing flickers while the player walks. Reuses its buffers.
/// </summary>
internal sealed class NearestChoice
{
    /// <summary>A shown marker counts as this much nearer than it is.</summary>
    public const float KeepYalms = 15f;

    private HashSet<int> shown = new(), next = new();
    private readonly HashSet<int> chosen = new();
    private float[] ranks = new float[64];
    private (int Index, int Key)[] items = new (int, int)[64];
    private int count;

    public void Begin() => count = 0;

    /// <param name="key">The same for the same place from one frame to the next.</param>
    public void Add(int index, int key, float yalms)
    {
        if (count == ranks.Length)
        {
            Array.Resize(ref ranks, count * 2);
            Array.Resize(ref items, count * 2);
        }

        ranks[count] = shown.Contains(key) ? yalms - KeepYalms : yalms;
        items[count++] = (index, key);
    }

    public void Take(int limit)
    {
        Array.Sort(ranks, items, 0, count);
        chosen.Clear();
        next.Clear();
        for (var i = 0; i < Math.Min(limit, count); i++)
        {
            chosen.Add(items[i].Index);
            next.Add(items[i].Key);
        }

        (shown, next) = (next, shown);
    }

    public bool Has(int index) => chosen.Contains(index);
}
