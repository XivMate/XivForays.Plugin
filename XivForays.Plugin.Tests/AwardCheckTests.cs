using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Every own award ends as a record or as a counted reason.</summary>
public sealed class AwardCheckTests
{
    private static readonly Guid Visit = Guid.NewGuid();
    private readonly AwardCheck check = new();

    private void Award(long ms, bool read = true, bool? taken = true, uint row = 1232)
    {
        check.Came(Visit, 1, row, ms);
        if (read) check.Read(Visit, 1, row, ms);
        if (read && taken is { } sent) check.Sent(Visit, row, sent);
    }

    [Fact]
    public void NothingIsSaidBeforeTheFirstAward() => Assert.Null(check.For(Visit, 1, 0));

    // 24 Dec 2026: five awards of the same item, the third while the screen loaded.
    [Fact]
    public void AnAwardWhoseLineIsNotReadShowsAsLost()
    {
        Award(0);
        Award(3_630);
        Award(4_052, read: false);
        Assert.Equal([3, 2, 0, 0], check.For(Visit, 1, 7_052)); // Could still come.
        Award(8_921);
        Award(12_881);
        Assert.Equal([5, 4, 1, 0], check.For(Visit, 1, 13_000));
        Assert.Equal([5, 4, 1, 0], check.For(Visit, 1, 60_000));
    }

    [Fact]
    public void ARecordStillHeldAndOneNotTakenAreToldApart()
    {
        Award(0, taken: null);
        Award(10, taken: false);
        Assert.Equal([2, 0, 0, 1], check.For(Visit, 1, 20));
        check.Sent(Visit, 1232, true);
        Assert.Equal([2, 1, 0, 1], check.For(Visit, 1, 20));
    }

    // 24 Dec 2026: a bronze coffer's item came with a line and no award message.
    [Fact]
    public void AnItemWithoutAnAwardMessageIsNotCountedAsStored()
    {
        Award(0);
        check.Read(Visit, 1, 1232, 5_000);
        check.Sent(Visit, 1232, true);
        Assert.Equal([1, 1, 0, 0], check.For(Visit, 1, 5_100));
        Award(6_000);
        Assert.Equal([2, 2, 0, 0], check.For(Visit, 1, 6_100));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALostAwardStaysSeenBesideAnItemWithoutOne(bool bareFirst)
    {
        Award(0);
        if (!bareFirst) Award(1_000, taken: null); // Its line was read; its record never left.
        check.Read(Visit, 1, 1232, 2_000);
        check.Sent(Visit, 1232, true);
        if (bareFirst) Award(3_000, taken: null);
        Assert.Equal([2, 1, 0, 0], check.For(Visit, 1, 60_000));
    }

    [Fact]
    public void AnItemWithoutAnAwardMessageBeforeTheFirstAwardOfAVisitIsKnown()
    {
        check.Read(Visit, 1, 1232, 0);
        check.Sent(Visit, 1232, true);
        Award(10);
        Assert.Equal([1, 1, 0, 0], check.For(Visit, 1, 20));
    }

    [Fact]
    public void TheSameRowTwiceNeedsTwoLines()
    {
        check.Came(Visit, 1, 1232, 0);
        check.Came(Visit, 1, 1232, 400);
        check.Read(Visit, 1, 1232, 405);
        Assert.Equal([2, 0, 1, 0], check.For(Visit, 1, 5_000));
    }

    [Fact]
    public void AnotherVisitOrASwitchedAreaStartsAnew()
    {
        Award(0);
        Assert.Null(check.For(Visit, 2, 10));
        check.Came(Visit, 2, 1232, 20);
        check.Sent(Guid.NewGuid(), 1232, true); // A record of the visit before.
        Assert.Equal([1, 0, 0, 0], check.For(Visit, 2, 30));
        Assert.Null(check.For(Guid.NewGuid(), 1, 40));
    }

    [Theory]
    [InlineData(ForayZones.Zadnor, 517u, 1232u, true)]
    [InlineData(ForayZones.Zadnor, 517u, 4576u, true)]
    [InlineData(ForayZones.EurekaPagos, 517u, 1233u, true)]
    [InlineData(ForayZones.EurekaPagos, 517u, 4576u, false)]
    [InlineData(ForayZones.SouthHorn, 517u, 4592u, true)]
    [InlineData(ForayZones.Zadnor, 517u, 4592u, false)]
    [InlineData(ForayZones.Zadnor, 517u, 557u, false)] // A defeat.
    [InlineData(ForayZones.Zadnor, 6u, 1232u, false)]
    public void OnlyAwardsThatMakeAPickupRecordCount(uint zone, uint category, uint row, bool counts) =>
        Assert.Equal(counts, AwardCheck.Counts(zone, category, row));

    [Fact]
    public void TheHeartbeatCarriesTheCounts()
    {
        var beat = Heartbeat.Create(new Observation { TerritoryId = ForayZones.Zadnor }, default, awards: [5, 4, 1, 0]);
        Assert.Equal("[5,4,1,0]", JsonSerializer.SerializeToElement(beat, ObservationJson.Options).GetProperty("awards").GetRawText());
        Assert.False(JsonSerializer.SerializeToElement(Heartbeat.Create(new Observation(), default), ObservationJson.Options)
            .TryGetProperty("awards", out _));
    }

    // A loss in the half minute before leaving would otherwise never be said.
    [Fact]
    public void AVisitThatIsOverStillTellsItsLastCounts()
    {
        Award(0);
        Award(100, read: false);
        Award(200, taken: null);
        check.Came(Guid.NewGuid(), 1, 1232, 300); // The next visit has begun.
        check.Sent(Visit, 1232, true); // What was held leaves late.
        Assert.Equal([3, 2, 1, 0], check.Last(Visit));
        Assert.Equal([3, 2, 1, 0], check.Last(Visit));
        Assert.Null(check.Last(Guid.NewGuid()));
    }

    // Every regular heartbeat counts as 30 s of watching. The extra one at the end must not.
    [Fact]
    public void OnlyTheLastHeartbeatOfAVisitSaysHowLongAfterTheRegularOneItIs()
    {
        var beat = Heartbeat.Create(new Observation { TerritoryId = ForayZones.Zadnor, ObservedAtMs = 1_000 }, default);
        Assert.False(JsonSerializer.SerializeToElement(beat, ObservationJson.Options).TryGetProperty("sinceHeartbeatMs", out _));
        foreach (var since in new long[] { 0, 12_000 })
        {
            var last = JsonSerializer.SerializeToElement(beat.AsLast(7, since), ObservationJson.Options);
            Assert.Equal(since, last.GetProperty("sinceHeartbeatMs").GetInt64());
            Assert.Equal(1_001, last.GetProperty("observedAtMs").GetInt64());
        }
    }

    [Theory]
    [InlineData(ForayZones.Zadnor, 0x80040021u, 0x80000010u, 1200u, true)]
    [InlineData(ForayZones.EurekaPagos, 0x80040010u, 0x80000010u, 1200u, true)]
    [InlineData(ForayZones.Zadnor, 0x80040021u, 0x80000010u, 0u, false)]
    [InlineData(ForayZones.Zadnor, 0x80040021u, 0x80000011u, 1200u, false)]
    [InlineData(ForayZones.SouthHorn, 0x80040021u, 0x80000010u, 1200u, false)]
    public void AMettleOrExpGainIsADirectorStepWithAnAmount(uint zone, uint content, uint step, uint amount, bool gain) =>
        Assert.Equal(gain, AwardCheck.IsGain(zone, 109, content, step, amount));

    [Fact]
    public void AGainIsStoredOnItsPickupOrOnARecordOfItsOwn()
    {
        Assert.True(AwardCheck.IsGain(new Observation { Kind = ObservationKind.Loot, MettleGain = 5 }));
        Assert.False(AwardCheck.IsGain(new Observation { Kind = ObservationKind.Loot }));
        Assert.True(AwardCheck.IsGain(new Observation { Kind = ObservationKind.Notice, NoticeRow = 9635 }));
        Assert.True(AwardCheck.IsGain(new Observation { Kind = ObservationKind.ElementalExp, NoticeRow = 9051, ExpAmount = 5 }));
        Assert.False(AwardCheck.IsGain(new Observation { Kind = ObservationKind.ElementalExp, NoticeRow = 9053 }));
    }
}
