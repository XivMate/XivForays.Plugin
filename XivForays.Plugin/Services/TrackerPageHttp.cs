using System;
using System.Net.Http;
using System.Threading.Tasks;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>Reads the one small file that names the tracker's page. Nothing about the player goes with it.</summary>
internal static class TrackerPageHttp
{
    public static async Task<string?> Get(Uri address)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = TrackerPage.MaxBody
        };
        using var response = await client.GetAsync(address).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync().ConfigureAwait(false) : null;
    }
}
