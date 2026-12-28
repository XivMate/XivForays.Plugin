using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class BodyMiddleTests
{
    private static readonly Vector3 At = new(100, 20, -50);

    // A small beetle, a bird that hovers, a very large enemy: the box says it, not the position.
    [Theory]
    [InlineData(0f, 0.8f, 0.4f)]
    [InlineData(1.5f, 4f, 2.75f)]
    [InlineData(-0.5f, 19.5f, 9.5f)]
    public void TheMiddleIsHalfwayBetweenTheLowestAndTheHighestPoint(float low, float high, float middle) =>
        Assert.Equal(middle, BodyMiddles.Of(At + new Vector3(-1, low, -1), At + new Vector3(1, high, 1), At)!.Value, 3);

    [Fact]
    public void ABoxThatIsNotThatBodyIsNotUsed()
    {
        Assert.Null(BodyMiddles.Of(default, default, At));
        Assert.Null(BodyMiddles.Of(new(-1, 0, -1), new(1, 2, 1), At)); // Not in the world's coordinates.
        Assert.Null(BodyMiddles.Of(At, At + new Vector3(1, float.NaN, 1), At));
        Assert.Null(BodyMiddles.Of(new(float.MaxValue), new(float.MinValue), At));
    }

    [Fact]
    public void ItSettlesAndThenDoesNotBob()
    {
        var bodies = new BodyMiddles();
        long now = 0;
        for (var i = 0; i < 1000; i++, now += 100)
            if (bodies.Wants(7, 1f, now))
                bodies.Look(7, 1f, i % 4 < 2 ? 2f : 3f, now);
        var settled = bodies.Middle(7, 1f, 9f);
        Assert.InRange(settled, 2f, 3f);
        Assert.False(bodies.Wants(7, 1f, now + 1_000_000));
        Assert.Equal(settled, bodies.Middle(7, 1f, 1f));
        Assert.True(bodies.Wants(7, 1.5f, now)); // The same model, another size.
    }

    [Fact]
    public void WithoutABoxItIsHalfTheKnownHeight()
    {
        var bodies = new BodyMiddles();
        Assert.Equal(1.5f, bodies.Middle(7, 1f, 3f));
        Assert.Equal(BodyMiddles.Unknown, bodies.Middle(7, 1f, 0f));
        Assert.Equal(BodyMiddles.Unknown, bodies.Middle(7, 1f, float.NaN));
    }
}
