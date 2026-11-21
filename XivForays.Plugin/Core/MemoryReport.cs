using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>One reading of this process's memory (bytes). Native is what the game process holds beyond the .NET runtime.</summary>
internal sealed record MemorySample(long ManagedLive, long ManagedHeap, long ManagedCommitted, long LargeObjectHeap, long Fragmented,
    long Private, long WorkingSet, int Threads, int Handles, long Gen0Collections, long Gen2Collections)
{
    /// <summary>Private bytes minus the runtime's committed managed memory: game, graphics driver and any native buffers.</summary>
    public long NativeEstimate => Math.Max(0, Private - ManagedCommitted);

    public static MemorySample Read()
    {
        var info = GC.GetGCMemoryInfo();
        var loh = info.GenerationInfo.Length > 3 ? info.GenerationInfo[3].SizeAfterBytes : 0;
        using var process = Process.GetCurrentProcess();
        return new MemorySample(GC.GetTotalMemory(false), info.HeapSizeBytes, info.TotalCommittedBytes, loh, info.FragmentedBytes,
            process.PrivateMemorySize64, process.WorkingSet64, process.Threads.Count, process.HandleCount,
            GC.CollectionCount(0), GC.CollectionCount(2));
    }
}

/// <summary>
/// Job 1756M: the plugin logs its own memory every 10 minutes, so a growing plugin shows up in dalamud.log without a
/// debugger. Managed numbers are the whole Dalamud runtime (every plugin shares one GC heap); Native is private bytes minus
/// the managed commit. Runs on its own worker (a PeriodicTimer task), never on the framework thread; stopped by Dispose.
/// </summary>
internal sealed class MemoryReport(string plugin, Action<string> write, Func<string>? extra = null, Func<MemorySample>? read = null) : IDisposable
{
    public const long IntervalMs = 10 * 60 * 1000;
    private readonly Func<MemorySample> reader = read ?? MemorySample.Read;
    private readonly CancellationTokenSource cancel = new();
    private MemorySample? first;
    private Task? worker;

    public int Lines { get; private set; }

    /// <summary>Writes one line now, then one every <paramref name="intervalMs"/>.</summary>
    public void Start(long intervalMs = IntervalMs)
    {
        worker ??= Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(intervalMs));
            try
            {
                do
                {
                    try { Report(); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { write($"[memory] {plugin}: self-report failed: {ex.GetType().Name}"); }
                } while (await timer.WaitForNextTickAsync(cancel.Token));
            }
            catch (OperationCanceledException) { }
        });
    }

    /// <summary>Takes one reading and writes the line (also used by tests).</summary>
    public string Report()
    {
        var s = reader();
        first ??= s;
        var line = Format(plugin, s, first, extra?.Invoke());
        Lines++;
        write(line);
        return line;
    }

    public void Dispose()
    {
        cancel.Cancel();
        try { worker?.Wait(1000); } catch (AggregateException) { }
        cancel.Dispose();
    }

    internal static string Format(string plugin, MemorySample s, MemorySample start, string? extra)
    {
        static string Mb(long b) => (b / 1048576.0).ToString("0", CultureInfo.InvariantCulture);
        static string Delta(long now, long then) => ((now - then) / 1048576.0).ToString("+0;-0;0", CultureInfo.InvariantCulture);
        return $"[memory] {plugin} self-report: managed live {Mb(s.ManagedLive)} MB, heap {Mb(s.ManagedHeap)} MB, committed {Mb(s.ManagedCommitted)} MB " +
               $"(large objects {Mb(s.LargeObjectHeap)} MB, fragmented {Mb(s.Fragmented)} MB, GCs gen0 {s.Gen0Collections} gen2 {s.Gen2Collections}); " +
               $"native estimate {Mb(s.NativeEstimate)} MB; process private {Mb(s.Private)} MB ({Delta(s.Private, start.Private)} since first report), " +
               $"working set {Mb(s.WorkingSet)} MB, {s.Threads} threads, {s.Handles} handles" + (string.IsNullOrEmpty(extra) ? "" : "; " + extra);
    }
}
