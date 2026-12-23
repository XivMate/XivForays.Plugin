using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using Xunit.Abstractions;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Job 2210P: in-memory robustness of the observations queue. A server outage (like 22 Nov 18:12 to 20:13) must not
/// cost batches, the queue is bounded and drops enemy samples first, a batch the working server keeps refusing is
/// dropped in the end without blocking others, and every batch carries the capture revision.
/// </summary>
public class UploadRobustnessTests(ITestOutputHelper output)
{
    private static readonly Guid Visit = Guid.Parse("4463f91b-5bd4-4d59-8830-261375699a11");

    private static Observation Record(int i, ObservationKind kind = ObservationKind.EnemyDied) => new()
    {
        Kind = kind, ObservedAtMs = 1793940205000 + i, VisitId = Visit, TerritoryId = 732, MapId = 414, GameId = (uint)i
    };

    // The worker loop, without the backoff wait: one attempt per call.
    private static UploadOutcome Attempt(ObservationBatcher batcher, UploadPolicy policy,
        Func<ObservationBatch, UploadOutcome> server, List<ObservationBatch> stored)
    {
        var batch = batcher.Next()!;
        var outcome = server(batch);
        if (outcome == UploadOutcome.Accepted)
            stored.Add(batch);
        batcher.Complete(batch, outcome, policy.Record(outcome, 0));
        return outcome;
    }

    private static uint?[] Ids(List<ObservationBatch> stored) =>
        stored.SelectMany(b => b.Observations).Select(o => o.GameId).OrderBy(i => i).ToArray();

    [Theory]
    [InlineData(UploadOutcome.Unreachable)] // server down, network error, timeout
    [InlineData(UploadOutcome.Retry)]       // API up but every request answers 5xx (MySQL down on 22 Nov)
    public void AnOutageOfAnyLengthLosesNothingWhileTheQueueHasRoom(object outcome)
    {
        var down = (UploadOutcome)outcome;
        var batcher = new ObservationBatcher(_ => 50, maxRecords: 10);
        var policy = new UploadPolicy();
        var stored = new List<ObservationBatch>();
        for (var i = 0; i < 35; i++)
            batcher.Enqueue(Record(i));

        for (var i = 0; i < 300; i++)
        {
            Assert.Equal(down, Attempt(batcher, policy, _ => down, stored));
            if (i % 10 == 0)
                batcher.Enqueue(Record(1000 + i)); // the game keeps recording meanwhile
        }

        while (batcher.HasWork)
            Attempt(batcher, policy, _ => UploadOutcome.Accepted, stored);

        var ids = Ids(stored);
        Assert.Equal(35 + 30, ids.Length);
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.Equal(0, batcher.DroppedQueueFull + batcher.DroppedRefused + batcher.DroppedTooLarge);
    }

    [Fact]
    public void ABatchThatFailedBeforeAndAfterARecoveryIsNotDroppedByASecondOutage()
    {
        // A fails, B is accepted, then the server goes down again (5xx for everything). A must survive.
        var batcher = new ObservationBatcher(_ => 50, maxRecords: 1);
        var policy = new UploadPolicy();
        var stored = new List<ObservationBatch>();
        for (var i = 1; i <= 3; i++)
            batcher.Enqueue(Record(i));
        Attempt(batcher, policy, _ => UploadOutcome.Retry, stored);    // A (1) fails
        Attempt(batcher, policy, _ => UploadOutcome.Accepted, stored); // B (2) accepted
        for (var i = 0; i < 50; i++)
            Attempt(batcher, policy, _ => UploadOutcome.Retry, stored); // second outage: 5xx for all
        Assert.Equal(0, batcher.DroppedRefused);
        while (batcher.HasWork)
            Attempt(batcher, policy, _ => UploadOutcome.Accepted, stored);
        Assert.Equal(new uint?[] { 1, 2, 3 }, Ids(stored));
    }

    [Fact]
    public void TwoPoisonBatchesDoNotBlockTheOthersAndAreDroppedInTheEnd()
    {
        // Batches 1 and 2 always fail with 5xx, the rest is fine.
        var batcher = new ObservationBatcher(_ => 50, maxRecords: 1);
        var policy = new UploadPolicy();
        var stored = new List<ObservationBatch>();
        for (var i = 1; i <= 8; i++)
            batcher.Enqueue(Record(i));
        UploadOutcome Server(ObservationBatch b) => b.Observations[0].GameId is 1 or 2 ? UploadOutcome.Retry : UploadOutcome.Accepted;

        // The game keeps recording: a new healthy record every attempt for a while, then the queue drains.
        for (var i = 0; i < 60; i++)
        {
            batcher.Enqueue(Record(100 + i));
            Attempt(batcher, policy, Server, stored);
        }

        var guard = 0;
        while (batcher.HasWork && guard++ < 200)
            Attempt(batcher, policy, Server, stored);

        Assert.False(batcher.HasWork);
        Assert.Equal(2, batcher.DroppedRefused);
        Assert.Equal(new uint?[] { 3, 4, 5, 6, 7, 8 }.Concat(Enumerable.Range(100, 60).Select(i => (uint?)i)), Ids(stored));
    }

    [Fact]
    public void APoisonBatchFoundAfterAnOutageIsDroppedAndTheRecoverableOnesGetThrough()
    {
        var batcher = new ObservationBatcher(_ => 50, maxRecords: 1);
        var policy = new UploadPolicy();
        var stored = new List<ObservationBatch>();
        for (var i = 1; i <= 6; i++)
            batcher.Enqueue(Record(i));
        for (var i = 0; i < 40; i++)
            Attempt(batcher, policy, _ => UploadOutcome.Unreachable, stored);
        UploadOutcome Server(ObservationBatch b) => b.Observations[0].GameId == 3 ? UploadOutcome.Retry : UploadOutcome.Accepted;
        for (var i = 0; i < 40; i++)
        {
            batcher.Enqueue(Record(100 + i));
            Attempt(batcher, policy, Server, stored);
        }

        var guard = 0;
        while (batcher.HasWork && guard++ < 200)
            Attempt(batcher, policy, Server, stored);
        Assert.False(batcher.HasWork);
        Assert.Equal(1, batcher.DroppedRefused);
        Assert.Equal(new uint?[] { 1, 2, 4, 5, 6 }.Concat(Enumerable.Range(100, 40).Select(i => (uint?)i)), Ids(stored));
    }

    [Fact]
    public void APoisonBatchLeftAloneStaysInTheBoundedRingUntilOtherBatchesAreAccepted()
    {
        // With nothing else accepted there is no proof the server works, so it is kept (one try per backoff).
        var batcher = new ObservationBatcher(_ => 50, maxRecords: 1);
        var policy = new UploadPolicy();
        var stored = new List<ObservationBatch>();
        batcher.Enqueue(Record(1));
        for (var i = 0; i < 50; i++)
            Attempt(batcher, policy, _ => UploadOutcome.Retry, stored);
        Assert.Equal(0, batcher.DroppedRefused);
        Assert.Equal(1, batcher.RetryBatches);
    }

    [Fact]
    public void UnreachableNeverCountsAgainstABatch()
    {
        // The server accepts others but this batch's request always times out: a network problem, not its content.
        var batcher = new ObservationBatcher(_ => 50, maxRecords: 1);
        var policy = new UploadPolicy();
        var stored = new List<ObservationBatch>();
        for (var i = 1; i <= 40; i++)
            batcher.Enqueue(Record(i));
        UploadOutcome Server(ObservationBatch b) => b.Observations[0].GameId == 1 ? UploadOutcome.Unreachable : UploadOutcome.Accepted;
        for (var i = 0; i < 60; i++)
            Attempt(batcher, policy, Server, stored);
        Assert.Equal(0, batcher.DroppedRefused);
        Assert.Equal(1, batcher.RetryBatches);
    }

    [Fact]
    public void ARetriedBatchKeepsItsBatchIdSoTheServerStoresItOnce()
    {
        var batcher = new ObservationBatcher(_ => 50);
        var policy = new UploadPolicy();
        batcher.Enqueue(Record(1));
        var first = batcher.Next()!;
        batcher.Complete(first, UploadOutcome.Retry, policy.Record(UploadOutcome.Retry, 0));
        var again = batcher.Next()!;
        Assert.Equal(first.BatchId, again.BatchId);
        Assert.Equal(first.Observations, again.Observations);
    }

    [Fact]
    public void AFullQueueDropsEnemySamplesFirstAndKeepsRareRecords()
    {
        var batcher = new ObservationBatcher(_ => 50, maxPending: 5, maxBulk: 3);
        for (var i = 0; i < 10; i++)
            batcher.Enqueue(Record(i, ObservationKind.EnemySample));
        for (var i = 0; i < 4; i++)
            batcher.Enqueue(Record(100 + i, ObservationKind.EnemyFormChange));

        Assert.Equal(7, batcher.DroppedBulkFull);
        Assert.Equal(0, batcher.DroppedQueueFull);
        Assert.Equal(7, batcher.PendingCount);

        for (var i = 0; i < 3; i++)
            batcher.Enqueue(Record(200 + i, ObservationKind.Loot));
        Assert.Equal(9, batcher.DroppedBulkFull); // over the total limit (5 + 3): waiting samples go first
        Assert.Equal(0, batcher.DroppedQueueFull);
        for (var i = 0; i < 3; i++)
            batcher.Enqueue(Record(300 + i, ObservationKind.Loot));
        Assert.Equal(2, batcher.DroppedQueueFull); // no samples left: the oldest main records go
        Assert.Equal(8, batcher.HeldCount);

        var batch = batcher.Next()!;
        Assert.Equal(ObservationKind.EnemyFormChange, batch.Observations[0].Kind); // main queue first, then samples
        Assert.DoesNotContain(batch.Observations, o => o.GameId == 100 || o.GameId == 101); // the oldest went
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Next_InvalidMiddlePreservesBothNeighbors(bool bulk)
    {
        var kind = bulk ? ObservationKind.EnemySample : ObservationKind.EnemyDied;
        var queue = new ObservationBatcher();
        var invalid = Record(2, kind) with { X = float.NaN };
        queue.Enqueue(Record(1, kind));
        queue.Enqueue(invalid);
        queue.Enqueue(Record(3, kind));
        var batch = queue.Next()!;
        Assert.Equal(new uint?[] { 1, 3 }, batch.Observations.Select(o => o.GameId));
        Assert.Equal(1, queue.DroppedInvalid);
        queue.Complete(batch, UploadOutcome.Accepted, false);
        Assert.Equal(2, queue.Accepted);
        Assert.Null(queue.Next());

        queue.Enqueue(invalid);
        queue.Enqueue(invalid);
        Assert.Null(queue.Next());
        Assert.False(queue.HasWork);
        Assert.Equal(3, queue.DroppedInvalid);
    }

    [Fact]
    public async Task SerializerFailureAndThrowingSendKeepValidRetry()
    {
        var queue = new ObservationBatcher(o => o.GameId == 2 ? throw new JsonException() : 100);
        var policy = new UploadPolicy();
        queue.Enqueue(Record(1));
        queue.Enqueue(Record(2));
        var batch = queue.Next()!;
        Assert.Single(batch.Observations);
        Assert.Equal(1, queue.DroppedInvalid);
        var outcome = (await UploadPolicy.Send(() => throw new IOException(), CancellationToken.None)).Outcome;
        Assert.Equal(UploadOutcome.Unreachable, outcome);
        queue.Complete(batch, outcome, policy.Record(outcome, 0));
        Assert.False(policy.CanAttempt(1999));
        Assert.True(policy.CanAttempt(2000));
        Assert.Equal(1, queue.RetryBatches);
        Assert.Equal(batch.BatchId, queue.Next()!.BatchId);
        var cancelled = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            UploadPolicy.Send(() => Task.FromCanceled<UploadResult>(cancelled), cancelled));
    }

    [Fact]
    public void Outage_ThreeHoursAtFivePerSecond()
    {
        var queue = new ObservationBatcher();
        var policy = new UploadPolicy();
        int attempts = 0, peakHeld = 0, peakTotal = 0;
        // Fixed-width fields make the serialized record bytes exact even after whole-batch evictions.
        var template = Record(100000);
        var bytes = ObservationBatcher.SerializedSize(template);
        long rowAllocations = 0;
        void Measure()
        {
            var total = queue.PendingCount + queue.InFlightCount;
            Assert.InRange(queue.HeldCount, 0, 20480);
            Assert.InRange(total, 0, 20736);
            peakHeld = Math.Max(peakHeld, queue.HeldCount);
            peakTotal = Math.Max(peakTotal, total);
        }

        for (var i = 0; i < 54000; i++)
        {
            var now = i * 200;
            // Isolate the record objects still held at the first full queue. No serializer or queue allocations.
            var before = GC.GetAllocatedBytesForCurrentThread();
            var row = template with { GameId = (uint)(100000 + i), ObservedAtMs = 1793940205000 + now };
            if (i < 20480)
                rowAllocations += GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(bytes, ObservationBatcher.SerializedSize(row));
            queue.Enqueue(row);
            if (i == 20479)
                Assert.Equal(20480, queue.HeldCount);
            Measure();
            if (now % UploadPolicy.WorkerIntervalMs != 0 || !policy.CanAttempt(now))
                continue;
            var batch = queue.Next()!;
            Measure();
            attempts++;
            queue.Complete(batch, UploadOutcome.Unreachable, policy.Record(UploadOutcome.Unreachable, now));
            Measure();
        }

        Assert.Equal(184, attempts);
        Assert.Equal(20480, peakHeld);
        var retained = queue.HeldCount;
        Assert.Equal(54000, queue.DroppedQueueFull + retained);
        output.WriteLine($"Outage counters managed record allocations at first peak={rowAllocations}");
        output.WriteLine($"Outage counters held={peakHeld} total={peakTotal} bytes={peakTotal * bytes} " +
                         $"perRecord={bytes} dropped={queue.DroppedQueueFull} retained={retained}");
        var seen = new HashSet<uint>();
        while (queue.HasWork)
        {
            var batch = queue.Next()!;
            foreach (var row in batch.Observations)
                Assert.True(seen.Add(row.GameId!.Value));
            queue.Complete(batch, UploadOutcome.Accepted, policy.Record(UploadOutcome.Accepted, policy.NextAttemptAtMs));
        }
        Assert.Equal(retained, seen.Count);
        Assert.Equal(retained, queue.Accepted);
    }

    [Fact]
    public void WhatIsHeldStaysBoundedDuringALongOutage()
    {
        var batcher = new ObservationBatcher(_ => 50, maxRecords: 2, maxPending: 20, maxBulk: 5);
        var policy = new UploadPolicy();
        var stored = new List<ObservationBatch>();
        for (var i = 0; i < 500; i++)
        {
            batcher.Enqueue(Record(i, i % 2 == 0 ? ObservationKind.EnemySample : ObservationKind.EnemyDied));
            if (i % 3 == 0)
                Attempt(batcher, policy, _ => UploadOutcome.Unreachable, stored);
            Assert.True(batcher.HeldCount <= 25);
            Assert.True(batcher.PendingCount + batcher.InFlightCount <= 25 + 2);
        }

        Assert.True(batcher.DroppedQueueFull + batcher.DroppedBulkFull > 0);
        while (batcher.HasWork)
            Attempt(batcher, policy, _ => UploadOutcome.Accepted, stored);
        var ids = Ids(stored);
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.Contains((uint?)499, ids); // the newest records are the ones kept
    }

    [Fact]
    public void ABulkOnlyOutageStaysBounded()
    {
        // Review finding: batches made only of enemy samples used to pile up in the retry ring without limit.
        var batcher = new ObservationBatcher(_ => 50, maxRecords: 2, maxPending: 20, maxBulk: 3);
        var policy = new UploadPolicy();
        var stored = new List<ObservationBatch>();
        for (var i = 0; i < 1000; i++)
        {
            batcher.Enqueue(Record(i, ObservationKind.EnemySample));
            Attempt(batcher, policy, _ => UploadOutcome.Retry, stored);
            Assert.True(batcher.HeldCount <= 23);
        }
    }

    [Fact]
    public void TheNewestRecordsAreKeptAcrossTheRingAndTheQueue()
    {
        // Review finding: an old record in the retry ring outlived newer waiting ones.
        var batcher = new ObservationBatcher(_ => 50, maxRecords: 1, maxPending: 3, maxBulk: 0);
        var policy = new UploadPolicy();
        var stored = new List<ObservationBatch>();
        batcher.Enqueue(Record(0));
        Attempt(batcher, policy, _ => UploadOutcome.Unreachable, stored); // record 0 is now in the ring
        for (var i = 1; i <= 5; i++)
            batcher.Enqueue(Record(i));
        while (batcher.HasWork)
            Attempt(batcher, policy, _ => UploadOutcome.Accepted, stored);
        Assert.Equal(new uint?[] { 3, 4, 5 }, Ids(stored));
    }

    [Fact]
    public void TheOldestRetryBatchIsDroppedEvenWhenTheRingIsInAnotherOrder()
    {
        // Review finding: retries rotate the ring, so its head is not always the oldest batch.
        var batcher = new ObservationBatcher(_ => 50, maxRecords: 1, maxPending: 3, maxBulk: 0);
        var policy = new UploadPolicy();
        var stored = new List<ObservationBatch>();
        batcher.Enqueue(Record(1));
        batcher.Enqueue(Record(2));
        Attempt(batcher, policy, _ => UploadOutcome.Unreachable, stored); // new batch 1 fails: ring [1]
        Attempt(batcher, policy, _ => UploadOutcome.Unreachable, stored); // retry of 1 fails: ring [1]
        Attempt(batcher, policy, _ => UploadOutcome.Unreachable, stored); // new batch 2 fails: ring [1, 2]
        Attempt(batcher, policy, _ => UploadOutcome.Unreachable, stored); // retry of 1 fails: ring [2, 1]
        batcher.Enqueue(Record(3));
        batcher.Enqueue(Record(4)); // over the limit of 3: record 1 (the oldest) must go, not 2
        while (batcher.HasWork)
            Attempt(batcher, policy, _ => UploadOutcome.Accepted, stored);
        Assert.Equal(new uint?[] { 2, 3, 4 }, Ids(stored));
        Assert.Equal(1, batcher.DroppedQueueFull);
    }

    [Fact]
    public void ManyBadBatchesDoNotBlockFreshRecords()
    {
        // Review finding: six batches that always get 5xx must not stop new records from being sent.
        var batcher = new ObservationBatcher(_ => 50, maxRecords: 1);
        var policy = new UploadPolicy();
        var stored = new List<ObservationBatch>();
        for (var i = 1; i <= 6; i++)
            batcher.Enqueue(Record(i));
        UploadOutcome Server(ObservationBatch b) => b.Observations[0].GameId <= 6 ? UploadOutcome.Retry : UploadOutcome.Accepted;
        for (var i = 0; i < 12; i++)
            Attempt(batcher, policy, Server, stored); // all six fail at least once, nothing else waits yet
        for (var i = 0; i < 80; i++)
        {
            batcher.Enqueue(Record(100 + i));
            Attempt(batcher, policy, Server, stored);
        }

        var guard = 0;
        while (batcher.HasWork && guard++ < 300)
            Attempt(batcher, policy, Server, stored);
        Assert.False(batcher.HasWork);
        Assert.Equal(6, batcher.DroppedRefused);
        Assert.Equal(Enumerable.Range(100, 80).Select(i => (uint?)i), Ids(stored));
    }

    [Fact]
    public void EveryBatchCarriesTheCaptureRevision()
    {
        var batcher = new ObservationBatcher();
        batcher.Enqueue(Record(1));
        var batch = batcher.Next()!;
        Assert.Equal(ContextRules.CaptureRevision, batch.CaptureRevision);
        var json = JsonSerializer.Serialize(batch, ObservationJson.Options);
        Assert.Contains($"\"captureRevision\":{ContextRules.CaptureRevision}", json);
        Assert.StartsWith("{\"schemaVersion\":1,\"batchId\":", json);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(batch with { Observations = [] }, ObservationJson.Options).Length
                    <= ObservationBatcher.EnvelopeBytes);
    }
}
