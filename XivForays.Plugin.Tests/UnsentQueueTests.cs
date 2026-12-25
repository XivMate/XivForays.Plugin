using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using Xunit.Abstractions;

namespace XivForays.Plugin.Tests;

/// <summary>
/// While the game runs, records survive a refused key and an outage, and reach the server exactly once. The fake server
/// follows the ingest: the key is checked before anything is stored, and a record's id is key + batch id + index, where
/// the first one stored wins.
/// </summary>
public sealed class UnsentQueueTests(ITestOutputHelper output)
{
    private const string Url = "https://web.xivforays.com/api/forays/";
    private const string KeyA = "00000000-0000-4000-8000-00000000000a";
    private const string KeyB = "00000000-0000-4000-8000-00000000000b";
    private static readonly Guid Visit = Guid.Parse("4463f91b-5bd4-4d59-8830-261375699a11");

    private sealed class Server
    {
        public readonly HashSet<string> Keys = [KeyA, KeyB];
        public readonly Dictionary<string, uint> Stored = [];
        public readonly List<(string Key, Guid Batch, byte[] Body)> Requests = [];
        public Func<ObservationBatch, UploadResult?> Before = _ => null; // answers without storing
        public Func<ObservationBatch, UploadResult?> After = _ => null;  // stores, then this answer arrives

        public UploadResult Post(string key, byte[] body)
        {
            var batch = JsonSerializer.Deserialize<ObservationBatch>(body, ObservationJson.Options)!;
            Requests.Add((key, batch.BatchId, body));
            if (!Keys.Contains(key))
                return UploadResult.Of(401);
            if (Before(batch) is { } early)
                return early;
            for (var i = 0; i < batch.Observations.Length; i++)
                Stored.TryAdd($"{key}:{batch.BatchId:N}:{i}", batch.Observations[i].GameId!.Value);
            return After(batch) ?? UploadResult.Of(200);
        }

        public uint[] Ids => Stored.Values.Order().ToArray();
    }

    /// <summary>One run of the plugin in one game client.</summary>
    private sealed class Client
    {
        public readonly ObservationBatcher Batcher;
        public readonly UnsentQueue Queue;
        public readonly ObservationUploader Uploader;
        public readonly List<UploadNotice> Notices = [];
        public string Key;
        public string Address = Url;
        public long Now = 1_000_000;

        public UploadScope Scope = UploadScope.Everything;

        /// <summary>Runs once, while the worker hands a batch to the queue.</summary>
        public Action? DuringAdd;

        public void OptOut()
        {
            Scope = Scope with { Sharing = false };
            Uploader.Stop();
        }

        public void OptIn()
        {
            Scope = Scope with { Sharing = true };
            Uploader.Enable();
        }

        /// <summary>The settings window saw a change of the switches (Plugin.RefreshUploadScope).</summary>
        public void Set(UploadScope scope)
        {
            Scope = scope;
            lock (Uploader.Gate)
                Uploader.RefreshConsent();
        }

        public Client(Server server, string key, long maxBytes = UnsentQueue.DefaultMaxBytes, int perBatch = 256)
        {
            Key = key;
            Batcher = new ObservationBatcher(maxRecords: perBatch);
            Queue = new UnsentQueue(() =>
            {
                (DuringAdd, var act) = (null, DuringAdd);
                act?.Invoke();
                return Now;
            }, maxBytes);
            Uploader = new ObservationUploader(Batcher, Queue, new UploadPolicy(), () => Scope, () => UploadOwner.Of(Address, Key),
                (body, _, _) => Task.FromResult(server.Post(Key, body)), () => Now, Notices.Add);
            Uploader.Enable();
        }

        public void Add(uint id, uint territory = 920, ObservationKind kind = ObservationKind.Loot)
        {
            lock (Uploader.Gate)
            {
                Uploader.CheckOwner();
                Batcher.Enqueue(Row(id, territory, kind));
            }
        }

        public void Run(int ticks = 1, long step = 2000)
        {
            for (var i = 0; i < ticks; i++)
            {
                Uploader.Tick(CancellationToken.None);
                Now += step;
            }
        }

        public int Red => Notices.Count(n => n.Red);
    }

    private static Observation Row(uint id, uint territory = 920, ObservationKind kind = ObservationKind.Loot) => new()
    {
        Kind = kind, ObservedAtMs = 1_793_940_205_000 + id, VisitId = Visit, TerritoryId = territory, MapId = 606, GameId = id
    };

    private static uint[] Range(uint from, int count) => Enumerable.Range((int)from, count).Select(i => (uint)i).ToArray();

    // ---- key missing, wrong or switched off ----

    [Fact]
    public void AWrongKeyKeepsEverythingWarnsOnceAndSendsAtOnceWhenTheKeyIsCorrected()
    {
        var server = new Server();
        var client = new Client(server, Guid.NewGuid().ToString());
        for (uint i = 1; i <= 300; i++)
        {
            client.Add(i);
            client.Run();
        }
        // Ten minutes of play: one try every five minutes, not one every two seconds.
        Assert.InRange(server.Requests.Count, 2, 3);
        Assert.Empty(server.Stored);
        Assert.Equal(1, client.Red);
        Assert.Contains("refused your API key", client.Notices[0].Text);
        Assert.Contains("/xivforays config", client.Uploader.Problem);

        client.Key = KeyA;
        var before = server.Requests.Count;
        client.Run();
        Assert.True(server.Requests.Count > before); // no waiting for the five minutes
        client.Run(200);
        Assert.Equal(Range(1, 300), server.Ids);
        Assert.Equal(0, client.Queue.Status.Records);
        Assert.Equal("", client.Uploader.Problem);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a key")]
    public void WithoutAKeyNothingIsSentAndTheRecordsWaitForOne(string key)
    {
        var server = new Server();
        var client = new Client(server, key);
        client.Add(1);
        client.Run(10);
        Assert.Empty(server.Requests);
        Assert.Equal(ObservationUploader.NoKeyText, Assert.Single(client.Notices).Text);
        client.Key = KeyA;
        client.Run(3);
        Assert.Equal([1u], server.Ids);
    }

    // ---- whose records ----

    [Fact]
    public void RecordsOfAKeyThatWorkedNeverGoOutUnderAnotherKeyUnlessThePlayerSaysSo()
    {
        var server = new Server();
        var client = new Client(server, KeyA);
        client.Add(1);
        client.Run(2);
        server.Keys.Remove(KeyA);
        client.Add(2);
        client.Run(2);
        client.Add(3); // recorded under A, still in memory when the key changes
        client.Key = KeyB;
        client.Add(4);
        client.Run(50);
        Assert.Equal([$"{KeyA}:1", $"{KeyB}:4"], server.Stored.Select(s => s.Key.Split(':')[0] + ":" + s.Value).Order());
        Assert.Equal(2, client.Queue.Status.HeldRecords);
        Assert.Contains(client.Notices, n => n.Text == ObservationUploader.EarlierKeyText);
        Assert.Equal(2, client.Queue.Status.ClaimableRecords);

        client.Queue.ClaimHeld(UploadOwner.Of(Url, client.Key));
        client.Run(10);
        Assert.Equal([1u, 2u, 3u, 4u], server.Ids);
    }

    [Fact]
    public void AnEarlierKeyGetsItsRecordsWhenItIsEnteredAgain()
    {
        var server = new Server();
        var client = new Client(server, KeyA);
        client.Add(1);
        client.Run(2);
        server.Before = _ => new UploadResult(UploadOutcome.Unreachable, NotStored: true);
        client.Add(2);
        client.Run(10);
        client.Key = KeyB;
        server.Before = _ => null;
        client.Run(50);
        Assert.Equal([1u], server.Ids);
        client.Key = KeyA;
        client.Run(50);
        Assert.Equal([1u, 2u], server.Ids);
        Assert.All(server.Stored.Keys, k => Assert.StartsWith(KeyA, k));
    }

    // ---- a batch the server never takes ----

    [Fact]
    public void ABatchThatOnlyGetsServerErrorsIsSetAsideWhileOthersPass()
    {
        var server = new Server { Before = b => b.Observations[0].GameId == 1 ? UploadResult.Of(500) : null };
        var client = new Client(server, KeyA, perBatch: 1);
        for (uint i = 1; i <= 40; i++)
        {
            client.Add(i);
            client.Run();
        }
        client.Run(100);
        Assert.Equal(Range(2, 39), server.Ids);
        Assert.Equal(1, client.Queue.Status.RefusedRecords);
    }

    [Theory]
    [InlineData(2, 500)]
    [InlineData(8, 500)]
    [InlineData(2, 503)] // looks like an outage, but only for these batches
    [InlineData(8, 503)]
    public void BatchesThatAlwaysGetServerErrorsNeverBlockTheOthers(int bad, int status)
    {
        var server = new Server { Before = b => b.Observations[0].GameId <= bad ? UploadResult.Of(status) : null };
        var client = new Client(server, KeyA, perBatch: 1);
        for (uint i = 1; i <= bad; i++)
            client.Add(i);
        client.Run(10);
        for (var i = (uint)bad + 1; i <= 100; i++)
        {
            client.Add(i);
            client.Run();
        }
        client.Run(2000);
        output.WriteLine($"{server.Requests.Count} requests for 100 batches");
        Assert.Equal(Range((uint)bad + 1, 100 - bad), server.Ids);
        Assert.Equal(bad, client.Queue.Status.RefusedRecords);
        Assert.InRange(server.Requests.Count, 100, 100 + bad * 30);
        Assert.Equal(0, client.Queue.Status.Records);
    }

    [Theory]
    [InlineData(0)] // no answer
    [InlineData(500)]
    [InlineData(503)]
    public void ARealOutageDropsNothingAndSendsFewRequests(int status)
    {
        var server = new Server { Before = _ => status == 0 ? new UploadResult(UploadOutcome.Unreachable) : UploadResult.Of(status) };
        var client = new Client(server, KeyA);
        for (uint i = 1; i <= 3600; i++) // two hours
        {
            client.Add(i);
            client.Run();
        }
        output.WriteLine($"{server.Requests.Count} requests in two hours");
        Assert.InRange(server.Requests.Count, 100, 130); // one a minute, and never more than one a round
        Assert.Equal(0, client.Queue.Status.LostFull);
        Assert.Equal(3600, client.Queue.Status.Records + client.Batcher.PendingCount);
        Assert.Equal([ObservationUploader.OutageText], client.Notices.Where(n => n.Red).Select(n => n.Text)); // told once
        server.Before = _ => null;
        client.Run(1200);
        Assert.Equal(Range(1, 3600), server.Ids);
        Assert.Equal(0, client.Queue.Status.RefusedRecords);
        Assert.Equal(ObservationUploader.BackText, client.Notices[^1].Text);
    }

    [Fact]
    public void AMissingRouteKeepsEverything()
    {
        var server = new Server { Before = _ => UploadResult.Of(404) };
        var client = new Client(server, KeyA);
        client.Add(1);
        client.Run(20);
        Assert.Single(server.Requests);
        server.Before = _ => null;
        client.Run(200);
        Assert.Equal([1u], server.Ids);
    }

    // ---- no duplicates, no losses ----

    [Fact]
    public void ASwitchedOffKeyKeepsEverythingAndSendsWhenItIsSwitchedOnAgain()
    {
        var server = new Server();
        var client = new Client(server, KeyA);
        client.Add(1);
        client.Run();
        server.Keys.Remove(KeyA);
        for (uint i = 2; i <= 50; i++)
        {
            client.Add(i);
            client.Run();
        }
        Assert.Equal(1, client.Red);
        server.Keys.Add(KeyA);
        client.Run(400);
        Assert.Equal(Range(1, 50), server.Ids);
        Assert.Contains(client.Notices, n => n.Text == ObservationUploader.WorksText);
    }

    // The case: stored, answer lost, key changed.
    [Theory]
    [InlineData(KeyA, false)]
    [InlineData(KeyA, true)] // key A is switched off later and refused, although it never got one acceptance back
    [InlineData("", false)]  // recorded without a key
    [InlineData("00000000-0000-4000-8000-0000000000ff", false)] // recorded with a key the server refuses
    public void ABatchThatMayBeStoredUnderOneKeyNeverGoesOutUnderAnother(string recordedWith, bool refusedLater)
    {
        var server = new Server();
        var client = new Client(server, recordedWith);
        if (recordedWith != KeyA)
        {
            client.Add(1);
            client.Run();
            client.Key = KeyA;
        }
        else
            client.Add(1);
        server.After = _ => new UploadResult(UploadOutcome.Unreachable);
        client.Run();
        Assert.Equal([1u], server.Ids);
        client.Now += 60_000;
        client.Add(2); // never sent
        server.After = _ => null;
        if (refusedLater)
        {
            server.Keys.Remove(KeyA);
            client.Run(3);
        }
        client.Key = KeyB;
        client.Run(200);
        client.Queue.ClaimHeld(UploadOwner.Of(Url, client.Key)); // not even when the player says they are their own
        client.Run(200);

        Assert.Equal([1u, 2u], server.Ids); // once each: the safe one is not held back
        Assert.Contains(server.Stored, s => s.Key.StartsWith(KeyA) && s.Value == 1);
        Assert.Equal(1, client.Queue.Status.HeldRecords);
        server.Keys.Add(KeyA);
        client.Key = KeyA;
        client.Run(200);
        Assert.Equal([1u, 2u], server.Ids);
        Assert.Equal(0, client.Queue.Status.HeldRecords);
    }

    [Fact]
    public void ARefusedBatchIsDroppedOnceCountedAndSaidAndTheRestGoesOn()
    {
        var server = new Server { Before = b => b.Observations.Any(o => o.GameId == 3) ? UploadResult.Of(400) : null };
        var client = new Client(server, KeyA, perBatch: 1);
        for (uint i = 1; i <= 6; i++)
            client.Add(i);
        client.Run(100);
        Assert.Equal([1u, 2u, 4u, 5u, 6u], server.Ids);
        Assert.Equal(6, server.Requests.Count); // never sent again
        Assert.Equal(1, client.Queue.Status.RefusedRecords);
        Assert.Equal((ObservationUploader.DroppedText, true), (Assert.Single(client.Notices).Text, client.Notices[0].Red));
    }

    [Fact]
    public void ALostAnswerSendsTheSameBytesAgainAndStoresEveryRecordOnce()
    {
        var server = new Server { After = _ => new UploadResult(UploadOutcome.Unreachable) };
        var client = new Client(server, KeyA);
        client.Add(1);
        client.Add(2);
        client.Run();
        server.After = _ => null;
        client.Run(5);
        Assert.Equal(2, server.Requests.Count);
        Assert.Equal(server.Requests[0].Body, server.Requests[1].Body);
        Assert.Equal([1u, 2u], server.Ids);
        Assert.Equal((0, 0L), (client.Queue.Status.Records, client.Queue.Status.Bytes));
    }

    [Fact]
    public void AnUnsteadyConnectionLosesAndDoublesNothing()
    {
        var random = new Random(7);
        var server = new Server();
        server.Before = _ => random.Next(3) == 0 ? UploadResult.Of(503) : null;
        server.After = _ => random.Next(3) == 0 ? new UploadResult(UploadOutcome.Unreachable) : null;
        var client = new Client(server, KeyA, perBatch: 20);
        for (uint i = 1; i <= 3000; i++)
        {
            client.Add(i);
            client.Run();
        }
        (server.Before, server.After) = (_ => null, _ => null);
        client.Run(1000);
        Assert.Equal(Range(1, 3000), server.Ids);
        Assert.Equal((0, 0L), (client.Queue.Status.Records, client.Queue.Status.Bytes));
    }

    [Fact]
    public void TooLargeSplitsAndASingleRecordThatIsTooLargeIsDropped()
    {
        var server = new Server { Before = b => b.Observations.Length > 3 || b.Observations.Any(o => o.GameId == 5) ? UploadResult.Of(413) : null };
        var client = new Client(server, KeyA);
        for (uint i = 1; i <= 10; i++)
            client.Add(i);
        client.Run(30);
        Assert.Equal([1u, 2u, 3u, 4u, 6u, 7u, 8u, 9u, 10u], server.Ids);
        Assert.Equal((0, 1, 0, 0L), (client.Queue.Status.RefusedRecords, client.Queue.Status.TooLargeRecords, client.Queue.Status.Records, client.Queue.Status.Bytes));
    }

    // ---- consent ----

    [Fact]
    public void SwitchingSharingOffStopsAtOnceAndNothingOfItComesBack()
    {
        var server = new Server { Before = _ => UploadResult.Of(503) };
        var client = new Client(server, KeyA, perBatch: 1);
        for (uint i = 1; i <= 5; i++)
            client.Add(i);
        client.Run(3);
        client.Add(6);
        client.OptOut();
        Assert.Equal((0, 0L, 0), (client.Queue.Status.Records, client.Queue.Status.Bytes, client.Batcher.PendingCount));
        server.Before = _ => null;
        client.Run(20);
        client.OptIn();
        client.Add(7);
        client.Run(200);
        Assert.Equal([7u], server.Ids);
    }

    [Fact]
    public void SwitchingSharingOffDuringARequestDoesNotKeepItsBatch()
    {
        var server = new Server();
        var client = new Client(server, KeyA);
        client.Add(1);
        server.Before = _ =>
        {
            client.OptOut();
            client.OptIn(); // and on again before the answer
            return UploadResult.Of(503);
        };
        client.Run();
        server.Before = _ => null;
        client.Run(200);
        Assert.Empty(server.Ids);
        Assert.Equal((0, 0L), (client.Queue.Status.Records, client.Queue.Status.Bytes));
    }

    [Fact]
    public void AnUntickedAreaIsGoneForGoodAlsoWhenItIsTickedAgainAtOnce()
    {
        const uint eureka = 732;
        var server = new Server { Before = _ => UploadResult.Of(503) };
        var client = new Client(server, KeyA);
        client.Add(1);
        client.Add(2, eureka);
        client.Run();
        client.Add(3, eureka);
        client.Run(8);
        client.Add(4, eureka);
        client.Set(UploadScope.Everything with { Eureka = false });
        client.Set(UploadScope.Everything); // before the worker ran
        server.Before = _ => null;
        client.Run(100);
        Assert.Equal([1u], server.Ids);
        Assert.Equal((0, 0L), (client.Queue.Status.Records, client.Queue.Status.Bytes));
    }

    // The switch was clicked, the settings are not saved yet, and the worker is about to send.
    [Fact]
    public void ASwitchClickedDuringARoundStopsTheRequest()
    {
        var server = new Server { Before = _ => UploadResult.Of(503) };
        var client = new Client(server, KeyA, perBatch: 1);
        client.Add(1);
        client.Add(2);
        client.Run();
        server.Requests.Clear();
        var sent = 0;
        server.Before = _ =>
        {
            if (sent++ == 0)
                client.Scope = (client.Scope with { Bozja = false });
            return UploadResult.Of(400);
        };
        client.Now += 600_000;
        client.Run();
        Assert.Single(server.Requests);
    }

    // ---- limits ----

    [Fact]
    public void TheSizeLimitDropsTheOldestAndWarnsLoudly()
    {
        var server = new Server { Before = _ => new UploadResult(UploadOutcome.Unreachable, NotStored: true) };
        var client = new Client(server, KeyA, maxBytes: 20_000, perBatch: 1);
        for (uint i = 1; i <= 200; i++)
        {
            client.Add(i);
            client.Run();
        }
        Assert.InRange(client.Queue.Status.Bytes, 10_000, 20_000);
        Assert.Contains(client.Notices, n => n is { Red: true, Text: ObservationUploader.NearlyFullText });
        Assert.InRange(client.Notices.Count(n => n is { Red: true, Text: ObservationUploader.FullText }), 1, 2);
        server.Before = _ => null;
        client.Run(400);
        Assert.Equal(200, server.Ids.Length + (int)client.Queue.Status.LostFull);
        Assert.Equal(200u, server.Ids[^1]); // the newest are kept
        Assert.Equal(Range(server.Ids[0], server.Ids.Length), server.Ids);
    }

    [Fact]
    public void ALongOutageStaysWithinTheLimitAndNeverHoldsTheGameThread()
    {
        var server = new Server { Before = _ => UploadResult.Of(503) };
        var client = new Client(server, KeyA);
        for (uint i = 0; i < 100_000; i++)
        {
            client.Add(i);
            if (i % 256 == 255)
                client.Run(1, 60_000);
        }
        var status = client.Queue.Status;
        output.WriteLine($"{status.Records} records, {status.Bytes / 1048576.0:0.0} MB, lost {status.LostFull}");
        Assert.Equal(100_000, status.Records + status.LostFull + client.Batcher.PendingCount);
        Assert.InRange(status.Bytes, 0, UnsentQueue.DefaultMaxBytes);

        var worker = Task.Run(() =>
        {
            client.Uploader.Tick(CancellationToken.None);
            client.Queue.Retain(UploadScope.Everything with { Eureka = false });
        });
        var waits = new List<double>();
        while (!worker.IsCompleted)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            client.Add(1);
            client.Queue.SetOwner("x"); // even the queue's own lock is only held for one batch
            waits.Add(watch.Elapsed.TotalMilliseconds);
            Thread.Sleep(1);
        }
        waits.Sort();
        output.WriteLine($"wait for {waits.Count} records: middle {waits[waits.Count / 2]:0.000} ms, longest {waits[^1]:0.0} ms");
        var stop = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(client.Uploader.Stop() > 0);
        output.WriteLine($"switching off: {stop.Elapsed.TotalMilliseconds:0.0} ms");
        Assert.True(stop.ElapsedMilliseconds < 200);
    }

    // ---- found by attacking the first version ----

    [Fact]
    public void RecordsWithoutAKeyBelongToTheFirstKeyThatWorks()
    {
        var server = new Server();
        var client = new Client(server, "", perBatch: 1);
        for (uint i = 1; i <= 8; i++)
            client.Add(i);
        client.Run();
        client.Key = Guid.NewGuid().ToString(); // a typing mistake first
        client.Run();
        client.Key = KeyA;
        client.Run();
        Assert.NotEmpty(server.Stored);
        client.Key = KeyB;
        client.Run(100);
        Assert.All(server.Stored.Keys, k => Assert.StartsWith(KeyA, k));
        client.Key = KeyA;
        client.Run(100);
        Assert.Equal(Range(1, 8), server.Ids);
    }

    [Fact]
    public void AClaimIsOnlyForTheKeyThatWasSetAtTheClick()
    {
        var server = new Server();
        var client = new Client(server, KeyA);
        client.Add(1);
        client.Run();
        server.Before = _ => new UploadResult(UploadOutcome.Unreachable, NotStored: true);
        client.Add(2);
        client.Run(5);
        client.Key = KeyB;
        client.Run();
        client.Key = "00000000-0000-4000-8000-00000000000c";
        client.Run();
        client.Queue.ClaimHeld(UploadOwner.Of(Url, KeyB)); // clicked while B was set
        Assert.Equal(1, client.Queue.Status.HeldRecords);
    }

    [Fact]
    public void AnotherKeysSuccessIsNoStrike()
    {
        var server = new Server();
        var client = new Client(server, KeyA, perBatch: 1);
        client.Add(1);
        for (uint i = 2; i < 30; i++)
        {
            server.Before = _ => client.Key == KeyA ? UploadResult.Of(500) : null;
            client.Key = KeyA;
            client.Run(1, 61_000);
            client.Key = KeyB;
            client.Add(i);
            client.Run(1, 61_000);
        }
        Assert.Equal(0, client.Queue.Status.RefusedRecords);
        server.Before = _ => null;
        client.Key = KeyA;
        client.Run(10);
        Assert.Equal(Range(1, 29), server.Ids);
    }

    [Fact]
    public void WhatIsRecordedAfterTickingAnAreaAgainIsKept()
    {
        const uint eureka = 732;
        var server = new Server();
        var client = new Client(server, KeyA, perBatch: 1);
        client.Add(1, eureka);
        client.Add(2);
        client.DuringAdd = () =>
        {
            client.Set(UploadScope.Everything with { Eureka = false });
            client.Set(UploadScope.Everything);
            client.Add(3, eureka); // after the switch
        };
        client.Run(100);
        Assert.Equal([2u, 3u], server.Ids);
    }

    [Fact]
    public void RedLinesDoNotRepeatWhileTheServerOrTheKeyFlaps()
    {
        var server = new Server();
        var client = new Client(server, KeyA, perBatch: 1);
        for (uint i = 1; i <= 1800; i++) // an hour: a key that is refused every second time
        {
            var refuse = i % 2 == 0;
            server.Before = _ => refuse ? UploadResult.Of(401) : null;
            client.Add(i);
            client.Run();
        }
        Assert.InRange(client.Notices.Count(n => n.Red), 1, 3);
        Assert.InRange(client.Notices.Count(n => !n.Red), 0, 3); // no "works again" without a red line before

        client.Notices.Clear();
        for (uint i = 0; i < 1800; i++) // an hour: six minutes away, one minute back
        {
            var down = i % 210 < 180;
            server.Before = _ => down ? UploadResult.Of(503) : null;
            client.Add(10_000 + i);
            client.Run();
        }
        Assert.InRange(client.Notices.Count(n => n.Red), 1, 3);
        Assert.InRange(client.Notices.Count(n => !n.Red), 1, 3);
    }

    [Fact]
    public void ANewKeyIsNotBlamedForAnOldOutageAndSwitchingOnAgainRepeatsTheKeyLine()
    {
        var server = new Server { Before = _ => UploadResult.Of(503) };
        var client = new Client(server, KeyA);
        client.Add(1);
        client.Run();
        client.Key = KeyB;
        server.Before = _ => null;
        client.Run(1, 600_000);
        client.Add(2);
        client.Run(3);
        Assert.DoesNotContain(client.Notices, n => n.Text == ObservationUploader.OutageText);

        client.Key = "";
        client.Add(3);
        client.Run(2);
        client.OptOut();
        client.OptIn();
        client.Add(4);
        client.Run(2);
        Assert.Equal(2, client.Notices.Count(n => n.Text == ObservationUploader.NoKeyText));
    }

    [Fact]
    public void NoLossIsReportedAfterTheQueueIsEmptyAgain()
    {
        var server = new Server { Before = _ => new UploadResult(UploadOutcome.Unreachable, NotStored: true) };
        var client = new Client(server, KeyA, maxBytes: 20_000, perBatch: 1);
        for (uint i = 1; i <= 150; i++)
        {
            client.Add(i);
            client.Run();
        }
        Assert.Equal(1, client.Notices.Count(n => n.Text == ObservationUploader.FullText));
        server.Before = _ => null;
        client.Run(100);
        Assert.Equal(0, client.Queue.Status.Records);
        client.Run(1, 700_000);
        client.Run(3);
        Assert.Equal(1, client.Notices.Count(n => n.Text == ObservationUploader.FullText));
    }

    [Fact]
    public void ABatchThatWasNotStoredIsNotBoundToAKeyThatNeverWorked()
    {
        var server = new Server { Before = _ => UploadResult.Of(429) };
        var client = new Client(server, "");
        client.Add(1);
        client.Run();
        client.Key = KeyA;
        client.Run();
        Assert.Single(server.Requests);
        server.Before = _ => null;
        client.Key = KeyB;
        client.Run(5);
        Assert.StartsWith(KeyB, Assert.Single(server.Stored).Key);
    }

    [Fact]
    public void ARecordMadeWhileTheKeyIsClearedDoesNotGoToTheEarlierKey()
    {
        var server = new Server();
        var client = new Client(server, KeyA, perBatch: 1);
        client.Add(1);
        client.Run(2);
        client.Add(2);
        client.DuringAdd = () =>
        {
            client.Key = "";
            client.Add(3);
        };
        client.Run();
        client.Key = KeyB;
        client.Run(10);
        Assert.Contains(server.Stored, r => r.Key.StartsWith(KeyB) && r.Value == 3);
    }

    [Fact]
    public void ARecordMadeAfterTickingAgainDuringTheRemovalIsKept()
    {
        const uint eureka = 732;
        var server = new Server { Before = _ => UploadResult.Of(503) };
        var client = new Client(server, KeyA, perBatch: 1);
        client.Add(1);
        client.Run();
        client.Set(UploadScope.Everything with { Eureka = false });
        client.Add(2);
        client.DuringAdd = () => // the round still works with the area off
        {
            client.Set(UploadScope.Everything);
            client.Add(3, eureka);
        };
        client.Run();
        server.Before = _ => null;
        client.Run(100);
        Assert.Equal([1u, 2u, 3u], server.Ids);
    }

    [Fact]
    public void AnOldAnswerSaysNothingAboutSharingSwitchedOnAgain()
    {
        var server = new Server();
        var client = new Client(server, KeyA);
        client.Add(1);
        server.Before = _ =>
        {
            client.OptOut();
            client.OptIn();
            return UploadResult.Of(401);
        };
        client.Run();
        Assert.Equal("", client.Uploader.Problem);
        Assert.Empty(client.Notices);
        server.Before = _ => null;
        client.Add(2);
        client.Run(2); // no five minutes of waiting
        Assert.Equal([2u], server.Ids);
    }
}
