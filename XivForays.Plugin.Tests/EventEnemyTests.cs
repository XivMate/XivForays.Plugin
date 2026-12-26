using System.Numerics;
using System.Text;
using Newtonsoft.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using PluginConfiguration = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

/// <summary>"FATE and engagement enemies": the "events" list of the public file and live enemies, off by default.</summary>
public sealed class EventEnemyTests
{
    private const uint Zadnor = ForayZones.Zadnor, Pagos = ForayZones.EurekaPagos;
    private const uint Ordinary = 1, Event = 2, Both = 3, Unlisted = 4, Area = 5;

    private static string Row(string key, uint enemy, uint layout, float x, string more = "") =>
        $"{{\"key\":\"{key}\",\"bnpcId\":{enemy},\"layoutId\":{layout},\"x\":{x},\"y\":0,\"z\":0,\"spawn\":\"exact\",\"rank\":\"Seen nearby\",\"ySource\":\"act\"{more}}}";

    private static CoverageSnapshot? Parse(uint zone, string events, out string error) => CoverageParser.Parse(Encoding.UTF8.GetBytes(
        $"{{\"schemaVersion\":\"1.0.0\",\"territoryId\":{zone},\"enemies\":[{{\"bnpcId\":2,\"name\":\"Raider\"}}],\"rows\":[" +
        Row("o", Ordinary, 11, 0) + "," + Row("b", Both, 13, 40) + "," + Row("ar", Area, 0, 60, ",\"area\":true") + "]" + events + "}"),
        zone, out error);

    private static string Events(string more = "") => ",\"events\":[" + Row("e", Event, 12, 20, ",\"event\":\"certain\",\"eventBy\":\"fate\"") +
        "," + Row("be", Both, 14, 90) + "," + Row("ae", Area, 15, 95) + more + "]";

    private static CollectorSession Session(uint zone, bool show = false)
    {
        var session = new CollectorSession { Territory = zone, ShowEventEnemies = show };
        session.SetSnapshot(Parse(zone, Events(), out _));
        session.BeginScan(1000, Vector3.Zero);
        return session;
    }

    private static OverlayEnemy Live(CollectorSession session, uint enemy, uint layout, float x, ushort fate = 0)
    {
        var track = Guid.NewGuid();
        var at = new Vector3(x, 0, 0);
        session.Seen(track, enemy, layout, at, at, at, false, fate);
        return session.Live[track];
    }

    [Fact]
    public void TheEventsListIsReadBesideTheRows()
    {
        var snapshot = Parse(Zadnor, Events(), out var error)!;
        Assert.Equal("", error);
        Assert.Equal(["ae", "be", "e"], snapshot.Points.Where(p => p.Event).Select(p => p.Key).Order());
        Assert.Equal("Raider", snapshot.ByKey["e"].Name);
        Assert.True(snapshot.OnlyInEvents(Event));
        // An ordinary place counts also when it is only an area.
        Assert.False(snapshot.OnlyInEvents(Both) || snapshot.OnlyInEvents(Area) || snapshot.OnlyInEvents(Ordinary) || snapshot.OnlyInEvents(0));
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"events\":null")]
    [InlineData(",\"events\":[]")]
    public void AFileWithoutEventsReadsAsBefore(string events)
    {
        var snapshot = Parse(Zadnor, events, out var error)!;
        Assert.Equal("", error);
        Assert.Equal(3, snapshot.Points.Count);
        Assert.DoesNotContain(snapshot.Points, p => p.Event);
    }

    [Fact]
    public void APlaceInBothListsIsRefused()
    {
        Assert.Null(Parse(Zadnor, Events("," + Row("o", Ordinary, 11, 0)), out var error));
        Assert.Equal("repeated key", error);
    }

    [Fact]
    public void ThePlaceDecidesFirst()
    {
        var session = Session(Zadnor);
        Assert.False(session.Hides(Live(session, Ordinary, 11, 0)));
        Assert.False(session.Hides(Live(session, Both, 13, 40, fate: 9))); // Its ordinary place.
        Assert.True(session.Hides(Live(session, Both, 14, 90)));
        Assert.True(session.Hides(Live(session, Event, 12, 20)));
        Assert.True(session.Hides(Live(session, Event, 77, 300))); // Nowhere else in the file.
        Assert.False(session.Hides(Live(session, Both, 78, 300)));
    }

    [Theory]
    [InlineData(ForayZones.BozjanSouthernFront, true)]
    [InlineData(Zadnor, true)]
    [InlineData(ForayZones.SouthHorn, true)]
    [InlineData(Pagos, false)] // Notorious monsters belong to a FATE there.
    public void AnUnlistedEnemyOfAFateIsAnEventEnemyOutsideEureka(uint zone, bool hidden)
    {
        var session = Session(zone);
        Assert.Equal(hidden, session.Hides(Live(session, Unlisted, 99, 200, fate: 9)));
        Assert.False(session.Hides(Live(session, Unlisted, 98, 250)));
        // The same without a spawn map.
        session.SetSnapshot(null);
        Assert.Equal(hidden, session.Hides(Live(session, Unlisted, 97, 200, fate: 9)));
    }

    [Fact]
    public void TheOptionShowsThemAll()
    {
        var session = Session(Zadnor, show: true);
        Assert.False(session.Hides(Live(session, Event, 12, 20)) || session.Hides(Live(session, Unlisted, 99, 200, fate: 9)));
        Assert.DoesNotContain(session.Snapshot!.Points, session.Hides);
    }

    [Theory]
    [InlineData(false, null, "ar,b,o")]
    [InlineData(false, "e", "ar,b,e,o")] // A picked point stays.
    [InlineData(true, null, "ae,ar,b,be,e,o")]
    public void TheMapLeavesEventPointsOut(bool show, string? picked, string keys)
    {
        var session = Session(Zadnor, show);
        var map = new MapPoint[20];
        var count = MapPoint.Prepare(true, session, new MapFilter(true, true, true, true, false, false), picked, Vector3.Zero,
            [], new SpawnConditions(), map);
        Assert.Equal(keys, string.Join(",", map.Take(count).Select(p => p.Point!.Key).Order(StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public void LiveMarkersAndTheirDeathsFollowTheOption(bool show, int shown)
    {
        var session = Session(Zadnor, show);
        session.SetSnapshot(null);
        Live(session, Ordinary, 11, 10);
        var raider = Live(session, Event, 12, 20, fate: 9);
        var markers = new LiveFieldMarkers();
        var map = new MapPoint[20];
        var features = new PluginConfiguration().OverlayFeatures;
        Assert.Equal(shown, markers.Prepare(session, Zadnor, 1000, Vector3.Zero, features, true, map));
        Assert.Equal(shown, HudBoardTests.Count(session, Zadnor, 1000, new PluginConfiguration()));

        session.Died(raider.TrackId, Event, 12, raider.Home, raider.Position, 9);
        Assert.Single(session.Deaths); // Kept, only not shown.
        Assert.Equal(shown, markers.Prepare(session, Zadnor, 1000, Vector3.Zero, features, true, map));
    }

    [Fact]
    public void TheOptionIsOffForNewAndOldSettings()
    {
        Assert.False(new PluginConfiguration().OverlayFeatures.EventEnemies);
        var old = JsonConvert.DeserializeObject<PluginConfiguration>("{\"OverlaySettingsVersion\":3,\"OverlayMapEnabled\":true}")!;
        Assert.False(old.OverlayFeatures.EventEnemies);
        old.OverlayEventEnemies = true;
        Assert.True(JsonConvert.DeserializeObject<PluginConfiguration>(JsonConvert.SerializeObject(old))!.OverlayFeatures.EventEnemies);
    }
}
