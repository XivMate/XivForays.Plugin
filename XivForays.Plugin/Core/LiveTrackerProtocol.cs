using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>One FATE start. The game server gives the second, so everyone in the instance has the same one.</summary>
internal readonly record struct LiveFate(uint Id, long Start);

/// <summary>One critical encounter as the game shows it now. State 1 can be joined, 2 warms up, 3 is the battle.</summary>
internal readonly record struct LiveEncounter(uint Id, byte State, long? Start, uint SecondsLeft);

/// <summary>Everything that is ever said about an event. No place, no player, no progress.</summary>
internal sealed record LiveEvent(
    string Kind,
    uint Id,
    string State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Start,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? End = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Until = null)
{
    public const string Fate = "fate", Encounter = "ce", Up = "up", Over = "over";
}

/// <summary>The answer of the service. Status 0 is no answer.</summary>
internal readonly record struct LiveAnswer(int Status, byte[]? Body = null, int? RetryAfterSeconds = null);

internal interface ILiveTrackerHttp
{
    Task<LiveAnswer> Post(Uri address, byte[] body, CancellationToken cancellationToken);
}

/// <summary>What goes to our live tracker service and what comes back. docs/LIVE_TRACKER.md is the list for readers.</summary>
internal static partial class LiveTrackerProtocol
{
    public const int Version = 1, MinFates = 2, MaxFates = 8, MaxEvents = 32, MaxEureka = 5;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Our site's names of the zones that have FATEs. Null for any other zone.</summary>
    public static string? ZoneOf(uint territory) => territory switch
    {
        ForayZones.EurekaAnemos => "anemos",
        ForayZones.EurekaPagos => "pagos",
        ForayZones.EurekaPyros => "pyros",
        ForayZones.EurekaHydatos => "hydatos",
        ForayZones.BozjanSouthernFront => "southern-front",
        ForayZones.Zadnor => "zadnor",
        ForayZones.SouthHorn => "south-horn",
        ForayZones.NorthHorn => "north-horn",
        _ => null
    };

    private sealed record FindBody(int V, string Zone,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Dc, IReadOnlyList<LiveFate> Fates,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Check);
    private sealed record EventsBody(int V, string Ticket, string Zone, IReadOnlyList<LiveEvent> Events,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Eureka);
    private sealed record AnswerBody(string? Status, string? Code, string? Ticket, LiveFate[]? Agreed, string[]? Eureka, string? Check);

    public static bool IsEureka(string zone) => zone is "anemos" or "pagos" or "pyros" or "hydatos";

    /// <summary>In Eureka two FATEs can be far apart, and one is not looked at alone. Elsewhere one opens the page as "checking".</summary>
    public static int FatesNeeded(string zone) => IsEureka(zone) ? MinFates : 1;

    /// <summary>The data center as it is sent: its name in small letters, for example "light". Null when the game's list gave something else.</summary>
    public static string? DataCenter(string? name) => name?.Trim().ToLowerInvariant() is { } dc && DataCenterShape().IsMatch(dc) ? dc : null;

    /// <param name="check">What the service gave with a tracker that is still being checked, so its page hears how it ended.</param>
    public static byte[] Find(string zone, string? dataCenter, IReadOnlyList<LiveFate> fates, string? check = null) =>
        JsonSerializer.SerializeToUtf8Bytes(new FindBody(Version, zone, dataCenter, fates, check), Json);

    public static byte[] Events(string ticket, string zone, IReadOnlyList<LiveEvent> events, string? eureka) =>
        JsonSerializer.SerializeToUtf8Bytes(new EventsBody(Version, ticket, zone, events, eureka), Json);

    public enum Found { Unclear, Checking, Tracker }

    /// <summary>With <see cref="Found.Checking"/> the code may be empty. When it isn't, that tracker may be looked at, and nothing written into it.</summary>
    public readonly record struct FindResult(Found Found, string Code = "", string Ticket = "", string Check = "");

    /// <summary>
    /// Reads the answer to <see cref="Find"/>. A tracker of others is only taken when at least two of the FATEs we sent
    /// ourselves are named as agreeing: the service's word alone is not enough.
    /// </summary>
    public static FindResult ReadFind(byte[]? body, IReadOnlyCollection<LiveFate> sent)
    {
        if (Read(body) is not { } answer)
            return new(Found.Unclear);
        var agreed = (answer.Agreed ?? []).Distinct().Count(sent.Contains);
        if (answer.Status == "checking")
            return agreed >= 1 && CodeShape().IsMatch(answer.Code ?? "") && TicketShape().IsMatch(answer.Check ?? "")
                ? new(Found.Checking, answer.Code!, Check: answer.Check!) : new(Found.Checking);
        if (answer.Status is not ("joined" or "opened") || !CodeShape().IsMatch(answer.Code ?? "") || !TicketShape().IsMatch(answer.Ticket ?? ""))
            return new(Found.Unclear);
        if (answer.Status == "joined" && agreed < MinFates)
            return new(Found.Checking);
        return new(Found.Tracker, answer.Code!, answer.Ticket!);
    }

    public static bool SaysOk(byte[]? body) => Read(body)?.Status == "ok";
    public static bool SaysOtherInstance(byte[]? body) => Read(body)?.Status == "otherInstance";

    /// <summary>The ffxiv-eureka trackers that players of this instance gave, newest first. Null when the answer has no list.</summary>
    public static IReadOnlyList<string>? Eureka(byte[]? body) => Read(body)?.Eureka is { } ids
        ? [.. ids.Where(id => id is { Length: 6 } && EurekaId(id) == id).Distinct().Take(MaxEureka)] : null;

    private static AnswerBody? Read(byte[]? body)
    {
        try { return body == null ? null : JsonSerializer.Deserialize<AnswerBody>(body, Json); }
        catch (JsonException) { return null; }
    }

    // \z and not $: $ also lets a line break through at the end.
    [GeneratedRegex(@"\A[A-Z0-9]{4,12}\z")] private static partial Regex CodeShape();
    [GeneratedRegex(@"\A[A-Za-z0-9_-]{16,64}\z")] private static partial Regex TicketShape();

    [GeneratedRegex(@"\A[a-z]{3,16}\z")] private static partial Regex DataCenterShape();

    /// <summary>An address typed in the settings, or null. Plain http is for a service on this PC only.</summary>
    public static Uri? Address(string? typed)
    {
        if (!Uri.TryCreate(typed?.Trim(), UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
            !(uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            return null;
        return uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
    }

    /// <summary>The page to look at. Only the short code is in it, never the right to write. With <paramref name="check"/> the page says it isn't sure yet.</summary>
    public static string? Link(string? site, string zone, string code, string check = "") =>
        Address(site) is { } page ? $"{page.AbsoluteUri}?live={code}{(check.Length > 0 ? "&check=" + check : "")}#{zone}" : null;

    /// <summary>The page that follows a ffxiv-eureka tracker through our relay.</summary>
    public static string? EurekaLink(string? site, string zone, string tracker) =>
        Address(site) is { } page ? $"{page.AbsoluteUri}?tracker={tracker}#{zone}" : null;

    // The site's own pages, such as /changelog, are no tracker: an ID has six characters.
    [GeneratedRegex(@"\A(?:(?:https?://)?(?:www\.)?ffxiv-eureka\.com/)?([A-Za-z0-9_-]{6})/?\z")] private static partial Regex EurekaTracker();

    /// <summary>The ID in a copied ffxiv-eureka link, or the six characters alone. Null for anything else.</summary>
    public static string? EurekaId(string? text) =>
        text is { Length: < 200 } && EurekaTracker().Match(text.Trim()) is { Success: true } match ? match.Groups[1].Value : null;
}
