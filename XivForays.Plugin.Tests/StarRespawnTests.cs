using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class StarRespawnTests
{
    private const uint Ordinary = 11837;
    private const long Return = 1810 * 1000;
    private static readonly Vector3 Place = new(10, 0, 10);
    private static readonly uint Star = Enumerable.Range(11000, 2000).Select(i => (uint)i).First(ForayRespawns.IsStar);

    private static EnemyRespawn? DieAndReturn(bool longer, uint bnpcId, long after)
    {
        var matcher = new RespawnMatcher(longer);
        matcher.Died(Guid.Empty, bnpcId, 5, Place, 0, 1000, Place);
        matcher.Tick(1000 + after / 2, new Vector3(10, 0, 130));
        matcher.Tick(1000 + after, Place);
        return matcher.Appeared(bnpcId, 5, Place, 0, 1000 + after);
    }

    [Fact]
    public void AStarIsStillKnownAfter30MinutesWithHowFarThePlayerWent()
    {
        var respawn = DieAndReturn(true, Star, Return)!;
        Assert.Equal((Return, 120f), (respawn.IntervalMs, respawn.MaxPlayerDistance));
        Assert.Null(DieAndReturn(true, Star, PoseRates.StarRespawnMaxWaitMs + 1));
        Assert.Null(DieAndReturn(true, Ordinary, Return));
    }

    [Fact]
    public void AFullListDropsAnotherDeathBeforeAStar()
    {
        var matcher = new RespawnMatcher(true);
        matcher.Died(Guid.Empty, Star, 5, Place, 0, 1000, Place);
        for (var i = 0; i < PoseRates.RespawnMaxPending; i++)
            matcher.Died(Guid.Empty, Ordinary, 9, new Vector3(500, 0, 500), 0, 2000, Place);
        Assert.Equal(PoseRates.RespawnMaxPending, matcher.PendingCount);
        Assert.NotNull(matcher.Appeared(Star, 5, Place, 0, 3000));
    }

    [Fact]
    public void SwitchedOffNothingWaitsLongerThanBefore()
    {
        Assert.Null(DieAndReturn(false, Star, Return));
        Assert.NotNull(DieAndReturn(false, Star, PoseRates.RespawnMaxWaitMs));
    }
}
