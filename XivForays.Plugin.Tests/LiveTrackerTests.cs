using System.Net;
using System.Text;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>The live tracker against a made-up service. Everything goes through the real HTTP client, so what is counted is what would leave the PC.</summary>
public class LiveTrackerTests
{
    private const string Address = "http://localhost:5188";
    private const uint Horn = ForayZones.NorthHorn;
    private const long T0 = 1_798_290_000;

    private sealed record Sent(HttpMethod Method, string Url, string Headers, string Body)
    {
        public JsonElement Json => JsonSerializer.Deserialize<JsonElement>(Body);
    }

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
        public uint Territory = Horn;
        public Func<long>? UnixMs;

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
                Tracker.Look(Territory, Fates, Encounters, UnixMs?.Invoke() ?? T0 * 1000 + Ms, Ms);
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
        await player.Second();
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
        Assert.Equal("", eureka.View.MaybeCode);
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
}
