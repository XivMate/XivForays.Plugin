using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class SignsTests
{
    [Theory]
    [InlineData((byte)CoverageStatus.Confirmed, true, true, (byte)Sign.Done)]
    [InlineData((byte)CoverageStatus.Confirmed, true, false, (byte)Sign.DropsMissing)] // count missing, old or not full
    [InlineData((byte)CoverageStatus.Confirmed, false, false, (byte)Sign.None)]
    [InlineData((byte)CoverageStatus.Confirmed, false, true, (byte)Sign.None)]
    [InlineData((byte)CoverageStatus.ToConfirm, true, true, (byte)Sign.PlaceUnknown)] // the place comes first
    [InlineData((byte)CoverageStatus.WalkPast, false, false, (byte)Sign.PlaceUnknown)]
    [InlineData((byte)CoverageStatus.NeverSeen, false, true, (byte)Sign.PlaceUnknown)]
    [InlineData((byte)CoverageStatus.Unknown, true, true, (byte)Sign.PlaceUnknown)]
    public void OneRuleForEverySign(byte status, bool canDrop, bool full, byte sign) =>
        Assert.Equal((Sign)sign, Signs.Of((CoverageStatus)status, canDrop, full));

    [Theory]
    [InlineData(732u, false)] // Anemos
    [InlineData(763u, false)] // Pagos
    [InlineData(795u, false)] // Pyros
    [InlineData(827u, false)] // Hydatos
    [InlineData(920u, true)] // Bozjan Southern Front
    [InlineData(975u, true)] // Zadnor
    [InlineData(ForayZones.SouthHorn, false)]
    [InlineData(ForayZones.NorthHorn, false)]
    public void OnlyBozjaAndZadnorSayThatDropsAreMissing(uint zone, bool counted)
    {
        var markers = new LiveFieldMarkers();
        var session = new CollectorSession { Territory = zone };
        Assert.Equal(counted, Signs.Counted(zone));
        var known = markers.SignOf(session, CoverageStatus.Confirmed, 1, 0);
        Assert.Equal(counted ? Sign.DropsMissing : Sign.None, known);
        Assert.Equal(Sign.PlaceUnknown, markers.SignOf(session, CoverageStatus.NeverSeen, 1, 0));
        Assert.Equal(counted ? "Place known, drops missing" : "", markers.WindowText(PlaceWords.Known, known, 1, zone));
        Assert.Equal(PlaceWords.Confirm, markers.WindowText(PlaceWords.Confirm, Sign.PlaceUnknown, 1, zone));
    }

    [Theory]
    [InlineData(732u, 20u, 0u, 19, false)]
    [InlineData(732u, 20u, 0u, 20, true)]
    [InlineData(827u, 60u, 40u, 40, true)]
    [InlineData(827u, 60u, 40u, 39, false)]
    [InlineData(827u, 0u, 0u, 1, true)] // own level not known: nothing is claimed
    [InlineData(827u, 60u, 0u, 0, true)] // its level not known
    [InlineData(ForayZones.SouthHorn, 60u, 0u, 1, true)]
    [InlineData(ForayZones.NorthHorn, 60u, 0u, 1, true)]
    [InlineData(975u, 60u, 0u, 1, true)]
    public void OnlyEurekaHasEnemiesThatCantDrop(uint zone, uint own, uint synced, int level, bool can) =>
        Assert.Equal(can, new CollectorSession { Territory = zone, OwnLevel = own, SyncedLevel = synced }.CanDrop((byte)level));

    [Fact]
    public void WithoutACountAKnownPlaceIsADiamondWithoutANumber()
    {
        var markers = new LiveFieldMarkers();
        var session = new CollectorSession { Territory = 975 };
        Assert.Equal(Sign.DropsMissing, markers.SignOf(session, CoverageStatus.Confirmed, 1, 3));
        Assert.Equal("", markers.NumberOf(Sign.DropsMissing, 1));
    }

    [Fact]
    public void AFateEnemyWithoutAFixedPointHasNoSign()
    {
        Assert.True(Signs.NoPlaceToFind(975, MatchKind.None, 0, true));
        Assert.False(Signs.NoPlaceToFind(975, MatchKind.None, 0, false));
        Assert.True(Signs.NoPlaceToFind(827, MatchKind.Taken, 5, false));
        Assert.False(Signs.NoPlaceToFind(975, MatchKind.Taken, 5, false));
        Assert.False(Signs.NoPlaceToFind(827, MatchKind.NewSpot, 5, false));
    }

    [Theory]
    [InlineData((byte)Sign.Done, false, false, true)]
    [InlineData((byte)Sign.Done, true, false, false)]
    [InlineData((byte)Sign.Done, false, true, false)]
    [InlineData((byte)Sign.DropsMissing, false, false, false)]
    [InlineData((byte)Sign.PlaceUnknown, false, false, false)]
    [InlineData((byte)Sign.None, true, true, true)]
    public void OnlyTheTickFollowsShowConfirmedEnemiesToo(byte sign, bool showConfirmed, bool flash, bool hidden) =>
        Assert.Equal(hidden, Signs.Hidden((Sign)sign, showConfirmed, flash));
}
