using System;
using System.Threading;
using System.Threading.Tasks;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Something read once off the game thread. A failed read is tried again after a minute, then ever more slowly up to half an
/// hour, and warned about once. Used on the game thread only.
/// </summary>
internal sealed class BackgroundLoad<T>(Func<CancellationToken, T> load, Action<Exception> failed) where T : class
{
    public const long FirstRetryMs = 60_000, MaxRetryMs = 30 * 60_000;

    private CancellationTokenSource? stop;
    private Task<T>? task;
    private long retryMs = FirstRetryMs;
    private long? retryAtMs;
    private bool told;

    /// <summary>The result, or null while there is none. Starts the read, and starts it again when a failed one is due.</summary>
    public T? Get(long nowMs)
    {
        if (task is { IsCompletedSuccessfully: true } done)
            return done.Result;
        if (task is { IsCompleted: true } bad)
        {
            if (retryAtMs == null)
            {
                retryAtMs = nowMs + retryMs;
                retryMs = Math.Min(2 * retryMs, MaxRetryMs);
                if (bad.Exception is { } error && !told)
                {
                    told = true;
                    failed(error.InnerException ?? error);
                }
            }
            if (nowMs < retryAtMs)
                return null;
            task = null;
        }
        if (task == null)
        {
            retryAtMs = null;
            var token = (stop = new CancellationTokenSource()).Token;
            task = Task.Run(() => load(token), token);
        }
        return null;
    }

    /// <summary>Ends a running read. The next <see cref="Get"/> starts afresh, a finished result stays.</summary>
    public void Stop()
    {
        stop?.Cancel();
        if (task is not { IsCompletedSuccessfully: true })
            (task, retryAtMs, retryMs) = (null, null, FirstRetryMs);
    }
}
