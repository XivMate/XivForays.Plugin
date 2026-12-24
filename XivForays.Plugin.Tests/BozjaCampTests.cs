using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using PluginConfiguration = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

public class BozjaCampTests
{
    private readonly CollectorSession session = new();
    private readonly BozjaCamps camps = new();
    private readonly MapFilter filter = new(false, true, true, true, true, false);
    private readonly BozjaCamps.Camp[] visible = new BozjaCamps.Camp[100];
    private static readonly MapView View = new(new(-1024, -1024), Vector2.One, 0, 0, 100,
        new(-5000), new(5000), Vector2.Zero);

    private static CoveragePoint Row(int key, float x, CoverageStatus status = CoverageStatus.ToConfirm, float z = 0) =>
        new() { Key = key.ToString(), Name = key.ToString(), BnpcId = (uint)key, Status = status, X = x, Z = z };

    private MapPoint[] Prepare(params CoveragePoint[] rows)
    {
        session.SetSnapshot(new CoverageSnapshot(920, "", rows));
        var points = new MapPoint[rows.Length];
        var count = MapPoint.Prepare(true, session, filter, null, Vector3.Zero, new(), new(), points, camps: camps);
        return points[..count];
    }

    [Fact]
    public void GroupsAcrossGridEdgesWithInclusiveHorizontalRadiusAndWorstState()
    {
        Prepare(Row(1, -1), Row(2, 35, CoverageStatus.WalkPast, 48), Row(3, -1, CoverageStatus.NeverSeen, -6),
            Row(4, 59.01f));
        Assert.Equal(2, camps.Visible(View, 0, visible));
        var first = visible[0];
        Assert.Equal(3, first.Count);
        Assert.Equal(new Vector2(11, 14), first.Centre);
        Assert.Equal(CoverageStatus.NeverSeen, first.Status);
        Assert.Equal(PlaceWords.WalkPast, first.Action);
        Assert.Equal(1, visible[1].Count);
        Assert.Equal(CoverageStatus.ToConfirm, visible[1].Status);
        Prepare(Row(5, 0), Row(6, 1, CoverageStatus.WalkPast));
        Assert.Equal(1, camps.Visible(View, 0, visible));
        Assert.Equal(CoverageStatus.WalkPast, visible[0].Status);
    }

    [Theory]
    [InlineData(920u, 0.25f, true)]
    [InlineData(975u, 0.2f, true)]
    [InlineData(975u, 0.2501f, false)]
    [InlineData(920u, 1f, false)]
    [InlineData(763u, 0.25f, false)]
    [InlineData(ForayZones.SouthHorn, 0.25f, true)]
    [InlineData(ForayZones.SouthHorn, 0.2501f, false)]
    [InlineData(ForayZones.NorthHorn, 0.25f, true)]
    public void OnlyCatalogueFieldsThroughDefaultZoomGroup(uint zone, float zoom, bool grouped) =>
        Assert.Equal(grouped, BozjaCamps.Grouped(zone, zoom));

    [Fact]
    public void TheNearestSixtyVisibleCentresComeFromTheEntireExport()
    {
        var rows = Enumerable.Range(1, 2000).Reverse().Select(i => Row(i, i * 64)).ToArray();
        Assert.Equal(2000, Prepare(rows).Length);
        Assert.Equal(60, camps.Visible(View, 0, visible));
        Assert.Equal(64, visible[0].Centre.X);
        Assert.Equal(60 * 64, visible[59].Centre.X);
        var panned = View with { ClipMin = new(640, -1), ClipMax = new(5100, 1) };
        Assert.Equal(60, camps.Visible(panned, 0, visible));
        Assert.Equal(640, visible[0].Centre.X);
        Assert.Equal(69 * 64, visible[59].Centre.X);
    }

    [Fact]
    public void SmallBudgetsKeepLocalMarkersBeforeCampsAndFaintChecks()
    {
        var rows = Enumerable.Range(1, 80).Select(i => Row(i, 61 * i)).Append(Row(81, 1, CoverageStatus.Confirmed)).ToArray();
        session.SetSnapshot(new CoverageSnapshot(920, "", rows));
        var points = new MapPoint[rows.Length + 1];
        points[0] = new(null, CoverageStatus.NeverSeen, false, false, false, 4, Vector3.UnitX * 2);
        var timers = new Dictionary<string, string> { ["10"] = "1" };
        MapPoint.Prepare(true, session, filter with { Confirmed = true }, null, Vector3.Zero,
            timers, new(), points, camps: camps, observations: 1);
        var singles = new int[50];
        Assert.Equal(48, camps.Select(View, 0, points, singles, visible, out var used));
        Assert.Equal(2, used);
        Assert.Null(points[singles[0]].Point);
        Assert.True(points[singles[1]].Pending);
        Assert.Equal(61, visible[0].Centre.X);
        Assert.Equal(60, camps.Select(View, 0, points, new int[100], visible, out used));
        Assert.Equal(3, used);
    }

    [Fact]
    public void ConfirmedIsOptionalFaintAndSeparateFromOpenCamps()
    {
        var known = Row(1, 1, CoverageStatus.Confirmed);
        Assert.Empty(Prepare(known));
        var markers = new MapPoint[1];
        Assert.Equal(1, MapPoint.Prepare(true, session, filter with { Confirmed = true }, null, Vector3.Zero,
            new(), new(), markers, camps: camps));
        Assert.True(markers[0].Greyed);
        Assert.False(markers[0].CampMember);
        Assert.Equal(PlaceWords.Known, PlaceWords.Do(markers[0].Status));
        Assert.Equal(0, camps.Visible(View, 0, visible));
    }

    [Fact]
    public void AreasAndUnplacedRowsNeverMatchOrGuideEvenWhenPicked()
    {
        var snapshot = CoverageParser.Parse("""
            {"schemaVersion":"1.0","territoryId":975,"enemies":[{"bnpcId":1,"name":"111","level":80,"rank":3}],"rows":[
            {"key":"1","bnpcId":1,"layoutId":2,"area":true,"areaSize":64,"spawn":"exact","rank":"Confirmed",
             "x":1,"y":2,"z":3,"ySource":"act","extra":true},
            {"key":"2","bnpcId":2,"spawn":"unseen","x":null,"y":null,"z":null},
            {"key":"3","bnpcId":3,"spawn":"unseen","x":5,"y":1,"z":2,"areaSize":"invalid","unknown":1}]}
            """u8, 975, out var error);
        Assert.NotNull(snapshot);
        Assert.Empty(error);
        var area = snapshot.ByKey["1"];
        Assert.True(area.Area);
        Assert.Equal(64f, area.AreaSize);
        Assert.False(area.HeightKnown);
        Assert.False(area.CanGuide);
        Assert.Equal(CoverageStatus.WalkPast, area.Status);
        Assert.Null(CoverageMatcher.Match(snapshot, 1, 2, 1, 3).Point);
        Assert.Null(CoverageMatcher.Match(snapshot, 1, 0, 1, 3).Point);
        Assert.Equal(Vector3.One, SpawnAnchor.Resolve(area, Vector3.One, Vector3.Zero).Position);
        Assert.False(Assert.Single(snapshot.Unplaced).CanGuide);
        Assert.True(snapshot.ByKey["3"].CanGuide);
        Assert.Null(snapshot.ByKey["3"].AreaSize);
        session.Territory = 975;
        session.SetSnapshot(snapshot);
        var points = new MapPoint[3];
        Assert.Equal(2, MapPoint.Prepare(true, session, filter, "1", Vector3.Zero, new(), new(), points, camps: camps));
        Assert.All(points[..2], p => Assert.True(p.CampMember && !p.Picked));
        Assert.Equal(1, camps.Visible(View, 0, visible));
        Assert.Contains("111  Rank III  (64 y area)  Walk by and look if it stands here.", visible[0].Tooltip(session));
        Assert.Equal(1, MapPoint.Prepare(true, session, filter with { WalkPast = false }, "1", Vector3.Zero,
            new(), new(), points, camps: camps));
        Assert.Equal(CoverageStatus.NeverSeen, points[0].Status);
    }

    [Fact]
    public void TooltipUsesKnownLevelsAndAtMostEightEntries()
    {
        session.Territory = 920;
        session.Seen(Guid.NewGuid(), 1, 0, null, Vector3.Zero, Vector3.Zero, false, 0, "1", 2);
        Prepare(Enumerable.Range(1, 10).Select(i => Row(i, i)).ToArray());
        Assert.Equal(1, camps.Visible(View, 0, visible));
        var lines = visible[0].Tooltip(session).Split(Environment.NewLine);
        Assert.Equal(9, lines.Length);
        Assert.Equal("1  Rank II  Kill it once and stay until it comes back.", lines[0]);
        Assert.Equal("and 2 more", lines[^1]);
    }

    [Fact]
    public void LiveMatchesAndPendingPointsRemainSinglesAndUnmatchedObservationsSurvive()
    {
        session.SetSnapshot(new CoverageSnapshot(975, "", [Row(1, 1), Row(2, 2), Row(3, 3)]));
        session.BeginScan(1000, Vector3.Zero);
        session.Seen(Guid.NewGuid(), 1, 0, null, Vector3.UnitX, Vector3.One, false, 0);
        session.Seen(Guid.NewGuid(), 4, 0, null, Vector3.Zero, Vector3.One, false, 0);
        session.Died(Guid.NewGuid(), 5, 0, null, Vector3.UnitZ, 0);
        session.EndScan();
        var markers = new LiveFieldMarkers();
        var points = new MapPoint[6];
        var features = new PluginConfiguration().OverlayFeatures;
        var observations = markers.Prepare(session, 975, 1000, Vector3.Zero, features, true, points, unmatchedMapOnly: true);
        Assert.Equal(2, observations);
        Assert.Equal(5, MapPoint.Prepare(true, session, filter, null, Vector3.Zero, new() { ["2"] = "1" },
            new(), points, camps: camps, observations: observations));
        Assert.Equal("3", Assert.Single(points, p => p.CampMember).Point!.Key);
        Assert.Equal(1, camps.Visible(View, 0, visible));
        Assert.Equal(1, visible[0].Count);
        Assert.Equal(1, MapPoint.Prepare(true, session, filter with { PendingOnly = true }, null,
            Vector3.Zero, new() { ["2"] = "1" }, new(), points, camps: camps));
        Assert.True(points[0].Pending);
        Assert.Equal(0, camps.Visible(View, 0, visible));
    }
}
