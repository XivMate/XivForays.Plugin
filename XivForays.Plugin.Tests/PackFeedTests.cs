#if XIVFORAYS_ROUTE
using System.Text;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>The same list from the server: prepared, and used by nothing yet.</summary>
public class PackFeedTests
{
    private sealed class Server : ICoverageFetcher
    {
        public readonly List<(string Url, string? ETag)> Asked = [];
        public Func<CoverageResponse> Answer = () => new CoverageResponse(404, null, null, null);

        public Task<CoverageResponse> Get(string url, string? etag, string? lastModified, CancellationToken token)
        {
            Asked.Add((url, etag));
            return Task.FromResult(Answer());
        }
    }

    [Fact]
    public void AFailureKeepsTheLastGoodListAndIsNotRepeatedAtOnce()
    {
        var server = new Server { Answer = () => new CoverageResponse(200, Encoding.UTF8.GetBytes(HudPackTests.Json("{\"id\":7}")), "a", null) };
        var feed = new PackFeed(server, "https://example.invalid/");
        void Round(long now, uint zone = 920)
        {
            feed.Tick(now, zone);
            feed.WaitForCompletion(5000);
            feed.Tick(now + 1, zone);
        }

        Round(1000);
        Assert.Equal(7u, Assert.Single(feed.Pack!.Enemies).Key);
        Assert.Equal("https://example.invalid/pack-bozja.json", server.Asked[0].Url);
        server.Answer = () => new CoverageResponse(200, "{"u8.ToArray(), "b", null);
        Round(1000 + CoverageFeed.PollMs);
        Assert.NotNull(feed.Pack);
        server.Answer = () => new CoverageResponse(500, null, null, null);
        Round(1000 + 2 * CoverageFeed.PollMs);
        Assert.NotNull(feed.Pack);
        Assert.Equal([null, "a", "a"], server.Asked.Select(a => a.ETag)); // A broken file's tag is not remembered.
        Round(2000 + 2 * CoverageFeed.PollMs);
        Assert.Equal(3, server.Asked.Count);
        Round(3000 + 2 * CoverageFeed.PollMs, 975);
        Assert.Null(feed.Pack); // Never another zone's.
    }

    [Fact]
    public void NothingInThePluginAsksTheServerForTheList()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "XivForays.Plugin.sln")))
            folder = folder.Parent!;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(folder.FullName, "XivForays.Plugin"), "*.cs", SearchOption.AllDirectories))
            if (Path.GetFileName(file) != "PackFeed.cs" && !file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
                Assert.DoesNotContain("PackFeed", File.ReadAllText(file));
    }
}
#endif
