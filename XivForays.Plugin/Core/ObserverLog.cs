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
    public const int Capacity = 50_000;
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
            worker = Task.Run(() => Drain(directory, version, pending));
        }
        Volatile.Write(ref current, this);
    }

    public static bool Recording => Volatile.Read(ref current)?.Enabled == true;
    public bool Enabled { get => enabled; set => enabled = value; }
    public string? FileName => Volatile.Read(ref fileName);
    public long Dropped => queue?.Dropped ?? 0;
    public long Records => Interlocked.Read(ref records);

    public void Enqueue(string line) => queue?.Enqueue(line);

    public static long? Note(int kind, string? source = null, uint? row = null, uint? gameId = null,
        long? quantity = null, Guid? enemyTrack = null, ReadOnlySpan<int> parameters = default, uint? chain = null,
        byte? expLinkMethod = null, int? expLinkCandidates = null)
    {
        if (Volatile.Read(ref current) is not { Enabled: true } observer)
            return null;

        try
        {
            var sequence = ObserverSeq.Next();
            Interlocked.Increment(ref observer.records);
            if (observer.queue != null)
                observer.Enqueue(ObserverLine.Record(ObserverEvent.Now(sequence), kind, source, row, gameId,
                    quantity, enemyTrack, parameters, chain, expLinkMethod, expLinkCandidates));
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
            ObservationKind.ElementalExp or ObservationKind.ContainerOpened or ObservationKind.Death))
            return record;

        var sequence = Note((int)record.Kind, row: record.NoticeRow, gameId: record.GameId ?? record.ContainerItemId,
            quantity: (long?)record.Quantity ?? record.ExpAmount, enemyTrack: record.EnemyTrackId ?? record.DefeatTrackId,
            chain: record.ChainNumber, expLinkMethod: record.ExpLinkMethod, expLinkCandidates: record.ExpLinkCandidates);
        return sequence.HasValue ? record with { CaptureSeq = sequence } : record;
    }

    private async Task Drain(string directory, string version, ObserverQueue pending)
    {
        var files = new ObserverFiles(directory, version);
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
                        Volatile.Write(ref fileName, files.FileName);
                    }
                    catch (Exception)
                    {
                        pending.Drop();
                        CloseFiles(files);
                    }
                }

                try
                {
                    files.Flush();
                }
                catch (Exception)
                {
                    CloseFiles(files);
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
