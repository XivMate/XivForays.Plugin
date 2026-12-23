using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// The collector overlay's own HTTP client for the public coverage files. Anonymous: no API key, no cookies, no
/// redirects, nothing in the request but the file name and the cache validators. Separate from <see cref="ApiService"/>.
/// </summary>
internal sealed class HttpCoverageFetcher : ICoverageFetcher, IDisposable
{
    private readonly HttpClient client;
    private readonly TimeSpan limit;

    public HttpCoverageFetcher(string version) : this(version, new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        Credentials = null,
        UseProxy = true,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli | DecompressionMethods.Deflate
    }, TimeSpan.FromSeconds(15)) { }

    internal HttpCoverageFetcher(string version, HttpMessageHandler handler, TimeSpan limit)
    {
        this.limit = limit;
        // The client's own time limit ends when the headers arrive. Get counts the whole answer instead.
        client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("XivForays/" + version);
    }

    public async Task<CoverageResponse> Get(string url, string? etag, string? lastModified, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(etag) && EntityTagHeaderValue.TryParse(etag, out var tag))
            request.Headers.IfNoneMatch.Add(tag);
        else if (!string.IsNullOrEmpty(lastModified) && DateTimeOffset.TryParse(lastModified, out var since))
            request.Headers.IfModifiedSince = since;

        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(limit);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, time.Token)
                .ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var newTag = response.Headers.ETag?.ToString();
            var modified = response.Content.Headers.LastModified?.ToString("R");
            if (status != 200)
                return new CoverageResponse(status, null, newTag, modified);
            if (response.Content.Headers.ContentLength is > CoverageParser.MaxBytes)
                return new CoverageResponse(413, null, null, null);
            return await ReadBounded(response.Content, time.Token).ConfigureAwait(false) is { } body
                ? new CoverageResponse(status, body, newTag, modified)
                : new CoverageResponse(413, null, null, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new CoverageResponse(0, null, null, null);
        }
        catch (HttpRequestException)
        {
            return new CoverageResponse(0, null, null, null);
        }
    }

    // A packed answer, or one without a length, shows its size only while it is read. Null when it is over the limit.
    private static async Task<byte[]?> ReadBounded(HttpContent content, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var body = new MemoryStream();
        var buffer = new byte[81920];
        while (await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false) is > 0 and var read)
        {
            if (body.Length + read > CoverageParser.MaxBytes)
                return null;
            body.Write(buffer, 0, read);
        }
        return body.ToArray();
    }

    public void Dispose() => client.Dispose();
}

/// <summary>The last good coverage file per zone, in memory only: after a restart the first check downloads it again.</summary>
internal sealed class MemoryCoverageStore : ICoverageStore
{
    private readonly ConcurrentDictionary<string, (byte[] Body, string? ETag, string? LastModified)> files = new();

    public (byte[] Body, string? ETag, string? LastModified)? Load(string zone) =>
        files.TryGetValue(zone, out var file) ? file : null;

    public void Save(string zone, byte[] body, string? etag, string? lastModified) => files[zone] = (body, etag, lastModified);
}
