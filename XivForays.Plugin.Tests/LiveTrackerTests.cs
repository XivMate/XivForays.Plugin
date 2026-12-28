using System.Net;
using System.Text;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;
using Xunit;

using Settings = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

/// <summary>The live tracker against a made-up service. Everything goes through the real HTTP client, so what is counted is what would leave the PC.</summary>
public partial class LiveTrackerTests
{
    private const string Address = "http://localhost:5188";
    private const string Page = "https://page.example/live/"; // made up: the real one is given to a build, never written here
    private const uint Horn = ForayZones.NorthHorn;
    private const long T0 = 1_798_290_000;

    private sealed record Sent(HttpMethod Method, string Url, string Headers, string Body)
    {
        public JsonElement Json => JsonSerializer.Deserialize<JsonElement>(Body);
    }

    [Theory]
    [InlineData("https://tracker.xivforays.com/api/live/find", true)]
    [InlineData("https://TRACKER.xivforays.com:443/api/live/find", true)]
    [InlineData("http://tracker.xivforays.com/api/live/find", false)]
    [InlineData("https://tracker.xivforays.com:8443/api/live/find", false)]
    [InlineData("https://tracker.xivforays.com.example.org/api/live/find", false)]
    [InlineData("https://tracker.xivforays.com@example.org/api/live/find", false)]
    [InlineData("https://beta.xivforays.com/api/live/find", false)]
    [InlineData("http://localhost:5188/api/live/find", false)]
    public async Task Only_our_own_service_gets_the_proof_made_from_the_upload_key_and_never_the_key(string address, bool ours)
    {
        var service = new Service { Instead = _ => Service.Say(200, "{}") };
        using var http = new LiveTrackerHttp(service, TimeSpan.FromSeconds(5), () => " made-up-upload-key ");

        await http.Post(new Uri(address), "{}"u8.ToArray(), CancellationToken.None);

        var sent = Assert.Single(service.Requests);
        // SHA-256 of "xivforays-tracker:made-up-upload-key", worked out apart from the plugin.
        Assert.Equal(ours, sent.Headers.Contains("X-XivForays-Tracker: d67618f365cdad0e39a71cfd9467e97ea0fc73e5d241e2ec4a6fe262b9e104a1"));
        Assert.Equal(ours, sent.Headers.Contains("X-XivForays-Tracker"));
        Assert.DoesNotContain("made-up-upload-key", sent.Headers + sent.Url + sent.Body);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_setting_means_our_tracker_and_the_builds_page_and_is_saved_empty(string saved)
    {
        var configuration = new Settings { LiveTrackerService = saved, LiveTrackerSite = saved };
        Assert.Equal("https://tracker.xivforays.com", configuration.TrackerAddress());
        Assert.Equal("", configuration.PageAddress()); // the tests are built without a page
        Assert.Equal(saved, configuration.LiveTrackerService);
        Assert.True(LiveTrackerHttp.IsOurs(LiveTrackerProtocol.Address(configuration.TrackerAddress())!));
        configuration.LiveTrackerService = "http://localhost:5188";
        configuration.LiveTrackerSite = "https://site.example";
        Assert.Equal(("http://localhost:5188", "https://site.example"), (configuration.TrackerAddress(), configuration.PageAddress()));
    }

    [Theory]
    [InlineData("anemos")]
    [InlineData("hydatos")]
    [InlineData("south-horn")]
    [InlineData("north-horn")]
    [InlineData("southern-front")]
    [InlineData("zadnor")]
    public void Every_zone_with_a_tracker_gets_a_link(string zone) =>
        Assert.Equal($"{Page}?live=K7M4X#{zone}", LiveTrackerProtocol.Link(Page, zone, "K7M4X"));

    /// <summary>The contract's matching rule, in memory. Every request of every plugin passes here.</summary>
    private sealed class Service : HttpMessageHandler
    {
        public readonly List<Sent> Requests = [];
        public readonly Dictionary<string, (string Zone, HashSet<(uint, long)> Fates)> Trackers = [];
        /// <summary>The ffxiv-eureka trackers given per code, newest first.</summary>
        public readonly Dictionary<string, List<string>> Eureka = [];
        /// <summary>Set to answer something else than the contract does.</summary>
        public Func<Sent, HttpResponseMessage?>? Instead;
        public TaskCompletionSource? Hold;
        public IEnumerable<Sent> Finds => Requests.Where(r => r.Url.EndsWith("/find"));
        public IEnumerable<Sent> Events => Requests.Where(r => r.Url.EndsWith("/events"));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var sent = new Sent(request.Method, request.RequestUri!.AbsoluteUri,
                request.Headers.ToString() + request.Content!.Headers, await request.Content.ReadAsStringAsync(cancellationToken));
            lock (Requests) Requests.Add(sent);
            if (Hold is { } hold) await hold.Task.WaitAsync(cancellationToken);
            return Instead?.Invoke(sent) ?? Answer(sent);
        }

        private HttpResponseMessage Answer(Sent sent)
        {
            lock (Requests)
            {
                if (!sent.Url.EndsWith("/find"))
                {
                    var room = sent.Url.Split('/')[^2];
                    if (!Trackers.ContainsKey(room)) return Say(404, "{}");
                    foreach (var e in sent.Json.GetProperty("events").EnumerateArray().Where(e => e.GetProperty("kind").GetString() == "fate"))
                        Trackers[room].Fates.Add((e.GetProperty("id").GetUInt32(), e.GetProperty("start").GetInt64()));
                    if (!Eureka.TryGetValue(room, out var given)) Eureka[room] = given = [];
                    if (sent.Json.TryGetProperty("eureka", out var id) && !given.Contains(id.GetString()!)) given.Insert(0, id.GetString()!);
                    return Say(200, JsonSerializer.Serialize(new { v = 1, status = "ok", eureka = given }));
                }
                var zone = sent.Json.GetProperty("zone").GetString()!;
                var fates = sent.Json.GetProperty("fates").EnumerateArray()
                    .Select(f => (f.GetProperty("id").GetUInt32(), f.GetProperty("start").GetInt64())).ToArray();
                var best = Trackers.Where(t => t.Value.Zone == zone).Select(t => (t.Key, Same: fates.Where(t.Value.Fates.Contains).ToArray()))
                    .OrderByDescending(t => t.Same.Length).FirstOrDefault();
                if (best.Same is { Length: 1 } && fates.Length < 4) return Checking(best.Key, best.Same);
                var joined = best.Same is { Length: >= 2 };
                var code = joined ? best.Key : "K7M4" + "XYWT"[Trackers.Count];
                if (!joined) Trackers[code] = (zone, []);
                Trackers[code].Fates.UnionWith(fates);
                return Found(joined ? "joined" : "opened", code, joined ? best.Same! : []);
            }
        }

        public static HttpResponseMessage Found(string status, string code, params (uint Id, long Start)[] agreed) =>
            Say(200, JsonSerializer.Serialize(new { v = 1, status, code, ticket = "ticket-ticket-ticket", agreed = agreed.Select(a => new { id = a.Id, start = a.Start }) }));
        public static HttpResponseMessage Checking(string code, params (uint Id, long Start)[] agreed) =>
            Say(200, JsonSerializer.Serialize(new { v = 1, status = "checking", code, check = "check-check-check-" + code, agreed = agreed.Select(a => new { id = a.Id, start = a.Start }) }));
        public static HttpResponseMessage Say(int status, string body) =>
            new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    /// <summary>One player's plugin, with a clock that only moves when told.</summary>
    private sealed class Player : IDisposable
    {
        public long Ms = 1_000_000;
        public readonly List<string> Log = [];
        public readonly LiveTracker Tracker;
        private readonly LiveTrackerHttp http;
        public List<FateSnapshot> Fates = [];
        public List<LiveEncounter> Encounters = [];
        public List<uint> Fallen = [];
        public uint Territory = Horn;
        public Func<long>? UnixMs;
        /// <summary>The tick box "when I enter": then every look is followed by its press, as in the game.</summary>
        public bool Ticked;

        public Player(HttpMessageHandler service, TimeSpan? limit = null)
        {
            http = new LiveTrackerHttp(service, limit ?? TimeSpan.FromSeconds(5));
            Tracker = new LiveTracker(http, Log.Add);
        }

        public bool Press(string address = Address) => Tracker.Press(Territory, address, Ms, "Light");
        public LiveView View => Tracker.View;

        /// <summary>One second of the game: a look at the lists, and the sender.</summary>
        public async Task Second(int seconds = 1)
        {
            for (var i = 0; i < seconds; i++)
            {
                Ms += 1000;
                Tracker.Look(Territory, Fates, Encounters, UnixMs?.Invoke() ?? T0 * 1000 + Ms, Ms, Fallen);
                if (Ticked)
                    Tracker.PressOnEnter(Territory, Address, Ms, "Light");
                await Tracker.Send(Ms, () => Ms).WaitAsync(TimeSpan.FromSeconds(20));
            }
        }

        public void Dispose() { Tracker.Dispose(); http.Dispose(); }
    }

    private static FateSnapshot Fate(uint id, long start) => new(id, FateLifecycle.Running, 40, (int)start, 123.5f, 4, -678.25f, 30);
    private static readonly FateSnapshot A = Fate(2072, T0 + 1), B = Fate(2060, T0 + 200), C = Fate(2061, T0 + 400), D = Fate(2062, T0 + 600), E = Fate(2063, T0 + 700);

    [Fact]
    public async Task NothingLeavesBeforeThePress()
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B] };
        await player.Second(200);
        player.Tracker.Gap(false, player.Ms);
        player.Tracker.Leave();
        player.Tracker.Stop();
        Assert.Empty(service.Requests);
        Assert.Equal(LiveState.Off, player.View.State);

        Assert.True(player.Press());
        Assert.Empty(service.Requests); // The press alone doesn't send either.
        await player.Second(6);
        Assert.NotEmpty(service.Requests); // So the count above really counts.
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("localhost:5188")]
    [InlineData("http://tracker.example")]
    [InlineData("ftp://localhost")]
    [InlineData("https://name:word@tracker.example")]
    public async Task WithoutAUsableAddressNothingStarts(string address)
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B] };
        Assert.False(player.Press(address));
        await player.Second(100);
        Assert.Empty(service.Requests);
    }

    [Fact]
    public async Task OutsideTheZonesWithFatesNothingStarts()
    {
        var service = new Service();
        foreach (var territory in new[] { 0u, 129u, ForayZones.Gangos, ForayZones.DelubrumReginae, ForayZones.DelubrumReginaeSavage })
        {
            using var player = new Player(service) { Fates = [A, B], Territory = territory };
            Assert.False(player.Press());
            await player.Second(5);
        }
        Assert.Empty(service.Requests);
        Assert.Equal(8, ForayZones.All.Select(LiveTrackerProtocol.ZoneOf).OfType<string>().Distinct().Count());
    }

    [Fact]
    public async Task InEurekaOneFateIsNotEnoughToAsk()
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A], Territory = ForayZones.EurekaPagos };
        await player.Second();
        player.Tracker.Leave(); // The first visit since the plugin was loaded may be one it was reloaded in: see AfterAReload.
        player.Press();
        await player.Second(300);
        Assert.Empty(service.Requests);
        Assert.Equal((LiveState.Waiting, 1), (player.View.State, player.View.Fates));
        player.Fates = [A, B];
        await player.Second();
        Assert.Equal(LiveState.Live, player.View.State);
    }

    [Fact]
    public async Task TwoPlayersInOneInstanceGetTheSameCodeAndAnotherInstanceGetsItsOwn()
    {
        var service = new Service();
        using var one = new Player(service) { Fates = [A, B] };
        using var two = new Player(service) { Fates = [B, A] };
        using var elsewhere = new Player(service) { Fates = [Fate(A.FateId, A.StartedAt + 1), Fate(B.FateId, B.StartedAt - 7)] };
        using var otherZone = new Player(service) { Fates = [A, B], Territory = ForayZones.SouthHorn };
        foreach (var player in new[] { one, two, elsewhere, otherZone })
            Assert.True(player.Press());
        await Task.WhenAll(one.Second(), two.Second());
        await elsewhere.Second();
        await otherZone.Second();
        Assert.All(new[] { one, two, elsewhere, otherZone }, p => Assert.Equal(LiveState.Live, p.View.State));
        Assert.Equal(one.View.Code, two.View.Code);
        Assert.Equal(3, new[] { one, elsewhere, otherZone }.Select(p => p.View.Code).Distinct().Count());
    }

    private const string Pass = "CDFGHJKMNPQRTWXY3479";
    private static HttpResponseMessage WithPass(Sent sent, string? pass) => sent.Url.EndsWith("/find")
        ? Service.Say(201, JsonSerializer.Serialize(new { v = 1, status = "opened", code = "K7M4X", ticket = "ticket-ticket-ticket", key = "RT9P", pass, agreed = Array.Empty<object>() }))
        : Service.Say(200, JsonSerializer.Serialize(new { v = 1, status = "ok", pass }));

    [Fact]
    public async Task ThePassOfTheServiceMakesTheLinkWithEditAndIsNowhereElse()
    {
        string? pass = Pass;
        var service = new Service();
        service.Instead = sent => WithPass(sent, pass);
        using var player = new Player(service) { Fates = [A, B] };
        Assert.Null(player.Tracker.EditLink(Page));
        player.Press();
        await player.Second();
        // Behind the #, never in the query: a browser keeps that part to itself.
        Assert.Equal(Page + "?live=K7M4X#north-horn&edit=" + Pass, player.Tracker.EditLink(Page));
        Assert.Null(player.Tracker.EditLink("no address"));

        pass = new string('W', 20); // Somebody was shut out: the next report brings another one.
        await player.Second(61);
        Assert.EndsWith("&edit=" + pass, player.Tracker.EditLink(Page));

        var told = player.View + string.Concat(player.Log) + string.Concat(service.Requests.Select(r => r.Url + r.Headers + r.Body));
        Assert.DoesNotContain(Pass, told);
        Assert.DoesNotContain(pass, told);
        Assert.DoesNotContain(typeof(Settings).GetProperties(), p => p.Name.Contains("Pass"));

        player.Tracker.Leave();
        Assert.Null(player.Tracker.EditLink(Page));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("RT9P")]
    [InlineData("CDFGHJKMNPQRTWXY347&")]
    public async Task WithoutAGoodPassThereIsOnlyTheLinkOfToday(string? pass)
    {
        var service = new Service();
        service.Instead = sent => WithPass(sent, pass);
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(2);
        Assert.Equal(LiveState.Live, player.View.State);
        Assert.Null(player.Tracker.EditLink(Page));
    }

    [Fact]
    public async Task ThePassGoesWithTheTracker()
    {
        var service = new Service();
        service.Instead = sent => WithPass(sent, Pass);
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(2);
        Assert.NotNull(player.Tracker.EditLink(Page));
        service.Instead = _ => Service.Say(404, "{}");
        await player.Second(61);
        Assert.Null(player.Tracker.EditLink(Page));
    }

    /// <summary>A service that can make a ffxiv-eureka tracker. <paramref name="now"/> is how it stands, or null when it can't.</summary>
    private static Service Relays(Func<object?> now) => new()
    {
        Instead = sent => sent.Url.EndsWith("/eureka") || sent.Url.EndsWith("/events")
            ? Service.Say(200, JsonSerializer.Serialize(new { v = 1, status = "ok", relay = now() }))
            : Service.Say(201, JsonSerializer.Serialize(new { v = 1, status = "opened", code = "K7M4X", ticket = "ticket-ticket-ticket", pass = Pass, relay = now(), agreed = Array.Empty<object>() }))
    };
    private static readonly object None = new { status = "none", waiting = 0 }, Making = new { status = "making", waiting = 0 },
        Made = new { status = "made", id = "abc123", password = "made up & secret#1", waiting = 2 };
    private static IEnumerable<Sent> Presses(Service service) => service.Requests.Where(r => r.Url.EndsWith("/eureka"));
    private static async Task<Player> InPagos(Service service)
    {
        var player = new Player(service) { Fates = [A, B], Territory = ForayZones.EurekaPagos };
        player.Press();
        await player.Second(2);
        return player;
    }

    [Fact]
    public async Task OnePressMakesOneFfxivEurekaTrackerAndItsPasswordIsOnlyInTheTwoCopies()
    {
        object? now = None;
        var service = Relays(() => now);
        using var player = await InPagos(service);
        await player.Second(130);
        Assert.Equal(LiveRelayState.None, player.View.Relay!.State);
        Assert.Empty(Presses(service)); // Never by itself.

        now = Making;
        player.Tracker.MakeRelay(player.Ms);
        player.Tracker.MakeRelay(player.Ms);
        Assert.Equal(LiveRelayState.Making, player.View.Relay!.State);
        await player.Second(7);
        player.Tracker.MakeRelay(player.Ms); // While it is being made another press is none.
        now = Made;
        await player.Second(4);
        player.Tracker.MakeRelay(player.Ms);
        await player.Second(70);

        Assert.Single(Presses(service), r => r.Json.GetProperty("make").GetBoolean());
        Assert.InRange(Presses(service).Count(), 2, 5);
        Assert.Equal("""{"v":1,"ticket":"ticket-ticket-ticket","zone":"pagos","make":true}""", Presses(service).First().Body);
        var made = player.View.Relay!;
        Assert.Equal((LiveRelayState.Made, "abc123", "made up & secret#1", 2), (made.State, made.Id, made.Password, made.Waiting));
        // All of it behind the #, so it is in no server's log. The zone is first, as in every link of the page.
        Assert.Equal(Page + "#pagos&tracker=abc123&trackerpw=made%20up%20%26%20secret%231",
            LiveTrackerProtocol.RelayLink(Page, "pagos", made));
        Assert.Null(LiveTrackerProtocol.RelayLink("no address", "pagos", made));
        Assert.Equal("https://ffxiv-eureka.com/abc123", LiveTrackerProtocol.EurekaAddress(made.Id));

        player.Tracker.Leave();
        var told = player.View + string.Concat(player.Log) + string.Concat(service.Requests.Select(r => r.Url + r.Headers + r.Body));
        Assert.DoesNotContain("secret", told);
        Assert.DoesNotContain("abc123", told);
        Assert.All(service.Requests, r => Assert.StartsWith(Address, r.Url)); // Never ffxiv-eureka itself.
    }

    [Fact]
    public async Task AfterLeavingItIsStillThereToShareUntilTheNextOneIsMade()
    {
        object? now = Made;
        var service = Relays(() => now);
        using var player = await InPagos(service);
        Assert.Null(player.View.Last);
        player.Tracker.Leave();
        Assert.Null(player.View.Relay);
        Assert.Equal(("pagos", "abc123"), (player.View.Last!.Value.Zone, player.View.Last.Value.Relay.Id));
        now = None;
        player.Press();
        await player.Second(2);
        Assert.Equal((LiveRelayState.None, "abc123"), (player.View.Relay!.State, player.View.Last!.Value.Relay.Id));
        now = new { status = "made", id = "next01", password = "other", waiting = 0 };
        player.Tracker.MakeRelay(player.Ms);
        await player.Second(2);
        Assert.Null(player.View.Last);
        player.Tracker.Leave();
        Assert.Equal("next01", player.View.Last!.Value.Relay.Id);
        player.Tracker.Dispose();
        Assert.Null(player.View.Last);
    }

    [Theory]
    [InlineData("wait", LiveRelayState.Wait)]
    [InlineData("refused", LiveRelayState.Refused)]
    [InlineData("off", LiveRelayState.Off)]
    [InlineData("gone", LiveRelayState.Gone)]
    [InlineData("unavailable", LiveRelayState.NoAnswer)]
    [InlineData("unsure", LiveRelayState.Unsure)]
    [InlineData("made", LiveRelayState.Unsure)] // without an ID and a password
    [InlineData("something new", LiveRelayState.Unsure)]
    public async Task ANoIsSaidAndOnlyAnotherPressAsksAgain(string status, object state)
    {
        object? now = None;
        var service = Relays(() => now);
        using var player = await InPagos(service);
        now = new { status, waiting = 0 };
        player.Tracker.MakeRelay(player.Ms);
        await player.Second(200);
        Assert.Equal(state, player.View.Relay!.State);
        Assert.Single(Presses(service));
        player.Tracker.MakeRelay(player.Ms);
        await player.Second(2);
        Assert.Equal(2, Presses(service).Count(r => r.Json.GetProperty("make").GetBoolean()));
    }

    [Fact]
    public async Task ALostAnswerToThePressIsAskedAboutAndNeverPressedAgain()
    {
        object? now = None;
        var service = Relays(() => now);
        var usual = service.Instead!;
        using var player = await InPagos(service);
        service.Instead = sent => sent.Url.EndsWith("/eureka") ? Service.Say(502, "{}") : usual(sent);
        player.Tracker.MakeRelay(player.Ms);
        await player.Second(10);
        Assert.Equal(LiveRelayState.Making, player.View.Relay!.State);
        now = Made;
        service.Instead = usual;
        await player.Second(4);
        Assert.True(player.View.Relay!.Made);
        Assert.Single(Presses(service), r => r.Json.GetProperty("make").GetBoolean());
    }

    [Fact]
    public async Task WhatIsStillToBeWrittenIsAskedAboutOnceAndReportsGoOn()
    {
        object? now = Made; // 2 to be written, as the service says before it wrote them.
        var service = Relays(() => now);
        using var player = await InPagos(service);
        now = new { status = "made", id = "abc123", password = "made up & secret#1", waiting = 0 };
        await player.Second(15);
        Assert.Equal((true, 0), (player.View.Relay!.Made, player.View.Relay.Waiting));
        Assert.False(Assert.Single(Presses(service)).Json.GetProperty("make").GetBoolean());

        // It stays unwritten: once after each report, and a no to the question takes nothing away.
        now = Made;
        await player.Second(61);
        var usual = service.Instead!;
        service.Instead = sent => sent.Url.EndsWith("/eureka") ? Service.Say(503, "{}") : usual(sent);
        var (asked, told) = (Presses(service).Count(), service.Events.Count());
        await player.Second(300);
        Assert.Equal((true, 2), (player.View.Relay!.Made, player.View.Relay.Waiting));
        Assert.InRange(service.Events.Count() - told, 4, 5);
        Assert.InRange(Presses(service).Count() - asked, 4, 6);
    }

    [Fact]
    public async Task WithoutTheServiceSayingSoOrOutsideEurekaThereIsNoSuchButton()
    {
        var service = Relays(() => null);
        using var player = await InPagos(service);
        Assert.Null(player.View.Relay);
        player.Tracker.MakeRelay(player.Ms);
        await player.Second(3);
        var wrong = Relays(() => Made);
        using var horn = new Player(wrong) { Fates = [A, B] };
        horn.Press();
        await horn.Second(2);
        Assert.Equal(LiveState.Live, horn.View.State);
        Assert.Null(horn.View.Relay);
        Assert.Empty(Presses(service).Concat(Presses(wrong)));
    }

    [Fact]
    public async Task ReportsGoOnWhileItIsBeingMade()
    {
        var service = Relays(() => Making);
        using var player = await InPagos(service);
        player.Fates = [A, B, C];
        await player.Second(8);
        Assert.Contains(service.Events, r => r.Body.Contains(C.FateId.ToString()));
        Assert.InRange(Presses(service).Count(), 1, 4);
    }

    [Fact]
    public void ItsWordsArePlain()
    {
        foreach (var state in Enum.GetValues<LiveRelayState>())
            Assert.NotEmpty(LiveTrackerWords.Relay(new(state), 0));
        Assert.Contains("in 3 min", LiveTrackerWords.Relay(new(LiveRelayState.Wait, RetryAtMs: 150_000), 0));
        Assert.StartsWith("1 NM is", LiveTrackerWords.Relay(new(LiveRelayState.Made, "abc123", "x", 1), 0));
        Assert.Equal("LiveRelay Made", new LiveRelay(LiveRelayState.Made, "abc123", "x").ToString());
    }

    [Fact]
    public async Task OneMatchingFateDoesNotJoinAnotherInstance()
    {
        var service = new Service();
        using var first = new Player(service) { Fates = [A, B] };
        first.Press();
        await first.Second();
        using var stranger = new Player(service) { Fates = [B, C] };
        stranger.Press();
        await stranger.Second(30);
        Assert.Equal((LiveState.Checking, "", first.View.Code), (stranger.View.State, stranger.View.Code, stranger.View.MaybeCode));
        Assert.DoesNotContain(service.Events, r => r.Body.Contains(C.FateId.ToString())); // Not a word into the wrong tracker.

        stranger.Fates = [B, C, D, E];
        await stranger.Second(20);
        Assert.Equal(LiveState.Live, stranger.View.State);
        Assert.NotEqual(first.View.Code, stranger.View.Code);
        Assert.True(stranger.View.WasOther);
        Assert.Equal("The first one was another instance. This one is yours.", LiveTrackerWords.Status(stranger.View));
    }

    [Fact]
    public async Task TheFirstFateOpensThePageAsCheckingAndTheSecondSettlesIt()
    {
        var service = new Service();
        using var first = new Player(service) { Fates = [A] };
        first.Press();
        await first.Second(2);
        Assert.Equal(LiveState.Live, first.View.State); // Nobody has this FATE: a new tracker, so it can't be a wrong one.
        first.Fates = [A, B];
        await first.Second();

        using var friend = new Player(service) { Fates = [B] };
        friend.Press();
        await friend.Second(2);
        var view = friend.View;
        Assert.Equal((LiveState.Checking, "", first.View.Code), (view.State, view.Code, view.MaybeCode));
        Assert.True(friend.Tracker.TakeOpen(friend.Ms));
        Assert.Equal($"https://site.example/?live={view.MaybeCode}&check={view.Check}#north-horn",
            LiveTrackerProtocol.Link("https://site.example", view.Zone, view.MaybeCode, view.Check));
        var events = service.Events.Count();
        await friend.Second(12);
        Assert.Equal(events, service.Events.Count()); // Not a word into it before it is sure.

        first.Fates = [A, B, C]; // The first player's plugin sees it too.
        await first.Second();
        friend.Fates = [B, C];
        await friend.Second(16);
        Assert.Equal((LiveState.Live, first.View.Code, false), (friend.View.State, friend.View.Code, friend.View.WasOther));
        Assert.Equal(view.Check, service.Finds.Last().Json.GetProperty("check").GetString());
    }

    [Fact]
    public async Task WhileCheckingANewFateIsAskedAboutAtOnce()
    {
        var service = new Service();
        using var first = new Player(service) { Fates = [A] };
        first.Press();
        await first.Second(2);
        using var friend = new Player(service) { Fates = [A] };
        friend.Press();
        await friend.Second(2);
        Assert.Equal(LiveState.Checking, friend.View.State);
        var asked = service.Finds.Count();
        await friend.Second(2);
        Assert.Equal(asked, service.Finds.Count()); // Nothing new, so it waits.
        friend.Fates = [A, B];
        await friend.Second();
        Assert.Equal(asked + 1, service.Finds.Count());
        await friend.Second(2);
        Assert.Equal(asked + 1, service.Finds.Count()); // Once for one FATE.
    }

    [Fact]
    public async Task AFateAloneIsAskedAboutWhenItIsAFewSecondsOld()
    {
        var service = new Service();
        using var player = new Player(service);
        player.UnixMs = () => T0 * 1000 + player.Ms;
        player.Fates = [Fate(2072, T0 + player.Ms / 1000 + 1)];
        player.Press();
        await player.Second(5);
        Assert.Empty(service.Requests);
        await player.Second(3);
        Assert.Single(service.Finds);
    }

    [Fact]
    public async Task ACheckingAnswerIsOnlyShownForAFateOfOurs()
    {
        var service = new Service { Instead = _ => Service.Checking("K7M4X", (9999, T0)) };
        using var player = new Player(service) { Fates = [A] };
        player.Press();
        await player.Second(3);
        Assert.Equal((LiveState.Checking, ""), (player.View.State, player.View.MaybeCode));
        Assert.False(player.Tracker.TakeOpen(player.Ms));

        service.Instead = _ => Service.Checking("K7M4X", (A.FateId, A.StartedAt));
        using var eureka = new Player(service) { Fates = [A, B], Territory = ForayZones.EurekaPagos };
        eureka.Press();
        await eureka.Second(3);
        Assert.Equal("K7M4X", eureka.View.MaybeCode); // The service names one there only to the key that filled it.
        Assert.Empty(service.Events);
    }

    [Fact]
    public async Task TheDataCenterGoesOutAfterThePressAndOnlyToFindTheTracker()
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(65);
        Assert.Equal("light", Assert.Single(service.Finds).Json.GetProperty("dc").GetString());
        Assert.DoesNotContain(service.Events, r => r.Body.Contains("light", StringComparison.OrdinalIgnoreCase));
        foreach (var odd in new[] { null, "", "Some One", "Light7", new string('a', 17) })
            Assert.Null(LiveTrackerProtocol.DataCenter(odd));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task TheServicesWordAloneIsNotEnoughToJoin(int agreed)
    {
        // One real pair and one we never sent, or the same pair twice.
        (uint, long)[] pairs = [(B.FateId, B.StartedAt), agreed == 1 ? (9999, T0) : (B.FateId, B.StartedAt)];
        var service = new Service { Instead = _ => Service.Found("joined", "K7M4X", pairs) };
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(5);
        Assert.Equal(LiveState.Checking, player.View.State);
        Assert.Empty(service.Events);
    }

    [Fact]
    public async Task OnlyTheseThingsAreSent()
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B], Encounters = [new(49, 1, T0 + 10, 170)] };
        player.Press();
        await player.Second(2);
        player.Fates = [A, C];
        player.Encounters = [new(49, 3, T0 + 190, 600)];
        await player.Second(2);
        player.Encounters = [];
        await player.Second(70);

        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var request in service.Requests)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal($"Content-Type: application/json\r\nContent-Length: {request.Body.Length}", Headers(request));
            Assert.StartsWith(Address + "/api/live/", request.Url);
            Collect(request.Json, "");
        }
        Assert.Equal(["events", "events.end", "events.id", "events.kind", "events.start", "events.state", "events.until",
            "fates", "fates.id", "fates.start", "ticket", "v", "zone"], names.Where(n => n != "dc"));
        var all = string.Concat(service.Requests.Select(r => r.Body));
        Assert.DoesNotContain("123.5", all); // where the FATE is
        Assert.DoesNotContain("678.25", all);

        var events = service.Events.SelectMany(r => r.Json.GetProperty("events").EnumerateArray())
            .Select(e => $"{e.GetProperty("kind")} {e.GetProperty("id")} {e.GetProperty("state")}").ToArray();
        Assert.Equal(["fate 2072 up", "fate 2060 up", "ce 49 join", "fate 2061 up", "fate 2060 over", "ce 49 battle", "ce 49 over"], events);

        static string Headers(Sent request) => string.Join("\r\n", request.Headers.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Where(h => !h.StartsWith("Content-Length")).Append($"Content-Length: {request.Body.Length}"));

        void Collect(JsonElement value, string path)
        {
            if (value.ValueKind == JsonValueKind.Array)
                foreach (var item in value.EnumerateArray()) Collect(item, path);
            if (value.ValueKind != JsonValueKind.Object) return;
            foreach (var member in value.EnumerateObject())
            {
                names.Add(path + member.Name);
                Collect(member.Value, path + member.Name + ".");
            }
        }
    }

    [Fact]
    public async Task OnlyChangesAreSentAndOnceAMinuteThatItIsStillHere()
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        for (var i = 0; i < 302; i++)
        {
            player.Fates = [A with { Progress = (byte)(i % 90) }, B with { X = i }];
            player.Encounters = [new(49, 1, T0, (uint)(400 - i))];
            await player.Second();
        }
        Assert.Single(service.Finds);
        Assert.Equal(1 + 5, service.Events.Count());
        Assert.All(service.Events.Skip(1), r => Assert.Empty(r.Json.GetProperty("events").EnumerateArray()));
    }

    [Theory]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(429)]
    [InlineData(302)]
    [InlineData(0)]
    public async Task ADeadServiceIsAskedLessAndLessAndGetsTheLatestAfterwards(int status)
    {
        var down = false;
        var service = new Service();
        service.Instead = _ => !down ? null : status == 0 ? throw new HttpRequestException("down") : Service.Say(status, "<html>");
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(2);
        down = true;
        var before = service.Requests.Count;
        player.Fates = [A, C];
        await player.Second(5);
        Assert.True(player.View.Trouble);
        player.Fates = [A];
        await player.Second(595);
        Assert.InRange(service.Requests.Count - before, 10, 16); // 2, 4, 8 ... 60 seconds, not 600 times
        Assert.Single(player.Log);

        down = false;
        var after = service.Events.Count();
        await player.Second(61);
        Assert.False(player.View.Trouble);
        var late = service.Events.Skip(after).First().Json.GetProperty("events").EnumerateArray()
            .Select(e => $"{e.GetProperty("id")} {e.GetProperty("state")}").ToArray();
        Assert.Equal(["2060 over", "2061 over"], late); // C's start alone would be old news.
    }

    [Fact]
    public async Task RetryAfterIsKept()
    {
        var service = new Service();
        service.Instead = _ =>
        {
            var answer = Service.Say(429, "{}");
            answer.Headers.Add("Retry-After", "120");
            return answer;
        };
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(120);
        Assert.Single(service.Requests);
        await player.Second(2);
        Assert.Equal(2, service.Requests.Count);
    }

    [Fact]
    public async Task AServiceThatHangsHoldsUpNothingAndIsGivenUp()
    {
        var service = new Service { Hold = new TaskCompletionSource() };
        using var player = new Player(service, TimeSpan.FromMilliseconds(300)) { Fates = [A, B] };
        player.Press();
        player.Tracker.Look(Horn, player.Fates, null, T0 * 1000, player.Ms);
        var request = player.Tracker.Send(player.Ms, () => player.Ms);
        Assert.False(request.IsCompleted); // The game's thread is back already.
        for (var i = 0; i < 50; i++) // One request at a time, however often it is asked.
            Assert.True(player.Tracker.Send(player.Ms + i * 1000, () => player.Ms).IsCompleted);
        await request.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Single(service.Requests);
        Assert.True(player.View.Trouble);
    }

    [Theory]
    [InlineData("stop", LiveState.Off)]
    [InlineData("leave", LiveState.LeftInstance)]
    [InlineData("other zone", LiveState.LeftInstance)]
    [InlineData("unload", LiveState.Off)]
    public async Task StoppingLeavingAndUnloadingCutOffTheRequestAndEndIt(string how, object state)
    {
        var service = new Service { Hold = new TaskCompletionSource() };
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        player.Tracker.Look(Horn, player.Fates, null, T0 * 1000, player.Ms);
        var request = player.Tracker.Send(player.Ms, () => player.Ms);
        Assert.True(SpinWait.SpinUntil(() => { lock (service.Requests) return service.Requests.Count == 1; }, 20_000));
        switch (how)
        {
            case "stop": player.Tracker.Stop(); break;
            case "leave": player.Tracker.Leave(); break;
            case "unload": player.Tracker.Dispose(); break;
            default: player.Territory = ForayZones.SouthHorn; player.Tracker.Look(player.Territory, player.Fates, null, T0 * 1000, player.Ms); break;
        }
        await request.WaitAsync(TimeSpan.FromSeconds(3)); // Not the 5 seconds of the time limit: it was cut off.
        Assert.Equal((LiveState)state, player.View.State);
        service.Hold = null;
        await player.Second(200);
        Assert.Single(service.Requests);
        Assert.Equal(how != "unload", player.Press());
    }

    [Fact]
    public async Task ANewInstanceStartsFromNothing()
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(2);
        var first = player.View.Code;
        player.Tracker.Leave(); // The same zone again, so only the change of zone tells.
        player.Fates = [Fate(2072, T0 + 5000), Fate(2060, T0 + 5100)];
        await player.Second(100);
        Assert.Equal(2, service.Requests.Count); // Off until pressed again.
        player.Press();
        await player.Second(2);
        Assert.NotEqual(first, player.View.Code);
        Assert.DoesNotContain((A.StartedAt).ToString(), string.Concat(service.Requests.Skip(2).Select(r => r.Body)));
    }

    [Fact]
    public async Task AnotherInstanceSaidByTheServiceStopsIt()
    {
        var service = new Service();
        service.Instead = r => r.Url.EndsWith("/events") ? Service.Say(409, """{"v":1,"status":"otherInstance"}""") : null;
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(100);
        Assert.Equal(LiveState.OtherInstance, player.View.State);
        Assert.Single(service.Events);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(403)]
    public async Task AGoneTrackerIsLookedForAgainAndGetsEverything(int status)
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(2);
        service.Instead = r => r.Url.EndsWith("/events") ? Service.Say(status, "{}") : null;
        player.Fates = [A, B, C];
        await player.Second(1);
        Assert.Equal("", player.View.Code);
        service.Instead = null;
        await player.Second(50);
        Assert.Single(service.Finds); // At most once a minute.
        await player.Second(15);
        Assert.Equal(LiveState.Live, player.View.State);
        Assert.Equal(3, service.Events.Last().Json.GetProperty("events").GetArrayLength());
    }

    private const string ClosedBody = """{"v":1,"status":"closed"}""";

    [Fact]
    public async Task AnUnknownKeyIsSaidAskedLessAndLessAndRecoversByItself()
    {
        var closed = true;
        var service = new Service();
        service.Instead = _ => closed ? Service.Say(403, ClosedBody) : null;
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(10);
        Assert.Single(service.Requests);
        Assert.True(player.View is { State: LiveState.Waiting, Closed: true, Trouble: false });
        Assert.Equal("Your key isn't on our tracker list yet. Ask us.", LiveTrackerWords.Status(player.View));

        await player.Second(900); // After 30 s, 1, 2 and then every 5 minutes.
        Assert.Equal(6, service.Requests.Count);
        var line = Assert.Single(player.Log);
        Assert.Contains("doesn't know this key", line);
        Assert.DoesNotContain("ticket", line);

        closed = false;
        await player.Second(300);
        Assert.True(player.View is { State: LiveState.Live, Closed: false });
    }

    [Fact]
    public async Task AKeyTakenOffTheListKeepsTheTrackerAndSendsTheSameAgain()
    {
        var closed = false;
        var service = new Service();
        service.Instead = r => closed && r.Url.EndsWith("/events") ? Service.Say(403, ClosedBody) : null;
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(2);
        var code = player.View.Code;
        closed = true;
        player.Fates = [A, B, C];
        await player.Second(5);
        Assert.True(player.View.Closed);
        Assert.Equal(code, player.View.Code);
        var refused = service.Events.Count();
        await player.Second(20);
        Assert.Equal(refused, service.Events.Count());
        closed = false;
        await player.Second(30);
        Assert.False(player.View.Closed);
        Assert.Contains("2061", service.Events.Last().Body);
        Assert.Single(service.Finds);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(0)]
    public async Task OtherFaultsKeepTheirOwnWords(int status)
    {
        var service = new Service();
        service.Instead = r => !r.Url.EndsWith("/events") ? null
            : status == 0 ? throw new HttpRequestException("down") : Service.Say(status, """{"v":1,"status":"notFound"}""");
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(3);
        Assert.False(player.View.Closed);
        Assert.NotEqual(LiveTrackerWords.UnknownKey, LiveTrackerWords.Status(player.View));
    }

    /// <summary>
    /// The game's "StartTimestamp" is the end of the present step (seen 26 Dec 2026): 3 minutes to join, 10 seconds of warmup,
    /// then the battle's whole length.
    /// </summary>
    [Theory]
    [InlineData(49, 1200)]
    [InlineData(64, 3600)]
    public async Task AnEncounterSaysWhenEachStepEndsAndWhenTheFightBegan(uint id, int length)
    {
        var service = new Service();
        var at = 0L; // Seconds since T0, as the player's clock will be.
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(2);
        long Now() => T0 + player.Ms / 1000;

        async Task Step(byte state, int left, int seconds)
        {
            at = Now() + left;
            for (var i = 0; i < seconds; i++)
            {
                player.Encounters = [new(id, state, at, (uint)(left - i), (uint)length)];
                await player.Second();
            }
        }

        JsonElement Last() => service.Events.SelectMany(r => r.Json.GetProperty("events").EnumerateArray())
            .Last(e => e.GetProperty("kind").GetString() == "ce");

        foreach (var (state, name, left) in new[] { ((byte)1, "join", 180), ((byte)2, "warmup", 10) })
        {
            await Step(state, left, 3);
            Assert.Equal(name, Last().GetProperty("state").GetString());
            Assert.Equal(at, Last().GetProperty("until").GetInt64());
            Assert.False(Last().TryGetProperty("start", out _));
        }

        var began = Now() + 1;
        await Step(3, length, 30);
        Assert.Equal("battle", Last().GetProperty("state").GetString());
        Assert.Equal(at, Last().GetProperty("until").GetInt64());
        Assert.InRange(Last().GetProperty("start").GetInt64(), began - 2, began);

        player.Encounters = [];
        await player.Second(2);
        Assert.Equal("over", Last().GetProperty("state").GetString());
        Assert.InRange(Last().GetProperty("start").GetInt64(), began - 2, began);
        Assert.True(Last().GetProperty("start").GetInt64() <= Last().GetProperty("end").GetInt64());
    }

    [Theory]
    [InlineData(1, 1200u)] // Over while it could still be joined.
    [InlineData(3, 0u)] // A battle of unknown length.
    [InlineData(3, 60u)] // More left than the battle is long.
    public async Task WithoutAKnownBeginningAnEncounterCarriesNoStart(byte state, uint length)
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B], Encounters = [new(49, state, T0 + 2000, 900, length)] };
        player.Press();
        await player.Second(3);
        player.Encounters = [];
        await player.Second(3);
        var said = service.Events.SelectMany(r => r.Json.GetProperty("events").EnumerateArray())
            .Where(e => e.GetProperty("kind").GetString() == "ce").ToArray();
        Assert.NotEmpty(said);
        Assert.All(said, e => Assert.False(e.TryGetProperty("start", out _)));
        Assert.Equal("over", said[^1].GetProperty("state").GetString());
    }

    [Fact]
    public async Task ARefusedMessageIsNotRepeated()
    {
        var service = new Service();
        service.Instead = r => r.Url.EndsWith("/events") ? Service.Say(400, "{}") : null;
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(30);
        Assert.Single(service.Events);
        service.Instead = _ => Service.Say(400, "{}");
        using var other = new Player(service) { Fates = [A, B] };
        other.Press();
        await other.Second(30);
        Assert.Equal(LiveState.Refused, other.View.State);
    }

    /// <summary>What the service says to a key that comes back to its own last tracker with one FATE.</summary>
    private static HttpResponseMessage Back(FateSnapshot agreed, bool write) => Service.Say(200, JsonSerializer.Serialize(write
        ? new { v = 1, status = "checking", code = "K7M4X", check = "check-check-check-1", back = true, ticket = "ticket-ticket-ticket", agreed = new[] { new { id = agreed.FateId, start = agreed.StartedAt } } }
        : (object)new { v = 1, status = "checking", code = "K7M4X", check = "check-check-check-1", agreed = new[] { new { id = agreed.FateId, start = agreed.StartedAt } } }));

    [Theory]
    [InlineData(Horn)]
    [InlineData(ForayZones.EurekaPagos)]
    public async Task AfterAReloadOneFateFindsItsOwnTrackerAgain(uint territory)
    {
        foreach (var write in new[] { true, false })
        {
            var service = new Service { Instead = r => r.Url.EndsWith("/find") ? Back(A, write) : Service.Say(200, """{"v":1,"status":"ok"}""") };
            using var player = new Player(service) { Territory = territory, Fates = [A] };
            await player.Second(10);
            player.Press();
            await player.Second(3);
            Assert.Equal(write ? LiveState.Live : LiveState.Checking, player.View.State);
            Assert.Equal("K7M4X", write ? player.View.Code : player.View.MaybeCode);
            Assert.Equal(write, service.Events.Any());
            Assert.True(player.Tracker.TakeOpen(player.Ms)); // the page is there at once either way
        }
    }

    [Fact]
    public async Task ItsOwnTrackerIsNotTakenWithoutAFateOfOurs()
    {
        var service = new Service { Instead = _ => Back(B, true) };
        using var player = new Player(service) { Fates = [A] };
        player.Press();
        await player.Second(20);
        Assert.Empty(service.Events);
        Assert.Equal(("", ""), (player.View.Code, player.View.MaybeCode));
    }

    [Fact]
    public async Task InEurekaOneFateIsAskedAboutOnlyInTheFirstVisitAndARefusalWaitsForTheSecond()
    {
        var service = new Service();
        service.Instead = r => r.Url.EndsWith("/find") && r.Json.GetProperty("fates").GetArrayLength() == 1 ? Service.Say(400, "{}") : null;
        using var player = new Player(service) { Territory = ForayZones.EurekaPagos, Fates = [A] };
        player.Press();
        await player.Second(60);
        Assert.Single(service.Finds);
        Assert.Equal(LiveState.Waiting, player.View.State);
        Assert.DoesNotContain("Nothing is sent", LiveTrackerWords.Status(player.View));
        player.Fates = [A, B];
        await player.Second(3);
        Assert.Equal(LiveState.Live, player.View.State);

        player.Tracker.Leave();
        var before = service.Finds.Count();
        player.Fates = [C];
        player.Press();
        await player.Second(60);
        Assert.Equal(before, service.Finds.Count());
    }

    [Fact]
    public async Task ATeleportOrARaidDoesNotEndTheFates()
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B], Encounters = [new(49, 3, T0, 100)] };
        player.Press();
        await player.Second(2);
        var before = service.Requests.Count;
        player.Tracker.Gap(paused: false, player.Ms);
        (player.Fates, player.Encounters) = ([], []); // The lists are still filling up.
        await player.Second(3);
        (player.Fates, player.Encounters) = ([A], [new(49, 3, T0, 90)]);
        await player.Second(10);
        var late = service.Requests.Skip(before).SelectMany(r => r.Json.GetProperty("events").EnumerateArray()).ToArray();
        Assert.Equal(["2060 over"], late.Select(e => $"{e.GetProperty("id")} {e.GetProperty("state")}"));

        // In a raid it knows nothing, so it doesn't say it is still here.
        before = service.Requests.Count;
        for (var i = 0; i < 200; i++)
        {
            player.Ms += 1000;
            player.Tracker.Gap(paused: true, player.Ms);
            await player.Tracker.Send(player.Ms, () => player.Ms);
        }
        Assert.Equal(before, service.Requests.Count);
        Assert.True(player.View.Paused);
    }

    [Fact]
    public async Task ThePageOpensByItselfOnlyRightAfterThePress()
    {
        var service = new Service();
        using var quick = new Player(service) { Fates = [A, B] };
        quick.Press();
        Assert.False(quick.Tracker.TakeOpen(quick.Ms));
        await quick.Second();
        Assert.True(quick.Tracker.TakeOpen(quick.Ms));
        Assert.False(quick.Tracker.TakeOpen(quick.Ms));

        using var slow = new Player(service) { Fates = [A], Territory = ForayZones.EurekaPagos };
        slow.Press();
        await slow.Second(20);
        slow.Fates = [A, B];
        await slow.Second();
        Assert.Equal(LiveState.Live, slow.View.State);
        Assert.False(slow.Tracker.TakeOpen(slow.Ms)); // He may be in a fight by now.
    }

    [Theory]
    [InlineData("""{"status":"opened","code":"K7M4X/../x","ticket":"ticket-ticket-ticket"}""")]
    [InlineData("""{"status":"opened","code":"K7M4X\n","ticket":"ticket-ticket-ticket"}""")]
    [InlineData("""{"status":"opened","code":"K7M4X","ticket":"short"}""")]
    [InlineData("""{"status":"opened"}""")]
    [InlineData("""[1]""")]
    [InlineData("<html>")]
    [InlineData("")]
    public async Task AStrangeAnswerIsNoAnswer(string body)
    {
        var service = new Service { Instead = _ => Service.Say(200, body) };
        using var player = new Player(service) { Fates = [A, B] };
        player.Press();
        await player.Second(3);
        Assert.Equal("", player.View.Code);
        Assert.True(player.View.Trouble);
    }

    [Fact]
    public async Task AnEndlessAnswerIsNotReadToTheEnd()
    {
        var service = new Service { Instead = _ => Service.Say(200, new string(' ', LiveTrackerHttp.MaxAnswerBytes + 1)) };
        using var http = new LiveTrackerHttp(service, TimeSpan.FromSeconds(5));
        Assert.Equal(0, (await http.Post(new Uri(Address), [], default)).Status);
    }

    [Fact]
    public async Task AEurekaTrackerReachesTheOthersInTheInstanceAndNobodyElse()
    {
        var service = new Service();
        Player In(params FateSnapshot[] fates) => new(service) { Fates = [.. fates], Territory = ForayZones.EurekaPagos };
        using var one = In(A, B);
        using var two = In(A, B);
        using var elsewhere = In(C, D);
        one.Tracker.GiveEureka("abc123"); // Before the press: goes nowhere.
        await one.Second(100);
        Assert.Empty(service.Requests);
        foreach (var player in new[] { one, two, elsewhere })
        {
            player.Press();
            await player.Second(3);
        }
        Assert.DoesNotContain(service.Requests, r => r.Body.Contains("eureka"));

        one.Tracker.GiveEureka("abc123");
        await one.Second(130);
        Assert.Single(service.Requests, r => r.Body.Contains("\"eureka\":\"abc123\"")); // Once, not each minute.
        await two.Second(61);
        await elsewhere.Second(61);
        Assert.Equal(["abc123"], two.View.Eureka);
        Assert.Empty(elsewhere.View.Eureka);

        two.Tracker.GiveEureka("xyz789");
        await two.Second(2);
        await one.Second(61);
        Assert.Equal(["xyz789", "abc123"], one.View.Eureka); // Both are kept, the newest first.

        one.Tracker.Leave();
        Assert.Empty(one.View.Eureka);
        one.Press();
        await one.Second(130);
        Assert.Equal(2, service.Requests.Count(r => r.Body.Contains("eureka"))); // Forgotten: the new visit passes nothing on.
    }

    [Fact]
    public async Task AGoneTrackerGetsTheEurekaTrackerAgainAndOtherZonesNever()
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B], Territory = ForayZones.EurekaPagos };
        player.Press();
        player.Tracker.GiveEureka("abc123");
        await player.Second(3);
        service.Trackers.Clear();
        await player.Second(130);
        Assert.Equal(2, service.Requests.Count(r => r.Body.Contains("abc123")));

        service.Requests.Clear();
        using var horn = new Player(service) { Fates = [A, B] };
        horn.Press();
        horn.Tracker.GiveEureka("abc123");
        await horn.Second(70);
        Assert.DoesNotContain(service.Requests, r => r.Body.Contains("abc123"));
        Assert.Empty(horn.View.Eureka);
    }

    [Fact]
    public void OnlyIdsAreTakenFromTheListOfEurekaTrackers()
    {
        static IReadOnlyList<string>? Read(string json) => LiveTrackerProtocol.Eureka(Encoding.UTF8.GetBytes(json));
        Assert.Equal(["abc123", "b-_456"], Read("""{"eureka":["abc123","https://x.example/",null,"abc123","","b-_456","#bad?1","abc123/"]}"""));
        Assert.Equal(5, Read("""{"eureka":["aaaaa1","aaaaa2","aaaaa3","aaaaa4","aaaaa5","aaaaa6"]}""")!.Count);
        Assert.Null(Read("""{"status":"ok"}"""));
    }

    /// <summary>
    /// The same steps against the real service on this PC. Runs only with XIVFORAYS_LIVE_SERVICE set to its address, for example
    /// http://localhost:5188, and refuses any other PC.
    /// </summary>
    [SkippableFact]
    public async Task TheRealServiceOnThisPcKeepsTheContract()
    {
        var address = Environment.GetEnvironmentVariable("XIVFORAYS_LIVE_SERVICE");
        Skip.If(string.IsNullOrEmpty(address));
        Assert.True(new Uri(address!).IsLoopback);
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };
        // Starts nobody used before, or an earlier run would be the same instance.
        var t = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 1200;
        Player In(uint zone, params (uint Id, long Start)[] fates) =>
            new(handler) { Territory = zone, Fates = [.. fates.Select(f => Fate(f.Id, f.Start))] };
        using var one = In(ForayZones.EurekaPagos, (1351, t), (1352, t + 60));
        using var two = In(ForayZones.EurekaPagos, (1352, t + 60), (1351, t));
        using var oneFateOnly = In(ForayZones.EurekaPagos, (1351, t), (1352, t + 61));
        using var elsewhere = In(ForayZones.EurekaPagos, (1351, t + 5), (1352, t + 70));
        using var horn = In(ForayZones.NorthHorn, (2072, t), (2073, t + 300));
        using var hornChecking = In(ForayZones.NorthHorn, (2072, t));
        var all = new[] { one, two, oneFateOnly, elsewhere, horn, hornChecking };
        foreach (var player in all)
        {
            player.UnixMs = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Assert.True(player.Press(address!));
            await player.Second(2);
            Assert.False(player.View.Trouble, string.Join(" ", player.Log));
        }
        Assert.Equal([LiveState.Live, LiveState.Live, LiveState.Checking, LiveState.Live, LiveState.Live, LiveState.Checking], all.Select(p => p.View.State));
        Assert.Equal(one.View.Code, two.View.Code);
        Assert.Equal(3, new[] { one, elsewhere, horn }.Select(p => p.View.Code).Distinct().Count());

        Assert.Equal(horn.View.Code, hornChecking.View.MaybeCode);
        hornChecking.Fates = [.. horn.Fates];
        await hornChecking.Second(2);
        Assert.Equal((LiveState.Live, horn.View.Code), (hornChecking.View.State, hornChecking.View.Code));

        horn.Encounters = [new(49, 1, t + 400, 170)];
        horn.Fates = [horn.Fates[0]];
        await horn.Second(2);
        horn.Encounters = [];
        await horn.Second(62);
        one.Tracker.GiveEureka("abc123");
        await one.Second(2);
        two.Tracker.GiveEureka("xyz789");
        await two.Second(2);
        await one.Second(62);
        Assert.Equal(["xyz789", "abc123"], one.View.Eureka);
        await elsewhere.Second(62);
        Assert.Empty(elsewhere.View.Eureka);
        Assert.All(all, p => Assert.Empty(p.Log)); // Not one refused message.
    }

    // ---- the visit before the press: the North Horn on 26 December 2026, from the maintainer's own records. Ids and times only. ----

    private const long Came = 1798304672, Reloaded = 1798306093, Pressed = 1798307390; // 17:04:32, 17:28:13 and 17:49:50 UTC
    private const uint NorthPot = 2072;
    private const long NorthPotAt = 1798305871, SouthPotCame = 1798307675, PotTurn = 1804;

    /// <summary>Id, start, and the second its end was seen.</summary>
    private static readonly (uint Id, long Start, long End)[] VisitFates =
    [
        (2081, 1798304815, 1798305007), (2078, 1798305022, 1798305140), (2074, 1798305172, 1798305289), (2079, 1798305320, 1798305401),
        (2084, 1798305411, 1798305488), (2082, 1798305502, 1798305615), (2076, 1798305651, 1798305831), (2083, 1798305861, 1798306079),
        (NorthPot, NorthPotAt, 1798305912), (2077, 1798306104, 1798306272), (2081, 1798306284, 1798306402), (2075, 1798306409, 1798306579),
        (2080, 1798306592, 1798306800), (2078, 1798306835, 1798306936), (2079, 1798306958, 1798307058), (2084, 1798307076, 1798307190),
        (2074, 1798307199, 1798307322), (2076, 1798307350, 1798307457)
    ];

    /// <summary>From when, id, state (0: gone), the end of that step, and the battle's length.</summary>
    private static readonly (long From, uint Id, byte State, long? Ends, uint Length)[] VisitEncounters =
    [
        (1798304971, 64, 1, null, 3600), (1798304972, 52, 1, 1798305152, 1200), (1798305153, 52, 2, 1798305163, 1200),
        (1798305164, 52, 3, 1798306364, 1200), (1798305303, 64, 0, null, 3600), (1798305321, 52, 0, null, 1200),
        (1798305501, 54, 1, 1798305681, 1200), (1798305682, 54, 2, 1798305692, 1200), (1798305693, 54, 3, 1798306893, 1200),
        (1798306200, 54, 0, null, 1200), (1798306380, 60, 1, 1798306560, 1200), (1798306561, 60, 2, 1798306571, 1200),
        (1798306571, 60, 3, 1798307772, 1200), (1798306927, 64, 1, null, 3600), (1798306927, 60, 0, null, 1200),
        (1798307107, 63, 1, 1798307287, 1200), (1798307259, 64, 2, 1798307269, 3600), (1798307270, 64, 3, 1798310870, 3600),
        (1798307288, 63, 2, 1798307298, 1200), (1798307299, 63, 3, 1798308499, 1200)
    ];

    private static async Task Replay(Player player, long from, long to)
    {
        player.UnixMs = () => player.Ms;
        for (player.Ms = (from - 1) * 1000; player.Ms < to * 1000;)
        {
            var now = player.Ms / 1000 + 1;
            player.Fates = [.. VisitFates.Where(f => f.Start <= now && now < f.End).Select(f => Fate(f.Id, f.Start))];
            player.Encounters = [.. VisitEncounters.Where(e => e.From <= now).GroupBy(e => e.Id).Select(g => g.Last()).Where(e => e.State > 0)
                .Select(e => new LiveEncounter(e.Id, e.State, e.Ends, e.State == 3 ? (uint)Math.Min(e.Ends!.Value - now, e.Length) : 0, e.Length))];
            await player.Second();
        }
    }

    private static string[] Told(Service service, string kind) => [.. service.Events.SelectMany(r => r.Json.GetProperty("events").EnumerateArray())
        .Where(e => e.GetProperty("kind").GetString() == kind)
        .Select(e => $"{e.GetProperty("id")} {e.GetProperty("state")} {Time(e, "start")} {Time(e, "end")}")];
    private static string Time(JsonElement e, string name) => e.TryGetProperty(name, out var at) ? at.GetInt64().ToString() : "-";

    [Fact]
    public async Task APressInTheMiddleOfAVisitTellsAllOfIt()
    {
        var service = new Service();
        using var player = new Player(service);
        await Replay(player, Came, Pressed);
        Assert.Empty(service.Requests);

        Assert.True(player.Press());
        await player.Second(3);
        Assert.Equal(LiveState.Live, player.View.State);
        Assert.True(player.Tracker.TakeOpen(player.Ms));
        Assert.Equal(VisitFates.TakeLast(8).Select(f => f.Start), Assert.Single(service.Finds).Json.GetProperty("fates").EnumerateArray()
            .Select(f => f.GetProperty("start").GetInt64()));
        Assert.All(service.Events, r => Assert.InRange(r.Json.GetProperty("events").GetArrayLength(), 0, 32));

        Assert.Equal(VisitFates.SkipLast(1).Select(f => $"{f.Id} over {f.Start} {f.End}").Append("2076 up 1798307350 -").Order(), Told(service, "fate").Order());
        // The page adds 30:04 to the last pot. That is the second in which the south pot really came.
        Assert.Contains($"{NorthPot} over {NorthPotAt} 1798305912", Told(service, "fate"));
        Assert.Equal(SouthPotCame, NorthPotAt + PotTurn);
        Assert.Equal(["64 over - 1798305303", "52 over 1798305164 1798305321", "54 over 1798305693 1798306200", "60 over 1798306571 1798306927",
            "64 battle 1798307270 -", "63 battle 1798307299 -"], Told(service, "ce"));
    }

    [Fact]
    public async Task APluginLoadedDuringTheVisitTellsWhatItSawAndInventsNothing()
    {
        var service = new Service();
        using var player = new Player(service);
        await Replay(player, Reloaded, Pressed);
        player.Press();
        await player.Second(3);
        Assert.Equal(VisitFates.Where(f => f.End > Reloaded).Select(f => f.Start).Order(),
            Told(service, "fate").Select(f => long.Parse(f.Split(' ')[2])).Order());
        Assert.DoesNotContain(NorthPotAt.ToString(), string.Concat(service.Requests.Select(r => r.Body)));
        Assert.Equal("54 over 1798305693 1798306200", Told(service, "ce")[0]); // Its battle was still on, and the game gives its times.
    }

    [Fact]
    public async Task StoppedAndPressedAgainNoEndedEncounterIsToldTwice()
    {
        var service = new Service();
        using var player = new Player(service);
        await Replay(player, Came, Pressed);
        player.Press();
        await player.Second(3);
        var code = player.View.Code;
        player.Tracker.Stop();
        var before = service.Events.Count();
        await player.Second(5);
        Assert.Equal(before, service.Events.Count());
        player.Press();
        await player.Second(3);
        Assert.Equal(code, player.View.Code);
        Assert.Equal(4, Told(service, "ce").Count(e => e.Contains("over")));
        Assert.Equal(2, Told(service, "fate").Count(e => e.Contains(NorthPotAt.ToString()))); // A FATE is known by its start second.
    }

    [Fact]
    public async Task WhatEndedUnseenHasNoEnd()
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B], Encounters = [new(49, 3, T0 + 2000, 900, 1200)] };
        await player.Second(2);
        for (var i = 0; i < 300; i++) // In the raid.
        {
            player.Ms += 1000;
            player.Tracker.Gap(paused: true, player.Ms);
        }
        (player.Fates, player.Encounters) = ([B], []);
        await player.Second(10);
        player.Fates = [];
        await player.Second();
        player.Press();
        await player.Second(3);
        Assert.Equal([$"2072 over {A.StartedAt} -", $"2060 over {B.StartedAt} {T0 + player.Ms / 1000 - 3}"], Told(service, "fate"));
        Assert.Equal([$"49 over {T0 + 800} -"], Told(service, "ce"));
    }

    [Fact]
    public async Task ABattleMadeLongerKeepsItsBeginning()
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B] };
        await player.Second(2);
        player.Encounters = [new(64, 2, T0 + player.Ms / 1000 + 1, 0, 3600)];
        await player.Second();
        var now = T0 + player.Ms / 1000 + 1;
        player.Encounters = [new(64, 3, now + 3600, 3600, 3600)];
        await player.Second(400);
        player.Encounters = [new(64, 3, now + 4200, 3800, 3600)];
        await player.Second(400);
        player.Encounters = [];
        await player.Second();
        player.Press();
        await player.Second(3);
        Assert.Equal([$"64 over {now} {now + 800}"], Told(service, "ce"));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(48)]
    [InlineData(64)]
    public async Task ARaidFirstSeenInTheMiddleHasNoStart(uint id)
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B] };
        foreach (var left in new[] { 3000, 3500, 600 }) // Its end moves at each step.
        {
            player.Encounters = [new(id, 3, T0 + player.Ms / 1000 + 1 + left, (uint)left, 3600)];
            await player.Second(100);
        }
        player.Encounters = [];
        await player.Second();
        player.Press();
        await player.Second(3);
        Assert.Equal([$"{id} over - {T0 + player.Ms / 1000 - 3}"], Told(service, "ce"));
    }

    [Fact]
    public async Task FatesOlderThanTheServiceTakesAreLeftOut()
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A] };
        await player.Second(2);
        player.Fates = [];
        await player.Second(4 * 3600);
        player.Fates = [Fate(2060, T0 + player.Ms / 1000 - 60)];
        await player.Second();
        player.Press();
        await player.Second(3);
        Assert.Equal(LiveState.Live, player.View.State);
        Assert.DoesNotContain(A.StartedAt.ToString(), string.Concat(service.Requests.Select(r => r.Body)));
    }

    [Fact]
    public async Task LeavingForgetsTheVisitAlsoWithoutAPress()
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B] };
        await player.Second(5);
        player.Tracker.Leave();
        Assert.Equal(LiveState.Off, player.View.State);
        player.Fates = [C, D];
        await player.Second(5);
        player.Press();
        await player.Second(3);
        var all = string.Concat(service.Requests.Select(r => r.Body));
        Assert.DoesNotContain(A.StartedAt.ToString(), all);
        Assert.Contains(C.StartedAt.ToString(), all);
    }

    /// <summary>The same visit, moved to end now, through the real service on this PC and read back as the page reads it.</summary>
    [SkippableFact]
    public async Task TheRealServiceOnThisPcHoldsTheWholeVisit()
    {
        var address = Environment.GetEnvironmentVariable("XIVFORAYS_LIVE_SERVICE");
        Skip.If(string.IsNullOrEmpty(address));
        Assert.True(new Uri(address!).IsLoopback);
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };
        // The service only takes times near its own clock, so everything is told as if the press were now.
        var shift = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - Pressed;
        using var moved = new Player(new Shifted(handler, shift));
        await Replay(moved, Came, Pressed);
        Assert.True(moved.Press(address!));
        await moved.Second(3);
        Assert.True(moved.View.State == LiveState.Live, string.Join(" ", moved.Log));
        Assert.Empty(moved.Log);
        using var http = new HttpClient();
        var page = JsonSerializer.Deserialize<JsonElement>(await http.GetStringAsync($"{address!.TrimEnd('/')}/api/live/{moved.View.Code}"));
        var events = page.GetProperty("events").EnumerateArray().ToArray();
        var pot = Assert.Single(events, e => e.GetProperty("id").GetUInt32() == NorthPot);
        Assert.Equal((NorthPotAt + shift, "over"), (pot.GetProperty("start").GetInt64(), pot.GetProperty("state").GetString()));
        Assert.Equal(VisitFates.Length, events.Count(e => e.GetProperty("kind").GetString() == "fate"));
        Assert.Equal(6, events.Count(e => e.GetProperty("kind").GetString() == "ce"));
    }

    /// <summary>Moves every time in a message by the same number of seconds.</summary>
    private sealed class Shifted(HttpMessageHandler inner, long by) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Content = new StringContent(Move(await request.Content!.ReadAsStringAsync(cancellationToken), by), Encoding.UTF8, "application/json");
            var answer = await base.SendAsync(request, cancellationToken);
            answer.Content = new StringContent(Move(await answer.Content.ReadAsStringAsync(cancellationToken), -by), Encoding.UTF8, "application/json");
            return answer;
        }

        private static string Move(string body, long by) =>
            System.Text.RegularExpressions.Regex.Replace(body, @"(?<=:)1\d{9}\b", m => (long.Parse(m.Value) + by).ToString());
    }

    [Fact]
    public async Task AfterTwoTrackersBecameOneThePluginShowsTheOneThatStays()
    {
        var service = new Service();
        using var player = new Player(service) { Fates = [A, B] };
        Assert.True(player.Press());
        await player.Second(2);
        var code = player.View.Code;
        service.Instead = _ => Service.Say(200, """{"v":1,"status":"ok","code":"not a code"}""");
        await player.Second(61);
        Assert.Equal(code, player.View.Code);
        service.Instead = _ => Service.Say(200, """{"v":1,"status":"ok","code":"C3DF9"}""");
        await player.Second(61);
        Assert.Equal((LiveState.Live, "C3DF9"), (player.View.State, player.View.Code));
    }

    [Fact]
    public void LinksCarryTheShortCodeOnly()
    {
        Assert.Equal("https://site.example/live/x/?live=K7M4X#north-horn", LiveTrackerProtocol.Link("https://site.example/live/x", "north-horn", "K7M4X"));
        Assert.Equal("https://site.example/?tracker=abc123#pagos", LiveTrackerProtocol.EurekaLink("https://site.example/", "pagos", "abc123"));
        Assert.Null(LiveTrackerProtocol.Link("", "north-horn", "K7M4X"));
        Assert.Null(LiveTrackerProtocol.Link("javascript:alert(1)", "north-horn", "K7M4X"));
    }

    [Theory]
    [InlineData("https://ffxiv-eureka.com/aB3-_9", "aB3-_9")]
    [InlineData(" ffxiv-eureka.com/abc123/ \n", "abc123")]
    [InlineData("abc123", "abc123")]
    [InlineData("https://ffxiv-eureka.com/changelog", null)]
    [InlineData("https://ffxiv-eureka.com/", null)]
    [InlineData("https://ffxiv-eureka.com.example/abc123", null)]
    [InlineData("https://example.com/abc123", null)]
    [InlineData("my password is abc123", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OnlyATrackerLinkIsTakenFromWhatWasCopied(string? text, string? id) => Assert.Equal(id, LiveTrackerProtocol.EurekaId(text));

    // ---- the public ffxiv-eureka trackers. All answers are made up: no test asks the real site.

    private const long Now = T0 + 9000;

    private static string List(params (string Id, long Updated, (uint, long)[] Pops)[] trackers) => JsonSerializer.Serialize(new
    {
        v = 1, status = "ok", at = Now,
        trackers = trackers.Select(t => new { id = t.Id, created = t.Updated - 60, updated = t.Updated, pops = t.Pops.Select(p => new { id = p.Item1, at = p.Item2 }) })
    });

    [Fact]
    public async Task OnePressAsksOnceForTheDataCenterAndTheZone()
    {
        var service = new Service { Instead = _ => Service.Say(200, List(("abc123", Now - 1500, []))) };
        using var http = new LiveTrackerHttp(service, TimeSpan.FromSeconds(5));
        using var list = new LiveTrackerPublic(http);
        list.Look([A, B]);
        Assert.False(list.Ask("", "pagos", "Light"));
        Assert.False(list.Ask(Address, "north-horn", "Light"));
        Assert.False(list.Ask(Address, "pagos", null));
        Assert.False(list.Wanted);
        Assert.Empty(service.Requests);

        service.Hold = new TaskCompletionSource();
        Assert.True(list.Ask(Address, "pagos", "Light"));
        Assert.False(list.Ask(Address, "pagos", "Light")); // Still asking.
        list.Look([A, B]);
        service.Hold.SetResult();
        await list.Answered;
        var sent = Assert.Single(service.Requests);
        Assert.Equal((Address + "/api/live/public", """{"v":1,"zone":"pagos","dc":"light"}"""), (sent.Url, sent.Body));
        Assert.Equal((PublicState.Shown, null), (list.View.State, list.View.Looks));
        Assert.Equal("changed 25 min ago, 0 NMs popped in the last 2 hours", LiveTrackerWords.Tracker(Assert.Single(list.View.Trackers), Now));
        list.Clear();
        Assert.Equal((PublicState.NotAsked, 0), (list.View.State, list.View.Trackers.Count));
    }

    [Theory]
    [InlineData(503, PublicState.SwitchedOff)]
    [InlineData(500, PublicState.NoAnswer)]
    [InlineData(400, PublicState.NoAnswer)]
    [InlineData(200, PublicState.NoAnswer)]
    public async Task AFailedQuestionIsNotAskedAgain(int status, object state)
    {
        var service = new Service { Instead = _ => Service.Say(status, "{}") };
        using var http = new LiveTrackerHttp(service, TimeSpan.FromSeconds(5));
        using var list = new LiveTrackerPublic(http);
        Assert.True(list.Ask(Address, "pagos", "Light"));
        await list.Answered;
        for (var i = 0; i < 100; i++) list.Look([A]);
        Assert.Single(service.Requests);
        Assert.Equal((PublicState)state, list.View.State);
    }

    [Fact]
    public async Task LeavingTheZoneCutsTheQuestionOff()
    {
        var service = new Service { Hold = new TaskCompletionSource() };
        using var http = new LiveTrackerHttp(service, TimeSpan.FromSeconds(20));
        using var list = new LiveTrackerPublic(http);
        list.Ask(Address, "pagos", "Light");
        list.Clear();
        await list.Answered.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PublicState.NotAsked, list.View.State);
    }

    [Fact]
    public async Task OneLooksLikeYoursOnlyWhenTwoNmsFit()
    {
        (uint, long) a = (A.FateId, A.StartedAt), b = (B.FateId, B.StartedAt), c = (C.FateId, C.StartedAt);
        (uint, long) Late((uint Id, long At) pop, long by) => (pop.Id, pop.At + by);
        async Task<string?> Looks(params (string, long, (uint, long)[])[] trackers)
        {
            var service = new Service { Instead = _ => Service.Say(200, List(trackers)) };
            using var http = new LiveTrackerHttp(service, TimeSpan.FromSeconds(5));
            using var list = new LiveTrackerPublic(http);
            list.Ask(Address, "pagos", "Light");
            await list.Answered;
            list.Look([A, B]);
            list.Look([C]); // A and B are over by now and still count.
            return list.View.Looks;
        }

        Assert.Null(await Looks());
        Assert.Null(await Looks(("one001", Now, [a])));
        Assert.Null(await Looks(("one001", Now, [a, Late(b, 121)])));
        Assert.Null(await Looks(("one001", Now, [a, Late(a, 5)]))); // The same NM twice is one NM.
        Assert.Equal("two002", await Looks(("one001", Now, [a]), ("two002", Now - 900, [Late(a, 90), Late(b, -120)])));
        Assert.Equal("all003", await Looks(("two002", Now, [a, b]), ("all003", Now - 900, [a, b, c])));
        Assert.Equal("new004", await Looks(("old004", Now - 900, [a, b]), ("new004", Now, [a, b])));
    }

    [Fact]
    public void AnOddEntryOfTheListIsLeftOut()
    {
        static IReadOnlyList<PublicTracker>? Read(string json) => LiveTrackerPublic.Read(Encoding.UTF8.GetBytes(json));
        Assert.Equal(["abc123"], Read("""{"status":"ok","trackers":[null,{"id":null},{"id":"a/../b"},{"id":"abc123","pops":[null]},{"id":"abc123"}]}""")!.Select(t => t.Id));
        Assert.Null(Read("""{"status":"off","trackers":[]}"""));
        Assert.Null(Read("""{"status":"ok"}"""));
        Assert.Null(Read("<html>"));
    }

    [Fact]
    public async Task With_the_tick_entering_joins_the_running_tracker_once_enough_fates_are_up_and_opens_no_page()
    {
        var service = new Service();
        service.Trackers["K7M4X"] = ("north-horn", [(A.FateId, A.StartedAt), (B.FateId, B.StartedAt)]);
        using var player = new Player(service) { Ticked = true };
        await player.Second(30);
        Assert.Empty(service.Requests);
        player.Fates = [A, B];
        await player.Second(5);
        Assert.Equal((LiveState.Live, "K7M4X"), (player.View.State, player.View.Code));
        Assert.False(player.Tracker.TakeOpen(player.Ms));
        // The button afterwards is the same tracker: no second question.
        Assert.True(player.Press());
        await player.Second(5);
        Assert.Single(service.Finds);
        Assert.Single(service.Trackers);
    }

    [Theory]
    [InlineData(Horn)]
    [InlineData(ForayZones.EurekaPagos)]
    [InlineData(ForayZones.BozjanSouthernFront)]
    [InlineData(ForayZones.Zadnor)]
    public async Task With_the_tick_entering_starts_a_tracker_when_none_is_running(uint territory)
    {
        var service = new Service();
        using var player = new Player(service) { Territory = territory, Ticked = true, Fates = [A, B] };
        await player.Second(10);
        Assert.Equal(LiveState.Live, player.View.State);
        Assert.Single(service.Trackers);
    }

    [Fact]
    public async Task Delubrum_Reginae_has_no_tracker()
    {
        var service = new Service();
        using var player = new Player(service) { Territory = ForayZones.DelubrumReginae, Ticked = true, Fates = [A, B] };
        await player.Second(60);
        Assert.False(player.Press());
        Assert.Empty(service.Requests);
        Assert.Equal(LiveState.Off, player.View.State);
    }

    [Fact]
    public async Task After_a_stop_entering_starts_nothing_until_the_zone_is_left()
    {
        var service = new Service();
        using var player = new Player(service) { Ticked = true, Fates = [A, B] };
        await player.Second(5);
        player.Tracker.Stop();
        var sent = service.Requests.Count;
        await player.Second(200);
        Assert.Equal((LiveState.Off, sent), (player.View.State, service.Requests.Count));
        player.Tracker.Leave();
        await player.Second(5);
        Assert.Equal(LiveState.Live, player.View.State);
        Assert.Single(service.Trackers); // back into the same one
    }

    [Fact]
    public async Task After_a_no_entering_asks_once_and_logs_one_line_in_that_visit()
    {
        var service = new Service { Instead = _ => Service.Say(400, "{}") };
        using var player = new Player(service) { Ticked = true, Fates = [A, B] };
        await player.Second(600);
        Assert.Single(service.Requests);
        Assert.Single(player.Log);
        Assert.Equal(LiveState.Refused, player.View.State);
    }

    /// <summary>A reload is a new plugin: the same press brings back the own last tracker with one FATE, without a button.</summary>
    [Theory]
    [InlineData(Horn)]
    [InlineData(ForayZones.EurekaPagos)]
    public async Task After_a_reload_the_tick_brings_it_back_on_its_own_tracker_with_one_fate(uint territory)
    {
        var service = new Service { Instead = r => r.Url.EndsWith("/find") ? Back(A, write: true) : Service.Say(200, """{"v":1,"status":"ok"}""") };
        using var reloaded = new Player(service) { Territory = territory, Ticked = true, Fates = [A] };
        await reloaded.Second(10);
        Assert.Equal((LiveState.Live, "K7M4X"), (reloaded.View.State, reloaded.View.Code));
        Assert.Single(service.Finds);
        Assert.NotEmpty(service.Events);
        Assert.False(reloaded.Tracker.TakeOpen(reloaded.Ms));

        // Without the tick it is as before: the button.
        var quiet = new Service { Instead = service.Instead };
        using var unticked = new Player(quiet) { Territory = territory, Fates = [A] };
        await unticked.Second(60);
        Assert.Empty(quiet.Requests);
        unticked.Press();
        await unticked.Second(3);
        Assert.Equal("K7M4X", unticked.View.Code);
    }

    [Fact]
    public void It_runs_by_itself_while_sharing_until_stopped()
    {
        var configuration = new Settings { LiveTrackerSwitch = true };
        Assert.False(configuration.TrackerStartsOnEnter(false));
        Assert.True(configuration.TrackerStartsOnEnter(true));
        configuration.TrackerOnEnter = false; // Stop.
        Assert.False(configuration.TrackerStartsOnEnter(true));
        configuration.TrackerOnEnter = true; // Start.
        Assert.True(configuration.TrackerStartsOnEnter(true));
        Assert.False(configuration.TrackerStartsOnEnter(false));
    }

    /// <summary>A recorded visit, second by second, as the service's lists showed it. Times are seconds from its beginning.</summary>
    private static async Task Replay(Player player, LiveVisit visit, int from, int to, Action<int>? each = null)
    {
        player.Territory = visit.Territory;
        player.UnixMs ??= () => T0 * 1000 + player.Ms;
        for (var t = from; t < to; t++)
        {
            player.Ms = (t + 1_000) * 1000L - 1000;
            if (visit.Pauses(t)) // Never in these two raids (job 2330-Q).
            {
                player.Tracker.Gap(paused: true, player.Ms + 1000);
                player.Ms += 1000;
                await player.Tracker.Send(player.Ms, () => player.Ms).WaitAsync(TimeSpan.FromSeconds(20));
            }
            else
            {
                (player.Fates, player.Encounters) = (visit.FatesAt(t, T0 + 1_000), visit.EncountersAt(t, T0 + 1_000));
                await player.Second();
            }
            each?.Invoke(t);
        }
    }

    [Theory]
    [InlineData(ForayZones.BozjanSouthernFront, 616u, 606u, false)] // Castrum Lacus Litore
    [InlineData(ForayZones.Zadnor, 672u, 665u, false)] // the Dalriada
    [InlineData(ForayZones.Zadnor, 675u, 665u, false)]
    [InlineData(ForayZones.BozjanSouthernFront, 606u, 606u, false)]
    [InlineData(ForayZones.EurekaHydatos, 999u, 515u, true)] // another layer of a zone, the Arsenal for one
    public void The_tracker_runs_on_in_Castrum_and_the_Dalriada(uint territory, uint map, uint zoneMap, bool pauses) =>
        Assert.Equal(pauses, LiveTrackerProtocol.PausesOnMap(territory, map, zoneMap));

    /// <summary>Also with the lists empty the whole time inside, the tracker it had is the one it keeps.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(180)]
    public async Task No_second_tracker_after_a_raid_of_any_length(int minutes)
    {
        var service = new Service();
        using var player = new Player(service) { Territory = ForayZones.Zadnor, Ticked = true, Fates = [A, B] };
        await player.Second(5);
        var (code, finds) = (player.View.Code, service.Finds.Count());
        Assert.NotEqual("", code);
        player.Fates = [];
        await player.Second(minutes * 60);
        player.Fates = [C];
        await player.Second(10);
        Assert.Equal((LiveState.Live, code), (player.View.State, player.View.Code));
        Assert.Equal(finds, service.Finds.Count());
        Assert.Single(service.Trackers);
    }

    [Theory]
    [InlineData("southern-front")]
    [InlineData("zadnor")]
    public async Task A_recorded_visit_opens_one_tracker_and_keeps_it_through_the_raid_and_a_reload(string zone)
    {
        var visit = LiveVisit.Of(zone);
        var service = new Service();
        using var player = new Player(service) { Ticked = true };
        var before = 0;
        var reload = visit.Length / 2;
        while (visit.InRaid(reload))
            reload++;
        var inRaid = 0;
        await Replay(player, visit, 0, reload, t =>
        {
            if (visit.InRaid(t))
                inRaid += service.Requests.Count - before;
            before = service.Requests.Count;
            Assert.False(player.View.Paused);
        });
        Assert.Equal(LiveState.Live, player.View.State);
        var code = player.View.Code;
        Assert.Equal(zone, Assert.Single(service.Trackers).Value.Zone);
        Assert.All(service.Finds, f => Assert.Equal(zone, f.Json.GetProperty("zone").GetString()));

        // A reload is a new plugin. The made-up service answers as ours does to the same key: its own tracker, "back".
        player.Tracker.Dispose();
        var back = new Service { Instead = r => r.Url.EndsWith("/find") ? Service.Say(200, JsonSerializer.Serialize(new
        {
            v = 1, status = "checking", back = true, code, ticket = "ticket-ticket-ticket", check = "check-check-check-back",
            agreed = r.Json.GetProperty("fates").EnumerateArray().Select(f => new { id = f.GetProperty("id").GetUInt32(), start = f.GetProperty("start").GetInt64() }).Take(1)
        })) : Service.Say(200, """{"v":1,"status":"ok"}""") };
        using var reloaded = new Player(back) { Ticked = true };
        var sentBefore = back.Requests.Count;
        await Replay(reloaded, visit, reload, visit.Length, t =>
        {
            if (visit.InRaid(t))
                inRaid += back.Requests.Count - sentBefore;
            sentBefore = back.Requests.Count;
        });
        // Zadnor's raid is in the second half of the visit, the Front's in the first.
        Assert.True(inRaid > 0, "nothing was sent from inside the raid");
        Assert.Equal((LiveState.Live, code), (reloaded.View.State, reloaded.View.Code));

        var told = service.Events.Concat(back.Events).SelectMany(r => r.Json.GetProperty("events").EnumerateArray()).ToList();
        // Every FATE that was up was told, also the skirmishes that came while the player was in the raid.
        var fates = told.Where(e => e.GetProperty("kind").GetString() == "fate").Select(e => e.GetProperty("start").GetInt64() - T0 - 1_000).ToHashSet();
        // Not the first seconds after a loading screen, where the lists are still filling.
        Assert.All(Enumerable.Range(6, visit.Length - 7).Where(t => visit.MapAt(t) == visit.MapAt(t - 6) && visit.MapAt(t) == visit.MapAt(t + 1))
            .SelectMany(t => visit.FatesAt(t, 0).Where(f => visit.FatesAt(t + 1, 0).Any(x => x.FateId == f.FateId))),
            f => Assert.Contains((long)f.StartedAt, fates));
        // Nothing of the raid's own inside is shown: only the zone's skirmishes and its engagements.
        var (firstFate, lastFate, firstCe, lastCe) = zone == "southern-front" ? (1597, 1628, 1, 16) : (1717, 1742, 17, 32);
        Assert.All(told, e => Assert.InRange(e.GetProperty("id").GetInt32(),
            e.GetProperty("kind").GetString() == "fate" ? firstFate : firstCe,
            e.GetProperty("kind").GetString() == "fate" ? lastFate : lastCe));
        // An engagement never has a start in the future: the game's time is the end of its phase.
        var engagements = told.Where(e => e.GetProperty("kind").GetString() == "ce").ToList();
        Assert.NotEmpty(engagements);
        Assert.All(engagements.Where(e => e.TryGetProperty("start", out _) && e.TryGetProperty("until", out _)),
            e => Assert.True(e.GetProperty("start").GetInt64() < e.GetProperty("until").GetInt64()));
    }

    [Fact]
    public async Task Leaving_the_Southern_Front_for_Zadnor_starts_another_tracker()
    {
        var service = new Service();
        using var player = new Player(service) { Ticked = true };
        await Replay(player, LiveVisit.Of("southern-front"), 0, 900);
        var front = player.View.Code;
        player.Tracker.Leave();
        await Replay(player, LiveVisit.Of("zadnor"), 0, 900);
        Assert.NotEqual(front, player.View.Code);
        Assert.Equal(["southern-front", "zadnor"], service.Trackers.Values.Select(t => t.Zone).Order());
    }

    [Theory]
    [InlineData(ForayZones.BozjanSouthernFront)]
    [InlineData(ForayZones.Zadnor)]
    public async Task With_nothing_up_nothing_is_sent_until_the_first_fate(uint territory)
    {
        var service = new Service();
        using var player = new Player(service) { Territory = territory, Ticked = true, Encounters = [new(17, 1, T0 + 2_000, 200, 1200)] };
        await player.Second(120);
        Assert.Empty(service.Requests);
        Assert.Equal("Waiting for the first FATE. Nothing is sent yet.", LiveTrackerWords.Status(player.View));
        player.Fates = [Fate(1717, T0 + 1_100)];
        await player.Second(10);
        Assert.Equal(LiveState.Live, player.View.State);
    }
}
