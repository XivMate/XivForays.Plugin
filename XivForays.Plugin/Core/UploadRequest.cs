using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal readonly record struct UploadRequest(string Endpoint, HttpContent Content)
{
    public static UploadRequest Ended(Fate fate) => new("fateended", JsonContent.Create(fate));
    public static UploadRequest Positions(List<EnemyPosition> enemies) => new("enemyposition", JsonContent.Create(enemies));

    public static UploadRequest Observations(byte[] body)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        return new("observations", content);
    }

    public HttpRequestMessage? Build(string? url, string version, RequestAuthentication authentication, Guid key, Action<string> warn)
    {
        if (!Uri.TryCreate(url?.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttps && !(baseUri.IsLoopback && baseUri.Scheme == Uri.UriSchemeHttp)) ||
            baseUri.UserInfo.Length != 0 || baseUri.Query.Length != 0 || baseUri.Fragment.Length != 0)
            return null;

        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, Endpoint));
        request.Headers.Add("User-Agent", $"XivForays/{version}");
        authentication.Apply(request, key, warn);
        request.Content = Content;
        return request;
    }
}
