using System.Numerics;
using PluginConfiguration = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>At every dead enemy of Bozja and the Horns: when it is back, also where the place is not known yet.</summary>
public class ForayRespawnTests
{
    private const uint Front = ForayZones.BozjanSouthernFront;
    private const uint Zadnor = ForayZones.Zadnor;
    private const uint South = ForayZones.SouthHorn;
    private const uint North = ForayZones.NorthHorn;
    private const string HornNight = "night 22:00 to 4:00";

    private static CoveragePoint Row(uint bnpc, string condition, string key = "a", bool inEvent = false) => new()
    {
        Key = key + bnpc, BnpcId = bnpc, LayoutId = bnpc, X = 500, Z = 500, HeightKnown = true, Condition = condition, Event = inEvent,
        Status = CoverageStatus.Confirmed
    };

    private static SpawnConditions Now(string? weather, bool night, int hour)
    {
        var now = new SpawnConditions();
        now.Refresh(weather, night, [], hour);
        return now;
    }

    // What he reads at an enemy killed 20 seconds ago at a place nobody knows yet.
    private static string Reads(uint zone, uint bnpc, string condition, SpawnConditions? now = null, long ago = 20_000, ushort fate = 0)
    {
        var file = new CoverageSnapshot(zone, "", [Row(bnpc, condition), Row(1, "night")]);
        var session = new CollectorSession { Territory = zone };
        session.SetSnapshot(file);
        session.BeginScan(1000, Vector3.Zero);
        session.Died(Guid.NewGuid(), bnpc, 77, null, Vector3.One, fate);
        var death = Assert.Single(session.Deaths);
        Assert.Null(death.PointKey);
        return RespawnTimer.ForDeath(zone, death, null, 1000, 1000 + ago, file, now);
    }

    [Theory]
    [InlineData(Front, 11799u, "any time", "back in 0:21")] // 4th Legion Slasher, own time
    [InlineData(Zadnor, 12943u, "night", "back in 1:21")] // Zadnor Banshee
    [InlineData(Zadnor, 12942u, "weather Snow", "back in 1:51")] // Ice Sprite
    [InlineData(South, 17855u, "any time", "back in 0:51")] // Crescent Inkstain
    [InlineData(Front, 11851u, "any time", "back in 29:50")] // Viy, a star
    [InlineData(Front, 900001u, "any time", "back in about 0:21")] // not measured: the time of its kind
    [InlineData(Front, 900001u, "night", "back in about 1:21")]
    [InlineData(Zadnor, 900001u, "weather Rain", "back in about 1:51")]
    [InlineData(South, 900001u, "any time", "back in about 0:51")]
    [InlineData(South, 900001u, HornNight, "back in about 1:51")]
    [InlineData(North, 900001u, "any time", "back in about 0:51")]
    [InlineData(North, 900001u, HornNight, "died 0:20 ago")] // seen too rarely
    [InlineData(South, 900001u, "weather Rain", "died 0:20 ago")] // never seen
    [InlineData(North, 900001u, "weather Clouds", "died 0:20 ago")]
    [InlineData(Zadnor, 900001u, "unknown", "died 0:20 ago")] // no condition, no guess
    [InlineData(Zadnor, 900001u, "", "died 0:20 ago")]
    [InlineData(Zadnor, 900001u, "night + weather Snow", "died 0:20 ago")]
    [InlineData(Front, 900001u, "during its FATE (1600)", "died 0:20 ago")]
    [InlineData(Front, 11799u, "during its FATE (1600)", "died 0:20 ago")]
    public void AKillAtAnUnknownPlaceSaysWhenItIsBack(uint zone, uint bnpc, string condition, string expected) =>
        Assert.Equal(expected, Reads(zone, bnpc, condition));

    [Fact]
    public void AMeasuredTimeNeedsNoFileAndAnEventEnemyHasNone()
    {
        var death = new OverlayDeath { BnpcId = 11799 };
        Assert.Equal("back in 0:21", RespawnTimer.ForDeath(Front, death, null, 0, 20_000));
        Assert.Equal("died 0:20 ago", Reads(Front, 11799, "any time", fate: 1600));
        Assert.Equal("back any moment", Reads(Front, 11799, "any time", ago: 41_000));
        Assert.Equal("back any moment", Reads(Front, 11799, "any time", ago: 300_000));
    }

    [Fact]
    public void OutsideItsTimeItSaysWhenInstead()
    {
        Assert.Equal("Only at night.", Reads(Zadnor, 12943, "night", Now("Rain", false, 6)));
        Assert.Equal("back in 1:21", Reads(Zadnor, 12943, "night", Now("Rain", true, 5)));
        Assert.Equal("Only in snow.", Reads(Zadnor, 12942, "weather Snow", Now("Rain", true, 5)));
        Assert.Equal("Only in rain.", Reads(South, 900001, "weather Rain", Now("Clouds", true, 5)));
        // The Horns' own night ends at 4:00.
        Assert.Equal("Only at night.", Reads(South, 17908, HornNight, Now("Rain", false, 4)));
        Assert.Equal("back in 1:51", Reads(South, 17908, HornNight, Now("Rain", true, 3)));
        // Weather that cannot be read says nothing against it.
        Assert.Equal("back in 1:51", Reads(Zadnor, 12942, "weather Snow", Now(null, true, 5)));
    }

    [Fact]
    public void TheFileSaysWhenAnEnemyIsUpOnlyWhereItsPlacesAgree()
    {
        var file = new CoverageSnapshot(Zadnor, "",
            [Row(5, "night"), Row(5, "night", "b"), Row(5, "during its FATE (1)", "c", true), Row(6, "night"), Row(6, "any time", "b"), Row(7, "any time", "e", true)]);
        Assert.Equal("night", file.WhenOf(5));
        Assert.Equal("", file.WhenOf(6));
        Assert.Equal("any time", file.WhenOf(6, Row(6, "any time")));
        Assert.Equal("", file.WhenOf(7));
        Assert.Equal("", file.WhenOf(8));
    }

    // The files of the Horns before 24 December called every enemy "any time", the night ones too.
    [Fact]
    public void AnOldFileOfTheHornsIsNoReasonForAGuess()
    {
        Assert.Equal("", new CoverageSnapshot(South, "", [Row(5, "any time")]).WhenOf(5));
        Assert.Equal("any time", new CoverageSnapshot(South, "", [Row(5, "any time"), Row(6, HornNight)]).WhenOf(5));
        Assert.Equal("any time", new CoverageSnapshot(Front, "", [Row(5, "any time")]).WhenOf(5));
    }

    [Fact]
    public void AStarStaysUntilItWasDueAlsoAfterManyKills()
    {
        var session = new CollectorSession { Territory = Zadnor };
        session.BeginScan(0, Vector3.Zero);
        session.Died(Guid.NewGuid(), 12929, 1, null, Vector3.One, 0);
        for (uint i = 0; i < 2 * CollectorSession.MaxDeaths; i++)
            session.Died(Guid.NewGuid(), 12943, 100 + i, null, Vector3.One, 0);
        Assert.Equal(CollectorSession.MaxDeaths, session.Deaths.Count);
        Assert.Equal(12929u, session.Deaths[0].BnpcId);
        session.BeginScan(OverlayRates.DeathKeepMs + 1, Vector3.Zero);
        Assert.Equal(12929u, Assert.Single(session.Deaths).BnpcId);
        session.BeginScan(1_810_000 + OverlayRates.DueKeepMs, Vector3.Zero);
        Assert.Single(session.Deaths);
        session.BeginScan(1_810_001 + OverlayRates.DueKeepMs, Vector3.Zero);
        Assert.Empty(session.Deaths);
    }

    [Fact]
    public void ThePackHelperKnowsTheNextOne()
    {
        var session = new CollectorSession { Territory = Zadnor, PackEnabled = true };
        session.SetSnapshot(new CoverageSnapshot(Zadnor, "", [Row(900001, "night")]));
        session.BeginScan(1000, Vector3.Zero);
        var track = Guid.NewGuid();
        session.DefeatLinked(track, 1);
        session.Died(track, 900001, 77, null, Vector3.One, 0);
        var point = Assert.Single(session.Pack.Points);
        Assert.Equal("night", point.Condition);
        Assert.Equal(101, RespawnTable.For(point.BnpcId, point.Condition, Zadnor).Seconds);
        Assert.True(RespawnTimer.OutOfTime(point.Condition, Now("Rain", false, 7)));
        Assert.False(RespawnTimer.OutOfTime(point.Condition, Now("Rain", true, 20)));
        Assert.Equal("day", PackWatch.EndReason(HornNight, false));
        Assert.Equal("In range of all 1, waiting: next in ~0:25", session.Pack.Status(Vector3.Zero, 60, 2000, _ => false, 25).Line);
        Assert.Equal("In range of all 1, waiting: next in ~1:40", session.Pack.Status(Vector3.Zero, 60, 2000, _ => false, 100).Line);
    }

    [Fact]
    public void TheMapAndTheGameSayTheSameWithoutAPlace()
    {
        var session = new CollectorSession { Territory = Zadnor };
        var file = new CoverageSnapshot(Zadnor, "", [Row(12943, "night")]);
        session.SetSnapshot(file);
        session.BeginScan(1000, Vector3.Zero);
        session.Died(Guid.NewGuid(), 12943, 77, null, Vector3.One, 0);
        session.BeginScan(21_000, Vector3.Zero);
        var features = new PluginConfiguration { OverlayMapEnabled = true }.OverlayFeatures;
        var map = new MapPoint[4];
        Assert.Equal(1, new LiveFieldMarkers().Prepare(session, Zadnor, 21_000, Vector3.Zero, features, true, map, true, Now("Rain", true, 20)));
        Assert.Equal("back in 1:21", map[0].LiveText);
        new LiveFieldMarkers().Prepare(session, Zadnor, 21_000, Vector3.Zero, features, true, map, true, Now("Rain", false, 7));
        Assert.Equal("Only at night.", map[0].LiveText);
    }

    // A later correction comes with the file, without a new version of the plugin.
    [Fact]
    public void ATimeInTheFileWins()
    {
        const string json = """
            {"schemaVersion":"1.0.0","territoryId":975,"rows":[],"enemies":[
             {"bnpcId":12943,"backAfterSeconds":90},{"bnpcId":5,"backAfterSeconds":80,"backAfterAbout":true},
             {"bnpcId":12942,"backAfterSeconds":0},{"bnpcId":12929,"backAfterSeconds":7201},{"bnpcId":12941,"backAfterSeconds":"30"},
             {"bnpcId":12932,"respawnSeconds":38.4}]}
            """;
        var file = CoverageParser.Parse(System.Text.Encoding.UTF8.GetBytes(json), Zadnor, out var error);
        Assert.Equal("", error);
        string At(uint bnpc) => RespawnTimer.ForDeath(Zadnor, new OverlayDeath { BnpcId = bnpc }, null, 0, 20_000, file);
        Assert.Equal("back in 1:10", At(12943));
        Assert.Equal("back in about 1:00", At(5));
        Assert.Equal("died 0:20 ago", At(12942)); // taken back
        Assert.Equal("back in 29:50", At(12929)); // out of range: the plugin's own
        Assert.Equal("back in 0:21", At(12941));
        Assert.Equal("back in 0:21", At(12932)); // the site's field counts from another moment
        Assert.Equal(0, RespawnTable.For(12943, "during its FATE (1)", Zadnor, file).Seconds);
    }

    [Fact]
    public void EveryTimeInTheTableIsOneOfTheKindsMeasured()
    {
        Assert.All(ForayRespawns.Table, row =>
        {
            Assert.True(row.Value.Count >= RespawnTable.MinSamples);
            Assert.Contains(row.Value.MedianSeconds, new[] { 40, 41, 100, 101, 130, 131, 71, 72 });
            Assert.False(RespawnTable.Table.ContainsKey(row.Key));
        });
    }
}
