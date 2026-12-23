#if XIVFORAYS_DEV
using System.Text.Json;
using System.IO.Compression;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

[Collection("Capture key")]
public sealed class ObserverTests
{
    private static readonly ObserverEvent Entry = new(7, 11, 1000, 3);
    private static readonly DateTimeOffset Day = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(20)]
    [InlineData(22)]
    public void UnverifiedKettleDiagnosticsAppendAfterExistingFields(int kind)
    {
        var prefix = ObserverLine.Record(Entry, kind, "logmessage", 9020, parameters: [1, 2]);
        var line = ObserverLine.Record(Entry, kind, "logmessage", 9020, parameters: [1, 2],
            unverified: true, kettle: new KettleReadTrace(65536, 131072, 3, 42));
        Assert.Equal(prefix + " director=65536 block=131072 yield=3 bar=42 unverified=1", line);
        Assert.DoesNotContain("unverified", prefix);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(22)]
    public void UnreadableKettleFieldsRemainAbsentRatherThanZero(int kind)
    {
        var line = ObserverLine.Record(Entry, kind, "memory", unverified: true,
            kettle: new KettleReadTrace(65536, null, null, null));
        Assert.EndsWith(" director=65536 block=- yield=- bar=- unverified=1", line);
    }

    [Fact]
    public void SequenceIncreasesAcrossEightThreads()
    {
        ObserverSeq.Reset();
        var calls = Enumerable.Range(0, 8).Select(_ => new long[1000]).ToArray();
        var threads = calls.Select(sequence => new Thread(() =>
        {
            for (var i = 0; i < sequence.Length; i++)
                sequence[i] = ObserverSeq.Next();
        })).ToArray();
        foreach (var thread in threads)
            thread.Start();
        foreach (var thread in threads)
            thread.Join();

        Assert.All(calls, sequence =>
            Assert.True(sequence.Zip(sequence.Skip(1)).All(pair => pair.First < pair.Second)));
        Assert.Equal(Enumerable.Range(1, 8000).Select(n => (long)n), calls.SelectMany(values => values).Order());
    }

    [Fact]
    public void StampHasSequenceAndMonotonicMicroseconds()
    {
        ObserverSeq.Reset();
        var before = ObserverSeq.TickUs();
        var stamp = ObserverSeq.Stamp();
        Assert.Matches(@"\A seq=1 tick=[0-9]+\z", stamp);
        Assert.InRange(long.Parse(stamp.AsSpan(" seq=1 tick=".Length)), before, ObserverSeq.TickUs());
        Assert.StartsWith(" seq=2 tick=", ObserverSeq.Stamp());
    }

    [Fact]
    public void ActorControlLineKeepsAllRawArguments()
    {
        Assert.Equal("seq=7 tick=11 wall=1000 hook=ac th=3 ent=40 cat=6 a1=1 a2=2 a3=3 a4=4 a5=5 a6=6 a7=7 a8=8 tgt=90 rec=1",
            ObserverLine.ActorControl(Entry, 40, 6, 1, 2, 3, 4, 5, 6, 7, 8, 90, true));
    }

    [Fact]
    public void ActionLineGroupsRawEffectsByTarget()
    {
        Assert.Equal("seq=7 tick=11 wall=1000 hook=fx th=3 src=40 action=81 n=2 global=91 sourceSeq=10 t0=50 e0=3:52,0:0 t1=60 e1=4:2,1:0",
            ObserverLine.Action(Entry, 40, 81, 2, 91, 10, [50, 60], [new(3, 52), new(0, 0), new(4, 2), new(1, 0)], 2));
    }

    [Fact]
    public void ActionLineCapsTargetsAndEffects()
    {
        var ids = Enumerable.Repeat(50UL, 33).ToArray();
        var effects = Enumerable.Repeat(new ObserverEffect(3, 52), 33 * 9).ToArray();
        var suffix = string.Concat(Enumerable.Range(0, 32)
            .Select(i => $" t{i}=50 e{i}=3:52,3:52,3:52,3:52,3:52,3:52,3:52,3:52"));
        Assert.Equal("seq=7 tick=11 wall=1000 hook=fx th=3 src=40 action=81 n=33 global=91 sourceSeq=10" + suffix + " trunc=1",
            ObserverLine.Action(Entry, 40, 81, 33, 91, 10, ids, effects, 9));
    }

    [Theory]
    [InlineData(false, "inv")]
    [InlineData(true, "invu")]
    public void InventoryLinesKeepMappedItemFields(bool update, string hook)
    {
        Assert.Equal($"seq=7 tick=11 wall=1000 hook={hook} th=3 context=10 container=1 slot=2 item=42 qty=4 flags=5 condition=6 bondOrCollectability=7 glamour=8 materia=9,10 grades=1,2 stains=3,4",
            ObserverLine.Inventory(Entry, update, new ObserverInventory(10, 1, 2, 42, 4, 5, 6, 7, 8), [9, 10], [1, 2], [3, 4]));
    }

    [Fact]
    public void NpcLineWithMissingOwner()
    {
        Assert.Equal("seq=7 tick=11 wall=1000 hook=npc th=3 ent=50 base=12 nameId=14 owner=- level=30 hp=55 maxHp=60 fate=0 layout=71",
            ObserverLine.Npc(Entry, 50, 12, 14, null, 30, 55, 60, 0, 71));
    }

    [Fact]
    public void TreasureLineKeepsNumericItemList()
    {
        Assert.Equal("seq=7 tick=11 wall=1000 hook=trs th=3 ent=80 base=10 event=20 layout=2 coffer=1 state=2 visibility=3 targetable=4 n=2 items=90,91",
            ObserverLine.Treasure(Entry, 80, 10, 20, 2, 1, 2, 3, 4, 2, [90, 91]));
    }

    [Fact]
    public void EventPlayLineKeepsSceneFields()
    {
        Assert.Equal("seq=7 tick=11 wall=1000 hook=evp th=3 actor=30 event=20 scene=-2 flags=6 n=2 params=1,2",
            ObserverLine.EventPlay(Entry, 30, 20, -2, 6, 2, [1, 2]));
    }

    [Fact]
    public void PacketLineContainsHeaderFieldsOnly()
    {
        Assert.Equal("seq=7 tick=11 wall=1000 hook=pkt th=3 opcode=22 size=60 sequence=71",
            ObserverLine.Packet(Entry, 22, 60, 71));
    }

    [Fact]
    public void RecordLineContainsOnlySelectedIdsAndNumbers()
    {
        var track = Guid.Parse("00000000-0000-0000-0000-000000000123");
        Assert.Equal("seq=7 tick=11 wall=1000 hook=rec th=3 kind=9 src=logmessage row=21 game=10 qty=3 track=00000000000000000000000000000123 params=4,-2",
            ObserverLine.Record(Entry, 9, "logmessage", 21, 10, 3, track, [4, -2]));
        Assert.Equal("seq=7 tick=11 wall=1000 hook=rec th=3 kind=10 src=chat row=- chain=12",
            ObserverLine.Record(Entry, 10, "chat", chain: 12));
    }

    [Fact]
    public void HeaderUsesVersionAndIsoUtc()
    {
        Assert.Equal("# observer v1 build=1.2.3 utc=2026-03-01T00:00:00.0000000Z",
            ObserverLine.Header("1.2.3", Day.ToOffset(TimeSpan.FromHours(3))));
    }

    [Theory]
    [InlineData("observer-20260301.log", true)]
    [InlineData("observer-20260301.2.log", true)]
    [InlineData("observer-20260230.log", false)]
    [InlineData("observer-20260301.0.log", false)]
    [InlineData("observer-20260301.02.log", false)]
    [InlineData("observer-20260301.2.log.bak", false)]
    [InlineData("observer-20260301.2.log.gz", true)]
    [InlineData("observer-20260301.2.log.gz.tmp", false)]
    [InlineData("observer-other.log", false)]
    [InlineData("light-gains.log", false)]
    public void RotationRecognizesOnlyObserverFileNames(string name, bool expected) =>
        Assert.Equal(expected, ObserverFiles.IsObserverFile(name));

    [Fact]
    public void WriterRestartKeepsCaptureSessionAndStartsNewSegment()
    {
        using var folder = new TestFolder();
        long session;
        using (var files = new ObserverFiles(folder.Path, "1"))
        {
            Assert.True(files.Write(Day.AddMinutes(5).ToOffset(TimeSpan.FromHours(-2)), "first"));
            Assert.True(files.Write(Day.AddDays(1), "second"));
            session = files.SessionId;
            Assert.Equal("observer-20260301.log", files.FileName);
            Assert.False(File.Exists(folder.File("observer-20260301.log.gz")));
        }
        long restarted;
        using (var files = new ObserverFiles(folder.Path, "1"))
        {
            Assert.True(files.Write(Day.AddMinutes(7), "third"));
            restarted = files.SessionId;
        }

        Assert.Equal(CaptureKey.SessionId, session);
        Assert.Equal(session, restarted);
        Assert.Equal(new[] { ObserverLine.Header("1", Day.AddMinutes(5), session), "first", "second" },
            ReadArchive(folder.File("observer-20260301.log.gz")));
        Assert.Equal(new[] { ObserverLine.Header("1", Day.AddMinutes(7), restarted), "third" },
            ReadArchive(folder.File("observer-20260301.1.log.gz")));
    }

    [Fact]
    public void RotationRollsAtByteCap()
    {
        using var folder = new TestFolder();
        var cap = ObserverLine.Header("1", Day, long.MaxValue).Length + 4;
        long session;
        var values = new[] { new string('1', 24), new string('2', 24), new string('3', 24) };
        using (var files = new ObserverFiles(folder.Path, "1", fileCap: cap + 24))
        {
            session = files.SessionId;
            foreach (var value in values)
                Assert.True(files.Write(Day, value));
        }

        for (var i = 0; i < 3; i++)
        {
            var path = folder.File(ObserverFiles.Name("20260301", i) + ".gz");
            Assert.Equal(new[] { ObserverLine.Header("1", Day, session), values[i] }, ReadArchive(path));
        }
    }

    [Fact]
    public void TotalCapRemovesOldestObserverSegmentsOnly()
    {
        using var folder = new TestFolder();
        const int fileCap = 256;
        var lookalike = folder.File("observer-20260301.0.log");
        var other = folder.File("other.log");
        File.WriteAllText(lookalike, "keep");
        File.WriteAllText(other, "keep");
        File.WriteAllText(folder.File("observer-20260228.log"), new string('x', fileCap));
        using (var files = new ObserverFiles(folder.Path, "1", fileCap, 2 * fileCap))
        {
            Assert.True(files.Write(Day, new string('1', 140)));
            Assert.True(files.Write(Day, new string('2', 140)));
            Assert.True(File.Exists(folder.File(files.FileName!)));
        }

        Assert.False(File.Exists(folder.File("observer-20260228.log")));
        Assert.True(File.Exists(folder.File("observer-20260301.log.gz")));
        Assert.True(File.Exists(folder.File("observer-20260301.1.log.gz")));
        Assert.Equal("keep", File.ReadAllText(lookalike));
        Assert.Equal("keep", File.ReadAllText(other));
    }

    [Fact]
    public void QueueDropsNewLinesPastItsCap()
    {
        var queue = new ObserverQueue();
        for (var i = 0; i < ObserverQueue.Capacity; i++)
            queue.Enqueue("first");
        queue.Enqueue("dropped");
        queue.Enqueue("dropped");
        Assert.Equal(2, queue.Dropped);
        Assert.True(queue.Reader.TryRead(out var first));
        Assert.Equal("first", first);
        queue.Enqueue("last");
        for (var i = 1; i < ObserverQueue.Capacity; i++)
        {
            Assert.True(queue.Reader.TryRead(out var kept));
            Assert.Equal("first", kept);
        }
        Assert.True(queue.Reader.TryRead(out var last));
        Assert.Equal("last", last);
        Assert.False(queue.Reader.TryRead(out _));
    }

    [Fact]
    public void DisposeFlushesQueuedLinesAndOffSkipsRecords()
    {
        using var folder = new TestFolder();
        using (var observer = new ObserverLog(folder.File("observer.log"), "1"))
        {
            Assert.False(observer.Enabled);
            observer.Enqueue(ObserverLine.Packet(Entry, 22, 60, 71));
            observer.Enabled = true;
            observer.Enqueue(ObserverLine.Packet(Entry, 22, 60, 71));
            observer.Enabled = false;
            Assert.Null(ObserverLog.Note(9));
            observer.Enabled = true;
            Assert.NotNull(ObserverLog.Note(9));
        }

        var lines = Directory.EnumerateFiles(folder.Path).Order().SelectMany(ReadArchive).ToArray();
        Assert.Single(lines, line => line.Contains(" hook=pkt "));
        Assert.Single(lines, line => line.Contains(" hook=rec "));
    }

    [Fact]
    public void CaptureSequenceIsOnWireAndObserverNameRemainsIgnored()
    {
        var record = new Observation { Kind = ObservationKind.Loot, GameId = 42, Quantity = 2 };
        var stamped = record with { CaptureSeq = 71, ObserverNameId = 24 };
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(stamped, ObservationJson.Options));
        Assert.Equal(71, wire.RootElement.GetProperty("captureSeq").GetInt64());
        Assert.False(wire.RootElement.TryGetProperty("observerNameId", out _));
        Assert.Equal(JsonSerializer.Serialize(record with { CaptureSeq = 71 }, ObservationJson.Options),
            JsonSerializer.Serialize(stamped, ObservationJson.Options));
    }

    [Fact]
    public void RecordLineAppendsCaptureSequenceAndObserverPreservesKey()
    {
        var record = CaptureKey.Stamp(new Observation { Kind = ObservationKind.Loot, GameId = 42 });
        var prefix = ObserverLine.Record(Entry, 9, gameId: 42);
        Assert.Equal(prefix + $" capSeq={record.CaptureSeq}",
            ObserverLine.Record(Entry, 9, gameId: 42, details: record));
        using var observer = new ObserverLog(null, "1");
        Assert.Same(record, ObserverLog.NoteObservation(record));
    }

    [Fact]
    public void ObserverAndCaptureUseOneSequenceAndClock()
    {
        CaptureKey.Reset(71);
        Assert.Equal(1, CaptureKey.Next());
        Assert.Equal(2, ObserverSeq.Next());
        var before = CaptureKey.TickUs();
        var entry = ObserverSeq.Event();
        Assert.Equal(3, entry.Sequence);
        Assert.InRange(entry.TickUs, before, CaptureKey.TickUs());
        Assert.InRange(ObserverSeq.TickUs(), before, CaptureKey.TickUs());
        Assert.Equal(4, CaptureKey.Next());
    }

    [Fact]
    public void UnpublishedArchiveDoesNotReplacePlaintext()
    {
        using var folder = new TestFolder();
        using (var files = new ObserverFiles(folder.Path, "1"))
        {
            Assert.True(files.Write(Day, "original"));
            // Model a failure publishing the archive after the source was read.
            File.WriteAllText(folder.File(files.FileName! + ".gz"), "other");
        }
        Assert.EndsWith("original\n", File.ReadAllText(folder.File("observer-20260301.log")));
        Assert.Empty(Directory.EnumerateFiles(folder.Path, "*.tmp"));
    }

    [Fact]
    public void ChatRedactsPeopleAndWithholdsUnknownText()
    {
        ObserverAlias[] names =
        [
            new("Example Alpha", "<player>"), new("Example Beta", "<other>"),
            new("O'Example Co-Op", "<party:2>")
        ];
        Assert.Equal("<player> defeats <other>.", ObserverChat.Sanitize("Example Alpha defeats Example Beta.", names));
        Assert.Equal("<party:2> defeats <player>.", ObserverChat.Sanitize("O'Example Co-Op defeats example alpha.", names));
        Assert.Equal("XExample Alpha Example Beta-like", ObserverChat.RedactKnown("XExample Alpha Example Beta-like", names));
        Assert.Equal("<redacted>",
            ObserverChat.Sanitize("XExample Alpha, Example Alpha, Unknown Visitor\n42", names));
        Assert.Equal("seq=7 tick=11 wall=1000 hook=chat th=3 type=61 text=42\\u000a\\u0000\\\\",
            ObserverLine.Chat(Entry, 61, "42\n\0\\"));
    }

    [Fact]
    public void FieldFormatsKeepSlotsAndNumericIdentifiers()
    {
        Assert.EndsWith("hook=lm th=3 row=557 nameId=24 p=8,-,-9", ObserverLine.LogMessage(Entry, 557, [8, null, -9], 24));
        Assert.EndsWith("hook=party th=3 trigger=3 snapshot=6 index=2 job=19 level=90 loaded=0 x=- y=- z=- dist=- hpPct=50 target=-",
            ObserverLine.Party(Entry, ObserverTrigger.Loot, 2, 19, 90, null, null, null, null, 50, null, 6));
        Assert.EndsWith("hook=obj th=3 present=1 id=30 base=12 type=2 x=1.5 y=2 z=3 nameId=11 level=24 hp=75",
            ObserverLine.Object(Entry, new ObserverObject(30, 12, 2, 11, 1.5f, 2, 3, 24, 75), true));
        Assert.EndsWith("hook=tgt th=3 old=30 new=31", ObserverLine.Target(Entry, 30, 31));
    }

    [Fact]
    public void PartyIndicesSurviveReordersAndThrottleIsPerTrigger()
    {
        var roster = new ObserverPartyIndex();
        Assert.Equal(1, roster.Get(30));
        Assert.Equal(2, roster.Get(20));
        Assert.Equal(2, roster.Get(20));
        Assert.Equal(1, roster.Get(30));
        Assert.Null(roster.Get(0));
        var throttle = new ObserverThrottle();
        Assert.True(throttle.Take(ObserverTrigger.Loot, 1000));
        Assert.True(throttle.Take(ObserverTrigger.Exp, 1001));
        Assert.True(throttle.Take(ObserverTrigger.Periodic, 1001));
        Assert.False(throttle.Take(ObserverTrigger.Loot, 1099));
        Assert.True(throttle.Take(ObserverTrigger.Loot, 1100));
        Assert.False(throttle.Take(ObserverTrigger.Periodic, 2000));
        Assert.True(throttle.Take(ObserverTrigger.Periodic, 2001));
    }

    [Fact]
    public void DiffReportsPresenceEdgesAndUsesLatestValuesOnDisappearance()
    {
        var diff = new ObserverObjectDiff();
        var item = new ObserverObject(30, 12, 2, null, 1, 2, 3, 24, 75);
        var edges = new List<(ObserverObject, bool)>();
        void Edge(ObserverObject sample, bool appeared) => edges.Add((sample, appeared));
        diff.Add(item);
        diff.Finish(Edge);
        Assert.Equal((item, true), Assert.Single(edges));
        edges.Clear();
        var moved = item with { Hp = 0, X = 5 };
        diff.Add(moved);
        diff.Finish(Edge);
        Assert.Empty(edges);
        var reused = item with { Base = 21 };
        diff.Add(reused);
        diff.Finish(Edge);
        Assert.Equal(new[] { (moved, false), (reused, true) }, edges);
        edges.Clear();
        diff.Finish(Edge);
        Assert.Equal((reused, false), Assert.Single(edges));
    }

    private static string[] ReadArchive(string path)
    {
        using var gzip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var text = new StreamReader(gzip);
        return text.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    internal sealed class TestFolder : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateDirectory(System.IO.Path.Combine(
            AppContext.BaseDirectory, "tmp", "observer-" + Guid.NewGuid().ToString("N")));

        public string Path => directory.FullName;
        public string File(string name) => System.IO.Path.Combine(Path, name);

        public void Dispose()
        {
            foreach (var file in directory.EnumerateFiles())
                file.Delete();
            directory.Delete();
        }
    }
}
#else
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivMate.DataGathering.Forays.Dalamud.Tests;

public sealed class ObserverReleaseTests
{
    [Fact]
    public void ReleaseCoreHasNoObserverRecorder()
    {
        var core = typeof(Observation).Assembly;
        Assert.DoesNotContain(core.GetTypes(), type =>
            type.Namespace == "XivMate.DataGathering.Forays.Dalamud.Core" &&
            type.Name.StartsWith("Observer", StringComparison.Ordinal));
        foreach (var name in new[] { "CaptureSession", "CaptureSeq", "CaptureTickUs" })
            Assert.Equal(typeof(long?), typeof(Observation).GetProperty(name,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)!.PropertyType);
        Assert.Null(typeof(Observation).GetProperty("ObserverNameId",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic));
    }
}
#endif
