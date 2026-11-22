using System;
using System.Collections.Concurrent;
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
    private static readonly ConcurrentQueue<(string Path, string Text)> Queue = new();
    private static readonly object Gate = new();
    private static bool draining;

    public static void Append(string path, string text)
    {
        lock (Gate)
        {
            Queue.Enqueue((path, text));
            if (draining)
                return;
            draining = true;
        }

        Task.Run(Drain);
    }

    private static void Drain()
    {
        while (true)
        {
            (string Path, string Text) job;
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
                File.AppendAllText(job.Path, job.Text);
            }
            catch (Exception)
            {
                // The local file is a convenience; never let it break recording.
            }
        }
    }

    /// <summary>Waits until everything queued so far is written (tests).</summary>
    public static bool Flush(int timeoutMs = 3000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < until)
        {
            lock (Gate)
                if (!draining && Queue.IsEmpty)
                    return true;
            Thread.Sleep(5);
        }

        return false;
    }
}
