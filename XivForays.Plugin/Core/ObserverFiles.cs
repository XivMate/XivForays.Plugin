#if XIVFORAYS_DEV
using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

// Owned by the background writer. Names use the load's UTC day, then a numeric segment.
internal sealed class ObserverFiles(string directory, string version,
    long fileCap = 1_000_000_000, long totalCap = 20_000_000_000, DateTimeOffset? sessionUtc = null,
    bool deleteOldest = true, string? headerNote = null) : IDisposable
{
    private static readonly Regex FilePattern = new(
        @"\Aobserver-(?<day>[0-9]{8})(?:\.(?<part>[1-9][0-9]*))?\.log(?:\.gz)?\z",
        RegexOptions.CultureInvariant);
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    internal long SessionId { get; } = CaptureKey.SessionId;

    private StreamWriter? writer;
    private string? openPath;
    private DateTimeOffset? started = sessionUtc;
    private int nextSegment;
    private long fileBytes;
    private long totalBytes;

    public string? FileName => Path.GetFileName(openPath);

    /// <summary>All files together reached the cap and none may be deleted, so writing has stopped.</summary>
    public bool Full { get; private set; }

    public static string Name(string day, int segment) =>
        segment == 0 ? $"observer-{day}.log" : string.Create(CultureInfo.InvariantCulture, $"observer-{day}.{segment}.log");

    public static bool IsObserverFile(string name) => Parse(name, out _, out _);

    private static bool Parse(string name, out string day, out int segment)
    {
        var match = FilePattern.Match(name);
        day = match.Groups["day"].Value;
        var part = match.Groups["part"];
        segment = 0;
        return match.Success && DateOnly.TryParseExact(day, "yyyyMMdd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _) && (!part.Success ||
            int.TryParse(part.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out segment));
    }

    public bool Write(DateTimeOffset utc, string line)
    {
        var bytes = Utf8.GetByteCount(line) + 1L;
        if (writer == null || fileBytes + bytes > fileCap)
        {
            started ??= utc;
            var day = started.Value.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var header = ObserverLine.Header(version, started.Value, SessionId) + headerNote;
            var headerBytes = Utf8.GetByteCount(header) + 1L;
            if (bytes + headerBytes > Math.Min(fileCap, totalCap))
                return false;

            Close();
            Directory.CreateDirectory(directory);
            var files = ListFiles();
            var last = files.LastOrDefault(f => f.Day == day);
            var segment = last.Info == null ? nextSegment : Math.Max(nextSegment, checked(last.Segment + 1));
            var path = Path.Combine(directory, Name(day, segment));
            if (!MakeRoom(files, path, bytes + headerBytes))
                return false;

            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            writer = new StreamWriter(stream, Utf8, bufferSize: 16 * 1024) { NewLine = "\n" };
            openPath = path;
            nextSegment = checked(segment + 1);
            writer.WriteLine(header);
            fileBytes = headerBytes;
            totalBytes += headerBytes;
        }
        else if (totalBytes + bytes > totalCap)
        {
            writer.Flush();
            if (!MakeRoom(ListFiles(), openPath!, bytes))
                return false;
        }

        writer.WriteLine(line);
        fileBytes += bytes;
        totalBytes += bytes;
        return true;
    }

    private (FileInfo Info, string Day, int Segment)[] ListFiles() =>
        Directory.EnumerateFiles(directory, "observer-*.log*")
            .Select(path => new FileInfo(path))
            .Select(info => (Info: info, Matches: Parse(info.Name, out var day, out var segment), Day: day, Segment: segment))
            .Where(f => f.Matches && (f.Info.Attributes & FileAttributes.ReparsePoint) == 0)
            .OrderBy(f => f.Day, StringComparer.Ordinal).ThenBy(f => f.Segment)
            .ThenBy(f => f.Info.Name, StringComparer.Ordinal)
            .Select(f => (f.Info, f.Day, f.Segment)).ToArray();

    private bool MakeRoom((FileInfo Info, string Day, int Segment)[] files, string keep, long additional)
    {
        totalBytes = files.Sum(f => f.Info.Length);
        if (!deleteOldest)
            return !(Full = totalBytes + additional > totalCap);
        foreach (var file in files)
        {
            if (totalBytes + additional <= totalCap)
                break;
            if (string.Equals(file.Info.FullName, keep, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var length = file.Info.Length;
                File.Delete(file.Info.FullName);
                totalBytes -= length;
            }
            catch (Exception)
            {
                // Keep accounting for files that could not be removed.
            }
        }
        return totalBytes + additional <= totalCap;
    }

    public void Flush() => writer?.Flush();

    public void Close()
    {
        var old = writer;
        var path = openPath;
        writer = null;
        openPath = null;
        old?.Dispose();
        if (path != null)
            Compress(path);
    }

    private static void Compress(string path)
    {
        var archive = path + ".gz";
        var temporary = archive + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // FileShare.Read protects the source from retention while it is being compressed.
            using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var gzip = new GZipStream(target, CompressionLevel.Fastest))
                    source.CopyTo(gzip);
                File.Move(temporary, archive);
            }

            // Keep the completed archive protected until the original has been removed.
            using var published = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read);
            File.Delete(path);
        }
        catch (Exception)
        {
            // An unsuccessful compression leaves the original readable.
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception)
            {
                // Retention and readers ignore incomplete files.
            }
        }
    }

    public void Dispose() => Close();
}
#endif
