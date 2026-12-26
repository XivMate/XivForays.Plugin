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
    [InlineData(5f, 9.75f)]
    [InlineData(21f, 9.56f)]
    [InlineData(43f, 7.18f)]
    [InlineData(100f, 7f)]
    [InlineData(150f, 7f)]
    public void SignGetsSmallerWithDistance(float yalms, float half)
    {
        Assert.Equal(half, HudScale.Half(Full, HudScale.Start, yalms), 1);
    }

    [Fact]
    public void TextNeverGetsUnderAReadableSize()
    {
        foreach (var scale in new[] { 0f, HudScale.Small, HudScale.Start, HudScale.Large, float.NaN })
            for (var yalms = 0f; yalms <= 200f; yalms += 1f)
                Assert.True(HudScale.Font(HudScale.Half(Full, scale, yalms)) >= 13f);
    }

    [Theory]
    [InlineData(20f, 46f)]
    [InlineData(40f, 36f)]
    [InlineData(60f, 34f)]
    public void TwoSignsSideBySideStayNarrow(float yalms, float widest)
    {
        Assert.True(HudScale.Width(HudScale.Half(Full, HudScale.Start, yalms), 2) <= widest);
    }

    private static int[] Shown(NearestChoice choice, int limit, float player, params float[] places)
    {
        choice.Begin();
        for (var i = 0; i < places.Length; i++)
            choice.Add(i, i, Math.Abs(places[i] - player));
        choice.Take(limit);
        return Enumerable.Range(0, places.Length).Where(choice.Has).ToArray();
    }

    [Fact]
    public void TheMapShowsTheNearestMarkersAndFollowsThePlayer()
    {
        var choice = new NearestChoice();
        Assert.Equal([1, 2], Shown(choice, 2, 0, 500, 10, 40, 900));
        Assert.Equal([0, 3], Shown(choice, 2, 700, 500, 10, 40, 900));
        Assert.Equal([0, 1, 2, 3], Shown(choice, 50, 700, 500, 10, 40, 900));
    }

    [Fact]
    public void AShownMarkerStaysUntilAnotherIsClearlyNearer()
    {
        var choice = new NearestChoice();
        Assert.Equal([0], Shown(choice, 1, 45, 0, 100));
        foreach (var player in new[] { 52f, 48f, 55f, 49f, 57f })
            Assert.Equal([0], Shown(choice, 1, player, 0, 100));
        Assert.Equal([1], Shown(choice, 1, 60, 0, 100));
        Assert.Equal([1], Shown(choice, 1, 45, 0, 100));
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
