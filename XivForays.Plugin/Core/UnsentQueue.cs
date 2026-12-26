using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Which key and address a record belongs to, as a short hash (never the key itself). The server assigns a record to
/// the key that sends it and recognises a repeated batch per key, so a batch is bound to the key it was recorded under.
/// </summary>
internal static class UploadOwner
{
    /// <summary>No usable key or address was set.</summary>
    public const string None = "0000000000000000";

    public static string Of(string? url, string? key)
    {
        if (!Guid.TryParse(key, out var id) || !Uri.TryCreate(url?.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri))
            return None;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("unsent-owner\n" + uri.AbsoluteUri + "\n" + id.ToString("N")));
        return Convert.ToHexStringLower(hash.AsSpan(0, 8));
    }
}

/// <summary>What the queue holds. An immutable copy, so the settings window never waits for the worker.</summary>
internal sealed record QueueStatus(long Records = 0, int Batches = 0, long Bytes = 0, long HeldRecords = 0,
    long ClaimableRecords = 0, long RefusedRecords = 0, long LostFull = 0, bool NearlyFull = false, long TooLargeRecords = 0);

/// <summary>
/// Unsent observation batches, so a wrong key or a server outage does not cost them while the game runs. In memory
/// only: nothing is ever written to the player's PC, so what is not sent when the game closes or crashes is lost.
/// A batch is held as the finished request body, which is much smaller than the records it was made from.
/// <para>A batch is marked <see cref="Item.Tried"/> before it is sent and unmarked only when the server certainly did
/// not store it, so a marked batch may already be on the server under that key.</para>
/// </summary>
internal sealed class UnsentQueue
{
    /// <summary>About 14 hours of busy play.</summary>
    public const long DefaultMaxBytes = 64L * 1024 * 1024;

    /// <summary>While the server is down, the same batch is tried this many times before another one.</summary>
    private const int ProbeSameBatch = 5;

    internal sealed class Item
    {
        public long CreatedMs;
        public Guid Id;
        public string Owner = UploadOwner.None;
        public int Records;
        public byte[] Body = [];
        public bool Tried;
        public (string Owner, bool Tried) Before;
        public int Strikes;
        public long AcceptedAtLastFailure = -1;
        public bool Gone;
    }

    private readonly object io = new();
    private readonly long maxBytes;
    private readonly Func<long> clock;
    private readonly LinkedList<Item> fresh = new();
    private readonly LinkedList<Item> backlog = new();
    private readonly List<Item> held = [];
    private readonly Dictionary<string, long> acceptedBatches = []; // per key, so one key's success is no strike for another
    private readonly HashSet<string> refusedKeys = [];
    private Item? sending;
    private string owner = UploadOwner.None;
    private int minGeneration;
    private long bytes, refusedRecords, tooLargeRecords, lostFull;
    private int failing, failedBatches;
    private Guid lastFailed;
    private bool preferFresh;
    private volatile QueueStatus status = new();

    public UnsentQueue(Func<long>? clock = null, long maxBytes = DefaultMaxBytes)
    {
        this.clock = clock ?? (() => Environment.TickCount64);
        this.maxBytes = maxBytes;
    }

    public QueueStatus Status => status;

    private IEnumerable<Item> Waiting => backlog.Concat(fresh).Concat(held);
    private IEnumerable<Item> All => sending == null ? Waiting : Waiting.Append(sending);

    // ---- adding ----

    /// <summary>
    /// Takes over one batch. A batch taken from the records before sharing was switched off is thrown away: see
    /// <see cref="Clear"/>.
    /// </summary>
    public void Add(ObservationBatch batch, byte[] body, string recordedUnder, int generation)
    {
        lock (io)
        {
            if (generation < minGeneration)
                return;
            var item = new Item
            {
                CreatedMs = clock(), Id = batch.BatchId, Owner = recordedUnder, Records = batch.Observations.Length, Body = body
            };
            if (Accepted(owner) > 0 && Allowed(item))
                item.Owner = owner;
            Place(item, fresh);
            bytes += body.Length;
            Trim();
            Publish();
        }
    }

    // The newest data is kept. The caller warns loudly when anything is lost here.
    private void Trim()
    {
        while (bytes > maxBytes && Waiting.MinBy(i => i.CreatedMs) is { } oldest)
        {
            Remove(oldest);
            Drop(oldest);
            lostFull += oldest.Records;
        }
    }

    // ---- which key may send what ----

    /// <summary>
    /// A batch goes out only under the key it was recorded with. The exception is a batch that was never sent, recorded
    /// with no key or with a key the server refused and never once accepted (a typing mistake): it goes to the key that
    /// is entered next, and belongs to it once that key works (<see cref="Settled"/>). A batch that may already be stored never goes out under another key, because the server would
    /// store it a second time.
    /// </summary>
    private bool Allowed(Item item) => item.Owner == owner || !item.Tried &&
        (item.Owner == UploadOwner.None || refusedKeys.Contains(item.Owner) && Accepted(item.Owner) == 0);

    private long Accepted(string key) => acceptedBatches.GetValueOrDefault(key);

    // The current key works: records without a key of their own are its records now, not those of a later key.
    private void Settled()
    {
        foreach (var item in Waiting)
            if (item.Owner != owner && Allowed(item))
                item.Owner = owner;
    }

    public void SetOwner(string current)
    {
        lock (io)
        {
            if (owner == current)
                return;
            owner = current;
            Sort();
            Publish();
        }
    }

    private void Sort()
    {
        var items = Waiting.OrderBy(i => i.CreatedMs).ToList();
        backlog.Clear();
        fresh.Clear();
        held.Clear();
        foreach (var item in items)
            Place(item, backlog);
    }

    private void Place(Item item, LinkedList<Item> queue, bool first = false)
    {
        if (owner != UploadOwner.None && !Allowed(item))
            held.Add(item);
        else if (first)
            queue.AddFirst(item);
        else
            queue.AddLast(item);
    }

    /// <summary>
    /// The user says the records of an earlier key are their own. Batches that key may already have delivered stay:
    /// under another key the server would store them a second time. Nothing happens when the key is not
    /// <paramref name="claimant"/> any more: the answer was about that key.
    /// </summary>
    public void ClaimHeld(string claimant)
    {
        lock (io)
        {
            if (owner == UploadOwner.None || owner != claimant)
                return;
            foreach (var item in held.Where(i => !i.Tried))
                (item.Owner, item.Strikes, item.AcceptedAtLastFailure) = (owner, 0, -1);
            Sort();
            Publish();
        }
    }

    // ---- consent ----

    /// <summary>Sharing was switched off: everything goes, also a batch made before this and added later.</summary>
    public void Clear(int generation)
    {
        lock (io)
        {
            minGeneration = generation;
            foreach (var item in All)
                item.Gone = true;
            backlog.Clear();
            fresh.Clear();
            held.Clear();
            bytes = 0;
            Publish();
        }
    }

    /// <summary>An area was switched off: its records go. For the worker, between two sends.</summary>
    public void Retain(UploadScope scope)
    {
        List<Item> items;
        lock (io)
            items = Waiting.ToList();
        // One lock per batch: the game thread must not wait for a long queue.
        foreach (var item in items)
            lock (io)
                if (!item.Gone)
                    LoadAllowed(item, scope);
        lock (io)
            Publish();
    }

    // The batch without records that may no longer be sent. Null when nothing usable is left; it is gone then.
    private ObservationBatch? LoadAllowed(Item item, UploadScope allowed)
    {
        if (Read(item.Body) is not { } batch)
        {
            Remove(item);
            Refuse(item);
            return null;
        }
        var kept = batch.Observations.Select(allowed.Allows).ToArray();
        if (kept.All(k => k))
            return batch;
        if (!kept.Any(k => k))
        {
            Remove(item);
            Drop(item);
            return null;
        }
        var body = Cut(item.Body, i => kept[i], null);
        bytes += body.Length - item.Body.Length;
        (item.Records, item.Body) = (kept.Count(k => k), body);
        return batch with { Observations = batch.Observations.Where((_, i) => kept[i]).ToArray() };
    }

    private static ObservationBatch? Read(byte[] body)
    {
        try
        {
            return JsonSerializer.Deserialize<ObservationBatch>(body, ObservationJson.Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static byte[] Cut(byte[] body, Func<int, bool> keep, Guid? newId)
    {
        var node = JsonNode.Parse(body)!.AsObject();
        var rows = node["observations"]!.AsArray();
        for (var i = rows.Count - 1; i >= 0; i--)
            if (!keep(i))
                rows.RemoveAt(i);
        if (newId is { } id)
            node["batchId"] = id;
        return JsonSerializer.SerializeToUtf8Bytes(node, ObservationJson.Options);
    }

    // ---- sending ----

    /// <summary>
    /// The next batch to send: new and older ones take turns. Once the server was down for two different batches in a
    /// row, the one tried last is tried again, so an outage does not mark many batches as possibly delivered. After
    /// every fifth failure another batch gets a turn, new ones first, so failing batches never block the others.
    /// </summary>
    public Item? Next()
    {
        lock (io)
        {
            if (sending != null || owner == UploadOwner.None)
                return null;
            var otherTurn = failing > 0 && failing % ProbeSameBatch == 0;
            preferFresh = !preferFresh || otherTurn;
            var probing = failedBatches >= 2 && !otherTurn && backlog.First is { Value.Tried: true };
            var from = fresh.Count > 0 && !probing && (preferFresh || backlog.Count == 0) ? fresh : backlog;
            if (from.First is not { } first)
                return null;
            from.RemoveFirst();
            return sending = first.Value;
        }
    }

    /// <summary>The body to send, after marking the batch as sent with the current key. Null when it is gone.</summary>
    public (byte[] Body, ObservationBatch Batch)? Begin(Item item, UploadScope allowed)
    {
        lock (io)
        {
            if (sending != item || item.Gone || LoadAllowed(item, allowed) is not { } batch)
            {
                if (sending == item)
                    sending = null;
                Publish();
                return null;
            }
            item.Before = (item.Owner, item.Tried);
            (item.Owner, item.Tried) = (owner, true);
            return (item.Body, batch);
        }
    }

    /// <summary>The batch stays, with its id. <paramref name="notSent"/>: it certainly never reached the server.</summary>
    public void Return(Item item, bool notSent = false)
    {
        lock (io)
        {
            if (sending != item)
                return;
            sending = null;
            if (item.Gone)
                return;
            if (notSent)
                (item.Owner, item.Tried) = item.Before;
            Place(item, backlog);
            Publish();
        }
    }

    /// <summary>Handles the server's answer. True when the batch was dropped because the server will never take it.</summary>
    public bool Complete(Item item, UploadResult result)
    {
        lock (io)
        {
            var mine = sending == item && !item.Gone;
            if (sending == item)
                sending = null;
            if (result.Outcome is not (UploadOutcome.Retry or UploadOutcome.Unreachable))
                failing = failedBatches = 0;
            else
            {
                failing++;
                // A plain 500 can be about this one batch. Only no answer, 502, 503 and 504 say the server is down.
                if (result.Outcome == UploadOutcome.Retry && result.Status is not (502 or 503 or 504))
                    failedBatches = 0;
                else if (failedBatches == 0 || lastFailed != item.Id)
                    failedBatches++;
                lastFailed = item.Id;
            }
            if (result.Outcome == UploadOutcome.Accepted)
            {
                acceptedBatches[item.Owner] = Accepted(item.Owner) + 1;
                if (item.Owner == owner)
                    Settled();
            }
            if (mine && result.Outcome == UploadOutcome.Unauthorized)
                refusedKeys.Add(item.Owner);
            var dropped = mine && Settle(item, result);
            Trim();
            Publish();
            return dropped;
        }
    }

    private bool Settle(Item item, UploadResult result)
    {
        switch (result.Outcome)
        {
            case UploadOutcome.Accepted:
                Drop(item);
                return false;
            case UploadOutcome.TooLarge when item.Records > 1:
                Split(item);
                return false;
            case UploadOutcome.TooLarge:
                Drop(item);
                tooLargeRecords += item.Records;
                return true;
            case UploadOutcome.Drop:
            // A strike only for a server error while the server was accepting other batches.
            case UploadOutcome.Retry when item.AcceptedAtLastFailure >= 0 && Accepted(item.Owner) > item.AcceptedAtLastFailure &&
                                          ++item.Strikes >= ObservationBatcher.StrikesToDrop:
                Refuse(item);
                return true;
        }
        if (result.NotStored) // as if it was never sent: also not bound to this key
            (item.Owner, item.Tried) = item.Before;
        item.AcceptedAtLastFailure = Accepted(item.Owner);
        Place(item, backlog, first: failedBatches >= 2 && failing % ProbeSameBatch != 0);
        return false;
    }

    private void Split(Item item)
    {
        var middle = item.Records / 2;
        Drop(item);
        for (var part = 1; part >= 0; part--)
        {
            var first = part == 0;
            var id = Guid.NewGuid();
            var half = new Item
            {
                CreatedMs = item.CreatedMs, Id = id, Owner = item.Before.Owner, Records = first ? middle : item.Records - middle,
                Tried = item.Before.Tried, Body = Cut(item.Body, i => i < middle == first, id)
            };
            bytes += half.Body.Length;
            Place(half, backlog, first: true);
        }
    }

    // The server will never take it.
    private void Refuse(Item item)
    {
        Drop(item);
        refusedRecords += item.Records;
    }

    private void Remove(Item item)
    {
        if (sending == item)
            sending = null;
        else if (!backlog.Remove(item) && !fresh.Remove(item))
            held.Remove(item);
    }

    private void Drop(Item item)
    {
        if (!item.Gone)
            bytes -= item.Body.Length;
        item.Gone = true;
    }

    private void Publish()
    {
        long records = 0, heldRecords = 0, claimable = 0;
        var batches = 0;
        foreach (var item in All)
        {
            if (item.Gone)
                continue;
            records += item.Records;
            batches++;
        }
        foreach (var item in held)
        {
            heldRecords += item.Records;
            if (!item.Tried)
                claimable += item.Records;
        }
        status = new QueueStatus(records - heldRecords, batches - held.Count, bytes, heldRecords, claimable,
            refusedRecords, lostFull, bytes >= maxBytes / 4 * 3, tooLargeRecords);
    }
}
