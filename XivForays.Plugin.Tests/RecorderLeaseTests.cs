using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class RecorderLeaseTests
{
    private sealed class Clock
    {
        public long Now = 100_000;
        public long Read() => Interlocked.Read(ref Now);
    }

    private static RecorderLease Open(long[] slot, Clock clock, List<string>? warnings = null) =>
        new(() => slot, clock.Read, warnings == null ? null : warnings.Add);

    /// <summary>Moves time in one second steps, ticking every copy at each step (frames are far more often in the game).</summary>
    private static void Advance(Clock clock, long ms, params RecorderLease[] leases)
    {
        for (long t = 0; t < ms; t += 1000)
        {
            clock.Now += 1000;
            foreach (var l in leases) l.Tick();
        }
    }

    [Fact]
    public void TwoInstancesRacingGiveExactlyOneHolderAndTheStandbyNeverRecords()
    {
        for (var round = 0; round < 300; round++)
        {
            var slot = RecorderLease.OpenSlot("test-" + Guid.NewGuid().ToString("N"));
            var clock = new Clock();
            var leases = new RecorderLease?[2];
            using var barrier = new Barrier(2);
            Task.WaitAll(new[] { 0, 1 }.Select(i => Task.Run(() =>
            {
                barrier.SignalAndWait();
                leases[i] = Open(slot, clock);
            })).ToArray());
            Assert.Equal(1, leases.Count(l => l!.State == LeaseState.Holder));
            Assert.Equal(1, leases.Count(l => l!.State == LeaseState.Standby));
            Assert.Equal(1, leases.Count(l => l!.Recording));
            Assert.False(leases.Single(l => l!.State == LeaseState.Standby)!.Recording);
        }
    }

    [Fact]
    public void ReloadHandsOverAtOnceWithoutWaitingForTheStaleLimit()
    {
        var slot = new long[2];
        var clock = new Clock();
        var first = Open(slot, clock);
        var second = Open(slot, clock);
        Assert.Equal(LeaseState.Holder, first.State);
        Assert.Equal(LeaseState.Standby, second.State);

        first.Dispose();
        Advance(clock, RecorderLease.RetryMs, second);
        Assert.Equal(LeaseState.Holder, second.State);
        Assert.True(second.Recording);
        Assert.Equal(1, second.Takeovers);

        var third = Open(slot, clock);
        Assert.False(third.Recording);
        second.Dispose();
        Advance(clock, RecorderLease.RetryMs, third);
        Assert.True(third.Recording);
    }

    [Fact]
    public void ALeakedHolderIsTakenOverAfterTenSecondsAndSeesItLostOnItsNextRenew()
    {
        var slot = new long[2];
        var clock = new Clock();
        var leaked = Open(slot, clock);
        var other = Open(slot, clock);
        var lost = 0;
        var tookOver = 0;
        leaked.Lost += () => lost++;
        other.TookOver += () => tookOver++;

        Advance(clock, 8000, other); // leaked stops renewing
        Assert.False(other.Recording);
        Advance(clock, 6000, other);
        Assert.Equal(LeaseState.Holder, other.State);
        Assert.Equal(1, other.Takeovers);
        Assert.Equal(1, tookOver);

        Advance(clock, 1000, leaked);
        Assert.Equal(LeaseState.Standby, leaked.State);
        Assert.False(leaked.Recording);
        Assert.Equal(1, lost);
    }

    [Fact]
    public void ASingleInstanceAcquiresAtOnceAndStaysHolderAcrossManyRenews()
    {
        var clock = new Clock();
        var lease = Open(new long[2], clock);
        Assert.True(lease.Recording);
        Assert.Equal(LeaseState.Holder, lease.State);
        for (var i = 0; i < 500; i++)
        {
            Advance(clock, 1000, lease);
            Assert.Equal(LeaseState.Holder, lease.State);
        }
        Assert.Equal(0, lease.Takeovers);
    }

    [Fact]
    public void WhenTheSlotFailsTheGateIsOpenAndItRecords()
    {
        var warnings = new List<string>();
        var clock = new Clock();
        var lease = new RecorderLease(() => throw new InvalidOperationException("no slot"), clock.Read, warnings.Add);
        Assert.Equal(LeaseState.FailOpen, lease.State);
        Assert.True(lease.Recording);
        Advance(clock, 5000, lease);
        Assert.True(lease.Recording);
        Assert.Single(warnings);

        var wrongShape = new RecorderLease(() => new long[3], clock.Read);
        Assert.Equal(LeaseState.FailOpen, wrongShape.State);
        Assert.True(wrongShape.Recording);
    }

    [Fact]
    public void TakingOverRaisesTheCallbackOnceAndNotOnFirstAcquireOrRenew()
    {
        var slot = new long[2];
        var clock = new Clock();
        var first = Open(slot, clock);
        var second = Open(slot, clock);
        var firstRaised = 0;
        var secondRaised = 0;
        first.TookOver += () => firstRaised++;
        second.TookOver += () => secondRaised++;

        Advance(clock, 5000, first, second);
        Assert.Equal(0, firstRaised);
        Assert.Equal(0, secondRaised);

        first.Dispose();
        Advance(clock, 4000, second);
        Assert.Equal(1, secondRaised);
    }

    [Fact]
    public void ADisposedInstanceNeverTakesTheLeaseAgain()
    {
        var slot = new long[2];
        var clock = new Clock();
        var holder = Open(slot, clock);
        var leaked = Open(slot, clock);
        leaked.Dispose();
        holder.Dispose();
        Advance(clock, 20000, leaked); // a leaked frame handler keeps calling Tick on the disposed copy
        Assert.Equal(0, slot[0]);
        Assert.False(leaked.Recording);
    }

    [Fact]
    public void AHitchThatPausesBothCopiesDoesNotCauseATakeover()
    {
        var slot = new long[2];
        var clock = new Clock();
        var holder = Open(slot, clock);
        var other = Open(slot, clock);
        Advance(clock, 3000, holder, other);

        clock.Now += 15000; // both copies were paused, then resume; the holder has not yet had a turn
        other.Tick();
        other.Tick();
        Advance(clock, 2000, other); // standby checks again, still inside the guard after the first recent tick
        Assert.Equal(LeaseState.Standby, other.State);
        holder.Tick();
        Assert.Equal(LeaseState.Holder, holder.State);
        Advance(clock, 6000, holder, other);
        Assert.Equal(LeaseState.Standby, other.State);
        Assert.Equal(0, other.Takeovers);
    }

    [Fact]
    public void StandbyLeavesTheBatcherEmptyOverAScriptedVisit()
    {
        var slot = new long[2];
        var clock = new Clock();
        var holder = Open(slot, clock);
        var standby = Open(slot, clock);
        var batcher = new ObservationBatcher();
        for (var i = 0; i < 100; i++)
        {
            Advance(clock, 1000, holder, standby);
            if (RecorderGate.Admit(standby))
                batcher.Enqueue(new Observation { Kind = ObservationKind.EnemySpawnPose, ObservedAtMs = i, TerritoryId = 732 });
        }
        Assert.Equal(0, batcher.PendingCount);
        Assert.False(batcher.HasWork);

        Assert.True(RecorderGate.Admit(holder));
        Assert.True(RecorderGate.Admit(null));
    }

    [Fact]
    public void StandbyShowsTheStandbyLineAndLeaseState()
    {
        var recording = new DebugStatus.Recording(ForayZones.EurekaPagos, true, true, true);
        var uploads = new UploadStatus(0, 0, 0, 0, 0, 0, 0, 0, 0, null, null, 0);
        var lines = DebugStatus.Format(
#if XIVFORAYS_DEV
            default, [],
#endif
            true, recording, uploads, DateTimeOffset.UnixEpoch, 0, 0, new DebugStatus.LeaseStatus(LeaseState.Standby, 0)).ToArray();
        Assert.Equal(new DebugStatus.Line("Recording: standby, another copy of XivForays is recording in this game", false), lines[1]);
        Assert.Equal("Recorder lease: standby, takeovers 0", lines[2].Text);
    }

    [Fact]
    public void ThreeCopiesRacingAStaleTakeoverLeaveExactlyOneHolderAndOneOwnerToken()
    {
        for (var round = 0; round < 300; round++)
        {
            var slot = new long[2];
            var clock = new Clock();
            var dead = Open(slot, clock);
            var copies = new[] { Open(slot, clock), Open(slot, clock), Open(slot, clock) };
            // Two stale checks in a row are needed; the dead holder never renews.
            for (var step = 0; step < 14; step++)
            {
                clock.Now += 1000;
                using var barrier = new Barrier(copies.Length);
                Task.WaitAll(copies.Select(c => Task.Run(() => { barrier.SignalAndWait(); c.Tick(); })).ToArray());
            }
            Assert.Equal(1, copies.Count(c => c.State == LeaseState.Holder));
            Assert.Equal(1, copies.Count(c => c.Recording));
            Assert.Equal(1, copies.Sum(c => c.Takeovers));
            Assert.NotEqual(0, Interlocked.Read(ref slot[0]));
        }
    }

    [Fact]
    public void TheTakeoverCallbackRunsBeforeTheGateOpens()
    {
        var slot = new long[2];
        var clock = new Clock();
        var leaked = Open(slot, clock);
        var other = Open(slot, clock);
        var recordingInCallback = true;
        other.TookOver += () => recordingInCallback = other.Recording;
        Advance(clock, 14000, other);
        Assert.False(recordingInCallback);
        Assert.True(other.Recording);
    }

    [Fact]
    public void AFailureAfterWinningReleasesTheTokenAndFailsOpen()
    {
        var slot = new long[2];
        var clock = new Clock();
        var fail = false;
        var lease = new RecorderLease(() => slot, () => fail ? throw new InvalidOperationException("clock") : clock.Read());
        Assert.NotEqual(0, slot[0]);
        fail = true;
        clock.Now += 1000;
        lease.Tick();
        Assert.Equal(LeaseState.FailOpen, lease.State);
        Assert.True(lease.Recording);
        Assert.Equal(0, slot[0]);
        var next = Open(slot, clock);
        Assert.Equal(LeaseState.Holder, next.State);
    }

    [Fact]
    public void ACopyWithSharingOffNeverHoldsTheLeaseSoAnOptedInCopyRecords()
    {
        var slot = new long[2];
        var clock = new Clock();
        var off = Open(slot, clock);   // takes the lease at load, before the config is known
        var on = Open(slot, clock);
        Assert.False(on.Recording);
        var lost = 0;
        off.Lost += () => lost++;
        clock.Now += 1000;
        off.Tick(eligible: false);     // sharing is off: gives the lease up at once
        Assert.Equal(1, lost);
        Assert.Equal(0, slot[0]);
        clock.Now += 2000;
        on.Tick();
        Assert.True(on.Recording);
        for (var i = 0; i < 6; i++) { clock.Now += 1000; off.Tick(eligible: false); on.Tick(); }
        Assert.Equal(LeaseState.Standby, off.State);
        Assert.True(on.Recording);
    }

    [Fact]
    public void ACopyThatTurnsSharingBackOnTakesTheFreeLeaseAgain()
    {
        var slot = new long[2];
        var clock = new Clock();
        var a = Open(slot, clock);
        clock.Now += 1000;
        a.Tick(eligible: false);
        clock.Now += 2000;
        a.Tick();
        Assert.True(a.Recording);
    }

    [Fact]
    public void AStaleHolderThatNeverTicksAgainStopsRecordingTheMomentItIsTakenOver()
    {
        var slot = new long[2];
        var clock = new Clock();
        var leaked = Open(slot, clock);
        var other = Open(slot, clock);
        Assert.True(leaked.Recording);
        Advance(clock, 14000, other);
        Assert.True(other.Recording);
        Assert.Equal(LeaseState.Holder, leaked.State); // never ticked, cached state is stale
        Assert.False(leaked.Recording);                // but admission checks the slot
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(3000)]
    public void ASlowFrameRateStillTakesOverADeadHolder(int frameMs)
    {
        var slot = new long[2];
        var clock = new Clock();
        var dead = Open(slot, clock);
        var other = Open(slot, clock);
        for (var t = 0; t < 40000 && !other.Recording; t += frameMs)
        {
            clock.Now += frameMs;
            other.Tick();
        }
        Assert.True(other.Recording);
    }

    [Fact]
    public void AHitchOfFiveSecondsOrMoreIsNotADeadHolder()
    {
        var slot = new long[2];
        var clock = new Clock();
        var holder = Open(slot, clock);
        var other = Open(slot, clock);
        other.Tick();
        clock.Now += 20000;    // everything froze, nobody renewed
        other.Tick();
        clock.Now += 100;
        other.Tick();
        Assert.False(other.Recording);
    }

    [Fact]
    public void EligibilityFollowsTheCurrentTerritoryNotAnyContent()
    {
        var eureka = ForayZones.EurekaAnemos;
        var bozjaZone = ForayZones.BozjanSouthernFront;
        var config = new XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration
        {
            RecordEureka = false, RecordBozja = true, RecordOccultCrescent = false,
            RecordLockboxesInKugane = false, RecordQuestNpcsOutsideEureka = false,
        };
        Assert.False(config.RecordsIn(eureka));      // Eureka off: must not hold the lease in Eureka
        Assert.True(config.RecordsIn(bozjaZone));
        Assert.False(config.RecordsIn(0));
        config.RecordLockboxesInKugane = true;
        Assert.True(config.RecordsIn(XivMate.DataGathering.Forays.Dalamud.Core.FieldworkRows.Kugane));

        // Mixed options in Eureka: copy A (Eureka off) never blocks copy B (Eureka on).
        var slot = new long[2];
        var clock = new Clock();
        var a = Open(slot, clock);
        var b = Open(slot, clock);
        clock.Now += 1000;
        a.Tick(config.RecordsIn(eureka));
        clock.Now += 2000;
        b.Tick(true);
        Assert.False(a.Recording);
        Assert.True(b.Recording);
    }

    [Fact]
    public void ADisposedPluginAdmitsNothingEvenWithoutALeaseObject()
    {
        Assert.True(RecorderGate.Admit(null));
        Assert.False(RecorderGate.Admit(null, pluginDisposed: true));
        var slot = new long[2];
        var lease = Open(slot, new Clock());
        Assert.True(RecorderGate.Admit(lease));
        Assert.False(RecorderGate.Admit(lease, pluginDisposed: true));
    }

    [Fact]
    public void ALoneCopyThatLeavesARecordedZoneStillAdmitsTheDepartedVisitFlush()
    {
        var slot = new long[2];
        var clock = new Clock();
        var lease = Open(slot, clock);
        var takeovers = 0;
        var lost = 0;
        lease.TookOver += () => takeovers++;
        lease.Lost += () => lost++;
        Assert.True(lease.Recording);
        clock.Now += 1000;
        lease.Tick(eligible: false);       // teleported to a zone it does not record
        Assert.Equal(1, lost);
        Assert.Equal(0, slot[0]);
        Assert.True(lease.Recording);      // the flush of the visit it just left must still be queued
        clock.Now += 2000;
        lease.Tick(eligible: true);        // back in a recorded zone
        Assert.Equal(LeaseState.Holder, lease.State);
        Assert.Equal(0, takeovers);        // taking its own free lease back is not a takeover
        Assert.Equal(0, lease.Takeovers);
    }

    [Fact]
    public void AStandbyCopyStillRefusesWhileAnotherLiveCopyOwnsTheSlot()
    {
        var slot = new long[2];
        var clock = new Clock();
        var holder = Open(slot, clock);
        var other = Open(slot, clock);
        Assert.False(other.Recording);
        Assert.True(holder.Recording);
    }

    [Fact]
    public void ACopyThatGaveTheLeaseUpDoesNotClaimAnotherCopyIsRecording()
    {
        var recording = new DebugStatus.Recording(ForayZones.EurekaPagos, true, true, true);
        var uploads = new UploadStatus(0, 0, 0, 0, 0, 0, 0, 0, 0, null, null, 0);
        var lines = DebugStatus.Format(
#if XIVFORAYS_DEV
            default, [],
#endif
            true, recording, uploads, DateTimeOffset.UnixEpoch, 0, 0,
            new DebugStatus.LeaseStatus(LeaseState.Standby, 0, OtherCopyOwns: false)).ToArray();
        Assert.DoesNotContain(lines, l => l.Text.Contains("another copy of XivForays is recording"));
        Assert.Contains(lines, l => l.Text.Contains("released"));
    }

    [Fact]
    public void ACopyThatLeavesItsZonesStillFlushesTheDepartedVisitWhenTheOtherCopyTakesTheLeaseWithinASecond()
    {
        var slot = new long[2];
        var clock = new Clock();
        var a = Open(slot, clock);                 // records Eureka
        var b = Open(slot, clock);                 // records only Kugane, standby for now
        var flush = new FlushAuthorization();
        var visit = Guid.NewGuid();
        var nextVisit = Guid.NewGuid();
        var currentVisit = visit;
        a.GaveUp += () => flush.Add(currentVisit); // what ForayService does
        a.Lost += () => currentVisit = nextVisit;

        Assert.True(RecorderGate.AdmitRecord(a, false, flush, visit));
        clock.Now += 1000;
        a.Tick(eligible: false);                   // A leaves Eureka and gives the lease up
        clock.Now += 1000;
        b.Tick(eligible: true);                    // B takes it before A's next flush tick
        Assert.True(b.Recording);
        Assert.False(a.Recording);

        Assert.True(RecorderGate.AdmitRecord(a, false, flush, visit));       // the departed visit's flush queues
        Assert.False(RecorderGate.AdmitRecord(a, false, flush, nextVisit));  // fresh capture does not
        Assert.False(RecorderGate.AdmitRecord(a, false, flush, Guid.NewGuid()));
        Assert.False(RecorderGate.AdmitRecord(a, true, flush, visit));       // never after the plugin is disposed
    }

    [Fact]
    public void AStaleTakeoverDoesNotAuthorizeTheDisplacedHoldersFlush()
    {
        var slot = new long[2];
        var clock = new Clock();
        var leaked = Open(slot, clock);
        var other = Open(slot, clock);
        var flush = new FlushAuthorization();
        var visit = Guid.NewGuid();
        leaked.GaveUp += () => flush.Add(visit);
        Advance(clock, 14000, other);
        Advance(clock, 1000, leaked);              // displaced, not a voluntary release
        Assert.False(RecorderGate.AdmitRecord(leaked, false, flush, visit));
    }

    [Fact]
    public void TheFlushAuthorizationIsBounded()
    {
        var flush = new FlushAuthorization();
        var first = Guid.NewGuid();
        flush.Add(first);
        for (var i = 0; i < 20; i++) flush.Add(Guid.NewGuid());
        Assert.False(flush.Allows(first));
    }

    [Fact]
    public void AHolderDisplacedBeforeItsIneligibleTickGetsNoFlushAuthorization()
    {
        var slot = new long[2];
        var clock = new Clock();
        var a = Open(slot, clock);
        var b = Open(slot, clock);
        var flush = new FlushAuthorization();
        var visit = Guid.NewGuid();
        a.GaveUp += () => flush.Add(visit);
        var lost = 0;
        a.Lost += () => lost++;
        Advance(clock, 14000, b);                  // A stopped ticking, B took over
        Assert.True(b.Recording);
        clock.Now += 1000;
        a.Tick(eligible: false);                   // A wakes up ineligible, its release CAS fails
        Assert.Equal(1, lost);
        Assert.False(RecorderGate.AdmitRecord(a, false, flush, visit));
        Assert.True(b.Recording);                  // and it did not free B's lease
        Assert.NotEqual(0, slot[0]);
    }

    [Fact]
    public void ATakeoverAfterSeeingAnotherOwnerIsARealTakeoverEvenAfterAnEarlierRelease()
    {
        var slot = new long[2];
        var clock = new Clock();
        var a = Open(slot, clock);
        var b = Open(slot, clock);
        clock.Now += 1000;
        a.Tick(eligible: false);            // A releases
        clock.Now += 1000;
        b.Tick();                           // B acquires
        Assert.True(b.Recording);
        clock.Now += 1000;
        a.Tick(eligible: true);             // A retries and sees B's token
        Assert.False(a.Recording);
        Advance(clock, 16000, a);           // B stops renewing; A takes over
        Assert.Equal(LeaseState.Holder, a.State);
        Assert.Equal(1, a.Takeovers);
    }
}
