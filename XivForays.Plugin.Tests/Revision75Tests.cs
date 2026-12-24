using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Revision 75: the order of the messages around a payout, a full purse, and rewards that were not received.</summary>
public class Revision75Tests
{
    private static Observation Pickup(long pktSeq, long pktTick = 1_000_000, uint item = 45044) => new()
    {
        Kind = ObservationKind.Loot, GameId = item, PktSeq = pktSeq, PktTickUs = pktTick
    };

    private static void Death(RewardBundles b, long seq, long tick) => b.Note(seq, tick, 6, false, 0, 0, 0, 0);
    private static void Pay(RewardBundles b, long seq, long tick, uint category = 517, uint a1 = 1232) =>
        b.Note(seq, tick, category, true, a1, 1, 0, 0);

    private static (long?, long?, uint?) Fields(Observation o) => (o.BundleStartSeq, o.FrontSeq, o.FrontCategory);

    [Fact]
    public void TwoDeathsInOneStepGiveThePayoutTheDeathDirectlyInFront()
    {
        var b = new RewardBundles();
        Death(b, 1, 1_000_000);
        Death(b, 2, 1_000_010);
        Pay(b, 3, 1_000_020, 12);
        Pay(b, 4, 1_000_030);
        Pay(b, 5, 1_000_040);
        Assert.Equal((3, 2, 6u), Fields(b.Stamp(Pickup(4))));
        Assert.Equal((3, 2, 6u), Fields(b.Stamp(Pickup(5))));
        Assert.Equal(10, b.Stamp(Pickup(5)).FrontAgeUs);
    }

    [Fact]
    public void EachDeathKeepsItsOwnRun()
    {
        var b = new RewardBundles();
        Death(b, 1, 1_000_000);
        Pay(b, 2, 1_000_010);
        Death(b, 3, 1_000_020);
        Pay(b, 4, 1_000_030);
        Assert.Equal((2, 1, 6u), Fields(b.Stamp(Pickup(2))));
        Assert.Equal((4, 3, 6u), Fields(b.Stamp(Pickup(4))));
    }

    [Fact]
    public void APayoutWithNothingInFrontNamesNoMessage()
    {
        var b = new RewardBundles();
        Pay(b, 1, 1_000_000);
        Assert.Equal((1, null, null), Fields(b.Stamp(Pickup(1))));
        Assert.Null(b.Stamp(Pickup(1)).FrontAgeUs);
        Death(b, 2, 2_000_000);
        Pay(b, 3, 2_000_000 + RewardBundles.GapUs);
        Assert.Equal((3, null, null), Fields(b.Stamp(Pickup(3))));
    }

    [Fact]
    public void ALaterPayoutDoesNotTakeAFrontFromBeforeTheRunBeforeIt()
    {
        var b = new RewardBundles();
        Death(b, 1, 1_000_000);
        Pay(b, 2, 1_000_010);
        Pay(b, 3, 1_000_010 + RewardBundles.GapUs);
        Assert.Equal((3, null, null), Fields(b.Stamp(Pickup(3))));
    }

    [Fact]
    public void ACofferShownRightBehindChangesNothingAndAnOwnOtherControlEndsTheRun()
    {
        var b = new RewardBundles();
        Pay(b, 1, 1_000_000);
        Pay(b, 2, 1_000_001);
        b.Note(3, 1_000_002, 413, false, 16, 32, 0, 0); // The coffer's opening.
        Assert.Equal((1, null, null), Fields(b.Stamp(Pickup(2))));
        b.Note(4, 1_000_003, 34, true, 0, 0, 0, 0);
        Pay(b, 5, 1_000_004);
        Assert.Equal((5, 4, 34u), Fields(b.Stamp(Pickup(5))));
    }

    [Fact]
    public void AnotherPlayersPayoutControlIsNoPayoutOfMine()
    {
        var b = new RewardBundles();
        Death(b, 1, 1_000_000);
        b.Note(2, 1_000_001, 517, false, 1232, 1, 0, 0);
        Pay(b, 3, 1_000_002);
        Assert.Equal((3, 2, 517u), Fields(b.Stamp(Pickup(3))));
    }

    [Fact]
    public void OnlyPickupsAndLinesOfThisSessionWithAPacketInARunTakeTheNumbers()
    {
        var b = new RewardBundles();
        Death(b, 1, 1_000_000);
        Pay(b, 2, 1_000_001);
        Assert.Null(b.Stamp(Pickup(9)).BundleStartSeq);
        Assert.Null(b.Stamp(Pickup(2) with { Kind = ObservationKind.SelfDefeat }).BundleStartSeq);
        Assert.Null(b.Stamp(Pickup(2) with { CaptureSession = CaptureKey.SessionId + 1 }).BundleStartSeq);
        Assert.Equal(2, b.Stamp(Pickup(2) with { Kind = ObservationKind.Notice }).BundleStartSeq);
    }

    [Theory]
    [InlineData(9999u, true)]
    [InlineData(8727u, false)]
    public void APurseAtItsLimitAfterThePaymentMarksThePickup(uint stock, bool full)
    {
        var b = new RewardBundles();
        b.Note(1, 1_000_000, 517, true, 11395, 45044, 1272, 0);
        b.Note(2, 1_000_001, 378, true, 255, 45044, 9999, stock);
        b.Note(3, 1_000_002, 517, true, 4592, 1272, 45044, 0);
        var record = b.Stamp(Pickup(3, 1_000_002));
        if (full) Assert.Equal([(int)stock, 9999], record.PurseFull);
        else Assert.Null(record.PurseFull);
        Assert.Null(b.Stamp(Pickup(3, 1_000_002, 45043)).PurseFull);
    }

    [Fact]
    public void RecordsWithoutTheNewFieldsStillRead()
    {
        var old = JsonSerializer.Deserialize<Observation>("""{"kind":9,"gameId":45044,"pktSeq":3}""", ObservationJson.Options)!;
        Assert.Null(old.BundleStartSeq);
        Assert.Null(old.PurseFull);
        var json = JsonSerializer.Serialize(old, ObservationJson.Options);
        Assert.DoesNotContain("bundleStartSeq", json);
        Assert.DoesNotContain("purseFull", json);
    }

    [Theory]
    [InlineData(460u)]
    [InlineData(2075u)]
    [InlineData(10755u)]
    [InlineData(461u)]
    [InlineData(7002u)]
    [InlineData(2175u)]
    [InlineData(4577u)]
    public void ARewardThatCouldNotBeTakenIsNeverAnAwardOrAPickup(uint row)
    {
        Assert.True(NotReceivedRows.Is(row));
        Assert.False(AwardCheck.Counts(1252, 517, row));
        Assert.False(LogNotices.IsKillDropRow(row));
        Assert.False(LogNotices.IsOccultPayRow(row));
    }

    [Fact]
    public void EachNotReceivedLineTakesItsOwnAwardPacket()
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Guid.NewGuid(), 1252, 1);
        ledger.Add(1, 1_000_000, 7, 517, 4577, 45043, 0, 0, 0, 0);
        ledger.Add(2, 1_000_001, 7, 517, 4577, 45043, 0, 0, 0, 0);
        Observation Line(uint row, int item) => PacketLootRecords.StampNotReceived(
            new Observation { Kind = ObservationKind.Notice, NoticeRow = row, NoticeParams = [item, 0] }, 1_000_002, ledger);
        Assert.Equal(1, Line(4577, 45043).PktSeq);
        Assert.Equal(2, Line(4577, 45043).PktSeq);
        Assert.Null(Line(4577, 45043).PktSeq);
        Assert.Null(Line(460, 45043).PktSeq);
    }
}
