using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Chain end (field work P2, job 2356P): a kind 10 record with chainEvent 2 when the chain timer stops after it ran,
/// timed at the last running sample plus its remaining seconds, never later than the sample that saw the end.
/// </summary>
public class ChainEndTests
{
    private static readonly Guid Visit = Guid.Parse("4463f91b-5bd4-4d59-8830-261375699a11");
    private static readonly Guid Other = Guid.Parse("5563f91b-5bd4-4d59-8830-261375699a12");
    private const long T0 = 1793940205000;

    private static Observation At(long ms, Guid? visit = null) => new()
    {
        ObservedAtMs = T0 + ms, VisitId = visit ?? Visit, TerritoryId = 827, MapId = 520, PlayerElementalLevel = 55
    };

    [Fact]
    public void NoEndWithoutARunningChain()
    {
        var d = new ChainEndDetector();
        Assert.Null(d.Sample(At(0), 0, 0));
        Assert.Null(d.Sample(At(1000), 0, 0));
        Assert.False(d.Running);
    }

    [Fact]
    public void TimedOutEndIsTheLastRunningSamplePlusItsRemainingSeconds()
    {
        var d = new ChainEndDetector();
        Assert.Null(d.Notice(At(0), 4, 30));
        Assert.Null(d.Sample(At(500), 29.5f, 30));
        Assert.Null(d.Sample(At(29_000), 1.2f, 30));
        var end = d.Sample(At(30_000), 0, 30);
        Assert.NotNull(end);
        Assert.Equal(ObservationKind.Chain, end!.Kind);
        Assert.Equal(ChainEvents.End, end.ChainEvent);
        Assert.Equal(ChainEvents.TimedOut, end.ChainEndCause);
        Assert.Equal(4u, end.ChainNumber);
        Assert.Null(end.ChainSecondsLeft);
        Assert.Equal(T0 + 30_000, end.ObservedAtMs); // 29.0 s + 1.2 s = 30.2 s, capped at the sample that saw the end
        Assert.Equal(55u, end.PlayerElementalLevel); // the shared context is kept
        Assert.False(d.Running);
    }

    [Fact]
    public void EndTimeIsNotCappedWhenTheEstimateIsEarlier()
    {
        var d = new ChainEndDetector();
        d.Notice(At(0), 2, 30);
        d.Sample(At(28_000), 0.4f, 30);
        var end = d.Sample(At(30_000), 0, 30);
        Assert.Equal(T0 + 28_400, end!.ObservedAtMs);
    }

    [Fact]
    public void NegativeOrNaNTimerCountsAsEnded()
    {
        var d = new ChainEndDetector();
        d.Sample(At(0), 5, 30);
        Assert.NotNull(d.Sample(At(1000), -1, 30));
        d.Sample(At(2000), 5, 30);
        Assert.NotNull(d.Sample(At(3000), float.NaN, 30));
    }

    [Theory]
    [InlineData(30u, 0u, ChainEvents.MaximumExpired)] // the maximum chain notice: 0 seconds left
    [InlineData(40u, 0u, ChainEvents.MaximumExpired)]
    [InlineData(30u, null, ChainEvents.TimedOut)] // seconds unknown (English fallback): never maximum
    [InlineData(30u, 12u, ChainEvents.TimedOut)] // seconds left: not maximum, whatever the number
    [InlineData(45u, 30u, ChainEvents.TimedOut)]
    public void MaximumIsOnlyANoticeWithZeroSecondsLeft(uint number, uint? secondsLeft, byte cause)
    {
        var d = new ChainEndDetector();
        d.Notice(At(0), number, secondsLeft);
        d.Sample(At(1000), 10, 30);
        var end = d.Sample(At(2000), 0, 30);
        Assert.Equal(cause, end!.ChainEndCause);
        Assert.Equal(number, end.ChainNumber);
    }

    [Fact]
    public void ANewChainBetweenTwoSamplesEndsTheOldOneFirst()
    {
        var d = new ChainEndDetector();
        d.Notice(At(0), 7, 30);
        d.Sample(At(29_500), 0.3f, 30);
        var end = d.Notice(At(30_100), 1, 30);
        Assert.NotNull(end);
        Assert.Equal(7u, end!.ChainNumber);
        Assert.Equal(ChainEvents.TimedOut, end.ChainEndCause);
        Assert.Equal(T0 + 29_800, end.ObservedAtMs);
        // The new chain is followed: its own end comes later with its own number.
        d.Sample(At(31_000), 29, 30);
        var second = d.Sample(At(61_000), 0, 30);
        Assert.Equal(1u, second!.ChainNumber);
        Assert.Equal(ChainEvents.TimedOut, second.ChainEndCause);
    }

    [Fact]
    public void ChainOneAfterChainOneIsANewChain()
    {
        var d = new ChainEndDetector();
        d.Notice(At(0), 1, 30);
        d.Sample(At(1000), 29, 30);
        Assert.NotNull(d.Notice(At(31_000), 1, 30));
    }

    [Fact]
    public void RisingOrRepeatedMaximumNoticesDoNotEndTheChain()
    {
        var d = new ChainEndDetector();
        d.Notice(At(0), 29, 30);
        d.Sample(At(1000), 29, 30);
        Assert.Null(d.Notice(At(2000), 30, 0));
        Assert.Null(d.Notice(At(3000), 30, 0));
        Assert.True(d.Running);
    }

    [Fact]
    public void VisitChangeWhileRunningIsCause3OnTheOldVisit()
    {
        var d = new ChainEndDetector();
        d.Notice(At(0), 5, 30);
        d.Sample(At(1000), 20, 30);
        var end = d.Sample(At(9000, Other), 0, 0);
        Assert.NotNull(end);
        Assert.Equal(ChainEvents.VisitChanged, end!.ChainEndCause);
        Assert.Equal(Visit, end.VisitId);
        Assert.Equal(5u, end.ChainNumber);
        Assert.Equal(T0 + 1000, end.ObservedAtMs); // the last running sample: the zone change came after it
        Assert.Equal(Other, d.VisitId);
        Assert.Null(d.Sample(At(10_000, Other), 0, 0));
    }

    [Fact]
    public void FollowEndsARunningChainWhenTheNewZoneIsNotSampled()
    {
        var d = new ChainEndDetector();
        d.Sample(At(0), 20, 30);
        var end = d.Follow(Other, T0 + 1000);
        Assert.Equal(ChainEvents.VisitChanged, end!.ChainEndCause);
        Assert.Null(end.ChainNumber); // no notice seen this visit
        Assert.Null(d.Follow(Other, T0 + 2000));
    }

    [Fact]
    public void VisitChangeWithoutAChainIsSilent()
    {
        var d = new ChainEndDetector();
        d.Sample(At(0), 0, 0);
        Assert.Null(d.Sample(At(1000, Other), 0, 0));
    }

    [Fact]
    public void ChainEndRecordsAreNeverLinkedToAKill()
    {
        // The module emits chain ends directly; the drop linker only sees chain notices. This checks that a chain end
        // emitted next to a kill keeps no defeat link and that the linker's state is unchanged.
        var linker = new DropLinker();
        var emitted = new List<Observation>();
        var defeat = At(0) with { Kind = ObservationKind.SelfDefeat, DefeatBy = 1 };
        linker.Defeat(defeat, 7213, (o, _, _, _) => o with { EnemyTrackId = Guid.NewGuid() }, emitted.Add);
        var d = new ChainEndDetector();
        d.Notice(At(100), 3, 30);
        d.Sample(At(200), 0.1f, 30);
        var end = d.Sample(At(1200), 0, 30)!;
        Assert.Null(end.DefeatTrackId);
        Assert.Null(end.DefeatAgeMs);
        var loot = At(1500) with { Kind = ObservationKind.Loot, GameId = 21801 };
        linker.Loot(loot, null, emitted.Add);
        Assert.Equal(defeat.ObservedAtMs, emitted[^1].ObservedAtMs - (long)emitted[^1].DefeatAgeMs!);
    }

    // ---- review fixes (job 2356P) ----

    [Fact]
    public void ARestartBeforeTheFirstTimerSampleStillEndsTheOldChain()
    {
        var d = new ChainEndDetector();
        Assert.Null(d.Notice(At(0), 6, 30)); // no running sample yet
        Assert.True(d.Running);
        var end = d.Notice(At(31_000), 1, 30);
        Assert.NotNull(end);
        Assert.Equal(6u, end!.ChainNumber);
        Assert.Equal(ChainEvents.TimedOut, end.ChainEndCause);
        Assert.Equal(T0 + 30_000, end.ObservedAtMs); // the notice's own expiry
    }

    [Fact]
    public void AVisitExitBeforeTheFirstTimerSampleIsCause3()
    {
        var d = new ChainEndDetector();
        d.Notice(At(0), 6, 30);
        var end = d.Follow(Other, T0 + 4000);
        Assert.Equal(ChainEvents.VisitChanged, end!.ChainEndCause);
        Assert.Equal(6u, end.ChainNumber);
        Assert.Equal(Visit, end.VisitId);
        Assert.Equal(T0, end.ObservedAtMs);
    }

    [Fact]
    public void ARestartWithUnknownSecondsUsesTheTimerMaximum()
    {
        var d = new ChainEndDetector();
        d.Notice(At(0), 3, 30);
        d.Sample(At(1000), 29, 30);
        Assert.NotNull(d.Notice(At(31_000), 1, null)); // English fallback, number only
        // The new chain's expiry is the notice plus the last timer maximum (30 s), not unknown.
        var second = d.Follow(Other, T0 + 70_000);
        Assert.Equal(ChainEvents.TimedOut, second!.ChainEndCause);
        Assert.Equal(T0 + 61_000, second.ObservedAtMs);
    }

    [Fact]
    public void ANoticeAloneIsNotEndedByATimerThatHasNotCaughtUp()
    {
        var d = new ChainEndDetector();
        d.Notice(At(0), 1, 30);
        Assert.Null(d.Sample(At(500), 0, 0)); // the timer still reads the old (stopped) value
        Assert.True(d.Running);
        var end = d.Sample(At(31_000), 0, 0);
        Assert.Equal(T0 + 30_000, end!.ObservedAtMs);
    }

    [Fact]
    public void AMaximumNoticeWithNoKnownLengthWaitsTheGrace()
    {
        var d = new ChainEndDetector();
        d.Notice(At(0), 40, 0);
        Assert.Null(d.Sample(At(FieldworkRows.ChainNoticeGraceMs - 1), 0, 0));
        var end = d.Sample(At(FieldworkRows.ChainNoticeGraceMs), 0, 0);
        Assert.Equal(ChainEvents.MaximumExpired, end!.ChainEndCause);
    }

    [Fact]
    public void ARefreshNoticeMovesTheEstimateOn()
    {
        var d = new ChainEndDetector();
        d.Notice(At(0), 2, 30);
        d.Sample(At(28_000), 0.4f, 30); // would expire at 28.4 s
        Assert.Null(d.Notice(At(28_300), 3, 30)); // refreshed: now expires at 58.3 s
        var end = d.Sample(At(59_000), 0, 30); // a delayed sample
        Assert.Equal(3u, end!.ChainNumber);
        Assert.Equal(T0 + 58_300, end.ObservedAtMs); // not before the refresh
    }

    [Fact]
    public void AVisitChangeSeenAfterTheTimerRanOutIsATimeoutAtItsExpiry()
    {
        var d = new ChainEndDetector();
        d.Notice(At(0), 9, 30);
        d.Sample(At(29_000), 0.5f, 30); // expires at 29.5 s
        var end = d.Follow(Other, T0 + 30_000);
        Assert.Equal(ChainEvents.TimedOut, end!.ChainEndCause);
        Assert.Equal(T0 + 29_500, end.ObservedAtMs);
        Assert.Equal(Visit, end.VisitId); // the old visit's context

        var max = new ChainEndDetector();
        max.Notice(At(0), 40, 0);
        max.Sample(At(29_000), 0.5f, 30);
        Assert.Equal(ChainEvents.MaximumExpired, max.Sample(At(30_000, Other), 0, 0)!.ChainEndCause);
    }

    [Fact]
    public void ATimerOnlyChainThatExpiredIsClosedBeforeANewNotice()
    {
        var d = new ChainEndDetector();
        d.Sample(At(0), 2, 30); // a chain known only from the timer (no notice number this visit)
        // It expires between two ticks, and a new chain's #1 notice arrives before the next sample.
        var end = d.Notice(At(2500), 1, 30);
        Assert.NotNull(end);
        Assert.Null(end!.ChainNumber);
        Assert.Equal(ChainEvents.TimedOut, end.ChainEndCause);
        Assert.Equal(T0 + 2000, end.ObservedAtMs);
        // The new chain is followed with its own number.
        var second = d.Sample(At(40_000), 0, 30);
        Assert.Equal(1u, second!.ChainNumber);
        Assert.Equal(T0 + 32_500, second.ObservedAtMs);
    }

    [Fact]
    public void ALateRefreshNoticeDoesNotCloseANumberedChain()
    {
        var d = new ChainEndDetector();
        d.Notice(At(0), 2, 30);
        d.Sample(At(28_000), 0.4f, 30); // estimate 28.4 s
        Assert.Null(d.Notice(At(28_450), 3, 30)); // the kill came in time; its notice a moment after the estimate
        Assert.True(d.Running);
    }

    [Fact]
    public void ATimerOnlyChainStillRunningIsNotClosedByANotice()
    {
        var d = new ChainEndDetector();
        d.Sample(At(0), 20, 30); // the timer of the chain this notice belongs to
        Assert.Null(d.Notice(At(300), 1, 30));
        Assert.True(d.Running);
    }

    [Fact]
    public void ClearForgetsTheChain()
    {
        var d = new ChainEndDetector();
        d.Sample(At(0), 20, 30);
        d.Clear();
        Assert.False(d.Running);
        Assert.Null(d.Sample(At(1000), 0, 0));
    }
}
