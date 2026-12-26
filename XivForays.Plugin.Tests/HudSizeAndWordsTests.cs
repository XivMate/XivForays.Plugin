using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class HudSizeAndWordsTests
{
    private const float Full = 13f;

    [Theory]
    [InlineData(5f, 10.4f)]
    [InlineData(21f, 10.2f)]
    [InlineData(43f, 7.7f)]
    [InlineData(100f, 7.7f)]
    [InlineData(150f, 7.7f)]
    public void SignGetsSmallerWithDistance(float yalms, float half)
    {
        Assert.Equal(half, HudScale.Half(Full, HudScale.Start, yalms), 1);
    }

    [Fact]
    public void TextNeverGetsUnderAReadableSize()
    {
        foreach (var scale in new[] { 0f, HudScale.Small, HudScale.Start, HudScale.Large, float.NaN })
            for (var yalms = 0f; yalms <= 200f; yalms += 1f)
                Assert.True(HudScale.Half(Full, scale, yalms) * HudScale.FontPerHalf >= 13f);
    }

    [Fact]
    public void AnOlderMapSizeLeavesTheSignsInTheGameAlone()
    {
        var configuration = new XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration { OverlayMarkerScale = 1.2f };
        Assert.Equal(HudScale.Start, configuration.OverlayFeatures.SignScale);
        Assert.Equal(1.2f, configuration.OverlayFeatures.MarkerScale);
    }

    // "back" for anything but a respawn.
    private static readonly string[] OtherBacks =
        ["the server is back", "when it is back.\" + Closing", "turn one back on", "Back one"];

    [Fact]
    public void NoVisibleTextSaysBackForARespawn()
    {
        var root = Root();
        var literal = new Regex("\"(?:[^\"\\\\]|\\\\.)*\"");
        var back = new Regex(@"\bback\b", RegexOptions.IgnoreCase);
        var found = Directory.EnumerateFiles(Path.Combine(root, "XivForays.Plugin"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .SelectMany(f => File.ReadLines(f)
                .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                .Where(line => literal.Matches(line).Any(m => back.IsMatch(m.Value)))
                .Where(line => !OtherBacks.Any(o => line.Contains(o, StringComparison.Ordinal)))
                .Select(line => Path.GetFileName(f) + ": " + line.Trim()));
        Assert.Empty(found);
    }

    [Fact]
    public void NoHelpTextSaysBackForARespawn()
    {
        var root = Root();
        var respawn = new Regex(@"\b(comes?|coming|are|is) back\b(?! on)|\bback (in|at|by|soon|now|\d)", RegexOptions.IgnoreCase);
        var found = new[] { "README.md", "CHANGELOG.md", "docs/SIGNS.md" }
            .SelectMany(f => File.ReadLines(Path.Combine(root, f))
                .Where(line => !line.Contains("server is back", StringComparison.Ordinal) && respawn.IsMatch(line))
                .Select(line => f + ": " + line));
        Assert.Empty(found);
    }

    private static string Root([CallerFilePath] string path = "") => Path.GetDirectoryName(Path.GetDirectoryName(path))!;
}
