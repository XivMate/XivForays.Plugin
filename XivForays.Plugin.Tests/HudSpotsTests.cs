using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class HudSpotsTests
{
    [Fact]
    public void TheSameSignStandsOnceAndNothingLiesOnAMoreImportantOne()
    {
        var spots = new HudSpots();
        spots.Clear(10); // the same within 26 pixels, any within 15
        Assert.True(spots.Take(new Vector2(100, 100), HudSign.Drops));
        Assert.False(spots.Take(new Vector2(125, 100), HudSign.Drops));
        Assert.True(spots.Take(new Vector2(127, 100), HudSign.Drops));
        Assert.False(spots.Take(new Vector2(100, 114), HudSign.Place));
        Assert.True(spots.Take(new Vector2(100, 116), HudSign.Place));
        spots.Clear(10);
        Assert.True(spots.Take(new Vector2(100, 100), HudSign.Place));
        Assert.True(spots.Take(new Vector2(-1, -1), HudSign.Place)); // across the edge of a cell
        Assert.False(spots.Take(new Vector2(1, 1), HudSign.Place));
    }

    [Fact]
    public void RowsInTheGameDontOverlap()
    {
        var spots = new HudSpots();
        spots.Clear(13);
        spots.Use(new Vector2(0, 0), new Vector2(50, 20));
        Assert.False(spots.Free(new Vector2(40, 10), new Vector2(90, 30)));
        Assert.True(spots.Free(new Vector2(50, 0), new Vector2(90, 20)));
    }
}
