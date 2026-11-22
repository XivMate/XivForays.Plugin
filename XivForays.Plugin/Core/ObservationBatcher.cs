using System;
using System.Collections.Generic;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The observations upload queue, in memory only (nothing is written to disk). Pending records sit in two bounded
/// queues: <see cref="ObservationKind.EnemySample"/> records (the bulk, about half of all records) in their own queue of
/// at most <see cref="UploadPolicy.MaxPendingBulk"/>, everything else (deaths, loot, poses, form changes, context ...)
/// in the main queue of at most <see cref="UploadPolicy.MaxPending"/>. When a queue is full its oldest record is dropped,
/// so a long server outage costs the bulk samples first and keeps the rare records. A new batch takes main records
/// first, then bulk, at most <see cref="UploadPolicy.MaxBatchSize"/> records and <see cref="UploadPolicy.MaxBatchBytes"/>
/// of serialized JSON (well under the live server's 512 KB request limit).
/// <para>Retries (job 2210P): a batch that fails with a transient error goes into a retry ring and is resent with the
/// same batch id (the server stores a batch id once, so a resend after a lost answer is harmless). Attempts alternate
/// between the ring and a new batch whenever new records wait, so any number of bad batches never blocks the others.
/// The ring's records count against the main queue's limit, so the total held stays bounded. A batch is never dropped
/// because the server is down or unreachable: it gets a strike only for a server error (5xx) answered while the server
/// accepted another batch since this batch last failed, and it is dropped after <see cref="StrikesToDrop"/> strikes.</para>
/// Not thread safe: the caller locks. Dependency-free for tests.
/// </summary>
internal sealed class ObservationBatcher
{
    /// <summary>The batch envelope around the records: {"schemaVersion":1,"batchId":"...","observations":[...],"captureRevision":7}.</summary>
    public const int EnvelopeBytes = 128;

    /// <summary>Server errors, each while the server was accepting other batches, after which a batch is dropped.</summary>
    public const int StrikesToDrop = 5;

    private sealed class Entry(ObservationBatch batch)
    {
        public ObservationBatch Batch { get; } = batch;
        public int Strikes;
        public long AcceptedAtLastFailure = -1;
    }

    private readonly Queue<Observation> pending = new();
    private readonly Queue<Observation> bulk = new();
    private readonly Queue<Entry> retry = new();

    // Halves of a 413'd batch, sent before any new records (oldest first).
    private readonly LinkedList<Observation[]> split = new();
    private readonly Func<Observation, int> sizeOf;
    private readonly int maxRecords;
    private readonly int maxBytes;
    private readonly int maxPending;
    private readonly int maxBulk;
    private Entry? current;
    private bool preferNew;
    private long acceptedBatches;
    private int retryRecords;

    public ObservationBatcher(Func<Observation, int>? sizeOf = null, int maxRecords = UploadPolicy.MaxBatchSize,
        int maxBytes = UploadPolicy.MaxBatchBytes, int maxPending = UploadPolicy.MaxPending,
        int maxBulk = UploadPolicy.MaxPendingBulk)
    {
        this.sizeOf = sizeOf ?? SerializedSize;
        this.maxRecords = maxRecords;
        this.maxBytes = maxBytes;
        this.maxPending = maxPending;
        this.maxBulk = maxBulk;
    }

    /// <summary>Records waiting for a batch (main and bulk queues).</summary>
    public int PendingCount => pending.Count + bulk.Count;

    /// <summary>Records in batches that are out, waiting for a retry, or split.</summary>
    public int InFlightCount
    {
        get
        {
            var n = current?.Batch.Observations.Length ?? 0;
            foreach (var entry in retry)
                n += entry.Batch.Observations.Length;
            foreach (var half in split)
                n += half.Length;
            return n;
        }
    }

    /// <summary>Batches waiting for a retry (the one being sent not counted).</summary>
    public int RetryBatches => retry.Count;

    public bool HasWork => current != null || retry.Count > 0 || split.Count > 0 || pending.Count > 0 || bulk.Count > 0;

    /// <summary>Records dropped because a single record alone was refused as too large.</summary>
    public int DroppedTooLarge { get; private set; }

    /// <summary>Records dropped because the main queue was full (the server was unreachable for a long time).</summary>
    public int DroppedQueueFull { get; private set; }

    /// <summary>Enemy sample records dropped because the bulk queue was full.</summary>
    public int DroppedBulkFull { get; private set; }

    /// <summary>Records dropped with a batch the server refused for good (4xx) or kept failing while it accepted others.</summary>
    public int DroppedRefused { get; private set; }

    /// <summary>Records accepted by the server since the plugin started.</summary>
    public long Accepted { get; private set; }

    public static int SerializedSize(Observation observation) =>
        JsonSerializer.SerializeToUtf8Bytes(observation, ObservationJson.Options).Length;

    public void Clear()
    {
        pending.Clear();
        bulk.Clear();
        split.Clear();
        retry.Clear();
        retryRecords = 0;
        current = null;
    }

    public void Enqueue(Observation observation)
    {
        (observation.Kind == ObservationKind.EnemySample ? bulk : pending).Enqueue(observation);
        Trim();
    }

    /// <summary>Records held now: waiting, and in the retry ring (the batch being sent and 413 halves not counted).</summary>
    public int HeldCount => pending.Count + bulk.Count + retryRecords;

    /// <summary>
    /// Keeps what is held within the limits, on every path that adds records (job 2318S review): enemy samples waiting
    /// at most <c>maxBulk</c>; everything held (waiting, both queues, and the retry ring) at most <c>maxPending +
    /// maxBulk</c>. Over the total, waiting enemy samples go first, then the oldest of the main queue's head and the
    /// retry ring's oldest batch (by the time of its first record), so the newest records are the ones kept.
    /// </summary>
    private void Trim()
    {
        while (bulk.Count > maxBulk)
        {
            bulk.Dequeue();
            DroppedBulkFull++;
        }

        var limit = maxPending + maxBulk;
        while (HeldCount > limit)
        {
            if (bulk.Count > 0)
            {
                bulk.Dequeue();
                DroppedBulkFull++;
            }
            else if (OldestRetry() is { } oldest && (pending.Count == 0 ||
                                                     FirstAt(oldest) <= pending.Peek().ObservedAtMs))
            {
                // Remove that batch and keep the others in their retry order.
                for (var n = retry.Count; n > 0; n--)
                {
                    var entry = retry.Dequeue();
                    if (!ReferenceEquals(entry, oldest))
                        retry.Enqueue(entry);
                }

                retryRecords -= oldest.Batch.Observations.Length;
                DroppedQueueFull += oldest.Batch.Observations.Length;
            }
            else
            {
                pending.Dequeue();
                DroppedQueueFull++;
            }
        }
    }

    private static long FirstAt(Entry entry) => entry.Batch.Observations[0].ObservedAtMs;

    /// <summary>The retry batch whose first record is the oldest (the ring is in retry order, not age order).</summary>
    private Entry? OldestRetry()
    {
        Entry? oldest = null;
        foreach (var entry in retry)
            if (oldest == null || FirstAt(entry) < FirstAt(oldest))
                oldest = entry;
        return oldest;
    }

    /// <summary>
    /// The batch to send now: a split half first, then, taking turns, a batch from the retry ring and a new batch;
    /// whichever exists when the other does not.
    /// </summary>
    public ObservationBatch? Next()
    {
        if (current != null)
            return current.Batch;

        if (split.First is { } half)
        {
            split.RemoveFirst();
            return (current = new Entry(NewBatch(half.Value))).Batch;
        }

        var canNew = pending.Count > 0 || bulk.Count > 0;
        preferNew = !preferNew;
        if (canNew && (preferNew || retry.Count == 0))
            return (current = new Entry(NewBatch(Take()))).Batch;
        if (retry.Count == 0)
            return null;
        current = retry.Dequeue();
        retryRecords -= current.Batch.Observations.Length;
        return current.Batch;
    }

    private Observation[] Take()
    {
        var records = new List<Observation>();
        var bytes = EnvelopeBytes;
        Fill(pending, records, ref bytes);
        Fill(bulk, records, ref bytes);
        return records.ToArray();
    }

    private void Fill(Queue<Observation> from, List<Observation> records, ref int bytes)
    {
        while (from.Count > 0 && records.Count < maxRecords)
        {
            var size = sizeOf(from.Peek()) + 1; // + the comma
            if (records.Count > 0 && bytes + size > maxBytes)
                return;
            records.Add(from.Dequeue());
            bytes += size;
        }
    }

    private static ObservationBatch NewBatch(Observation[] records) =>
        new(1, Guid.NewGuid(), records, ContextRules.CaptureRevision);

    /// <summary>
    /// The result for <paramref name="batch"/>. <paramref name="keep"/> is the policy's retry decision (true for a
    /// transient failure). A 413 splits the batch in two (each half a new batch id) and sends both before new records;
    /// a single record that is still too large is dropped.
    /// </summary>
    public void Complete(ObservationBatch batch, UploadOutcome outcome, bool keep)
    {
        if (current == null || !ReferenceEquals(batch, current.Batch))
            return;
        var entry = current;
        current = null;

        if (outcome == UploadOutcome.Accepted)
        {
            Accepted += batch.Observations.Length;
            acceptedBatches++;
            return;
        }

        if (outcome == UploadOutcome.TooLarge)
        {
            var records = batch.Observations;
            if (records.Length <= 1)
            {
                DroppedTooLarge += records.Length;
                return;
            }

            var middle = records.Length / 2;
            split.AddFirst(records[middle..]);
            split.AddFirst(records[..middle]);
            return;
        }

        if (!keep)
        {
            // Refused for good (4xx) or the route or key is missing: the server will never take this batch.
            DroppedRefused += batch.Observations.Length;
            return;
        }

        // A strike only for a server error while the server was accepting other batches: never for "down" or
        // "unreachable" (timeouts, network errors, 408, 429), and never while nothing at all is accepted.
        if (outcome == UploadOutcome.Retry && entry.AcceptedAtLastFailure >= 0 && acceptedBatches > entry.AcceptedAtLastFailure &&
            ++entry.Strikes >= StrikesToDrop)
        {
            DroppedRefused += batch.Observations.Length;
            return;
        }

        entry.AcceptedAtLastFailure = acceptedBatches;
        retry.Enqueue(entry);
        retryRecords += batch.Observations.Length;
        Trim();
    }
}
