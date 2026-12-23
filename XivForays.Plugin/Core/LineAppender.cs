#if XIVFORAYS_DEV
using System;
using System.Text;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Appends text to local files on a worker thread so the framework thread never waits on the disk (a virus scanner or a
/// sync folder can stall a write for tens of milliseconds). Order is kept; a failed write is dropped, like before.
/// </summary>
internal static class LineAppender
{
    private const long FileLimit = 10_000_000;
    internal const int Capacity = 4096;
    internal static BufferWarnings? Warnings { get; set; }
    internal readonly record struct Line(string Path, string Text, string Header);
    private static readonly Queue<Line> Queue = new();
    private static readonly object Gate = new();
    private static bool draining;

    // Called under Gate. The in-flight write is independent of the waiting lines.
    internal static bool Enqueue(Queue<Line> queue, Line line)
    {
        var full = queue.Count >= Capacity;
        if (full)
            queue.Dequeue();
        queue.Enqueue(line);
        return full;
    }

    public static void Append(string path, string text, string header = "")
    {
        bool dropped, start;
        lock (Gate)
        {
            dropped = Enqueue(Queue, new Line(path, text, header));
            start = !draining;
            draining = true;
        }

        if (start)
            Task.Run(Drain);
        if (dropped)
            Warnings?.Dropped("the diagnostic log queue");
    }

    private static void Drain()
    {
        while (true)
        {
            Line job;
            lock (Gate)
            {
                if (!Queue.TryDequeue(out job))
                {
                    draining = false;
                    return;
                }
            }

            try
            {
                Write(job.Path, job.Text, job.Header);
            }
            catch (Exception)
            {
                // The local file is a convenience; never let it break recording.
            }
        }
    }

    // Single writer. Keep one previous segment and repeat the CSV header on rotation.
    internal static void Write(string path, string text, string header, long limit = FileLimit)
    {
        var bytes = Encoding.UTF8.GetByteCount(text);
        if (bytes + Encoding.UTF8.GetByteCount(header) > limit)
            return;
        var file = new FileInfo(path);
        var empty = !file.Exists || file.Length == 0;
        if (!empty && file.Length + bytes > limit)
        {
            File.Move(path, path + ".1", overwrite: true);
            empty = true;
        }
        File.AppendAllText(path, empty ? header + text : text);
    }

    /// <summary>Waits until everything queued so far is written (tests).</summary>
    public static bool Flush(int timeoutMs = 3000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < until)
        {
            lock (Gate)
                if (!draining && Queue.Count == 0)
                    return true;
            Thread.Sleep(5);
        }

        return false;
    }
}
#endif
