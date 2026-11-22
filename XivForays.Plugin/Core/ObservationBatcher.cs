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
/// <para>Retries (job 2210P): a batch refused with a transient error (server down, 5xx, timeout) is kept and resent
/// with the same batch id (the server stores a batch id once, so a resend after a lost answer is harmless). It is never
/// given up just because the server is down. After <see cref="UploadPolicy.MaxAttempts"/> failed attempts it is parked
/// and the next batch is tried; only when another batch is accepted after that (so the server works) and the parked
/// batch still fails <see cref="FinalAttempts"/> more times is it dropped, as a batch the server cannot take.</para>
/// Not thread safe: the caller locks. Dependency-free for tests.
/// </summary>
internal sealed class ObservationBatcher
{
    /// <summary>The batch envelope around the records: {"schemaVersion":1,"batchId":"...","captureRevision":6,"observations":[...]}.</summary>
    public const int EnvelopeBytes = 128;

    /// <summary>Attempts a parked batch gets once the server is known to work again, before it is dropped.</summary>
    public const int FinalAttempts = 3;

    private readonly Queue<Observation> pending = new();
    private readonly Queue<Observation> bulk = new();

    // Halves of a 413'd batch, sent before any new records (oldest first).
    private readonly LinkedList<Observation[]> split = new();
    private readonly Func<Observation, int> sizeOf;
    private readonly int maxRecords;
    private readonly int maxBytes;
    private readonly int maxPending;
    private readonly int maxBulk;
    private ObservationBatch? current;
    private int currentAttempts;

    // A batch that failed MaxAttempts times, waiting while other batches are tried.
    private ObservationBatch? parked;
    private int parkedFinalFailures;
    private bool acceptedSinceParked;
    private bool currentIsParked;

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

    /// <summary>Records in batches that are out, retried, split or parked.</summary>
    public int InFlightCount
    {
        get
        {
            var n = (current?.Observations.Length ?? 0) + (parked?.Observations.Length ?? 0);
            foreach (var half in split)
                n += half.Length;
            return n;
        }
    }

    public bool HasWork => current != null || parked != null || split.Count > 0 || pending.Count > 0 || bulk.Count > 0;

    /// <summary>Records dropped because a single record alone was refused as too large.</summary>
    public int DroppedTooLarge { get; private set; }

    /// <summary>Records dropped because the main queue was full (the server was unreachable for a long time).</summary>
    public int DroppedQueueFull { get; private set; }

    /// <summary>Enemy sample records dropped because the bulk queue was full.</summary>
    public int DroppedBulkFull { get; private set; }

    /// <summary>Records dropped with a batch the working server kept refusing, or refused for good (4xx).</summary>
    public int DroppedRefused { get; private set; }

    /// <summary>Records accepted by the server since the plugin started.</summary>
    public long Accepted { get; private set; }

    public bool HasParked => parked != null;

    public static int SerializedSize(Observation observation) =>
        JsonSerializer.SerializeToUtf8Bytes(observation, ObservationJson.Options).Length;

    public void Clear()
    {
        pending.Clear();
        bulk.Clear();
        split.Clear();
        current = null;
        currentAttempts = 0;
        currentIsParked = false;
        ResetParked();
    }

    public void Enqueue(Observation observation)
    {
        var queue = observation.Kind == ObservationKind.EnemySample ? bulk : pending;
        if (queue.Count >= (ReferenceEquals(queue, bulk) ? maxBulk : maxPending))
        {
            queue.Dequeue();
            if (ReferenceEquals(queue, bulk))
                DroppedBulkFull++;
            else
                DroppedQueueFull++;
        }

        queue.Enqueue(observation);
    }

    /// <summary>
    /// The batch to send now: the one being retried, else the parked batch once the server has accepted another one,
    /// else a split half, else a new capped batch, else the parked batch (nothing else to send).
    /// </summary>
    public ObservationBatch? Next()
    {
        if (current != null)
            return current;

        if (parked != null && acceptedSinceParked)
            return TakeParked();

        if (split.First is { } half)
        {
            split.RemoveFirst();
            currentAttempts = 0;
            return current = NewBatch(half.Value);
        }

        if (pending.Count == 0 && bulk.Count == 0)
            return parked != null ? TakeParked() : null;

        var records = new List<Observation>();
        var bytes = EnvelopeBytes;
        Fill(pending, records, ref bytes);
        Fill(bulk, records, ref bytes);
        currentAttempts = 0;
        return current = NewBatch(records.ToArray());
    }

    private ObservationBatch TakeParked()
    {
        current = parked;
        parked = null;
        currentIsParked = true;
        currentAttempts = 0;
        return current!;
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
        if (!ReferenceEquals(batch, current))
            return;
        var wasParked = currentIsParked;
        current = null;
        currentIsParked = false;

        if (outcome == UploadOutcome.Accepted)
        {
            Accepted += batch.Observations.Length;
            if (wasParked)
                ResetParked();
            else if (parked != null)
                acceptedSinceParked = true;
            return;
        }

        if (outcome == UploadOutcome.TooLarge)
        {
            if (wasParked)
                ResetParked();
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
            if (wasParked)
                ResetParked();
            DroppedRefused += batch.Observations.Length;
            return;
        }

        if (wasParked)
        {
            // The server accepted another batch since this one was parked, so it is refused for what it holds.
            if (acceptedSinceParked && ++parkedFinalFailures >= FinalAttempts)
            {
                ResetParked();
                DroppedRefused += batch.Observations.Length;
                return;
            }

            // Back in the parking slot: other batches go first again.
            parked = batch;
            return;
        }

        currentAttempts++;
        if (currentAttempts >= UploadPolicy.MaxAttempts && parked == null &&
            (split.Count > 0 || pending.Count > 0 || bulk.Count > 0))
        {
            parked = batch;
            parkedFinalFailures = 0;
            acceptedSinceParked = false;
            currentAttempts = 0;
            return;
        }

        current = batch;
    }

    private void ResetParked()
    {
        parked = null;
        parkedFinalFailures = 0;
        acceptedSinceParked = false;
    }
}
