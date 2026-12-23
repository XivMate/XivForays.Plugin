using System;
using System.Collections.Generic;
using System.Threading;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Release the recording lease first, then unwind only resources acquired during load.</summary>
internal sealed class PluginLifetime(Action releaseLease, Action<string> warn) : IDisposable
{
    private readonly Stack<Action> stops = new();
    private int disposed;

    public bool IsDisposed => Volatile.Read(ref disposed) != 0;

    public void OnStop(Action stop) => stops.Push(stop);

    public void Start(Action start)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        try { start(); }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        TryStop(releaseLease, warn);
        while (stops.TryPop(out var stop))
            TryStop(stop, warn);
    }

    public static void TryStop(Action stop, Action<string> warn)
    {
        try { stop(); }
        catch (Exception ex)
        {
            try { warn($"XivForays cleanup failed ({ex.GetType().Name})."); }
            catch (Exception) { } // Preserve the original failure even when the logger is unavailable.
        }
    }
}
