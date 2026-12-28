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

/// <summary>
/// One critical encounter as the game shows it now. State 1 can be joined, 2 warms up, 3 is the battle. <paramref name="Ends"/>
/// is when the present step runs out: the game calls it StartTimestamp. <paramref name="Duration"/> is the length of the battle
/// in seconds, 0 when not known.
/// </summary>
internal readonly record struct LiveEncounter(uint Id, byte State, long? Ends, uint SecondsLeft, uint Duration = 0);

/// <summary>Everything that is ever said about an event. No place, no player, no progress. A star enemy has only its end: when it died.</summary>
internal sealed record LiveEvent(
    string Kind,
    uint Id,
    string State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Start,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? End = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Until = null)
{
    public const string Fate = "fate", Encounter = "ce", Star = "star", Up = "up", Over = "over";
}

/// <summary>The answer of the service. Status 0 is no answer.</summary>
internal readonly record struct LiveAnswer(int Status, byte[]? Body = null, int? RetryAfterSeconds = null);

internal enum LiveRelayState { None, Making, Made, Wait, Refused, Off, Gone, NoAnswer, Unsure }

/// <summary>The ffxiv-eureka tracker that our service made for this instance.</summary>
internal sealed record LiveRelay(LiveRelayState State, string Id = "", string Password = "", int Waiting = 0, long? RetryAtMs = null)
{
    public bool Made => State == LiveRelayState.Made;
    /// <summary>Never the ID or the password, whoever prints it.</summary>
    public override string ToString() => "LiveRelay " + State;
}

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

    /// <summary>The star enemies of the Southern Front and Zadnor, by base number. Each comes back on its own, half an hour after it died.</summary>
    public static bool IsStar(uint territory, uint baseId) => territory switch
    {
        ForayZones.BozjanSouthernFront => baseId is >= 11812 and <= 11814 or >= 11851 and <= 11853 or >= 11875 and <= 11877,
        ForayZones.Zadnor => baseId is >= 12929 and <= 12931 or >= 12950 and <= 12952 or >= 12974 and <= 12976,
        _ => false
    };

    private sealed record FindBody(int V, string Zone,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Dc, IReadOnlyList<LiveFate> Fates,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Check);
    private sealed record EventsBody(int V, string Ticket, string Zone, IReadOnlyList<LiveEvent> Events,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Eureka);
    private sealed record AnswerBody(string? Status, string? Code, string? Ticket, LiveFate[]? Agreed, string[]? Eureka, string? Check, bool? Back, string? Pass, RelayBody? Relay, bool? Stars);
    private sealed record RelayBody(string? Status, string? Id, string? Password, int? Waiting, long? RetryAt);
    private sealed record MakeBody(int V, string Ticket, string Zone, bool Make);

    /// <summary>
    /// Whether the tracker stands still on this map. A raid inside a zone is a map layer of it. In Castrum Lacus Litore and the
    /// Dalriada the zone's skirmishes go on appearing (job 2310-B), so it runs on there. The Baldesion Arsenal and the Forked
    /// Tower still pause it.
    /// </summary>
    public static bool PausesOnMap(uint territory, uint mapId, uint zoneMap) =>
        mapId != zoneMap && !ForayZones.IsRaid(territory, mapId);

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

    /// <summary>The player's press for a ffxiv-eureka tracker of this instance, or with <paramref name="make"/> false only the question how it stands.</summary>
    public static byte[] Relay(string ticket, string zone, bool make) => JsonSerializer.SerializeToUtf8Bytes(new MakeBody(Version, ticket, zone, make), Json);

    public enum Found { Unclear, Checking, Tracker }

    /// <summary>With <see cref="Found.Checking"/> the code may be empty. When it isn't, that tracker may be looked at, and nothing written into it.</summary>
    public readonly record struct FindResult(Found Found, string Code = "", string Ticket = "", string Check = "");

    /// <summary>
    /// Reads the answer to <see cref="Find"/>. A tracker of others is only taken when at least two of the FATEs we sent
    /// ourselves are named as agreeing: the service's word alone is not enough. One is enough for the tracker that this key filled
    /// until a few minutes ago.
    /// </summary>
    public static FindResult ReadFind(byte[]? body, IReadOnlyCollection<LiveFate> sent)
    {
        if (Read(body) is not { } answer)
            return new(Found.Unclear);
        var agreed = (answer.Agreed ?? []).Distinct().Count(sent.Contains);
        // Our own last tracker, after a reload: the service lets the same key go on with one.
        if (answer is { Status: "checking", Back: true } && agreed >= 1 && CodeShape().IsMatch(answer.Code ?? "") && TicketShape().IsMatch(answer.Ticket ?? ""))
            return new(Found.Tracker, answer.Code!, answer.Ticket!, answer.Check is { } own && TicketShape().IsMatch(own) ? own : "");
        if (answer.Status == "checking")
            return agreed >= 1 && CodeShape().IsMatch(answer.Code ?? "") && TicketShape().IsMatch(answer.Check ?? "")
                ? new(Found.Checking, answer.Code!, Check: answer.Check!) : new(Found.Checking);
        if (answer.Status is not ("joined" or "opened") || !CodeShape().IsMatch(answer.Code ?? "") || !TicketShape().IsMatch(answer.Ticket ?? ""))
            return new(Found.Unclear);
        if (answer.Status == "joined" && agreed < MinFates)
            return new(Found.Checking);
        return new(Found.Tracker, answer.Code!, answer.Ticket!);
    }

    /// <summary>The service takes a star enemy's death. One that doesn't refuses the whole message with it.</summary>
    public static bool TakesStars(byte[]? body) => Read(body)?.Stars == true;
    public static bool SaysOk(byte[]? body) => Read(body)?.Status == "ok";
    public static bool SaysClosed(byte[]? body) => Read(body)?.Status == "closed";
    /// <summary>The code in an answer, or null. Two trackers of one instance become one, and then the service names the one that stays.</summary>
    public static string? Code(byte[]? body) => Read(body)?.Code is { } code && CodeShape().IsMatch(code) ? code : null;
    public static bool SaysOtherInstance(byte[]? body) => Read(body)?.Status == "otherInstance";

    /// <summary>The ffxiv-eureka trackers that players of this instance gave, newest first. Null when the answer has no list.</summary>
    public static IReadOnlyList<string>? Eureka(byte[]? body) => Read(body)?.Eureka is { } ids
        ? [.. ids.Where(id => id is { Length: 6 } && EurekaId(id) == id).Distinct().Take(MaxEureka)] : null;

    /// <summary>What lets a page press in the tracker this plugin fills, or null: an older service, or one that takes no presses.</summary>
    public static string? Pass(byte[]? body) => Read(body)?.Pass is { } pass && PassShape().IsMatch(pass) ? pass : null;

    /// <summary>How it stands with the ffxiv-eureka tracker of this instance. Null: the service can't make one.</summary>
    public static LiveRelay? Relay(byte[]? body)
    {
        if (Read(body)?.Relay is not { Status: { } status } it)
            return null;
        if (status == "made")
            return it.Id is { } id && RelayId().IsMatch(id) && it.Password is { Length: > 0 and <= 100 } password && !password.Any(char.IsControl)
                ? new(LiveRelayState.Made, id, password, Math.Max(0, it.Waiting ?? 0)) : new(LiveRelayState.Unsure);
        return new(status switch
        {
            "none" => LiveRelayState.None,
            "making" => LiveRelayState.Making,
            "wait" => LiveRelayState.Wait,
            "refused" => LiveRelayState.Refused,
            "off" => LiveRelayState.Off,
            "gone" => LiveRelayState.Gone,
            "unavailable" => LiveRelayState.NoAnswer,
            _ => LiveRelayState.Unsure
        }, RetryAtMs: it.RetryAt);
    }

    private static AnswerBody? Read(byte[]? body)
    {
        try { return body == null ? null : JsonSerializer.Deserialize<AnswerBody>(body, Json); }
        catch (JsonException) { return null; }
    }

    // \z and not $: $ also lets a line break through at the end.
    [GeneratedRegex(@"\A[A-Z0-9]{4,12}\z")] private static partial Regex CodeShape();
    [GeneratedRegex(@"\A[A-Za-z0-9_-]{16,64}\z")] private static partial Regex TicketShape();

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{4,32}\z")] private static partial Regex RelayId();
    [GeneratedRegex(@"\A[A-Z0-9]{20}\z")] private static partial Regex PassShape();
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

    /// <summary>The same page for somebody who may change times. The pass stands behind the #, which no browser sends to a server.</summary>
    public static string? EditLink(string? site, string zone, string code, string pass) =>
        Link(site, zone, code) is { } link ? link + "&edit=" + pass : null;

    /// <summary>The page that follows a ffxiv-eureka tracker through our relay.</summary>
    public static string? EurekaLink(string? site, string zone, string tracker) =>
        Address(site) is { } page ? $"{page.AbsoluteUri}?tracker={tracker}#{zone}" : null;

    /// <summary>Our page with that tracker and the right to change it. All of it stands behind the #, which no browser sends to a server.</summary>
    public static string? RelayLink(string? site, string zone, LiveRelay relay) =>
        Address(site) is { } page && relay.Made ? $"{page.AbsoluteUri}#{zone}&tracker={relay.Id}&trackerpw={Uri.EscapeDataString(relay.Password)}" : null;

    /// <summary>Their own page, the one everybody knows. Without the password.</summary>
    public static string EurekaAddress(string id) => "https://ffxiv-eureka.com/" + id;

    // The site's own pages, such as /changelog, are no tracker: an ID has six characters.
    [GeneratedRegex(@"\A(?:(?:https?://)?(?:www\.)?ffxiv-eureka\.com/)?([A-Za-z0-9_-]{6})/?\z")] private static partial Regex EurekaTracker();

    /// <summary>The ID in a copied ffxiv-eureka link, or the six characters alone. Null for anything else.</summary>
    public static string? EurekaId(string? text) =>
        text is { Length: < 200 } && EurekaTracker().Match(text.Trim()) is { Success: true } match ? match.Groups[1].Value : null;
}
