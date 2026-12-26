#if XIVFORAYS_ROUTE
using System;
using System.Threading;
using System.Threading.Tasks;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The list of the zone from the server, pack-&lt;zone&gt;.json beside the coverage files (docs/SIGNS.md): asked for on entering and then
/// every three minutes, anonymously. A file that is missing or broken and a request that fails change nothing and are not retried
/// any sooner; the last good list stays. Framework thread only, the request runs on the thread pool.
/// Nothing uses it yet: the files aren't on the server.
/// </summary>
internal sealed class PackFeed(ICoverageFetcher fetcher, string baseUrl = CoverageFeed.DefaultBaseUrl)
{
    private Task<CoverageResponse>? inFlight;
    private CancellationTokenSource? cancel;
    private uint zone;
    private string? etag;
    private string? lastModified;
    private long nextCheckMs;

    /// <summary>The last good list of the current zone, or null.</summary>
    public HudPack? Pack { get; private set; }

    public void Tick(long nowMs, uint territory)
    {
        if (territory != zone)
        {
            Stop();
            zone = territory;
        }

        if (inFlight is { IsCompleted: true } done)
        {
            inFlight = null;
            cancel?.Dispose();
            cancel = null;
            if (done.IsCompletedSuccessfully)
                Take(done.Result);
            else
                _ = done.Exception;
        }

        if (inFlight != null || nowMs < nextCheckMs || CoverageFeed.ZoneName(zone) is not { } name)
            return;
        nextCheckMs = nowMs + CoverageFeed.PollMs;
        cancel = new CancellationTokenSource();
        var (url, tag, modified, token) = (baseUrl + "pack-" + name + ".json", etag, lastModified, cancel.Token);
        inFlight = Task.Run(() => fetcher.Get(url, tag, modified, token));
    }

    /// <summary>Leaving the zone, or the overlay off.</summary>
    public void Stop()
    {
        cancel?.Cancel();
        cancel = null;
        inFlight = null;
        zone = 0;
        etag = lastModified = null;
        nextCheckMs = 0;
        Pack = null;
    }

    private void Take(CoverageResponse response)
    {
        if (response.Status != 200 || response.Body is not { } body || HudPack.Read(body, zone, out _) is not { } read)
            return;
        Pack = read;
        etag = response.ETag;
        lastModified = response.LastModified;
    }

    /// <summary>Tests: waits for the request that is out.</summary>
    internal bool WaitForCompletion(int timeoutMs)
    {
        try
        {
            return inFlight?.Wait(timeoutMs) ?? false;
        }
        catch (AggregateException)
        {
            return true;
        }
    }
}
#endif
