using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class ServerClockTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1412)]
    [InlineData(-90_000)]
    public void OffsetIsRightWithinOneEorzeaSecond(int ahead)
    {
        const long pc = 1_797_973_222_415;
        var eorzea = (pc + ahead) * 18 / 875;
        Assert.InRange(ServerClock.OffsetMs(eorzea, pc)!.Value, ahead - 49, ahead);
    }

    [Fact]
    public void NoTimeOrAnImpossibleOneGivesNoOffset()
    {
        const long pc = 1_797_973_222_415;
        Assert.Null(ServerClock.OffsetMs(null, pc));
        Assert.Null(ServerClock.OffsetMs(0, pc));
        Assert.Null(ServerClock.OffsetMs(long.MaxValue, pc));
        Assert.Null(ServerClock.OffsetMs((pc + 90_000_000) * 18 / 875, pc));
    }

    [Fact]
    public void DeathsAreCountedPerVisitAndSentWithTheHeartbeat()
    {
        var count = new DeathCount();
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        Assert.Equal(0, count.For(first));
        count.Seen(first);
        count.Seen(first);
        Assert.Equal(2, count.For(first));
        count.Seen(second);
        Assert.Equal(1, count.For(second));
        Assert.Equal(0, count.For(first));

        Assert.Equal(0, Heartbeat.Create(new Observation(), default, deathPackets: 0).DeathPackets);
        Assert.Null(Heartbeat.Create(new Observation(), default).DeathPackets);
    }

    private static int? Farthest(bool known, params Vector3?[] others) => NoticeSnapshot.Apply(
        new Observation { Kind = ObservationKind.Loot }, Vector3.Zero, others, known).PartyFarthest;

    [Fact]
    public void FarthestMemberIsRoundedUpAndNeedsEveryPosition()
    {
        Assert.Equal(249, Farthest(true, new Vector3(3, 0, 0), new Vector3(0, 0, 248.7f)));
        Assert.Equal(30, Farthest(true, new Vector3(30, 0, 0)));
        Assert.Equal(31, Farthest(true, new Vector3(30.1f, 0, 0)));
        Assert.Null(Farthest(true));
        Assert.Null(Farthest(true, new Vector3(3, 0, 0), null));
        Assert.Null(Farthest(true, new Vector3(float.NaN, 0, 0)));
        Assert.Null(Farthest(false, new Vector3(3, 0, 0)));
    }
}
