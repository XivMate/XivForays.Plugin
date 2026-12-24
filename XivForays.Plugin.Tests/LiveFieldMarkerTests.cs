using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using PluginConfiguration = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

public class LiveFieldMarkerTests
{
    private readonly CollectorSession session = new();
    private readonly LiveFieldMarkers markers = new();
    private readonly MapPoint[] map = new MapPoint[MapRates.MaxMaxMarkers];
    private readonly PluginConfiguration config = new();

    private int Prepare(uint zone = 920, long now = 1000, bool visible = true) =>
        markers.Prepare(session, zone, now, Vector3.Zero, config.OverlayFeatures, visible, map);

    [Theory]
    [InlineData(920u, 606u, false)]
    [InlineData(920u, 606u, true)]
    [InlineData(975u, 665u, false)]
    [InlineData(975u, 665u, true)]
    public void LiveEnemiesNeedNoRowsOrSeparateHomes(uint zone, uint field, bool emptyFile)
    {
        Assert.True(OverlayZones.IsSupportedFieldMap(zone, field));
        if (emptyFile)
            session.SetSnapshot(new CoverageSnapshot(zone, "", []));
        session.Territory = zone;
        session.BeginScan(1000, Vector3.Zero);
        for (var i = 1; i <= 40; i++)
            session.Seen(Guid.NewGuid(), 1, 2, Vector3.One, Vector3.One, Vector3.UnitX * i, false, 0, "123", 4);
        session.Seen(Guid.NewGuid(), 2, 0, null, Vector3.Zero, Vector3.UnitZ * 101, false, 0);
        session.EndScan();

        Assert.Equal(40, Prepare(zone));
        Assert.Equal(40, markers.World.Count);
        Assert.All(markers.World, m =>
        {
            Assert.Equal(LiveFieldMarkers.Kind.Spawn, m.Type);
            Assert.Equal("123  Rank IV\nKill it once and stay until it comes back.", m.Text);
        });
        Assert.Equal(40f, map[39].X);
        Assert.Null(map[0].Point);
        Assert.Equal(0, Prepare(zone, visible: false));
        Assert.Equal(40, markers.World.Count);
        Assert.Equal(0, Prepare(zone, now: 3000));
        Assert.Empty(markers.World);
        Assert.Equal("scan paused", markers.WorldReason);
    }

    [Theory]
    [InlineData(920u)]
    [InlineData(975u)]
    public void MapUsesObservedDeathAndWorldClockUsesHome(uint zone)
    {
        var track = Guid.NewGuid();
        var home = new Vector3(1, 2, 3);
        var spot = new Vector3(8, 2, 14);
        session.BeginScan(1000, Vector3.Zero);
        session.Seen(track, 1, 2, home, home, spot, true, 0);
        session.Died(track, 1, 2, home, spot, 0);
        session.BeginScan(136000, Vector3.Zero);
        config.OverlayMapPendingOnly = true;
        session.Seen(Guid.NewGuid(), 2, 3, null, spot, spot, false, 0);
        Assert.Equal(1, Prepare(zone, 136000));
        Assert.Equal(spot, map[0].Observation);
        Assert.True(map[0].Pending);
        Assert.Equal("died 2:15 ago", map[0].LiveText);
        var clock = Assert.Single(markers.World, m => m.Type == LiveFieldMarkers.Kind.Clock);
        Assert.Equal(home, clock.Position);
        Assert.Equal("died 2:15 ago", clock.Text);

        config.OverlayGameEnabled = false;
        Assert.Equal(1, Prepare(zone, 136000));
        Assert.Empty(markers.World);
        session.Evidence(new Observation
        {
            Kind = ObservationKind.EnemyAppeared, TerritoryId = zone,
            Respawn = new EnemyRespawn { PreviousTrackId = track, MaxPlayerDistance = 80 }
        });
        Assert.Equal(0, Prepare(zone, 136000));
        Assert.Equal("pending only", markers.MapReason);
        config.OverlayMapPendingOnly = false;
        Assert.Equal(1, Prepare(zone, 136000));
        Assert.Equal(PlaceWords.Confirm, map[0].LiveText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConfirmationFlashesOnceEvenWithMarkersOff(bool show)
    {
        var track = Guid.NewGuid();
        config.OverlayEnemyMarkers = show;
        session.BeginScan(1000, Vector3.Zero);
        session.Seen(track, 1, 2, Vector3.One, Vector3.One, Vector3.One, false, 0);
        session.Evidence(new Observation
        {
            Kind = ObservationKind.EnemyAppeared, TerritoryId = 975, MapId = 665, GameId = 1, LayoutId = 2,
            EnemyTrackId = track, HomePosition = [1, 1, 1], SeenSpawning = true
        });
        Assert.Equal(1, Prepare(975));
        Assert.Equal("Confirmed locally", Assert.Single(markers.World).Text);
        Assert.Equal(CoverageStatus.Confirmed, map[0].Status);
        session.BeginScan(5000, Vector3.Zero);
        session.Seen(track, 1, 2, Vector3.One, Vector3.One, Vector3.One, false, 0);
        Assert.Equal(1, Prepare(975, 5000));
        Assert.Equal(PlaceWords.Known, map[0].LiveText);
        if (show)
        {
            Assert.Empty(markers.World); // nothing to do: no label in the game, the map keeps its words
            Assert.Equal("confirmed hidden", markers.WorldReason);
            config.OverlayShowConfirmed = true;
            Assert.Equal(1, Prepare(975, 5000));
            var marker = Assert.Single(markers.World);
            Assert.Equal(LiveFieldMarkers.Kind.Known, marker.Type);
            Assert.Equal(PlaceWords.Known, marker.Text);
        }
        else
        {
            Assert.Empty(markers.World);
            Assert.Equal("enemy markers off", markers.WorldReason);
        }
    }

    [Theory]
    [InlineData((byte)CoverageStatus.Confirmed, false, false, true)]
    [InlineData((byte)CoverageStatus.Confirmed, true, false, false)]
    [InlineData((byte)CoverageStatus.Confirmed, false, true, false)]
    [InlineData((byte)CoverageStatus.ToConfirm, false, false, false)]
    [InlineData((byte)CoverageStatus.WalkPast, false, false, false)]
    [InlineData((byte)CoverageStatus.NeverSeen, false, false, false)]
    [InlineData((byte)CoverageStatus.Unknown, false, false, false)]
    public void ALabelInTheGameOnlyWhereThereIsSomethingToDo(byte status, bool showConfirmed, bool flash, bool hidden) =>
        Assert.Equal(hidden, LiveFieldMarkers.NothingToSay((CoverageStatus)status, showConfirmed, flash));

    [Theory]
    [InlineData(920u)]
    [InlineData(975u)]
    [InlineData(763u)]
    public void WindowAloneShowsNearestObservedNeedsEvenWithNoCatalogue(uint zone)
    {
        config.OverlayGameEnabled = config.OverlayMapEnabled = false;
        config.OverlayWindowEnabled = true;
        config.OverlayListRows = 5;
        session.BeginScan(1000, Vector3.Zero);
        for (var i = 9; i >= 1; i--)
        {
            var track = Guid.NewGuid();
            var home = Vector3.UnitX * i;
            session.Seen(track, 1, 2, home, home, home, false, 0);
            if (i == 1)
                session.Evidence(new Observation
                {
                    Kind = ObservationKind.EnemyAppeared, TerritoryId = zone, MapId = zone == 763 ? 467u : zone == 920 ? 606u : 665u,
                    GameId = 1, LayoutId = 2, EnemyTrackId = track, HomePosition = [1, 0, 0], SeenSpawning = true
                });
        }
        Assert.Equal(0, Prepare(zone));
        Assert.Empty(markers.World);
        Assert.Equal(5, markers.Nearby.Count);
        Assert.Equal(CoverageStatus.Confirmed, markers.Nearby[0].Status);
        Assert.EndsWith(PlaceWords.Known, markers.Nearby[0].Text);
        Assert.Equal(CoverageStatus.NeverSeen, markers.Nearby[4].Status);
        Assert.EndsWith(PlaceWords.Confirm, markers.Nearby[4].Text);
        Prepare(zone, 3000);
        Assert.Empty(markers.Nearby);
    }

    [Fact]
    public void LiveOnlyReportsEmptyRangeAndDisabledTimers()
    {
        session.BeginScan(1000, Vector3.Zero);
        Assert.Equal(0, Prepare());
        Assert.Equal("no observations", markers.WorldReason);
        var track = Guid.NewGuid();
        var far = Vector3.UnitX * 101;
        session.Seen(track, 1, 2, Vector3.One, Vector3.One, far, false, 0);
        Assert.Equal(0, Prepare());
        Assert.Equal("out of range", markers.WorldReason);
        Assert.Equal("out of range", markers.MapReason);
        session.Died(track, 1, 2, Vector3.One, Vector3.One, 0);
        config.OverlayRespawn = false;
        Assert.Equal(1, Prepare());
        Assert.Equal("timers off", markers.WorldReason);
        Assert.Empty(markers.World);
    }

    [Theory]
    [InlineData(732u, 414u)]
    [InlineData(763u, 467u)]
    [InlineData(795u, 484u)]
    [InlineData(827u, 515u)]
    public void EurekaUsesOnlyFreshObservationsUntilRowsArrive(uint zone, uint field)
    {
        Assert.True(OverlayZones.IsSupportedFieldMap(zone, field));
        Assert.Equal(0, Prepare(zone));
        Assert.Equal("scan paused", markers.WorldReason);
        session.BeginScan(1000, Vector3.Zero);
        session.Seen(Guid.NewGuid(), 1, 2, null, Vector3.One, Vector3.One, false, 0);
        Assert.Equal(1, Prepare(zone));
        Assert.Equal(PlaceWords.Confirm, Assert.Single(markers.World).Text);
        Assert.Null(map[0].Point);
        Assert.Equal(CoverageStatus.NeverSeen, map[0].Status);
        session.SetSnapshot(new CoverageSnapshot(zone, "", []));
        config.OverlayGameEnabled = false;
        Assert.Equal(1, Prepare(zone));
        Assert.Empty(markers.World);
        config.OverlayGameEnabled = true;
        config.OverlayMapPendingOnly = true;
        Assert.Equal(0, Prepare(zone));
        Assert.Single(markers.World);
        Assert.Equal("pending only", markers.MapReason);
        Assert.Equal(0, Prepare(zone, now: 3000));
        Assert.Empty(markers.World);
    }

    [Fact]
    public void PagosWithoutRowsKeepsCountdownAndExcludesFatesFromPendingMap()
    {
        session.BeginScan(1000, Vector3.Zero);
        session.Died(Guid.NewGuid(), 1, 2, Vector3.One, Vector3.UnitX, 0);
        session.Died(Guid.NewGuid(), 2, 3, Vector3.UnitY, Vector3.UnitZ, 1);
        session.BeginScan(11000, Vector3.Zero);
        config.OverlayMapPendingOnly = true;
        Assert.Equal(1, Prepare(763, 11000));
        Assert.True(map[0].Pending);
        Assert.Equal(Vector3.UnitX, map[0].Observation);
        Assert.Equal("~40 s", map[0].LiveText);
        Assert.Contains(markers.World, m => m.Position == Vector3.One && m.Text == "~40 s");
        Assert.Contains(markers.World, m => m.Text == "FATE enemy: no timer");
    }

    [Fact]
    public void BozjaLiveRowsRespectCatalogueAndEarlierLocalEvidenceWithoutChangingEureka()
    {
        var track = Guid.NewGuid();
        session.BeginScan(1000, Vector3.Zero);
        session.Seen(track, 1, 2, Vector3.One, Vector3.One, Vector3.One, false, 0);
        session.Evidence(new Observation
        {
            Kind = ObservationKind.EnemyAppeared, TerritoryId = 920, MapId = 606, GameId = 1, LayoutId = 2,
            EnemyTrackId = track, HomePosition = [1, 1, 1], SeenSpawning = true
        });
        var local = new CoveragePoint { Key = "1", BnpcId = 1, LayoutId = 2, X = 1, Z = 1, Status = CoverageStatus.ToConfirm };
        var known = new CoveragePoint { Key = "2", BnpcId = 2, LayoutId = 3, Status = CoverageStatus.Confirmed };
        var needed = new CoveragePoint { Key = "3", BnpcId = 3, LayoutId = 4, Status = CoverageStatus.WalkPast };
        session.SetSnapshot(new CoverageSnapshot(920, "", [local, known, needed]));
        session.BeginScan(1500, Vector3.Zero);
        session.Seen(track, 1, 2, Vector3.One, Vector3.One, Vector3.One, false, 0);
        session.Seen(Guid.NewGuid(), 2, 3, Vector3.Zero, Vector3.Zero, Vector3.Zero, false, 0);
        session.Seen(Guid.NewGuid(), 3, 4, Vector3.Zero, Vector3.Zero, Vector3.Zero, false, 0);
        markers.PrepareCatalogue(session, 920, 1500);
        Assert.True(markers.TryGetNeed(local, out var a));
        Assert.True(markers.TryGetNeed(known, out var b));
        Assert.True(markers.TryGetNeed(needed, out var c));
        Assert.Equal(CoverageStatus.Confirmed, a);
        Assert.Equal(CoverageStatus.Confirmed, b);
        Assert.Equal(CoverageStatus.ToConfirm, c);
        Assert.Equal(CoverageStatus.ToConfirm, local.Status);
        markers.PrepareCatalogue(session, 732, 1500);
        Assert.False(markers.TryGetNeed(known, out _));
        markers.PrepareCatalogue(session, 920, 4000);
        Assert.False(markers.TryGetNeed(needed, out _));
    }

    [Fact]
    public void PopulatedEurekaAndBozjaStayOnTheCataloguePath()
    {
        session.BeginScan(1000, Vector3.Zero);
        session.Seen(Guid.NewGuid(), 1, 2, null, Vector3.Zero, Vector3.One, false, 0);
        Assert.True(LiveFieldMarkers.Applies(ForayZones.SouthHorn, null));
        Assert.True(LiveFieldMarkers.Applies(ForayZones.NorthHorn, null));
        Assert.Equal(1, Prepare(ForayZones.EurekaPagos));
        var point = new CoveragePoint { Key = "1", X = 10, Z = 20, Status = CoverageStatus.ToConfirm };
        foreach (var zone in new[] { ForayZones.EurekaPagos, ForayZones.BozjanSouthernFront })
        {
            session.SetSnapshot(new CoverageSnapshot(zone, "", [point]));
            Assert.Equal(0, Prepare(zone));
            Assert.Empty(markers.World);
            Assert.Equal(1, MapPoint.Prepare(true, session, config.OverlayFeatures.MapFilter, null,
                Vector3.Zero, new(), new(), map));
            Assert.Same(point, map[0].Point);
            Assert.Equal(10f, map[0].X);
            Assert.Equal(20f, map[0].Z);
        }
    }

    [Theory]
    [InlineData(920u, 606u, -127, -424, 227, 374)]
    [InlineData(763u, 467u, 0, 0, 100, -50)]
    [InlineData(975u, 665u, 0, 0, 100, -50)]
    [InlineData(827u, 515u, 0, 475, 100, -525)]
    public void SheetOffsetsProjectInsideTheScaledPannedImage(uint zone, uint field, int ox, int oy, int x, int z)
    {
        Assert.True(OverlayZones.IsSupportedFieldMap(zone, field));
        Assert.Equal(new Vector2(1124, 974), MapMath.ToTexture(x, z, ox, oy, 100));
        var frame = new MapFrame(new(200, 100), new(1100, 700), new(200, 100), new(1100, 700),
            1.5f, 0.5f, new(20, -10), default, new(600, 400));
        var sticky = -1;
        var view = MapCalibration.Resolve(frame, ox, oy, 100, Vector2.Zero, null, ref sticky,
            new float[MapModels.Count], out var model, out _);
        Assert.Equal(MapModels.MapCentre, model);
        Assert.True(view.Valid);
        Assert.Equal(new Vector2(710, 370), view.ToScreen(x, z));
        Assert.True(view.Visible(view.ToScreen(x, z)));
    }
}
