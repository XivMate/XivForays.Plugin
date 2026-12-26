using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>A line for the player's chat. <paramref name="Red"/>: something needs doing or data is at risk.</summary>
internal readonly record struct UploadNotice(string Text, bool Red);

/// <summary>
/// Moves records from the capture queue to the unsent queue to the server (see <see cref="UnsentQueue"/>). All of it is
/// in memory. <see cref="Tick"/> runs on one worker thread; the game thread only takes <see cref="Gate"/>, which is
/// never held during network work.
/// </summary>
internal sealed class ObservationUploader(ObservationBatcher batcher, UnsentQueue queue, UploadPolicy policy,
    Func<UploadScope> scope, Func<string> owner, Func<byte[], string, CancellationToken, Task<UploadResult>> send,
    Func<long> clock, Action<UploadNotice> notify)
{
    /// <summary>While nothing can be sent, records are packed into a batch this often, or sooner when one is full.</summary>
    public const long PackIntervalMs = 10_000;
    /// <summary>With a backlog, at most 60 batches a minute; the server allows 120 for each key.</summary>
    public const int SendsPerTick = 2;
    /// <summary>The player is told about an outage after this long; shorter ones pass by themselves.</summary>
    public const long OutageWarningMs = 5 * 60 * 1000;
    private const long FullWarningIntervalMs = 10 * 60 * 1000;
    /// <summary>The same red line comes back at most this often, however often the state changes.</summary>
    public const long RepeatWarningMs = 30 * 60 * 1000;

    internal const string Settings = "/xivforays config, tab System";
    private const string Closing = " Records that are not sent when you close the game are lost.";
    internal const string NoKeyText = "XivForays: no valid API key is set, so nothing is sent. Your records are kept while the " +
                                      "game runs. Enter your key in " + Settings + "." + Closing;
    internal const string RefusedText = "XivForays: the server refused your API key: it is wrong or switched off. Your records are " +
                                        "kept while the game runs and sent as soon as the key works. Check it in " + Settings + "." + Closing;
    internal const string WorksText = "XivForays: your API key works. The records that were kept are being sent.";
    internal const string AddressText = "XivForays: the upload address does not answer as expected. Your records are kept while the " +
                                        "game runs and tried again every 5 minutes. Check the API URL in " + Settings +
                                        ". Careful: entering another URL turns sharing off and deletes the kept records." + Closing;
    internal const string OutageText = "XivForays: the server cannot be reached. Your records are kept while the game runs and sent " +
                                       "when it is back." + Closing;
    internal const string BackText = "XivForays: the server is back. The records that were kept are being sent.";
    internal const string DroppedText = "XivForays: the server cannot read some records. They are lost; everything else goes on. " +
                                        "Please tell the maintainer.";
    internal const string NearlyFullText = "XivForays: the memory for unsent records is almost full. When it is full, the oldest " +
                                           "unsent records are deleted. Check your key and connection in " + Settings + ".";
    internal const string FullText = "XivForays: DATA IS BEING LOST. The memory for unsent records is full, so the oldest ones are " +
                                     "deleted. Check your key and connection in " + Settings + ".";
    internal const string EarlierKeyText = "XivForays: some records belong to an earlier API key and are not sent with this one. See " +
                                           Settings + "." + Closing;

    public object Gate { get; } = new();
    private UploadScope lastScope;
    private UploadScope? takenBack;
    private volatile bool enabled;
    private int generation;
    private long lastPack, nextFullWarning, lostWarned;
    private long? failingSince;
    private readonly Dictionary<string, long> warnedAt = [];
    private bool toldKey, toldAddress, toldDropped, toldNearlyFull, toldOutage, toldEarlier;

    public bool Enabled => enabled;

    /// <summary>A key or address problem now, for the settings window; empty when none.</summary>
    public string Problem { get; private set; } = "";

    /// <summary>After each attempt, under no lock: the result, and the batch.</summary>
    public Action<UploadResult, ObservationBatch>? Attempted { get; set; }

    public void Enable()
    {
        lock (Gate)
        {
            lastScope = scope();
            enabled = true;
            FreshKey();
            CheckOwner();
        }
    }

    /// <summary>
    /// The player switched sharing off, or the plugin unloads: nothing more goes out and everything that waits is gone
    /// at once. Returns how many records that were.
    /// </summary>
    public long Stop()
    {
        lock (Gate)
        {
            var waiting = batcher.PendingCount + queue.Status.Records + queue.Status.HeldRecords;
            enabled = false;
            Problem = "";
            takenBack = null;
            failingSince = null;
            toldOutage = false;
            batcher.Clear();
            queue.Clear(++generation);
            return waiting;
        }
    }

    /// <summary>
    /// Call under <see cref="Gate"/>. An area that was unticked takes effect at once: nothing is sent before the worker
    /// has removed its records from the waiting batches, also when the area is ticked again before that.
    /// </summary>
    public void RefreshConsent()
    {
        var now = scope();
        if (now == lastScope)
            return;
        batcher.Retain(now);
        takenBack = takenBack is { } earlier ? earlier.And(now) : now;
        lastScope = now;
    }

    /// <summary>Call under <see cref="Gate"/>, before a record is queued: it belongs to the key that is set now.</summary>
    public void CheckOwner()
    {
        var now = owner();
        if (now == batcher.Owner)
            return;
        batcher.Owner = now;
        policy.Reset(); // a new key is tried at once
        FreshKey();
    }

    // What was said about the key or address before says nothing about what is set now.
    private void FreshKey()
    {
        toldKey = toldAddress = toldEarlier = false;
        failingSince = null;
        Problem = "";
        foreach (var text in (string[])[NoKeyText, RefusedText, AddressText, EarlierKeyText])
            warnedAt.Remove(text);
    }

    // Under Gate. False when this line was shown not long ago; it is then said later, if it is still true.
    private bool MayWarn(string text)
    {
        if (warnedAt.TryGetValue(text, out var at) && clock() - at < RepeatWarningMs)
            return false;
        warnedAt[text] = clock();
        return true;
    }

    private static byte[] Body(ObservationBatch batch) => JsonSerializer.SerializeToUtf8Bytes(batch, ObservationJson.Options);

    /// <summary>One round of the worker: consent, pack, send.</summary>
    public void Tick(CancellationToken cancellation)
    {
        UploadScope allowed;
        UploadScope? remove;
        string key;
        int round;
        lock (Gate)
        {
            if (!enabled || cancellation.IsCancellationRequested)
                return;
            RefreshConsent();
            CheckOwner();
            (allowed, key, round) = (lastScope, batcher.Owner, generation);
            remove = takenBack;
        }

        // What the player took back goes before anything else happens.
        if (remove is { } keep)
        {
            queue.Retain(keep);
            lock (Gate)
                if (takenBack == remove) // else more was taken back meanwhile: next round
                    takenBack = null;
        }
        queue.SetOwner(key);
        Pack(key, round, allowed);
        Warn(key);

        for (var i = 0; i < SendsPerTick && !cancellation.IsCancellationRequested; i++)
        {
            lock (Gate)
                if (!policy.CanAttempt(clock()))
                    return;
            if (key == UploadOwner.None || !SendNext(key, round, allowed, cancellation))
                return;
        }
    }

    // Stops as soon as the key or a switch is not what this round started with: what is recorded after such a change waits
    // for the next round, which knows about it.
    private void Pack(string key, int round, UploadScope allowed)
    {
        for (var first = true;; first = false)
        {
            ObservationBatch? batch;
            string recordedUnder;
            lock (Gate)
            {
                if (!enabled || round != generation || !batcher.HasWork)
                    return;
                var quiet = policy.ConsecutiveFailures > 0 || !policy.CanAttempt(clock()) || key == UploadOwner.None;
                if (first && quiet && batcher.PendingCount < UploadPolicy.MaxBatchSize && clock() - lastPack < PackIntervalMs)
                    return;
                RefreshConsent();
                CheckOwner();
                if (takenBack != null || allowed != lastScope || key != batcher.Owner)
                    return;
#if XIVFORAYS_DEV
                var meter = HookMeter.Start();
#endif
                batch = batcher.Next();
#if XIVFORAYS_DEV
                HookMeter.Stop("packing under the record lock", meter);
#endif
                if (batch == null)
                    return;
                recordedUnder = batcher.SendingOwner;
                batcher.Taken(batch);
                lastPack = clock();
            }
            byte[] body;
            try { body = Body(batch); }
            catch (Exception ex) when (ex is ArgumentException or JsonException or NotSupportedException)
            {
                lock (Gate)
                    batcher.Unreadable(batch);
                continue;
            }
            queue.Add(batch, body, recordedUnder, round);
        }
    }

    // Consent, key and session are checked again under the lock that also starts the request.
    private Task<UploadResult>? Start(byte[] body, string key, int round, UploadScope allowed, CancellationToken cancellation)
    {
        lock (Gate)
        {
            RefreshConsent();
            CheckOwner();
            if (!enabled || cancellation.IsCancellationRequested || round != generation || key != batcher.Owner ||
                allowed != lastScope || takenBack != null) // the body was made before a switch was changed
                return null;
#if XIVFORAYS_DEV
            var meter = HookMeter.Start();
            try { return UploadPolicy.Send(() => send(body, key, cancellation), cancellation); }
            finally { HookMeter.Stop("starting a request under the record lock", meter); }
#else
            return UploadPolicy.Send(() => send(body, key, cancellation), cancellation);
#endif

        }
    }

    private bool SendNext(string key, int round, UploadScope allowed, CancellationToken cancellation)
    {
        if (queue.Next() is not { } item)
            return false;
        var started = false;
        try
        {
            if (queue.Begin(item, allowed) is not { } loaded)
                return true;
            if (Start(loaded.Body, key, round, allowed, cancellation) is not { } request)
                return false;
            started = true;
            var result = request.GetAwaiter().GetResult();
            Record(result, key, round);
            if (queue.Complete(item, result) && !toldDropped)
            {
                toldDropped = true;
                notify(new(DroppedText, true));
            }
            Attempted?.Invoke(result, loaded.Batch);
            return result.Outcome is UploadOutcome.Accepted or UploadOutcome.Drop or UploadOutcome.TooLarge;
        }
        finally
        {
            queue.Return(item, notSent: !started); // nothing to do after Complete
        }
    }

    private void Record(UploadResult result, string key, int round)
    {
        UploadNotice? notice = null;
        lock (Gate)
        {
            if (key != batcher.Owner || round != generation)
                return; // the key or the switch was changed meanwhile: this answer says nothing about now
            policy.Record(result.Outcome, clock());
            if (result.Outcome is UploadOutcome.Retry or UploadOutcome.Unreachable)
                failingSince ??= clock();
            else
                failingSince = null;
            switch (result.Outcome)
            {
                case UploadOutcome.Unauthorized:
                    Problem = RefusedText;
                    if (!toldKey && MayWarn(RefusedText))
                    {
                        toldKey = true;
                        notice = new(RefusedText, true);
                    }
                    break;
                case UploadOutcome.EndpointMissing:
                    Problem = AddressText;
                    if (!toldAddress && MayWarn(AddressText))
                    {
                        toldAddress = true;
                        notice = new(AddressText, true);
                    }
                    break;
                case UploadOutcome.Accepted:
                    if (toldKey)
                        notice = new(WorksText, false);
                    else if (toldOutage)
                        notice = new(BackText, false);
                    toldOutage = false;
                    Problem = "";
                    toldKey = toldAddress = false;
                    break;
            }
        }
        if (notice is { } n)
            notify(n);
    }

    private void Warn(string key)
    {
        var status = queue.Status;
        bool noKey, outage, nearlyFull;
        long lost;
        lock (Gate)
        {
            CheckOwner();
            if (key != batcher.Owner)
                return; // changed during this round: the next one knows
            var waiting = batcher.HasWork || status.Records > 0;
            lost = status.LostFull + batcher.DroppedQueueFull + batcher.DroppedBulkFull;
            if (key == UploadOwner.None && waiting)
                Problem = NoKeyText;
            noKey = key == UploadOwner.None && waiting && !toldKey;
            toldKey |= noKey;
            outage = !toldOutage && waiting && failingSince is { } since && clock() - since >= OutageWarningMs &&
                     MayWarn(OutageText);
            toldOutage |= outage;
            if (!status.NearlyFull)
                toldNearlyFull = false;
            nearlyFull = status.NearlyFull && !toldNearlyFull && MayWarn(NearlyFullText);
            toldNearlyFull |= nearlyFull;
        }
        if (noKey)
            notify(new(NoKeyText, true));
        if (outage)
            notify(new(OutageText, true));
        if (status.HeldRecords > 0 && !toldEarlier)
        {
            toldEarlier = true;
            notify(new(EarlierKeyText, true));
        }
        if (nearlyFull)
            notify(new(NearlyFullText, true));
        if (lost > lostWarned && clock() < nextFullWarning && !status.NearlyFull)
            lostWarned = lost; // said a moment ago, and it is over
        if (lost > lostWarned && clock() >= nextFullWarning)
        {
            lostWarned = lost;
            nextFullWarning = clock() + FullWarningIntervalMs;
            notify(new(FullText, true));
        }
    }

    /// <summary>What waits, for the settings window.</summary>
    public static string WaitingLine(QueueStatus s, int pending = 0)
    {
        static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
        var line = $"Records waiting to be sent: {N(s.Records + pending)} ({s.Bytes / 1048576.0:0.0} MB of memory). They are lost when you close the game.";
        if (s.HeldRecords > 0)
            line += $"\nFrom an earlier API key, not sent with this one: {N(s.HeldRecords)}" + (s.ClaimableRecords > 0 ? "" :
                " (the server may already have them, so they are sent again only with that key)");
        if (s.RefusedRecords > 0)
            line += $"\nLost because the server cannot read them: {N(s.RefusedRecords)}";
        if (s.TooLargeRecords > 0)
            line += $"\nLost because they are too large to send: {N(s.TooLargeRecords)}";
        if (s.LostFull > 0)
            line += $"\nDeleted because the memory was full: {N(s.LostFull)}";
        return line;
    }
}
