using System;
using System.Threading;
using System.Threading.Tasks;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum UploadOutcome
{
    /// <summary>2xx: the batch is done.</summary>
    Accepted,

    /// <summary>5xx (the server answered with an error): keep the batch and retry after a backoff.</summary>
    Retry,

    /// <summary>Any other 4xx: the server will never accept this batch. It is dropped, counted and never retried.</summary>
    Drop,

    /// <summary>404, 405, 410 or a redirect: the upload address does not work. Nothing is wrong with the batch: keep it and pause.</summary>
    EndpointMissing,

    /// <summary>401/403: the key is missing, wrong or disabled. Keep everything and pause until the key works.</summary>
    Unauthorized,

    /// <summary>413: the request body is over the server's limit. Split the batch in two and send both halves (no backoff).</summary>
    TooLarge,

    /// <summary>
    /// Timeout, network error, 408 or 429: the server could not be reached or asked to wait. Retried like
    /// <see cref="Retry"/>, but never held against the batch's content (job 2210P).
    /// </summary>
    Unreachable
}

/// <summary>One answer. <paramref name="Status"/> is the HTTP status, 0 without an answer.</summary>
/// <param name="NotStored">The server certainly stored nothing: it never got the request, or refused it before
/// storing (key check, rate limit, size limit, no such route). Anything else may have been stored.</param>
internal readonly record struct UploadResult(UploadOutcome Outcome, int Status = 0, bool NotStored = false)
{
    public static UploadResult Of(int status) =>
        new(UploadPolicy.Classify(status, false), status, status is 401 or 403 or 404 or 405 or 410 or 413 or 429 or >= 300 and < 400);
}

/// <summary>
/// Upload load policy, shared by every upload stream. Dependency-free so it can be unit tested.
/// Batching: the worker runs every <see cref="WorkerIntervalMs"/>, sends at most
/// <see cref="MaxBatchSize"/> records and holds at most <see cref="MaxPending"/> (plus <see cref="MaxPendingBulk"/>
/// enemy samples) in memory, oldest dropped. Observation batches wait in memory (see UnsentQueue). Nothing is written to disk. Retries back off exponentially from
/// <see cref="BaseBackoffMs"/> to <see cref="MaxBackoffMs"/> and go on while the server is down (job 2210P: a batch
/// is no longer given up while the server is down; see ObservationBatcher for the retry ring). The legacy streams (FATE,
/// enemy positions) keep their own small queues.
/// </summary>
internal sealed class UploadPolicy
{
    public const int WorkerIntervalMs = 2000;
    public const int MaxBatchSize = 256;
    public const int MaxDeathsPerVisit = 5_000;

    /// <summary>
    /// Serialized bytes per observations batch: well under the live server's 512 KB request limit (a 256-record pose
    /// batch is about 590 KB). The new ingest allows 2 MB, so this is safe on both.
    /// </summary>
    public const int MaxBatchBytes = 400 * 1024;
    /// <summary>
    /// Records held while the server cannot be reached (job 2210P; was 4096, about 10 minutes for a busy client on
    /// 22 Nov). About 1 KB each in memory, so at most about 16 MB, and only during an outage. With the bulk queue about
    /// an hour of a busy client's records.
    /// </summary>
    public const int MaxPending = 16384;

    /// <summary>Enemy samples (kind 2, about half of all records) held apart and dropped first (about 3.5 MB).</summary>
    public const int MaxPendingBulk = 4096;

    public const long BaseBackoffMs = 2000;

    /// <summary>At most one attempt a minute while the server is down (was 5 minutes), so uploads resume soon after it is back.</summary>
    public const long MaxBackoffMs = 60 * 1000;


    /// <summary>Pause after 401/403/404, which only an operator can fix, so the client does not poll the server.</summary>
    public const long PermanentFailurePauseMs = 5 * 60 * 1000;

    private int consecutiveFailures;
    private long nextAttemptAtMs;

    public int ConsecutiveFailures => consecutiveFailures;
    public long NextAttemptAtMs => nextAttemptAtMs;

    public static UploadOutcome Classify(int? statusCode, bool timedOut)
    {
        if (timedOut || statusCode == null)
            return UploadOutcome.Unreachable;

        var status = statusCode.Value;
        if (status is >= 200 and < 300)
            return UploadOutcome.Accepted;
        if (status is 408 or 429)
            return UploadOutcome.Unreachable;
        if (status >= 500)
            return UploadOutcome.Retry;
        if (status is 404 or 405 or 410 or >= 300 and < 400)
            return UploadOutcome.EndpointMissing;
        if (status == 413)
            return UploadOutcome.TooLarge;
        if (status is 401 or 403)
            return UploadOutcome.Unauthorized;
        // Other 4xx: the server read the batch and refused its content. Retrying cannot help.
        return UploadOutcome.Drop;
    }

    /// <summary>Delay before the next attempt after <paramref name="failures"/> consecutive transient failures.</summary>
    public static long BackoffMs(int failures)
    {
        if (failures <= 0)
            return 0;

        var shift = Math.Min(failures - 1, 20);
        return Math.Min(MaxBackoffMs, BaseBackoffMs << shift);
    }

    public bool CanAttempt(long nowMs) => nowMs >= nextAttemptAtMs;

    // Include synchronous send failures. Cancellation during disable or unload belongs to the worker.
    public static async Task<UploadResult> Send(Func<Task<UploadResult>> send, CancellationToken cancellationToken)
    {
        try
        {
            return await send().ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new UploadResult(UploadOutcome.Unreachable);
        }
    }

    /// <summary>Records the result of one attempt. Returns true when the current batch should be kept for a retry.</summary>
    public bool Record(UploadOutcome outcome, long nowMs)
    {
        if (outcome is not (UploadOutcome.Retry or UploadOutcome.Unreachable))
        {
            consecutiveFailures = 0;
            nextAttemptAtMs = outcome is UploadOutcome.EndpointMissing or UploadOutcome.Unauthorized
                ? nowMs + PermanentFailurePauseMs
                : 0;
            // The server stored nothing and the batch is fine: keep it for when the key or address works.
            return outcome is UploadOutcome.EndpointMissing or UploadOutcome.Unauthorized;
        }

        consecutiveFailures++;
        nextAttemptAtMs = nowMs + BackoffMs(consecutiveFailures);
        LastFailureAtMs = nowMs;
        // Kept for a retry: a server outage must not cost the data (job 2210P). The queues are bounded instead.
        return true;
    }

    /// <summary>The key or address was changed: try again at once.</summary>
    public void Reset()
    {
        consecutiveFailures = 0;
        nextAttemptAtMs = 0;
    }

    /// <summary>Environment.TickCount64 of the last transient failure; 0 when none.</summary>
    public long LastFailureAtMs { get; private set; }
}
