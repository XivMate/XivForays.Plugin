#if XIVFORAYS_DEV
using System;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal sealed class ObserverQueue
{
    public const int Capacity = 250_000;
    private readonly Channel<string> channel = Channel.CreateBounded<string>(new BoundedChannelOptions(Capacity)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait
    });
    private long dropped;

    public long Dropped => Interlocked.Read(ref dropped);
    public ChannelReader<string> Reader => channel.Reader;

    public void Enqueue(string line)
    {
        if (!channel.Writer.TryWrite(line))
            Drop();
    }

    public void Drop() => Interlocked.Increment(ref dropped);
    public void Complete() => channel.Writer.TryComplete();
}

internal sealed class ObserverLog : IDisposable
{
    private static ObserverLog? current;
    private readonly ObserverQueue? queue;
    private readonly Task? worker;
    private volatile bool enabled = true;
    private string? fileName;
    private long records;

    public ObserverLog(string? path, string version)
    {
        var directory = path == null ? null : Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            var pending = new ObserverQueue();
            queue = pending;
            var sessionUtc = DateTimeOffset.UtcNow;
            worker = Task.Run(() => Drain(directory, version, pending, sessionUtc));
        }
        Volatile.Write(ref current, this);
    }

    public static bool Recording => Volatile.Read(ref current)?.Enabled == true;
    public bool Enabled { get => enabled; set => enabled = value; }
    public string? FileName => Volatile.Read(ref fileName);
    public long Dropped => queue?.Dropped ?? 0;
    public long Records => Interlocked.Read(ref records);

    public void Enqueue(string line) => queue?.Enqueue(line);

    public static void Write(string line)
    {
        if (Volatile.Read(ref current) is { Enabled: true } observer)
            observer.Enqueue(line);
    }

    public static long? Note(int kind, string? source = null, uint? row = null, uint? gameId = null,
        long? quantity = null, Guid? enemyTrack = null, ReadOnlySpan<int> parameters = default, uint? chain = null,
        byte? expLinkMethod = null, int? expLinkCandidates = null, long? ordinal = null, uint? nameId = null,
        uint? actualLevel = null, uint? effectiveLevel = null, bool? synced = null,
        bool unverified = false, KettleReadTrace? kettle = null)
    {
        if (Volatile.Read(ref current) is not { Enabled: true } observer)
            return null;

        try
        {
            var sequence = ObserverSeq.Next();
            Interlocked.Increment(ref observer.records);
            if (observer.queue != null)
                observer.Enqueue(ObserverLine.Record(ObserverEvent.Now(sequence), kind, source, row, gameId,
                    quantity, enemyTrack, parameters, chain, expLinkMethod, expLinkCandidates, nameId: nameId,
                    ordinal: ordinal, actualLevel: actualLevel, effectiveLevel: effectiveLevel, synced: synced,
                    unverified: unverified, kettle: kettle));
            return sequence;
        }
        catch (Exception)
        {
            observer.queue?.Drop();
            return null;
        }
    }

    public static Observation NoteObservation(Observation record)
    {
        if (record.Kind is not (ObservationKind.Loot or ObservationKind.Chain or ObservationKind.SelfDefeat or
            ObservationKind.ElementalExp or ObservationKind.ContainerOpened or ObservationKind.Death or
            ObservationKind.Treasure or ObservationKind.BunnyCoffer or ObservationKind.FateEnded or ObservationKind.FateReward))
            return record;

        if (Volatile.Read(ref current) is not { Enabled: true } observer)
            return record;

        try
        {
            var entry = ObserverSeq.Event();
            Interlocked.Increment(ref observer.records);
            observer.Enqueue(ObserverLine.Record(entry, (int)record.Kind, row: record.NoticeRow,
                gameId: record.GameId ?? record.ContainerItemId, quantity: (long?)record.Quantity ?? record.ExpAmount,
                enemyTrack: record.EnemyTrackId ?? record.DefeatTrackId, chain: record.ChainNumber,
                expLinkMethod: record.ExpLinkMethod, expLinkCandidates: record.ExpLinkCandidates, observed: record.ObservedAtMs,
                objectId: record.ObjectId, fate: record.FateRewardId, treasureKind: record.TreasureKind,
                chainEvent: record.ChainEvent, items: record.ReceivedItems, defeatBy: record.DefeatBy,
                nameId: record.ObserverNameId, ordinal: record.NoticeOrdinal, details: record));
            return record with { CaptureSeq = entry.Sequence };
        }
        catch (Exception)
        {
            observer.queue?.Drop();
            return record;
        }
    }

    public static void NoteResolve(Observation record)
    {
        if (Volatile.Read(ref current) is not { Enabled: true } observer)
            return;
        try
        {
            Interlocked.Increment(ref observer.records);
            observer.Enqueue(ObserverLine.Record(ObserverSeq.Event(), (int)ObservationKind.SelfDefeat, "resolve",
                enemyTrack: record.EnemyTrackId, nameId: record.ObserverNameId, ordinal: record.NoticeOrdinal, details: record));
        }
        catch (Exception)
        {
            observer.queue?.Drop();
        }
    }

    private async Task Drain(string directory, string version, ObserverQueue pending, DateTimeOffset sessionUtc)
    {
        var files = new ObserverFiles(directory, version, sessionUtc: sessionUtc);
        try
        {
            while (await pending.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                for (var i = 0; i < 512 && pending.Reader.TryRead(out var line); i++)
                {
                    try
                    {
                        if (!files.Write(DateTimeOffset.UtcNow, line))
                            pending.Drop();
                    }
                    catch (Exception)
                    {
                        pending.Drop();
                        CloseFiles(files);
                    }
                    Volatile.Write(ref fileName, files.FileName);
                }

                try
                {
                    files.Flush();
                }
                catch (Exception)
                {
                    CloseFiles(files);
                    Volatile.Write(ref fileName, files.FileName);
                }
            }
        }
        finally
        {
            CloseFiles(files);
        }
    }

    private static void CloseFiles(ObserverFiles files)
    {
        try
        {
            files.Dispose();
        }
        catch (Exception)
        {
            // Diagnostics are best effort when the local file is unavailable.
        }
    }

    public void Dispose()
    {
        Interlocked.CompareExchange(ref current, null, this);
        Enabled = false;
        queue?.Complete();
        worker?.GetAwaiter().GetResult();
    }
}
#endif
