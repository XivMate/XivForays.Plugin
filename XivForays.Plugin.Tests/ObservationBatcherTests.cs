using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Upload batching: a byte cap under the live server's 512 KB limit, 413 split-and-retry, 429 kept and retried.</summary>
public class ObservationBatcherTests
{
    [Fact]
    public void DeathLimitReplacesOnlyTheOldestPendingDeathAndNeverRewritesRetries()
    {
        var queue = new ObservationBatcher(_ => 1);
        var visit = Guid.NewGuid();
        var loot = new Observation { Kind = ObservationKind.Loot, VisitId = visit, TerritoryId = 920 };
        Observation Death(int seq) => DeathPackets.Create(visit, 920, 1, seq, seq, seq, null,
            ObjectCategory.None, null, null);
        queue.Enqueue(loot);
        for (var i = 1; i <= 5001; i++)
            queue.Enqueue(Death(i));
        Assert.Equal(1, queue.DroppedDeathLimit);
        Assert.Equal(5001, queue.PendingCount);
        var first = queue.Next()!;
        Assert.Same(loot, first.Observations[0]);
        Assert.Equal(2L, first.Observations[1].PktSeq);
        queue.Complete(first, UploadOutcome.Unreachable, true);
        queue.Enqueue(Death(5002));
        Assert.Equal(2, queue.DroppedDeathLimit);
        var delivered = new List<long>();
        while (queue.Next() is { } batch)
        {
            delivered.AddRange(batch.Observations.Where(o => o.Kind == ObservationKind.DeathPacket)
                .Select(o => o.PktSeq!.Value));
            queue.Complete(batch, UploadOutcome.Accepted, false);
        }
        Assert.Equal(5000, delivered.Distinct().Count());
        Assert.Contains(2L, delivered);
        Assert.DoesNotContain(first.Observations[^1].PktSeq!.Value + 1, delivered);
        Assert.Contains(5002L, delivered);
        queue.Enqueue(Death(5003));
        Assert.Equal(3, queue.DroppedDeathLimit);
        Assert.Null(queue.Next());
        visit = Guid.NewGuid();
        queue.Enqueue(Death(5004));
        Assert.Equal(5004L, Assert.Single(queue.Next()!.Observations).PktSeq);
    }

    [Fact]
    public void DeathKeysSurviveLinkerGapsButNeverOptOut()
    {
        Assert.False(DeathPackets.IsBattleNpc(0x10000001));
        Assert.False(DeathPackets.IsBattleNpc(0xE0000000));
        Assert.True(DeathPackets.IsBattleNpc(0x40000001));
        var packet = DeathPackets.Create(Guid.Empty, 732, 1, 123, 45, 678, null, ObjectCategory.Unknown,
            new(float.NaN, 0, 0), new(1, 2, 3));
        var row = CaptureKey.Stamp(PacketStamp.AtEnqueue(packet, PacketPath.Off, PacketPathWhy.Gap));
        Assert.Equal(45L, row.PktSeq);
        Assert.Equal(678L, row.PktTickUs);
        Assert.Equal((byte)0, row.DeathPacketDefeatBy);
        Assert.Null(row.DeathDistance);
        Assert.Null(row.GameId);
        var queue = new ObservationBatcher();
        queue.Enqueue(row);
        queue.Retain(new UploadScope(true, false, true, true, true, true));
        Assert.Null(queue.Next());
    }

    private static Observation Record(int i) => new()
    {
        Kind = ObservationKind.EnemySpawnPose,
        ObservedAtMs = 1793940205000 + i,
        VisitId = Guid.Parse("4463f91b-5bd4-4d59-8830-261375699a11"),
        TerritoryId = 732,
        MapId = 414,
        GameId = 7777,
        EnemyTrackId = Guid.NewGuid(),
        Pose = new EnemyPose
        {
            BnpcId = 7777, Position = [1, 2, 3], DrawPosition = [1, 2, 3], DrawRotation = [0, 0.5f, 0, 0.8f],
            SkeletonRotation = [0.07f, 0.57f, -0.01f, 0.81f], Timelines = [[0, 3, 1]], Statuses = [[1, 2, 3, 6]],
            Equipment = Enumerable.Range(0, 10).ToArray(), Attached = [[0.1f, 1.2f, 0.3f, 1]]
        }
    };

    [Fact]
    public void BatchesStayUnderTheByteCapAndTheRecordCap()
    {
        var batcher = new ObservationBatcher();
        for (var i = 0; i < 1000; i++)
            batcher.Enqueue(Record(i));

        var sent = 0;
        while (batcher.Next() is { } batch)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(batch, ObservationJson.Options).Length;
            Assert.True(bytes <= UploadPolicy.MaxBatchBytes, $"batch of {batch.Observations.Length} is {bytes} bytes");
            Assert.True(batch.Observations.Length <= UploadPolicy.MaxBatchSize);
            Assert.Equal(1, batch.SchemaVersion);
            sent += batch.Observations.Length;
            batcher.Complete(batch, UploadOutcome.Accepted, keep: false);
        }

        Assert.Equal(1000, sent);
        Assert.True(UploadPolicy.MaxBatchBytes <= 400 * 1024);
    }

    [Fact]
    public void LargeRecordsAreCutByBytesNotOnlyByCount()
    {
        // 2 KB records: a 256-record batch would be ~512 KB, over the live server's limit.
        var batcher = new ObservationBatcher(_ => 2048);
        for (var i = 0; i < 300; i++)
            batcher.Enqueue(Record(i));
        var batch = batcher.Next()!;
        Assert.InRange(batch.Observations.Length, 150, 200);
        Assert.True(ObservationBatcher.EnvelopeBytes + batch.Observations.Length * 2049 <= UploadPolicy.MaxBatchBytes);
    }

    [Fact]
    public void TooLargeSplitsTheBatchAndSendsBothHalvesBeforeNewRecords()
    {
        var batcher = new ObservationBatcher(_ => 100);
        for (var i = 0; i < 8; i++)
            batcher.Enqueue(Record(i));
        var first = batcher.Next()!;
        Assert.Equal(8, first.Observations.Length);
        batcher.Enqueue(Record(100)); // arrives while the big batch is out

        var policy = new UploadPolicy();
        var outcome = UploadPolicy.Classify(413, timedOut: false);
        Assert.Equal(UploadOutcome.TooLarge, outcome);
        Assert.False(policy.Record(outcome, 10_000));
        Assert.True(policy.CanAttempt(10_000)); // no backoff for a split
        batcher.Complete(first, outcome, keep: false);

        var a = batcher.Next()!;
        Assert.Equal(first.Observations[..4], a.Observations);
        Assert.NotEqual(first.BatchId, a.BatchId);
        batcher.Complete(a, UploadOutcome.Accepted, false);
        var b = batcher.Next()!;
        Assert.Equal(first.Observations[4..], b.Observations);
        batcher.Complete(b, UploadOutcome.Accepted, false);
        var c = batcher.Next()!;
        Assert.Single(c.Observations);
        Assert.Equal(1793940205100, c.Observations[0].ObservedAtMs);
    }

    [Fact]
    public void ASingleRecordStillTooLargeIsDroppedNotRetriedForever()
    {
        var batcher = new ObservationBatcher();
        batcher.Enqueue(Record(0));
        var batch = batcher.Next()!;
        batcher.Complete(batch, UploadOutcome.TooLarge, keep: false);
        Assert.Null(batcher.Next());
        Assert.Equal(1, batcher.DroppedTooLarge);
    }

    [Fact]
    public void RateLimitedBatchesAreKeptAndRetried()
    {
        Assert.Equal(UploadOutcome.Unreachable, UploadPolicy.Classify(429, timedOut: false));
        var policy = new UploadPolicy();
        var batcher = new ObservationBatcher();
        batcher.Enqueue(Record(0));
        var batch = batcher.Next()!;
        var keep = policy.Record(UploadOutcome.Unreachable, 10_000);
        Assert.True(keep);
        Assert.False(policy.CanAttempt(10_000)); // backs off
        batcher.Complete(batch, UploadOutcome.Unreachable, keep);
        Assert.Same(batch, batcher.Next()); // the same batch (same id) is resent
    }
}
