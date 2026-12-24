using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class PlaceWordsTests
{
    [Fact]
    public void OneThingToDoPerPlaceWordForWordAsOnTheSite()
    {
        Assert.Equal("Nothing to do here, we know this place.", PlaceWords.Do(CoverageStatus.Confirmed));
        Assert.Equal("Kill it once and stay until it comes back.", PlaceWords.Do(CoverageStatus.ToConfirm));
        Assert.Equal("Walk by and look if it stands here.", PlaceWords.Do(CoverageStatus.WalkPast));
        Assert.Equal(PlaceWords.WalkPast, PlaceWords.Do(CoverageStatus.NeverSeen));
        Assert.Equal("", PlaceWords.Do(CoverageStatus.Unknown)); // never guessed
    }

    [Theory]
    [InlineData((byte)CoverageStatus.Unknown)]
    [InlineData((byte)CoverageStatus.ToConfirm)]
    [InlineData((byte)CoverageStatus.WalkPast)]
    [InlineData((byte)CoverageStatus.NeverSeen)]
    public void AnEnemyThatStandsThereNeedsNoLooking(byte status)
    {
        Assert.Equal(PlaceWords.Confirm, PlaceWords.Do((CoverageStatus)status, true));
        Assert.Equal(PlaceWords.Known, PlaceWords.Do(CoverageStatus.Confirmed, true));
    }

    [Theory]
    [InlineData("night", "Only at night.")]
    [InlineData("night 22:00 to 4:00", "Only at night.")]
    [InlineData("weather Rain + night 22:00 to 4:00", "Only in rain at night.")]
    [InlineData("night 22:30 to 4:00", "")]
    [InlineData("day", "Only during the day.")]
    [InlineData("weather Rain", "Only in rain.")]
    [InlineData("weather Rain/Wind", "Only in rain or wind.")]
    [InlineData("weather Blizzard/Snow", "Only in blizzards or snow.")]
    [InlineData("weather Heat", "Only in heat waves.")]
    [InlineData("weather Fair Skies", "Only in fair skies.")]
    [InlineData("weather Umbral Wind", "Only in umbral wind.")]
    [InlineData("weather Fog + night", "Only in fog at night.")]
    [InlineData("during its FATE (1360 or 1361)", "Only during its event.")]
    [InlineData("during its FATE (id unknown) + weather Fog", "Only during its event.")]
    [InlineData("any time", "")]
    [InlineData("unknown", "")]
    [InlineData("", "")]
    [InlineData("weather ", "")]
    [InlineData("something new", "")]
    [InlineData("something new + night", "")]
    public void SaysWhenOnlyWhereTheFileKnowsIt(string condition, string when)
    {
        Assert.Equal(when, PlaceWords.When(condition));
        Assert.Equal(when.Length == 0 ? PlaceWords.WalkPast : PlaceWords.WalkPast + " " + when,
            PlaceWords.Line(CoverageStatus.WalkPast, condition));
        Assert.Equal(when, PlaceWords.Line(CoverageStatus.Unknown, condition));
    }

    [Fact]
    public void TheTooltipSaysNameLevelAndOneThingToDo()
    {
        var spot = new CoveragePoint { Key = "a", HeightKnown = true, Condition = "night" };
        Assert.Equal("Zadnor Gourmand\nRank III\nKill it once and stay until it comes back. Only at night.",
            PlaceWords.Tooltip("Zadnor Gourmand", "Rank III", spot, CoverageStatus.ToConfirm, false));
        var area = new CoveragePoint { Key = "b", Area = true, AreaSize = 64, Condition = "unknown" };
        Assert.Equal("Water Sprite\nWalk by and look if it stands here.\n64 y area",
            PlaceWords.Tooltip("Water Sprite", "", area, CoverageStatus.WalkPast, false));
        Assert.Equal("Water Sprite\nKill it once and stay until it comes back.\n64 y area",
            PlaceWords.Tooltip("Water Sprite", "", area, CoverageStatus.WalkPast, true));
        var odd = new CoveragePoint { Key = "c", Qualifier = CoverageQualifier.Doubtful };
        Assert.Equal("Doubtful, height uncertain", PlaceWords.Extra(odd));
    }

    [Fact]
    public void ACampTellsTheTaskAndTheTimeOfEachPlace()
    {
        var session = new CollectorSession { Territory = 975 };
        CoveragePoint Row(string key, float x, CoverageStatus status, string condition) =>
            new() { Key = key, Name = key, BnpcId = (uint)key[0], X = x, Status = status, Condition = condition };
        session.SetSnapshot(new CoverageSnapshot(975, "",
            [Row("A", 1, CoverageStatus.ToConfirm, "any time"), Row("B", 2, CoverageStatus.WalkPast, "weather Rain")]));
        var camps = new BozjaCamps();
        var points = new MapPoint[2];
        MapPoint.Prepare(true, session, new MapFilter(false, true, true, true, false, false), null, Vector3.Zero, new(), new(), points, camps: camps);
        var visible = new BozjaCamps.Camp[1];
        var view = new MapView(new(-1024, -1024), Vector2.One, 0, 0, 100, new(-5000), new(5000), Vector2.Zero);
        Assert.Equal(1, camps.Visible(view, 0, visible));
        Assert.Equal(PlaceWords.WalkPast, visible[0].Action);
        Assert.Equal(["A  Kill it once and stay until it comes back.", "B  Walk by and look if it stands here. Only in rain."],
            visible[0].Tooltip(session).Split(Environment.NewLine));
    }
}
