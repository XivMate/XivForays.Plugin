using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using PluginConfiguration = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

/// <summary>Occult Crescent South Horn (territory 1252, map 967) in the Collector overlay. Dev builds only.</summary>
public class SouthHornOverlayTests
{
#if XIVFORAYS_DEV
    [Fact]
    public void SouthHornFieldMapSupportsCoverageAndLiveFallback()
    {
        Assert.True(OverlayZones.IsSupportedFieldMap(ForayZones.SouthHorn, 967));
        Assert.False(OverlayZones.IsSupportedFieldMap(ForayZones.SouthHorn, 966));
        Assert.False(OverlayZones.IsSupportedFieldMap(ForayZones.NorthHorn, 967));
        Assert.Equal("southhorn", CoverageFeed.ZoneName(ForayZones.SouthHorn));
        Assert.True(LiveFieldMarkers.Applies(ForayZones.SouthHorn, null));
    }

    [Fact]
    public void SouthHornDrawsLiveSpawnMarkersFromOwnRecords()
    {
        var session = new CollectorSession();
        var markers = new LiveFieldMarkers();
        var map = new MapPoint[MapRates.MaxMaxMarkers];
        var config = new PluginConfiguration();
        session.BeginScan(1000, Vector3.Zero);
        for (var i = 1; i <= 5; i++)
            session.Seen(Guid.NewGuid(), 1, 2, Vector3.One, Vector3.One, Vector3.UnitX * i, false, 0, "Crescent mob", 7);
        session.EndScan();
        Assert.Equal(5, markers.Prepare(session, ForayZones.SouthHorn, 1000, Vector3.Zero, config.OverlayFeatures, true, map));
        Assert.Equal(5, markers.World.Count);
    }
#else
    [Fact]
    public void SouthHornOverlayIsDevOnly()
    {
        Assert.False(OverlayZones.IsSupportedFieldMap(ForayZones.SouthHorn, 967));
        Assert.False(ForayZones.IsLiveCatalogueField(ForayZones.SouthHorn));
        Assert.Null(CoverageFeed.ZoneName(ForayZones.SouthHorn));
    }
#endif
}
