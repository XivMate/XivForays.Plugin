using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>One anonymous GET of a public coverage file. Status 0 = no answer (offline, timeout, DNS ...).</summary>
internal readonly record struct CoverageResponse(int Status, byte[]? Body, string? ETag, string? LastModified);

/// <summary>Does the HTTP request. The plugin's implementation is anonymous: no API key, no cookies.</summary>
internal interface ICoverageFetcher
{
    Task<CoverageResponse> Get(string url, string? etag, string? lastModified, CancellationToken cancellationToken);
}

/// <summary>The last good file of a zone, kept in memory (validated public coverage and its validators only).</summary>
internal interface ICoverageStore
{
    (byte[] Body, string? ETag, string? LastModified)? Load(string zone);
    void Save(string zone, byte[] body, string? etag, string? lastModified);

    static byte[]? ReadBounded(Stream stream, int limit)
    {
        var length = stream.Length;
        if (length > limit)
            return null;
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        return stream.ReadByte() < 0 ? bytes : null;
    }
}

/// <summary>Where the feed stands, for the overlay window.</summary>
internal enum CoverageFeedState : byte
{
    /// <summary>Not in a supported zone, or the overlay is off.</summary>
    Idle,
    /// <summary>Waiting for the first answer, no cache.</summary>
    Loading,
#if XIVFORAYS_DEV
    LocalDev,
#endif
    /// <summary>The last check succeeded (200 or 304).</summary>
    Fresh,
    /// <summary>A last good file is available, but the current check is pending or failed.</summary>
    OfflineCached,
    /// <summary>The last check failed and there is no good file: global coverage unavailable.</summary>
    Unavailable,
    /// <summary>The field is supported but its catalogue has not been published.</summary>
    NoCatalogue
}

/// <summary>
/// The per-zone coverage download: last-good cache, ETag / If-None-Match (If-Modified-Since as fallback), a check at once on
/// entering a zone, again 45 and 90 seconds later, then a poll about every minute with jitter (the list can set another pace, HudPack.PollMs), one request in flight,
/// increasing retry delays, cancellation on zone change and disable, and late answers of a previous zone or request dropped. <see cref="Tick"/> and <see cref="Stop"/> run on
/// the framework thread; the request and the parse run on the thread pool and hand back a finished snapshot.
/// </summary>
internal sealed class CoverageFeed(ICoverageFetcher fetcher, ICoverageStore? store, string baseUrl = CoverageFeed.DefaultBaseUrl)
{
    public const string DefaultBaseUrl = "https://beta.xivforays.com/live/";
    public const long PollMs = 60_000;
    public const long PollJitterMs = 5_000;

    /// <summary>
    /// How long past one wait the Occult Crescent still shows a file after its last good check: the jitter, one check that
    /// fails (15 s), its second try (15 s later) and time for the answer. Any shorter and the dots blink before a late check.
    /// </summary>
    public const long HornGraceMs = 60_000;

    /// <summary>The wait between two checks, from the list of the zone. Framework thread.</summary>
    public long PaceMs { get; set; } = PollMs;

    private long waitingPaceMs = PollMs; // the pace the next check was set with

    public long HornKeepMs => Math.Max(PaceMs, waitingPaceMs) + HornGraceMs;

    /// <summary>Extra checks this long after entering a zone: a zone nobody played in gets its new file only then.</summary>
    internal static readonly long[] EarlyMs = [45_000, 90_000];
    internal static readonly long[] RetryMs = [15_000, 30_000, 60_000, 120_000, 180_000];

    private readonly object gate = new();
    private readonly Random random = new();
    private CancellationTokenSource? inFlight;
    private int generation;
    private uint territory;
    private string? zone;
    private string? etag;
    private string? lastModified;
    private long enteredMs;
    private long nextCheckMs;
    private int failures;
    private Completed? completed;

    /// <summary>The current zone's last good snapshot (null = none yet). Framework thread.</summary>
    public CoverageSnapshot? Snapshot { get; private set; }

    /// <summary>Keep the last good file for conditional requests even when the overlay needs live markers.</summary>
    public CoverageSnapshot? SnapshotForOverlay(long nowMs)
    {
        // The Occult Crescent shows live records rather than a catalogue that was not checked lately. One failed check
        // does not hide it, only its age does.
        if (ForayZones.IsOccultCrescent(territory) &&
            (LastCheckedMs is not { } at || nowMs - at > HornKeepMs))
            return null;
        return Snapshot;
    }

    public CoverageFeedState State { get; private set; } = CoverageFeedState.Idle;

    /// <summary>Monotonic ms of the last successful check (200 or 304), or null.</summary>
    public long? LastCheckedMs { get; private set; }

    /// <summary>The last failure reason ("offline", "HTTP 503", "wrong zone" ...), or "".</summary>
    public string LastError { get; private set; } = "";

    /// <summary>Requests started since creation (tests: the overlay off must start none).</summary>
    private int requestsStarted;
    public int RequestsStarted => Volatile.Read(ref requestsStarted);

#if XIVFORAYS_DEV
    // Only the plugin installs a file reader. Offline tests can supply an in-memory stream.
    internal Func<string, Stream?>? OpenLocal { get; init; }

    internal static Stream? OpenDevFile(string zone)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (root.Length == 0)
            return null;
        var path = Path.Combine(root, "XivForays", "dev-coverage", $"coverage-{zone}.json");
        return File.Exists(path) ? File.OpenRead(path) : null;
    }

    private CoverageSnapshot? ReadLocal(string slug, uint expected)
    {
        try
        {
            using var stream = OpenLocal?.Invoke(slug);
            return stream != null && ICoverageStore.ReadBounded(stream, CoverageParser.MaxBytes) is { } bytes
                ? CoverageParser.Parse(bytes, expected, out _) : null;
        }
        catch (Exception)
        {
            return null; // Missing, unreadable or being replaced. Use the normal feed.
        }
    }
#endif

    public bool Busy => inFlight != null;

    /// <summary>The coverage zone name of a supported field territory, or null.</summary>
    public static string? ZoneName(uint territory) => territory switch
    {
        ForayZones.EurekaAnemos => "anemos",
        ForayZones.EurekaPagos => "pagos",
        ForayZones.EurekaPyros => "pyros",
        ForayZones.EurekaHydatos => "hydatos",
        ForayZones.BozjanSouthernFront => "bozja",
        ForayZones.Zadnor => "zadnor",
        ForayZones.SouthHorn => "southhorn",
        ForayZones.NorthHorn => "northhorn",
        _ => null
    };

    /// <summary>
    /// Per overlay tick. <paramref name="supportedTerritory"/> is the territory when the player is on a supported field
    /// map, else 0 (unsupported zone or map layer: nothing is fetched and the snapshot is cleared).
    /// </summary>
    public void Tick(long nowMs, uint supportedTerritory)
    {
        if (supportedTerritory != territory)
            SwitchZone(supportedTerritory, nowMs);
        else
            ApplyCompleted(nowMs);
        if (zone == null || inFlight != null || nowMs < nextCheckMs)
            return;
        Start(nowMs);
    }

    /// <summary>The overlay was turned off or the plugin unloads: cancel and forget the zone.</summary>
    public void Stop()
    {
        lock (gate)
        {
            generation++;
            completed = null;
        }

        Cancel();
        territory = 0;
        zone = null;
        Snapshot = null;
        State = CoverageFeedState.Idle;
    }

    private void SwitchZone(uint next, long nowMs)
    {
        lock (gate)
        {
            generation++;
            completed = null;
        }

        Cancel();
        territory = next;
        zone = ZoneName(next);
        etag = null;
        lastModified = null;
        failures = 0;
        Snapshot = null;
        LastCheckedMs = null;
        PaceMs = waitingPaceMs = PollMs; // another zone, another list
        LastError = "";
        enteredMs = nowMs;
        nextCheckMs = nowMs;
        State = zone == null ? CoverageFeedState.Idle : CoverageFeedState.Loading;
        if (zone == null || store == null)
            return;

        // Only Tick publishes the result. Switching zones invalidates even a late read of the same zone.
        var cacheZone = zone;
        var cacheGeneration = generation;
        var source = new CancellationTokenSource();
        inFlight = source;
        _ = Task.Run(() =>
        {
            CoverageSnapshot? snapshot = null;
            string? tag = null, modified = null;
            try
            {
                if (!source.IsCancellationRequested && store.Load(cacheZone) is { } cached &&
                    !source.IsCancellationRequested)
                {
                    snapshot = CoverageParser.Parse(cached.Body, next, out _);
                    tag = cached.ETag;
                    modified = cached.LastModified;
                }
            }
            catch (Exception)
            {
                // A broken cache file is ignored; the download replaces it.
            }

            lock (gate)
                if (cacheGeneration == generation)
                    completed = new Completed(cacheGeneration, next, false, false, snapshot, tag, modified, "", Cache: true);
        });
    }

    private void Start(long nowMs)
    {
        var source = new CancellationTokenSource();
        inFlight = source;
        int requestGeneration;
        lock (gate)
            requestGeneration = generation;
        var requestTerritory = territory;
        var requestZone = zone!;
        var url = baseUrl + "coverage-" + requestZone + ".json";
        var sentEtag = Snapshot == null ? null : etag;
        var sentModified = Snapshot == null ? null : lastModified;
        _ = Task.Run(async () =>
        {
            Completed result;
            try
            {
#if XIVFORAYS_DEV
                if (ReadLocal(requestZone, requestTerritory) is { } local)
                    result = new Completed(requestGeneration, requestTerritory, true, false, local, null, null, "")
                        { Local = true };
                else
#endif
                {
                    source.Token.ThrowIfCancellationRequested();
                    Interlocked.Increment(ref requestsStarted);
                    var response = await fetcher.Get(url, sentEtag, sentModified, source.Token).ConfigureAwait(false);
                    result = Interpret(response, requestTerritory, requestZone, requestGeneration);
                }
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                result = new Completed(requestGeneration, requestTerritory, false, false, null, null, null, "offline");
            }

            lock (gate)
            {
                if (result.Generation == generation)
                    completed = result;
            }
        });
    }

    private Completed Interpret(CoverageResponse response, uint requestTerritory, string requestZone, int requestGeneration)
    {
        if (response.Status == 404 && ForayZones.IsLiveCatalogueField(requestTerritory))
            return new Completed(requestGeneration, requestTerritory, true, false, null, null, null, "", NoCatalogue: true);
        if (response.Status == 304)
            return new Completed(requestGeneration, requestTerritory, true, true, null, response.ETag, response.LastModified, "");
        if (response.Status != 200 || response.Body == null)
            return new Completed(requestGeneration, requestTerritory, false, false, null, null, null,
                response.Status == 0 ? "offline" : "HTTP " + response.Status);

        var snapshot = CoverageParser.Parse(response.Body, requestTerritory, out var error);
        if (snapshot == null)
            return new Completed(requestGeneration, requestTerritory, false, false, null, null, null, error);
        try
        {
            store?.Save(requestZone, response.Body, response.ETag, response.LastModified);
        }
        catch (Exception)
        {
            // The cache is a convenience only.
        }

        return new Completed(requestGeneration, requestTerritory, true, false, snapshot, response.ETag, response.LastModified, "");
    }

    private void ApplyCompleted(long nowMs)
    {
        Completed? done;
        lock (gate)
        {
            done = completed;
            completed = null;
            if (done != null && done.Generation != generation)
                done = null;
        }

        if (done == null)
            return;
        inFlight?.Dispose();
        inFlight = null;
        if (done.Territory != territory)
            return;

        if (done.Cache)
        {
            if (done.Snapshot != null)
            {
                Snapshot = done.Snapshot;
                etag = done.ETag;
                lastModified = done.LastModified;
                State = CoverageFeedState.OfflineCached;
            }
            // Keep the first check due so this tick starts the conditional request.
            return;
        }

#if XIVFORAYS_DEV
        if (State == CoverageFeedState.LocalDev && !done.Local)
            Snapshot = null;
#endif
        if (done.Ok)
        {
            if (done.Snapshot != null)
                Snapshot = done.Snapshot;
            if (done.ETag != null)
                etag = done.ETag;
            if (done.LastModified != null)
                lastModified = done.LastModified;
            if (done.NotModified && Snapshot == null)
            {
                // A 304 without a body to keep: ask again without validators.
                etag = null;
                lastModified = null;
                nextCheckMs = nowMs;
                return;
            }

            failures = 0;
            LastError = "";
            if (done.NoCatalogue)
                State = Snapshot == null ? CoverageFeedState.NoCatalogue : CoverageFeedState.OfflineCached;
            else
            {
                LastCheckedMs = nowMs;
                State = CoverageFeedState.Fresh;
#if XIVFORAYS_DEV
                if (done.Local)
                {
                    etag = lastModified = null;
                    State = CoverageFeedState.LocalDev;
                }
#endif
            }

            waitingPaceMs = PaceMs;
            nextCheckMs = NextCheck(nowMs, PaceMs + (long)(random.NextDouble() * PollJitterMs));
            return;
        }

        LastError = done.Error;
        State = Snapshot != null ? CoverageFeedState.OfflineCached : CoverageFeedState.Unavailable;
        nextCheckMs = NextCheck(nowMs, RetryMs[Math.Min(failures, RetryMs.Length - 1)]);
        failures++;
    }

    /// <summary>After the usual wait, or at the next early check of this visit when that comes first.</summary>
    private long NextCheck(long nowMs, long wait)
    {
        foreach (var early in EarlyMs)
            if (enteredMs + early > nowMs)
                return Math.Min(nowMs + wait, enteredMs + early);
        return nowMs + wait;
    }

    private void Cancel()
    {
        var source = inFlight;
        inFlight = null;
        if (source == null)
            return;
        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>Test hook: waits until the in-flight request handed back its result.</summary>
    internal bool WaitForCompletion(int timeoutMs)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < until)
        {
            lock (gate)
                if (completed != null)
                    return true;
            Thread.Sleep(5);
        }

        return false;
    }

    private sealed record Completed(int Generation, uint Territory, bool Ok, bool NotModified, CoverageSnapshot? Snapshot,
        string? ETag, string? LastModified, string Error, bool NoCatalogue = false, bool Cache = false)
    {
#if XIVFORAYS_DEV
        public bool Local { get; init; }
#endif
    }
}
