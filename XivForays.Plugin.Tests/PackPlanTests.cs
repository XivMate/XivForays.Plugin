using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Pack watch: the fewest stops, then the most at the first, then the shortest way.</summary>
public class PackPlanTests
{
    private const float R = 51f;

    private static PackPlan Plan(Vector2 player, params (float X, float Z)[] points)
    {
        var plan = new PackPlan();
        plan.Make(points.Select(p => new Vector2(p.X, p.Z)).ToList(), R, player);
        return plan;
    }

    private static PackPoint Kill(string key, float x, float z) =>
        new() { Key = key, Name = key, BnpcId = 9000, Anchor = new Vector3(x, 0, z), Condition = "any time" };

    [Fact]
    public void StandsAtOneSideSoThatOneMoreStopReachesTheRest()
    {
        // A row of ten. The middle reaches eight and leaves one at each end: three stops. Seven at one side leave three.
        (float, float)[] row = [(0, 0), (20, 0), (40, 0), (60, 0), (70, 0), (80, 0), (90, 0), (110, 0), (120, 0), (150, 0)];
        var left = Plan(new Vector2(-20, 0), row);
        Assert.Equal((2, 0b0001111111, 0b1110000000), (left.Stops, left.First, left.Second));
        var right = Plan(new Vector2(170, 0), row);
        Assert.Equal((2, 0b1111111000, 0b0000000111), (right.Stops, right.First, right.Second));
    }

    [Fact]
    public void SevenOfTenThenThree()
    {
        var plan = Plan(new Vector2(200, 0),
            (0, 0), (10, 5), (20, 0), (30, 5), (40, 0), (50, 5), (60, 0), (150, 0), (160, 5), (170, 0));
        Assert.Equal((2, 0b0001111111, 0b1110000000), (plan.Stops, plan.First, plan.Second)); // though the three are nearer
        Assert.Equal(30, plan.FirstSpot.X, 1);
        Assert.Equal(160, plan.SecondSpot.X, 1);
    }

    [Fact]
    public void AmongEqualStopsTheShortestWayDecides()
    {
        (float, float)[] three = [(0, 0), (200, 0), (400, 0)];
        Assert.Equal(1, Plan(new Vector2(-10, 0), three).First);
        Assert.Equal(4, Plan(new Vector2(410, 0), three).First);
        Assert.Equal(3, Plan(new Vector2(410, 0), three).Stops);
        Assert.Equal(1, Plan(default, (5, 5)).Stops);
        Assert.Equal(0, Plan(default).Stops);
    }

    [Fact]
    public void NeverMoreStopsThanTryingEverySplit()
    {
        var random = new Random(65);
        for (var round = 0; round < 60; round++)
        {
            var points = Enumerable.Range(0, 7).Select(_ => ((float)random.Next(300), (float)random.Next(300))).ToArray();
            var plan = Plan(default, points);
            var at = points.Select(p => new Vector2(p.Item1, p.Item2)).ToArray();
            var fewest = Enumerable.Repeat(99, 128).ToArray();
            fewest[0] = 0;
            for (var set = 1; set < 128; set++)
                for (var part = set; part > 0; part = part - 1 & set)
                    if (fewest[set & ~part] + 1 < fewest[set] &&
                        PackGeometry.Coverable(at.Where((_, i) => (part & 1 << i) != 0).ToList(), R))
                        fewest[set] = fewest[set & ~part] + 1;
            Assert.Equal(fewest[127], plan.Stops);
        }
    }

    [Fact]
    public void ManyScatteredPointsStayCheap()
    {
        var points = Enumerable.Range(0, PackWatch.MaxPoints).Select(i => (i * 37f % 210, i * 53f % 190)).ToArray();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 100; i++)
            Plan(new Vector2(i, 0), points);
        Assert.True(clock.ElapsedMilliseconds < 5000, clock.ElapsedMilliseconds + " ms");
    }

    [Fact]
    public void TheSpritesOfTheSceneNeedOneStopAndCountWithTheMargin()
    {
        var watch = new PackWatch();
        foreach (var s in SpriteSceneTests.Scene)
            watch.Killed(new PackPoint { Key = s.Layout.ToString(), BnpcId = 11840, Anchor = s.Old, Condition = "any time" });
        var reach = PackWatch.Reach(60);
        Assert.Equal(R, reach);
        var status = watch.Status(new Vector3(330, 42, 500), reach, 1000, _ => false, -1);
        Assert.Equal("Best spot", status.Tag);
        Assert.Equal("", status.SecondTag);
        // From the spot every sprite, old place or new, is within the 60 yalms the player chose.
        var spot = new Vector3(status.Spot.X, 42, status.Spot.Y);
        Assert.True(watch.Status(spot, reach, 1000, _ => false, -1).AllInRange);
        Assert.All(SpriteSceneTests.Scene, s => Assert.True(Vector3.Distance(s.New, spot) <= 60));
        Assert.All(SpriteSceneTests.Scene, s => Assert.True(Vector3.Distance(s.New, s.Old) <= PackWatch.BirthMarginYalms));
    }

    [Fact]
    public void ACircleTurnsGreenAsThePlayerWalksIn()
    {
        var watch = new PackWatch();
        watch.Killed(Kill("a", 0, 0));
        watch.Killed(Kill("b", 60, 0));
        (bool, bool) At(float x)
        {
            watch.Status(new Vector3(x, 0, 0), PackWatch.Reach(60), 0, _ => false, -1);
            return (watch.Points[0].InRange, watch.Points[1].InRange);
        }
        Assert.Equal((false, false), At(-52));
        Assert.Equal((true, false), At(-50));
        Assert.Equal((true, true), At(30));
        Assert.Equal((false, true), At(52));
    }

    [Fact]
    public void APointFarBelowDoesNotAskForAnEndlessStep()
    {
        var watch = new PackWatch();
        watch.Killed(Kill("a", 0, 0));
        watch.Killed(new PackPoint { Key = "b", BnpcId = 9000, Anchor = new Vector3(20, -55, 0), Condition = "any time" });
        string At(float x) => watch.Status(new Vector3(x, 0, 0), R, 0, _ => false, -1).Line;
        Assert.Equal("Pack watch: in range of 1/2, move 1 y E", At(0));
        Assert.Equal("Pack watch: in range of 1/2, the rest is too far above or below", At(10));
        watch.Killed(Kill("c", 200, 0));
        Assert.Equal("Stop 1 of 2: 2 of 3, the rest is too far above or below", At(10));
    }

    [Fact]
    public void WhoWaitsAtAStopStaysUntilItsPointsAreBack()
    {
        var watch = new PackWatch();
        foreach (var (key, x) in new[] { ("a", 0f), ("b", 20f), ("c", 40f), ("d", 200f), ("e", 220f) })
            watch.Killed(Kill(key, x, 0));
        PackStatus At(float x) => watch.Status(new Vector3(x, 0, 0), R, 0, _ => true, 20);
        Assert.Equal("Stop 1 of 2: 3 of 5, waiting: next in ~0:20", At(20).Line);
        watch.Respawned("a", 0, 0, R);
        watch.Respawned("b", 0, 0, R);
        // Two wait elsewhere and one here: finish here first. Only leaving changes the order.
        Assert.Equal("Stop 1 of 2: 1 of 3, waiting: next in ~0:20", At(20).Line);
        Assert.Equal("Stop 1 of 2: 1 of 3, waiting: next in ~0:20", At(28).Line);
        Assert.StartsWith("Stop 1 of 2: 2 of 3, move ", At(120).Line);
        watch.Respawned("c", 0, 0, R);
        Assert.Equal("In range of all 2, waiting: next in ~0:20", At(210).Line);
        // A new kill far away is planned at once.
        watch.Killed(Kill("f", 500, 0));
        Assert.Equal("Stop 2 of 2: 1 of 3", At(210).SecondTag);
    }
}
