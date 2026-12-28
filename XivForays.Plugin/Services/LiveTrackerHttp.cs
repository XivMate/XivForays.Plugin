using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// The live tracker's own way out, apart from <see cref="ApiService"/>: no cookies, no version, no redirects.
/// The address, the body and its type are all there is, except to our own service (<see cref="IsOurs"/>): for now it lets
/// only listed players write, so it also gets <see cref="Proof"/>, made from the upload key. The key itself is never sent.
/// </summary>
internal sealed class LiveTrackerHttp : ILiveTrackerHttp, IDisposable
{
    public const int MaxAnswerBytes = 64 * 1024;
    public const string ProofHeader = "X-XivForays-Tracker";
    private readonly Func<string?>? uploadKey;
    private readonly HttpClient client;
    private readonly TimeSpan limit;

    public LiveTrackerHttp(Func<string?> uploadKey) : this(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, Credentials = null },
        TimeSpan.FromSeconds(10), uploadKey) { }

    internal LiveTrackerHttp(HttpMessageHandler handler, TimeSpan limit, Func<string?>? uploadKey = null)
    {
        (this.limit, this.uploadKey) = (limit, uploadKey);
        client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }; // The limit below counts the whole answer.
    }

    public async Task<LiveAnswer> Post(Uri address, byte[] body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (IsOurs(address) && uploadKey?.Invoke()?.Trim() is { Length: > 0 } key)
            request.Headers.Add(ProofHeader, Proof(key));
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(limit);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, time.Token).ConfigureAwait(false);
            int? retry = response.Headers.TryGetValues("Retry-After", out var values) &&
                         int.TryParse(values.First(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ? seconds : null;
            await using var stream = await response.Content.ReadAsStreamAsync(time.Token).ConfigureAwait(false);
            using var answer = new MemoryStream();
            var buffer = new byte[8192];
            while (await stream.ReadAsync(buffer, time.Token).ConfigureAwait(false) is > 0 and var read)
            {
                if (answer.Length + read > MaxAnswerBytes)
                    return default;
                answer.Write(buffer, 0, read);
            }
            return new LiveAnswer((int)response.StatusCode, answer.ToArray(), retry);
        }
        catch (Exception e) when (e is HttpRequestException or IOException ||
                                  e is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return default;
        }
    }

    /// <summary>Exactly https://tracker.xivforays.com, on its usual port. No other address gets anything made from the key.</summary>
    internal static bool IsOurs(Uri address) => address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort &&
        address.Host == "tracker.xivforays.com" && address.UserInfo.Length == 0;

    /// <summary>It can't be turned back into the key, and it is no good for uploads.</summary>
    internal static string Proof(string uploadKey) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("xivforays-tracker:" + uploadKey)));

    public void Dispose() => client.Dispose();
}
