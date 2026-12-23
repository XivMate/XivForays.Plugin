using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// HTTP client for the ingest. Never logs the API key, headers or request bodies; callers only see an
/// <see cref="UploadOutcome"/>.
/// </summary>
public sealed class ApiService(Plugin plugin, IDalamudPluginInterface pluginInterface) : IDisposable
{
    private (string? Url, string? Key, string Owner) owner = ("", "", UploadOwner.None);

    /// <summary>The key and address set now, as a short hash (see UploadOwner). Called for every record, so it is cached.</summary>
    internal string Owner
    {
        get
        {
            var system = plugin.Configuration.SystemConfiguration;
            var known = owner;
            var (url, key) = (system.ApiUrl, system.ApiKey); // once: a save in between must not mix two keys
            if (known.Url == url && known.Key == key)
                return known.Owner;
            var next = UploadOwner.Of(url, key);
            owner = (url, key, next);
            return next;
        }
    }

    internal UploadScope Scope
    {
        get
        {
            var c = plugin.Configuration;
            return c.Consent(c.CanCrowdsourceData);
        }
    }

    private readonly RequestAuthentication authentication = new();
    private readonly HttpClient httpClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    private async Task<UploadOutcome> Post<T>(T body, string endpoint, CancellationToken cancellationToken) =>
        (await PostContent(JsonContent.Create(body), endpoint, cancellationToken)).Outcome;

    // The address and key are read once: with an expected owner, a key saved at this very moment stops the request.
    private async Task<UploadResult> PostContent(HttpContent content, string endpoint, CancellationToken cancellationToken,
        string? expectedOwner = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var config = plugin.Configuration;
        if (!config.CanCrowdsourceData)
            throw new OperationCanceledException("Crowdsourcing is disabled.");

        var (url, savedKey) = (config.SystemConfiguration.ApiUrl, config.SystemConfiguration.ApiKey);
        if (expectedOwner != null && UploadOwner.Of(url, savedKey) != expectedOwner)
            return new UploadResult(UploadOutcome.Unreachable, NotStored: true);
        if (!Guid.TryParse(savedKey, out var key))
            return new UploadResult(UploadOutcome.Unauthorized, NotStored: true);

        if (!Uri.TryCreate(url?.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttps && !(baseUri.IsLoopback && baseUri.Scheme == Uri.UriSchemeHttp)) ||
            baseUri.UserInfo.Length != 0 || baseUri.Query.Length != 0 || baseUri.Fragment.Length != 0)
            return new UploadResult(UploadOutcome.EndpointMissing, NotStored: true); // the address is unusable, not the data

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, endpoint));
        request.Headers.Add("User-Agent", $"XivForays/{pluginInterface.Manifest.AssemblyVersion}");
        authentication.Apply(request, key, warning => Plugin.Log.Warning(warning));
        request.Content = content;

        try
        {
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            return UploadResult.Of((int)response.StatusCode);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new UploadResult(UploadOutcome.Unreachable);
        }
        catch (HttpRequestException ex)
        {
            // Without a connection the request never left; after that the server may have stored it.
            return new UploadResult(UploadOutcome.Unreachable, NotStored: ex.HttpRequestError is
                HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError);
        }
    }

    internal Task<UploadOutcome> UploadFate(Fate fate, CancellationToken cancellationToken) =>
        Post(fate, "fateended", cancellationToken);

    internal Task<UploadOutcome> UploadEnemyPosition(List<EnemyPosition> enemies, CancellationToken cancellationToken) =>
        Post(enemies, "enemyposition", cancellationToken);

    /// <summary>Sends the body as it is, so every retry of a batch is the same.</summary>
    internal Task<UploadResult> UploadObservations(byte[] body, string expectedOwner, CancellationToken cancellationToken)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        return PostContent(content, "observations", cancellationToken, expectedOwner);
    }

    public void Dispose() => httpClient.Dispose();
}
