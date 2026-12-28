using System.Reflection;
using System.Text;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Models;
using XivMate.DataGathering.Forays.Dalamud.Configuration;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using Xunit.Abstractions;

namespace XivForays.Plugin.Tests;

/// <summary>The list of a zone from the server, the only source in a published build.</summary>
public class PackFeedTests(ITestOutputHelper output)
{
    private sealed class Server : ICoverageFetcher
    {
        public readonly List<(string Url, string? ETag)> Asked = [];
        public Func<CoverageResponse> Answer = () => new CoverageResponse(404, null, null, null);

        public Task<CoverageResponse> Get(string url, string? etag, string? lastModified, CancellationToken token)
        {
            Asked.Add((url, etag));
            return Task.FromResult(Answer());
        }
    }

    private readonly Server server = new();
    private PackFeed? made;

    private PackFeed Feed => made ??= new PackFeed(server, "https://example.invalid/", () => 0);

    private void Round(long now, uint zone = 920)
    {
        Feed.Tick(now, zone);
        Feed.WaitForCompletion(5000);
        Feed.Tick(now, zone);
    }

    private static CoverageResponse File(string enemies, string tag, uint zone = 920) =>
        new(200, Encoding.UTF8.GetBytes(HudPackTests.Json(enemies, zone)), tag, null);

    [Theory]
    [InlineData(ForayZones.EurekaAnemos, "anemos")]
    [InlineData(ForayZones.EurekaPagos, "pagos")]
    [InlineData(ForayZones.EurekaPyros, "pyros")]
    [InlineData(ForayZones.EurekaHydatos, "hydatos")]
    [InlineData(ForayZones.BozjanSouthernFront, "bozja")]
    [InlineData(ForayZones.Zadnor, "zadnor")]
    [InlineData(ForayZones.SouthHorn, "southhorn")]
    [InlineData(ForayZones.NorthHorn, "northhorn")]
    public void EveryZoneAsksOurServerForItsList(uint territory, string name)
    {
        // The feed as the plugin makes it: no address, no setting, no file.
        var feed = new PackFeed(server, jitter: () => 0);
        feed.Tick(1000, territory);
        Assert.True(feed.WaitForCompletion(5000));
        Assert.Equal("https://beta.xivforays.com/live/pack-" + name + ".json", Assert.Single(server.Asked).Url);
    }

    /// <summary>A new install has the displays on, so the list is asked for without a tick in the settings.</summary>
    [Fact]
    public void ANewInstallNeedsNoSwitchForTheList() => Assert.True(new Configuration().OverlayFeatures.Enabled);

    [Fact]
    public void AFailureKeepsTheLastGoodListAndIsTriedAgainLessAndLessOften()
    {
        server.Answer = () => File("{\"id\":7}", "a");
        Round(1000);
        Assert.Equal(7u, Assert.Single(Feed.Pack!.Enemies).Key);
        Assert.Equal("https://example.invalid/pack-bozja.json", server.Asked[0].Url);
        Assert.Equal("", Feed.Error);

        var now = 1000 + CoverageFeed.PollMs;
        server.Answer = () => new CoverageResponse(200, "{"u8.ToArray(), "b", null);
        Round(now);
        Assert.NotNull(Feed.Pack);
        Assert.NotEqual("", Feed.Error);
        server.Answer = () => new CoverageResponse(500, null, null, null);
        foreach (var wait in CoverageFeed.RetryMs)
        {
            var asked = server.Asked.Count;
            Round(now + wait - 1);
            Assert.Equal(asked, server.Asked.Count);
            Round(now += wait);
            Assert.Equal(asked + 1, server.Asked.Count);
            Assert.Equal((7u, "HTTP 500"), (Feed.Pack!.Enemies.Keys.Single(), Feed.Error));
        }

        Assert.All(server.Asked.Skip(1), a => Assert.Equal("a", a.ETag)); // A broken file's tag is not remembered.
        server.Answer = () => new CoverageResponse(304, null, "a", null);
        Round(now += CoverageFeed.RetryMs[^1]);
        Assert.Equal((7u, ""), (Feed.Pack!.Enemies.Keys.Single(), Feed.Error));
        var last = server.Asked.Count;
        Round(now + CoverageFeed.PollMs - 1);
        Assert.Equal(last, server.Asked.Count);
        Round(now + 1, 975);
        Assert.Null(Feed.Pack); // Never another zone's.
        Assert.Null(server.Asked[^1].ETag);
    }

    [Fact]
    public void AMissingFileIsQuiet()
    {
        Round(1000);
        Assert.Null(Feed.Pack);
        Assert.Equal("not there yet", Feed.Error);
        server.Answer = () => throw new InvalidOperationException();
        Round(1000 + CoverageFeed.RetryMs[0]);
        Assert.Equal("offline", Feed.Error);
        Feed.Stop();
        Assert.Equal("", Feed.Error);
    }

    /// <summary>The half-minute sign of life says whether the list arrived: its date, or one word. No address and no error text.</summary>
    [Fact]
    public void TheHeartbeatSaysWhetherTheListArrived()
    {
        string Beat()
        {
            var beat = Heartbeat.Create(new Observation { TerritoryId = 920 }, default, list: PackFeed.Tell(made, 920));
            PayloadPrivacyTests.AssertReviewed(beat);
            var wire = JsonSerializer.SerializeToElement(beat, ObservationJson.Options);
            Assert.DoesNotContain(wire.EnumerateObject(), p => p.Value.ValueKind == JsonValueKind.String && p.Name is not ("visitId" or "listNone"));
            return (wire.TryGetProperty("listNone", out var none) ? none.GetString() : "") +
                (wire.TryGetProperty("listAsOfMs", out var asOf) ? asOf.GetInt64().ToString() : "");
        }

        Assert.Equal(typeof(ListNone?), typeof(Observation).GetProperty(nameof(Observation.ListNone))!.PropertyType); // A fixed set of words.
        Assert.Equal("notAsked", Beat()); // The overlay is off.
        _ = Feed;
        Assert.Equal("notAsked", Beat()); // On, not asked for this zone yet.
        var now = 1000L;
        Round(now);
        Assert.Equal("404", Beat());
        server.Answer = () => new CoverageResponse(500, null, null, null);
        Round(now += CoverageFeed.RetryMs[0]);
        Assert.Equal("failed", Beat());
        server.Answer = () => throw new InvalidOperationException();
        Round(now += CoverageFeed.RetryMs[1]);
        Assert.Equal("failed", Beat());
        server.Answer = () => new CoverageResponse(200, "{"u8.ToArray(), "b", null);
        Round(now += CoverageFeed.RetryMs[2]);
        Assert.Equal("unreadable", Beat());
        server.Answer = () => File("{\"id\":7}", "a");
        Round(now += CoverageFeed.RetryMs[^1]);
        var date = Feed.Pack!.AsOfMs.ToString();
        Assert.Equal(date, Beat());
        server.Answer = () => new CoverageResponse(404, null, null, null);
        Round(now += CoverageFeed.PollMs);
        Assert.Equal(date, Beat()); // The last good list is still the one in use.
        Feed.Stop();
        Assert.Equal("notAsked", Beat());
    }

    [Fact]
    public void AnAskThatIsStillOutSaysWaitingAndAZoneWithoutAListSaysNothing()
    {
        var feed = new PackFeed(server, jitter: () => 0);
        feed.Tick(1000, 920);
        Assert.Equal((null, ListNone.Waiting), PackFeed.Tell(feed, 920));
        Assert.Equal((null, ListNone.NotAsked), PackFeed.Tell(feed, 975)); // Never another zone's.
        Assert.Equal(default, PackFeed.Tell(feed, 936));
    }

    [Fact]
    public void OutsideTheZonesNothingIsAsked()
    {
        Round(1000, 0);
        Round(2000, 1);
        Assert.Empty(server.Asked);
    }

    /// <summary>
    /// The built plugin itself, with nothing but the server: its own request, its own reading and its own rule give the
    /// weakness of an enemy and the question mark of another. Runs with XIVFORAYS_PACK_SERVER set to the address of the files,
    /// for example https://beta.xivforays.com/live/.
    /// </summary>
    [SkippableTheory]
    [InlineData("southhorn", ForayZones.SouthHorn)]
    [InlineData("northhorn", ForayZones.NorthHorn)]
    public void TheBuiltPluginShowsAWeaknessFromTheServer(string zone, uint territory)
    {
        var address = Environment.GetEnvironmentVariable("XIVFORAYS_PACK_SERVER");
        Skip.If(string.IsNullOrEmpty(address), "XIVFORAYS_PACK_SERVER is not set");
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!System.IO.File.Exists(Path.Combine(folder.FullName, "XivForays.Plugin.sln")))
            folder = folder.Parent!;
        var plugin = Assembly.LoadFile(Path.Combine(folder.FullName, "XivForays.Plugin", "bin", "x64", "Release", "XivForays.Plugin.dll"));
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        Type Of(string name) => plugin.GetType("XivMate.DataGathering.Forays.Dalamud." + name, true)!;
        object? Get(object of, string name) => of.GetType().GetProperty(name, any)!.GetValue(of);
        void Set(object of, string name, object? value) => of.GetType().GetProperty(name, any)!.SetValue(of, value);

        var http = Activator.CreateInstance(Of("Services.HttpCoverageFetcher"), any, null, ["0.0.0.31"], null)!;
        var feed = Activator.CreateInstance(Of("Core.PackFeed"), any, null, [http, address], null)!;
        void Tick(long now) => feed.GetType().GetMethod("Tick", any)!.Invoke(feed, [now, territory]);
        Tick(0);
        feed.GetType().GetMethod("WaitForCompletion", any)!.Invoke(feed, [20_000]);
        Tick(1);
        Assert.Equal("", Get(feed, "Error"));
        var pack = Get(feed, "Pack")!;

        // What it shows, with both switches on and nothing noted on this PC.
        var rules = Activator.CreateInstance(Of("Core.HudRules"), true)!;
        Set(rules, "Pack", pack);
        Set(rules, "Territory", territory);
        Set(rules, "Settings", Activator.CreateInstance(Of("Core.HudSettings"), true, true, true, true, true, true, true));
        var known = rules.GetType().GetProperty("WeaknessOf", any)!;
        known.SetValue(rules, new Func<uint, byte>(_ => 0));
        var shown = new Dictionary<string, List<uint>>();
        foreach (var id in ((System.Collections.IEnumerable)Get(Get(pack, "Enemies")!, "Keys")!).Cast<uint>())
        {
            var subject = Activator.CreateInstance(Of("Core.HudSubject"), id, 0u, true, false, true, "")!;
            foreach (var item in (System.Collections.IEnumerable)rules.GetType().GetMethod("All", any)!.Invoke(rules, [subject])!)
                (shown.TryGetValue((string)Get(item, "Words")!, out var ids) ? ids : shown[(string)Get(item, "Words")!] = []).Add(id);
        }

        output.WriteLine($"{address}pack-{zone}.json, plugin {plugin.GetName().Version}");
        foreach (var (words, ids) in shown.OrderBy(s => s.Key))
            output.WriteLine($"{words} {ids.Count} enemies, for example {ids[0]}");
        Assert.Contains(shown.Keys, w => w.StartsWith("Weak to ", StringComparison.Ordinal));
        Assert.Contains(shown.Keys, w => w.EndsWith("Cast Occult Libra.", StringComparison.Ordinal));
        Assert.DoesNotContain(shown.Keys, w => w.Any(char.IsAsciiDigit)); // No count in the Occult Crescent.
    }
}
