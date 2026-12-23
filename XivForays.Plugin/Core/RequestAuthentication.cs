using System;
using System.Net.Http;
using System.Threading;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal sealed class RequestAuthentication
{
    private int warned;

    public void Apply(HttpRequestMessage request, Guid key, Action<string> warn)
    {
        var uri = request.RequestUri!;
        if (uri.IsLoopback || (uri.Scheme == Uri.UriSchemeHttps &&
            string.Equals(uri.IdnHost, "web.xivforays.com", StringComparison.OrdinalIgnoreCase)))
            request.Headers.Add("X-Api-Key", key.ToString());
        else if (Interlocked.Exchange(ref warned, 1) == 0)
            warn("XivForays: the configured destination is unrecognised. The API key was withheld.");
    }
}
