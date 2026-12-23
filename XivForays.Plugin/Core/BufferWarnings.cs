using System;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>One warning budget across all three backlogs, including concurrent diagnostic writers.</summary>
internal sealed class BufferWarnings(Action<string> write, Func<long>? clock = null)
{
    private readonly object gate = new();
    private long nextMs;

    public void Dropped(string buffer)
    {
        lock (gate)
        {
            var now = clock?.Invoke() ?? Environment.TickCount64;
            if (now < nextMs)
                return;
            nextMs = now + 60_000;
        }

        try { write($"XivForays dropped the oldest entry from {buffer}."); }
        catch (Exception) { } // Diagnostics must not interrupt capture.
    }
}
