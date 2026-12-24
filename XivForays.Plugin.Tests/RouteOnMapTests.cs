#if XIVFORAYS_ROUTE
using System.Text;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class RouteOnMapTests
{
    private const string WalkA =
        """{"v":1,"name":"Walk A","territory":1346,"map":1135,"points":[{"x":10,"z":-20.5,"n":1,"text":"Bombadeel, Gusion"},{"x":110,"z":-20.5,"n":2,"text":""}],"line":[[10,-20.5],[60,-20.5],[110,-20.5]]}""";

    private static RoutePlan Read(string json)
    {
        var read = RouteReader.Read(json);
        Assert.Equal("", read.Error);
        return Assert.Single(read.Plans);
    }

    private static string Refused(string? json)
    {
        var read = RouteReader.Read(json);
        Assert.Empty(read.Plans);
        Assert.NotEqual("", read.Error);
        return read.Error;
    }

    /// <summary>A walk through these places; the line has the same corners unless another one is given.</summary>
    private static RouteWalk Walk((int X, int Z)[] points, (int X, int Z)[]? line = null)
    {
        static string List((int X, int Z)[] all) => string.Join(",", all.Select(p => $"[{p.X},{p.Z}]"));
        var stops = string.Join(",", points.Select((p, i) => $$"""{"x":{{p.X}},"z":{{p.Z}},"n":{{i + 1}},"text":"stop"}"""));
        return new RouteWalk(Read($$"""{"v":1,"name":"w","territory":1346,"map":1135,"points":[{{stops}}],"line":[{{List(line ?? points)}}]}"""));
    }

    // ---- Format ----

    [Fact]
    public void ReadsOneWalk()
    {
        var plan = Read(WalkA);
        Assert.Equal(("Walk A", 1346u, 1135u), (plan.Name, plan.Territory, plan.Map));
        Assert.Equal(new RoutePoint(10f, -20.5f, "1", "Bombadeel, Gusion", 0), plan.Points[0]);
        Assert.Equal(2, plan.Points[1].LineIndex);
        Assert.Equal(3, plan.Line.Length);
    }

    [Fact]
    public void ReadsAListAndAByteOrderMark()
    {
        var read = RouteReader.Read("\uFEFF [" + WalkA + "," + WalkA.Replace("Walk A", "Walk B") + "]\n");
        Assert.Equal("", read.Error);
        Assert.Equal(["Walk A", "Walk B"], read.Plans.Select(p => p.Name));
    }

    [Fact]
    public void WithoutALineItGoesStraightFromNumberToNumber()
    {
        var plan = Read(WalkA[..WalkA.IndexOf(",\"line\"", StringComparison.Ordinal)] + "}");
        Assert.Equal(2, plan.Line.Length);
        Assert.Equal([0, 1], plan.Points.Select(p => p.LineIndex));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("12")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("[1]")]
    [InlineData("[null]")]
    [InlineData("{}")]
    [InlineData("""{"v":2}""")]
    [InlineData("""{"v":"1"}""")]
    [InlineData("""{"v":1,"territory":-1,"map":1135}""")]
    [InlineData("""{"v":1,"territory":1346,"map":"x"}""")]
    [InlineData("""{"v":1,"territory":129,"map":12,"points":[{"x":1,"z":1}]}""")]
    [InlineData("""{"v":1,"territory":1346,"map":1135}""")]
    [InlineData("""{"v":1,"territory":1346,"map":1135,"points":[]}""")]
    [InlineData("""{"v":1,"territory":1346,"map":1135,"points":{"x":1}}""")]
    [InlineData("""{"v":1,"territory":1346,"map":1135,"points":[{"x":1}]}""")]
    [InlineData("""{"v":1,"territory":1346,"map":1135,"points":[{"x":1,"z":"a"}]}""")]
    [InlineData("""{"v":1,"territory":1346,"map":1135,"points":[{"x":1e999,"z":1}]}""")]
    [InlineData("""{"v":1,"territory":1346,"map":1135,"points":[{"x":5000,"z":1}]}""")]
    [InlineData("""{"v":1,"territory":1346,"map":1135,"points":[{"x":1,"z":1,"n":1.5}]}""")]
    [InlineData("""{"v":1,"territory":1346,"map":1135,"points":[{"x":1,"z":1,"text":"\ud800"}]}""")]
    [InlineData("""{"v":1,"territory":1346,"map":1135,"points":[{"x":1,"z":1}],"line":[[1]]}""")]
    [InlineData("""{"v":1,"territory":1346,"map":1135,"points":[{"x":1,"z":1}],"line":7}""")]
    public void BadInputGetsAMessageAndNeverAnException(string? json) => Refused(json);

    [Fact]
    public void EveryCutOffTextGetsAMessage()
    {
        for (var length = 0; length < WalkA.Length; length++)
            Refused(WalkA[..length]);
    }

    [Fact]
    public void DeepNestingIsRefused() => Refused(new string('[', 100_000));

    // ---- Limits ----

    private static string Big(int points, int corners) =>
        """{"v":1,"territory":1346,"map":1135,"points":[""" + string.Join(",", Enumerable.Repeat("""{"x":1,"z":1}""", points)) +
        """],"line":[""" + string.Join(",", Enumerable.Repeat("[1,1]", corners)) + "]}";

    [Fact]
    public void SizeAndCountHaveLimits()
    {
        Assert.Equal(RouteReader.MaxPoints, Read(Big(RouteReader.MaxPoints, RouteReader.MaxLine)).Points.Length);
        Assert.Contains("points", Refused(Big(RouteReader.MaxPoints + 1, 1)));
        Assert.Contains("line", Refused(Big(1, RouteReader.MaxLine + 1)));
        Assert.Contains("Too many routes", Refused("[" + string.Join(",", Enumerable.Repeat(WalkA, RouteReader.MaxPlans + 1)) + "]"));
        Assert.Contains("Too big", Refused(new string(' ', 10) + new string('x', RouteReader.MaxCharacters)));
    }

    [Fact]
    public void TextIsOneShortLine()
    {
        var text = "a\\nb\\u0000c" + new StringBuilder().Insert(0, "\U0001F600", 80);
        var plan = Read(WalkA.Replace("Bombadeel, Gusion", text).Replace("Walk A", new string('n', 500)));
        Assert.StartsWith("a b c", plan.Points[0].Text);
        Assert.True(plan.Points[0].Text.Length <= RouteReader.MaxText);
        Assert.False(char.IsHighSurrogate(plan.Points[0].Text[^1]));
        Assert.Equal(RouteReader.MaxName, plan.Name.Length);
    }

    // ---- Map check ----

    [Fact]
    public void ShownOnlyOnItsOwnGroundWhereThePlayerIs()
    {
        var plan = Read(WalkA);
        Assert.True(RouteMaps.Shows(plan, 1346, 1135, 1135, 1135));
        Assert.True(RouteMaps.Shows(plan, 1346, 1135, 0, 1135));
        Assert.True(RouteMaps.Shows(plan, 1346, 1244, 1244, 1244)); // Below the lake.
        Assert.False(RouteMaps.Shows(plan, 1346, 1244, 1135, 1135)); // Another map is open.
        Assert.False(RouteMaps.Shows(plan, 1252, 1135, 1135, 1135));
        Assert.False(RouteMaps.Shows(plan, 1346, 0, 0, 0));
        foreach (var tower in Enumerable.Range(1136, 107).Select(m => (uint)m))
            Assert.False(RouteMaps.Shows(plan, 1346, tower, tower, tower));
        Assert.False(RouteMaps.SameGround(967, 1135));
    }

    // ---- Passing ----

    private static readonly (int, int)[] Straight = [(0, 0), (100, 0), (200, 0), (300, 0), (400, 0), (500, 0)];

    [Fact]
    public void NumbersPassInOrderWithin30Yalms()
    {
        var walk = Walk(Straight);
        Assert.False(walk.Moved(-31, 0));
        Assert.Equal(31f, walk.Distance);
        Assert.True(walk.Moved(-30, 0));
        Assert.Equal((1, 0), (walk.Next, walk.LinePassed));
        Assert.False(walk.Moved(60, 0));
        Assert.True(walk.Moved(75, 0));
        Assert.Equal((2, 1), (walk.Next, walk.LinePassed));
        Assert.False(walk.Moved(0, 0)); // Back at a passed one: nothing changes.
        Assert.Equal(2, walk.Next);
    }

    [Fact]
    public void LeavingOutOneOrTwoGoesOnBehindThemButNotFurther()
    {
        var walk = Walk(Straight);
        walk.Moved(0, 0);
        Assert.True(walk.Moved(200, 10));
        Assert.Equal(3, walk.Next);
        walk = Walk(Straight);
        walk.Moved(0, 0);
        Assert.True(walk.Moved(300, 10));
        Assert.Equal(4, walk.Next);
        walk = Walk(Straight);
        walk.Moved(0, 0);
        Assert.False(walk.Moved(400, 10));
        Assert.Equal(1, walk.Next);
    }

    [Fact]
    public void ALaterNumberOnTheWayToTheNextOneIsNotTakenForASkip()
    {
        // Out to 2 at the end of a spur and back; 3 lies beside the way out.
        var walk = Walk([(0, 0), (300, 0), (150, 10)]);
        walk.Moved(0, 0);
        Assert.False(walk.Moved(150, 0));
        Assert.Equal(1, walk.Next);
        Assert.True(walk.Moved(290, 0));
        Assert.True(walk.Moved(150, 0));
        Assert.True(walk.Done);
        Assert.Equal(-1f, walk.Distance);
        Assert.False(walk.Moved(150, 0));
    }

    [Fact]
    public void TheLineFadesOnlyUpToTheLastPassedNumber()
    {
        // The line comes past number 1 again on its way back.
        var walk = Walk([(0, 0), (200, 0), (0, 100)], [(-50, 0), (0, 0), (100, 0), (200, 0), (100, 0), (0, 0), (0, 100)]);
        walk.Moved(0, 0);
        Assert.Equal(1, walk.LinePassed);
        walk.Moved(200, 0);
        Assert.Equal(3, walk.LinePassed);
        walk.Moved(0, 100);
        Assert.Equal(6, walk.LinePassed);
    }

    [Fact]
    public void AStopWithoutACornerOfTheLineGetsOne()
    {
        // Straight past 2 to 3, then back beside 2: the way back must stay bright, and 3 must not be skipped to.
        var walk = Walk([(0, 0), (150, 0), (300, 0)], [(0, 0), (300, 0), (300, 60), (150, 60), (150, 300)]);
        Assert.Equal([0, 1, 2], walk.Plan.Points.Select(p => p.LineIndex));
        Assert.Equal(new System.Numerics.Vector2(150, 0), walk.Plan.Line[1]);
        Assert.Equal(6, walk.Plan.Line.Length);
        // A stop 20 yalms beside the way belongs to the first pass too, not to a nearer one much later.
        walk = Walk([(0, 0), (150, 20), (300, 0)], [(0, 0), (300, 0), (300, 45), (150, 45), (150, 300)]);
        Assert.Equal([0, 1, 2], walk.Plan.Points.Select(p => p.LineIndex));
    }

    [Fact]
    public void ByHandForwardAndBackStaysInsideTheWalk()
    {
        var walk = Walk(Straight);
        walk.Step(-1);
        Assert.Equal(0, walk.Next);
        for (var i = 0; i < 20; i++)
            walk.Step(1);
        Assert.True(walk.Done);
        walk.Step(-1);
        Assert.Equal(5, walk.Next);
    }

    [Fact]
    public void AStepBackHoldsUntilThePlayerHasLeft()
    {
        var walk = Walk(Straight);
        walk.Moved(0, 0);
        walk.Moved(100, 0);
        walk.Step(-1);
        Assert.False(walk.Moved(101, 0));
        Assert.Equal(1, walk.Next);
        walk.Moved(50, 0);
        Assert.True(walk.Moved(90, 0));
        Assert.Equal(2, walk.Next);
    }

    [Fact]
    public void AfterAWrongSkipTheLeftOutNumberCanStillBeWalked()
    {
        var walk = Walk([(0, 0), (100, 0), (100, 50), (300, 50)], [(0, 0), (100, 0), (100, 50), (300, 50)]);
        walk.Moved(0, 0);
        Assert.True(walk.Moved(100, 60)); // Came to 3 first.
        Assert.Equal(3, walk.Next);
        walk.Step(-2);
        Assert.Equal(1, walk.Next);
        Assert.False(walk.Moved(100, 55));
        Assert.True(walk.Moved(100, 25));
        Assert.Equal(2, walk.Next);
        Assert.True(walk.Moved(100, 26));
        Assert.Equal(3, walk.Next);
    }

    [Fact]
    public void AnUnknownPositionChangesNothing()
    {
        var walk = Walk(Straight);
        Assert.False(walk.Moved(float.NaN, 0));
        Assert.False(walk.Moved(0, float.PositiveInfinity));
        Assert.Equal(-1f, walk.Distance);
    }
}

#if HAS_LUMINA
/// <summary>The game's own Map sheet says that one walk fits both maps of North Horn. Skipped without a local game.</summary>
public class RouteGameSheetTests
{
    [SkippableFact]
    public void BothMapsOfNorthHornHaveTheSameScaleAndOffset()
    {
        var path = Environment.GetEnvironmentVariable("XIV_SQPACK") is { Length: > 0 } set ? set
            : @"C:\Program Files (x86)\Steam\steamapps\common\FINAL FANTASY XIV Online\game\sqpack";
        Skip.If(!Directory.Exists(path), "No local game install (set XIV_SQPACK).");
        using var game = new Lumina.GameData(path, new Lumina.LuminaOptions { PanicOnSheetChecksumMismatch = false });
        var maps = game.GetExcelSheet<Lumina.Excel.Sheets.Map>()!;
        var above = maps.GetRow(OverlayZones.NorthHornMap);
        var below = maps.GetRow(RouteMaps.NorthHornBelow);
        Assert.Equal((1346u, 1346u), (above.TerritoryType.RowId, below.TerritoryType.RowId));
        Assert.Equal((above.SizeFactor, above.OffsetX, above.OffsetY), (below.SizeFactor, below.OffsetX, below.OffsetY));
    }
}
#endif
#endif
