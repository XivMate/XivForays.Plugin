using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Job 2210P: in-memory robustness of the observations queue. A server outage (like 22 Nov 18:12 to 20:13) must not
/// give batches up, the queue is bounded and drops enemy samples first, a batch the working server keeps refusing is
/// dropped in the end, and every batch carries the capture revision.
/// </summary>
public class UploadRobustnessTests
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

    [Fact]
    public void AnOutageOfAnyLengthLosesNothingWhileTheQueueHasRoom()
    {
        var batcher = new ObservationBatcher(_ => 50, maxRecords: 10);
        var policy = new UploadPolicy();
        var stored = new List<ObservationBatch>();
        for (var i = 0; i < 35; i++)
            batcher.Enqueue(Record(i));

        // 200 failed attempts (with the 60 s cap that is over 3 hours of outage).
        for (var i = 0; i < 200; i++)
        {
            Assert.Equal(UploadOutcome.Retry, Attempt(batcher, policy, _ => UploadOutcome.Retry, stored));
            if (i % 10 == 0)
                batcher.Enqueue(Record(1000 + i)); // the game keeps recording meanwhile
        }

        Assert.True(batcher.HasParked); // the first batch was parked after MaxAttempts and the next one tried
        while (batcher.HasWork)
            Attempt(batcher, policy, _ => UploadOutcome.Accepted, stored);

        var ids = stored.SelectMany(b => b.Observations).Select(o => o.GameId).ToList();
        Assert.Equal(35 + 20, ids.Count);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(0, batcher.DroppedQueueFull + batcher.DroppedRefused + batcher.DroppedTooLarge);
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
        Assert.Equal(2, batcher.DroppedQueueFull); // rare records go only when their own queue is full, oldest first

        var batch = batcher.Next()!;
        Assert.Equal(ObservationKind.EnemyFormChange, batch.Observations[0].Kind); // main queue first, then samples
        Assert.Equal(ObservationKind.EnemySample, batch.Observations[^1].Kind);
    }

    [Fact]
    public void ABatchTheWorkingServerKeepsRefusingIsDroppedInTheEnd()
    {
        var batcher = new ObservationBatcher(_ => 50, maxRecords: 1);
        var policy = new UploadPolicy();
        var stored = new List<ObservationBatch>();
        batcher.Enqueue(Record(1)); // the poison record: the server fails on it every time
        for (var i = 2; i <= 4; i++)
            batcher.Enqueue(Record(i));
        UploadOutcome Server(ObservationBatch b) => b.Observations[0].GameId == 1 ? UploadOutcome.Retry : UploadOutcome.Accepted;

        var guard = 0;
        while (batcher.HasWork && guard++ < 100)
            Attempt(batcher, policy, Server, stored);

        Assert.False(batcher.HasWork);
        Assert.Equal(1, batcher.DroppedRefused);
        Assert.Equal(new uint?[] { 2, 3, 4 }, stored.Select(b => b.Observations[0].GameId).ToArray());
        Assert.True(guard <= UploadPolicy.MaxAttempts + ObservationBatcher.FinalAttempts + 3);
    }

    [Fact]
    public void AParkedBatchIsNotDroppedWhileTheServerIsStillDown()
    {
        var batcher = new ObservationBatcher(_ => 50, maxRecords: 1);
        var policy = new UploadPolicy();
        var stored = new List<ObservationBatch>();
        for (var i = 1; i <= 3; i++)
            batcher.Enqueue(Record(i));
        for (var i = 0; i < 100; i++)
            Attempt(batcher, policy, _ => UploadOutcome.Retry, stored);
        Assert.Equal(0, batcher.DroppedRefused);
        while (batcher.HasWork)
            Attempt(batcher, policy, _ => UploadOutcome.Accepted, stored);
        Assert.Equal(3, stored.Count);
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
