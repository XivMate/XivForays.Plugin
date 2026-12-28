using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public partial class LiveTrackerTests
{
    private const uint Ink = 11812, Patty = 11875, Anancus = 12929;

    private static IEnumerable<JsonElement> Stars(Service service) => service.Events
        .SelectMany(e => e.Json.GetProperty("events").EnumerateArray()).Where(e => e.GetProperty("kind").GetString() == "star");

    /// <summary>The made-up service, saying that it takes star enemies.</summary>
    private static Service WithStars()
    {
        var service = new Service();
        service.Instead = sent => sent.Url.EndsWith("/find")
            ? Service.Say(200, """{"v":1,"status":"opened","code":"K7M4X","ticket":"ticket-ticket-ticket","agreed":[],"stars":true}""")
            : Service.Say(200, """{"v":1,"status":"ok","stars":true}""");
        return service;
    }

    [Fact]
    public async Task ADeadStarEnemyIsToldOnceWithTheSecondItWasSeen()
    {
        var service = WithStars();
        using var player = new Player(service) { Territory = ForayZones.BozjanSouthernFront, Fates = [Fate(1601, T0 + 1)] };
        player.Press();
        await player.Second(10);
        var died = T0 + (player.Ms + 1000) / 1000;
        player.Fallen = [Ink, 555];
        await player.Second(8); // The body lies a few seconds.
        player.Fallen = [];
        await player.Second(200);

        var one = Assert.Single(Stars(service));
        Assert.Equal((Ink, "over", died), (one.GetProperty("id").GetUInt32(), one.GetProperty("state").GetString(), one.GetProperty("end").GetInt64()));
        Assert.False(one.TryGetProperty("start", out _));

        await player.Second(1600);
        player.Fallen = [Ink]; // Back after half an hour, and killed again.
        await player.Second(8);
        Assert.Equal(2, Stars(service).Count());
    }

    [Fact]
    public async Task AServiceThatDoesNotSayItTakesStarEnemiesIsSentNone()
    {
        var service = new Service();
        using var player = new Player(service) { Territory = ForayZones.Zadnor, Fates = [Fate(1601, T0 + 1), Fate(1602, T0 + 2)] };
        player.Press();
        await player.Second(10);
        player.Fallen = [Anancus];
        await player.Second(200);
        Assert.NotEmpty(service.Events);
        Assert.Empty(Stars(service));
    }

    [Fact]
    public async Task AStarEnemyThatDiedBeforeTheTrackerWasThereIsToldAndNotAgainAfterStopping()
    {
        var service = WithStars();
        using var player = new Player(service) { Territory = ForayZones.BozjanSouthernFront };
        player.Fallen = [Patty];
        await player.Second(2);
        player.Fallen = [];
        player.Fates = [Fate(1601, T0 + 1)];
        await player.Second(2);
        player.Press();
        await player.Second(70);
        Assert.Single(Stars(service));
        player.Tracker.Stop();
        player.Press();
        await player.Second(70);
        Assert.Single(Stars(service));
    }

    [Fact]
    public async Task LeavingForgetsTheStarEnemiesSoTheNextInstanceHearsNothingOfThem()
    {
        var service = WithStars();
        using var player = new Player(service) { Territory = ForayZones.BozjanSouthernFront, Fates = [Fate(1601, T0 + 1)] };
        player.Fallen = [Patty];
        await player.Second(2);
        player.Tracker.Leave();
        player.Fallen = [];
        await player.Second(2);
        player.Press();
        await player.Second(70);
        Assert.NotEmpty(service.Finds);
        Assert.Empty(Stars(service));
    }

    [Fact]
    public async Task ATrackerServiceUnderAPathBesideTheOldOneIsAskedThereAndGetsTheProof()
    {
        var service = WithStars();
        using var player = new Player(service) { Territory = ForayZones.Zadnor, Fates = [Fate(1601, T0 + 1)] };
        player.Press("http://localhost:5188/next");
        await player.Second(10);
        Assert.StartsWith("http://localhost:5188/next/api/live/", Assert.Single(service.Finds).Url);
        Assert.True(XivMate.DataGathering.Forays.Dalamud.Services.LiveTrackerHttp.IsOurs(
            LiveTrackerProtocol.Address("https://tracker.xivforays.com/next")!));
    }

    [Theory]
    [InlineData(ForayZones.BozjanSouthernFront, 9)]
    [InlineData(ForayZones.Zadnor, 9)]
    [InlineData(ForayZones.NorthHorn, 0)]
    [InlineData(ForayZones.EurekaPagos, 0)]
    public void NineStarEnemiesInEachBozjaZoneAndNoneElsewhere(uint territory, int count) =>
        Assert.Equal(count, Enumerable.Range(1, 20_000).Count(id => LiveTrackerProtocol.IsStar(territory, (uint)id)));
}
