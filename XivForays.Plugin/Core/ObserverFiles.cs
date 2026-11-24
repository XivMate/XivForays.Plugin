#if XIVFORAYS_DEV
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

// Owned by the writer. The rotation order is UTC file day, then segment number.
internal sealed class ObserverFiles(string directory, string version,
    long fileCap = 20_000_000, long totalCap = 100_000_000) : IDisposable
{
    private static readonly Regex FilePattern = new(
        @"\Aobserver-(?<day>[0-9]{8})(?:\.(?<part>[1-9][0-9]*))?\.log\z", RegexOptions.CultureInvariant);
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    private StreamWriter? writer;
    private string? openPath;
    private string? openDay;
    private long fileBytes;
    private long totalBytes;

    public string? FileName => Path.GetFileName(openPath);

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
        var day = utc.ToUniversalTime().ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var bytes = Utf8.GetByteCount(line) + 1L;
        if (writer == null || openDay != day || fileBytes + bytes > fileCap)
        {
            var header = ObserverLine.Header(version, utc);
            var headerBytes = Utf8.GetByteCount(header) + 1L;
            if (bytes + headerBytes > Math.Min(fileCap, totalCap))
                return false;

            Close();
            Directory.CreateDirectory(directory);
            var files = ListFiles();
            var last = files.LastOrDefault(f => f.Day == day);
            // A fresh writer can have a fresh sequence. Keep it in a separate segment.
            var segment = last.Info == null ? 0 : checked(last.Segment + 1);
            var path = Path.Combine(directory, Name(day, segment));
            if (!MakeRoom(files, path, bytes + headerBytes))
                return false;

            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            writer = new StreamWriter(stream, Utf8, bufferSize: 16 * 1024) { NewLine = "\n" };
            openPath = path;
            openDay = day;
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
        Directory.EnumerateFiles(directory, "observer-*.log")
            .Select(path => new FileInfo(path))
            .Select(info => (Info: info, Matches: Parse(info.Name, out var day, out var segment), Day: day, Segment: segment))
            .Where(f => f.Matches && (f.Info.Attributes & FileAttributes.ReparsePoint) == 0)
            .OrderBy(f => f.Day, StringComparer.Ordinal).ThenBy(f => f.Segment)
            .Select(f => (f.Info, f.Day, f.Segment)).ToArray();

    private bool MakeRoom((FileInfo Info, string Day, int Segment)[] files, string keep, long additional)
    {
        totalBytes = files.Sum(f => f.Info.Length);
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
        writer = null;
        openPath = null;
        openDay = null;
        old?.Dispose();
    }

    public void Dispose() => Close();
}
#endif
