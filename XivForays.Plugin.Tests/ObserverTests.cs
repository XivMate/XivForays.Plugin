#if XIVFORAYS_DEV
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class ObserverTests
{
    private static readonly ObserverEvent Entry = new(7, 11, 1000, 3);
    private static readonly DateTimeOffset Day = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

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
    [InlineData("observer-other.log", false)]
    [InlineData("light-gains.log", false)]
    public void RotationRecognizesOnlyObserverFileNames(string name, bool expected) =>
        Assert.Equal(expected, ObserverFiles.IsObserverFile(name));

    [Fact]
    public void RotationUsesUtcDayAndStartsNewSegmentOnRestart()
    {
        using var folder = new TestFolder();
        using (var files = new ObserverFiles(folder.Path, "1"))
        {
            Assert.True(files.Write(Day.AddMinutes(5).ToOffset(TimeSpan.FromHours(-2)), "first"));
            Assert.True(files.Write(Day.AddDays(1), "second"));
            Assert.Equal("observer-20260302.log", files.FileName);
        }
        using (var files = new ObserverFiles(folder.Path, "1"))
            Assert.True(files.Write(Day.AddDays(1).AddMinutes(2), "third"));

        Assert.Equal(new[] { ObserverLine.Header("1", Day.AddMinutes(5)), "first" },
            File.ReadAllLines(folder.File("observer-20260301.log")));
        Assert.Equal(new[] { ObserverLine.Header("1", Day.AddDays(1)), "second" },
            File.ReadAllLines(folder.File("observer-20260302.log")));
        Assert.Equal(new[] { ObserverLine.Header("1", Day.AddDays(1).AddMinutes(2)), "third" },
            File.ReadAllLines(folder.File("observer-20260302.1.log")));
    }

    [Fact]
    public void RotationRollsAtByteCap()
    {
        using var folder = new TestFolder();
        var cap = ObserverLine.Header("1", Day).Length + 1 + 2;
        using (var files = new ObserverFiles(folder.Path, "1", fileCap: cap))
        {
            Assert.True(files.Write(Day, "1"));
            Assert.True(files.Write(Day, "2"));
            Assert.True(files.Write(Day, "3"));
        }

        for (var i = 0; i < 3; i++)
        {
            var path = folder.File(ObserverFiles.Name("20260301", i));
            Assert.Equal(cap, new FileInfo(path).Length);
            Assert.Equal(new[] { ObserverLine.Header("1", Day), (i + 1).ToString() }, File.ReadAllLines(path));
        }
    }

    [Fact]
    public void TotalCapRemovesOldestObserverSegmentsOnly()
    {
        using var folder = new TestFolder();
        var fileCap = ObserverLine.Header("1", Day).Length + 1 + 2;
        var lookalike = folder.File("observer-20260301.0.log");
        var other = folder.File("other.log");
        File.WriteAllText(lookalike, "keep");
        File.WriteAllText(other, "keep");
        using (var files = new ObserverFiles(folder.Path, "1", fileCap, 3 * fileCap))
        {
            Assert.True(files.Write(Day, "1"));
            Assert.True(files.Write(Day, "2"));
            Assert.True(files.Write(Day.AddDays(1), "3"));
            Assert.True(files.Write(Day.AddDays(1), "4"));
        }

        Assert.False(File.Exists(folder.File("observer-20260301.log")));
        Assert.True(File.Exists(folder.File("observer-20260301.1.log")));
        Assert.True(File.Exists(folder.File("observer-20260302.log")));
        Assert.True(File.Exists(folder.File("observer-20260302.1.log")));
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
            observer.Enqueue(ObserverLine.Packet(Entry, 22, 60, 71));
            observer.Enabled = false;
            Assert.Null(ObserverLog.Note(9));
            observer.Enabled = true;
            Assert.NotNull(ObserverLog.Note(9));
        }

        var lines = Directory.EnumerateFiles(folder.Path).Order().SelectMany(File.ReadAllLines).ToArray();
        Assert.Single(lines, line => line.Contains(" hook=pkt "));
        Assert.Single(lines, line => line.Contains(" hook=rec "));
    }

    [Fact]
    public void ObservationSerializationIsByteIdenticalWithCaptureSequence()
    {
        var record = new Observation { Kind = ObservationKind.Loot, GameId = 42, Quantity = 2 };
        var original = JsonSerializer.SerializeToUtf8Bytes(record, ObservationJson.Options);
        var stamped = JsonSerializer.SerializeToUtf8Bytes(record with { CaptureSeq = 71 }, ObservationJson.Options);
        Assert.Equal(original, stamped);
    }

    private sealed class TestFolder : IDisposable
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
#endif
