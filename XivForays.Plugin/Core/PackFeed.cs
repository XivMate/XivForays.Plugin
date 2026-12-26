using System;
using System.Threading;
using System.Threading.Tasks;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The list of the zone from the server, pack-&lt;zone&gt;.json beside the coverage files (docs/SIGNS.md): asked for on entering
/// and then every three minutes, anonymously. After a failure it tries again after 15 seconds, then less and less often. A file
/// that is missing or broken changes nothing: the last good list stays. Framework thread only; the request and the reading run
/// on the thread pool.
/// </summary>
internal sealed class PackFeed(ICoverageFetcher fetcher, string baseUrl = CoverageFeed.DefaultBaseUrl)
{
    private sealed record Answer(CoverageResponse Response, HudPack? Pack, string Error);

    private Task<Answer>? inFlight;
    private CancellationTokenSource? cancel;
    private uint zone;
    private string? etag;
    private string? lastModified;
    private long nextCheckMs;
    private int failures;

    /// <summary>The last good list of the current zone, or null.</summary>
    public HudPack? Pack { get; private set; }

    /// <summary>Why the last check brought no list, or "".</summary>
    public string Error { get; private set; } = "";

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
                Take(done.Result, nowMs);
        }

        if (inFlight != null || nowMs < nextCheckMs || CoverageFeed.ZoneName(zone) is not { } name)
            return;
        nextCheckMs = nowMs + CoverageFeed.PollMs;
        cancel = new CancellationTokenSource();
        var (url, tag, modified, expected, token) = (baseUrl + "pack-" + name + ".json", etag, lastModified, zone, cancel.Token);
        inFlight = Task.Run(() => Ask(url, tag, modified, expected, token));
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
        failures = 0;
        Pack = null;
        Error = "";
    }

    private async Task<Answer> Ask(string url, string? tag, string? modified, uint expected, CancellationToken token)
    {
        try
        {
            var response = await fetcher.Get(url, tag, modified, token).ConfigureAwait(false);
            if (response.Status == 304)
                return new Answer(response, null, "");
            if (response.Status != 200 || response.Body is not { } body)
                return new Answer(response, null, response.Status switch { 0 => "offline", 404 => "not there yet", _ => "HTTP " + response.Status });
            var read = HudPack.Read(body, expected, out var error);
            return new Answer(response, read, error);
        }
        catch (Exception)
        {
            return new Answer(default, null, "offline"); // Also when it was cancelled: then nobody looks at it.
        }
    }

    private void Take(Answer answer, long nowMs)
    {
        Error = answer.Error;
        if (Error.Length > 0)
        {
            nextCheckMs = nowMs + CoverageFeed.RetryMs[Math.Min(failures++, CoverageFeed.RetryMs.Length - 1)];
            return;
        }

        failures = 0;
        if (answer.Pack == null)
            return; // Not changed.
        Pack = answer.Pack;
        etag = answer.Response.ETag;
        lastModified = answer.Response.LastModified;
    }

    /// <summary>Tests: waits for the request that is out.</summary>
    internal bool WaitForCompletion(int timeoutMs) => inFlight?.Wait(timeoutMs) ?? false;
}
