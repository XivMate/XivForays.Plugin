using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Who came and went between two scans, as the live scan counts it for the redraw rule.</summary>
public sealed class ArrivalCountTests
{
    private readonly record struct Seen(ulong Object, uint Enemy, bool Alive = true);

    private static (int Appeared, int InViewBefore, int Gone) Count(Seen[] before, Seen[] now)
    {
        var count = new ArrivalCount();
        foreach (var enemy in before)
            count.Before(!enemy.Alive);
        foreach (var enemy in now)
        {
            var was = Array.FindIndex(before, b => b.Object == enemy.Object);
            count.Now(enemy.Enemy, enemy.Alive, was < 0 ? null : (before[was].Enemy, !before[was].Alive));
        }
        return (count.Appeared, count.InViewBefore, count.Gone);
    }

    [Fact]
    public void WhoStaysNeitherCameNorWent() =>
        Assert.Equal((0, 2, 0), Count([new(1, 10), new(2, 10)], [new(1, 10), new(2, 10)]));

    [Fact]
    public void NewOnesCameAndMissingOnesWent() =>
        Assert.Equal((2, 3, 2), Count([new(1, 10), new(2, 10), new(3, 10)], [new(3, 10), new(4, 10), new(5, 11)]));

    [Fact]
    public void TheFirstScanHasOnlyNewOnes() => Assert.Equal((2, 0, 0), Count([], [new(1, 10), new(2, 10)]));

    [Fact]
    public void OneThatDiesInViewDidNotLeave() =>
        Assert.Equal((0, 1, 0), Count([new(1, 10)], [new(1, 10, Alive: false)]));

    [Fact]
    public void ACorpseCountsNeitherWhenItStaysNorWhenItFades()
    {
        Assert.Equal((0, 0, 0), Count([new(1, 10, Alive: false)], [new(1, 10, Alive: false)]));
        Assert.Equal((0, 0, 0), Count([new(1, 10, Alive: false)], []));
        Assert.Equal((0, 0, 0), Count([], [new(1, 10, Alive: false)]));
    }

    [Fact]
    public void AnObjectUsedAgainAfterADeathIsANewEnemy() =>
        Assert.Equal((1, 0, 0), Count([new(1, 10, Alive: false)], [new(1, 10)]));

    [Fact]
    public void AnotherTypeOnTheSameObjectIsOneGoneAndOneNew() =>
        Assert.Equal((1, 1, 1), Count([new(1, 10)], [new(1, 11)]));

    [Fact]
    public void AKillAndItsRespawnAreNoRedrawButAWholeNewSceneIs()
    {
        var kill = Count([new(1, 10), new(2, 10), new(3, 10)], [new(2, 10), new(3, 10), new(4, 10)]);
        Assert.False(PlayerHistory.Redrawn(kill.InViewBefore, kill.Gone));
        var scene = Count([new(1, 10), new(2, 10), new(3, 10)], [new(4, 10), new(5, 10), new(6, 10)]);
        Assert.True(PlayerHistory.Redrawn(scene.InViewBefore, scene.Gone));
    }
}
