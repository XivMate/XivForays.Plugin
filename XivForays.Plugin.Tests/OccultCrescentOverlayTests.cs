using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using PluginConfiguration = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

/// <summary>The Occult Crescent in the Collector overlay, in every build: South Horn (territory 1252, map 967) and
/// North Horn (territory 1346, map 1135).</summary>
public class OccultCrescentOverlayTests
{
    [Theory]
    [InlineData(ForayZones.SouthHorn, 967u, 1135u, "southhorn")]
    [InlineData(ForayZones.NorthHorn, 1135u, 967u, "northhorn")]
    public void FieldMapSupportsCoverageAndLiveFallback(uint zone, uint map, uint other, string slug)
    {
        Assert.True(OverlayZones.IsSupportedFieldMap(zone, map));
        foreach (var layer in new[] { 0u, map - 1, map + 1, other })
            Assert.False(OverlayZones.IsSupportedFieldMap(zone, layer));
        Assert.Equal(slug, CoverageFeed.ZoneName(zone));
        Assert.True(ForayZones.IsLiveCatalogueField(zone));
        Assert.True(LiveFieldMarkers.Applies(zone, null));
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn)]
    [InlineData(ForayZones.NorthHorn)]
    public void LiveMarkersComeFromOwnSightings(uint zone)
    {
        var session = new CollectorSession();
        var markers = new LiveFieldMarkers();
        var map = new MapPoint[MapRates.MaxMaxMarkers];
        var config = new PluginConfiguration();
        session.BeginScan(1000, Vector3.Zero);
        for (var i = 1; i <= 5; i++)
            session.Seen(Guid.NewGuid(), 1, 2, Vector3.One, Vector3.One, Vector3.UnitX * i, false, 0, "Crescent mob", 7);
        session.EndScan();
        Assert.Equal(5, markers.Prepare(session, zone, 1000, Vector3.Zero, config.OverlayFeatures, true, map));
        Assert.Equal(5, HudBoardTests.Count(session, zone, 1000, config));
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn)]
    [InlineData(ForayZones.NorthHorn)]
    public void AMissingFileStaysQuietForAnHour(uint zone)
    {
        var fetcher = new NotFoundFetcher();
        var feed = new CoverageFeed(fetcher, null);
        const int hour = 3_600_000;
        for (long t = 0; t < hour; t += 500)
        {
            feed.Tick(t, zone);
            Assert.True(!feed.Busy || feed.WaitForCompletion(5000));
            Assert.Empty(feed.LastError);
            Assert.Null(feed.SnapshotForOverlay(t));
        }

        Assert.Equal(CoverageFeedState.NoCatalogue, feed.State);
        Assert.InRange(fetcher.Count, 2, hour / CoverageFeed.PollMs + 1 + CoverageFeed.EarlyMs.Length);
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn)]
    [InlineData(ForayZones.NorthHorn)]
    public void ADeathShowsTimeSinceAndNoEurekaCountdown(uint zone)
    {
        var estimate = RespawnTable.For(1, "", zone);
        Assert.False(estimate.HasTimer);
        Assert.Equal("died 1:05 ago", RespawnTimer.Text(zone, "", estimate, 1000, 66_000, out _));
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn, "Occult Crescent")]
    [InlineData(ForayZones.NorthHorn, "Occult Crescent")]
    [InlineData(ForayZones.BozjanSouthernFront, "Bozja")]
    [InlineData(ForayZones.Zadnor, "Bozja")]
    public void TheTextsNameTheRightContent(uint zone, string content)
    {
        Assert.Equal(content + ": live markers only (no spawn catalogue yet)", LiveFieldMarkers.LiveOnlyText(zone));
        Assert.Contains(content, LiveFieldMarkers.ScanNeeded(zone));
    }

    private sealed class NotFoundFetcher : ICoverageFetcher
    {
        public int Count;

        public Task<CoverageResponse> Get(string url, string? etag, string? lastModified, CancellationToken token)
        {
            Count++;
            return Task.FromResult(new CoverageResponse(404, null, null, null));
        }
    }
}
