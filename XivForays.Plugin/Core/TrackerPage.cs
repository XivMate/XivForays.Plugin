using System;
using System.Text.Json;
using System.Threading.Tasks;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The address of the tracker's page, from a small file on our site, so that it can move without a release. Asked for once
/// each time the plugin is loaded, and only when the tracker needs it. Only a page on our own two names is taken.
/// </summary>
internal sealed class TrackerPage(Func<Uri, Task<string?>> fetch)
{
    public static readonly Uri File = new("https://beta.xivforays.com/live/tracker-page.json");
    public const int MaxBody = 2048, MaxAddress = 200;

    private Task? asked;
    private volatile string found = "";

    /// <summary>Empty until the file named a page.</summary>
    public string Found => found;

    /// <summary>The file was asked for and named no page.</summary>
    public bool None => asked is { IsCompleted: true } && found.Length == 0;

    /// <summary>Comes back at once. The task is for the tests.</summary>
    public Task Ask() => asked ??= Task.Run(async () =>
    {
        try
        {
            found = Read(await fetch(File).ConfigureAwait(false)) ?? "";
        }
        catch (Exception)
        {
            // No answer is "no page".
        }
    });

    /// <summary>{"v":1,"page":"https://..."}. Null for anything else.</summary>
    public static string? Read(string? body)
    {
        if (body is not { Length: > 0 and <= MaxBody })
            return null;
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number ||
                !v.TryGetInt32(out var version) || version != 1 || !root.TryGetProperty("page", out var page) ||
                page.ValueKind != JsonValueKind.String || page.GetString() is not { Length: <= MaxAddress } address ||
                !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
                uri.Host is not ("beta.xivforays.com" or "xivforays.com") || uri.UserInfo.Length > 0 || uri.Query.Length > 0 ||
                uri.Fragment.Length > 0)
                return null;
            return uri.AbsoluteUri;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
