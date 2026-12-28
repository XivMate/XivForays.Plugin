using System.Text;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>What the zone's list can set: how often the files are asked for, and where enemies give up.</summary>
public class PaceAndLeashTests
{
    private static HudPack Pack(string more)
    {
        var text = $$"""{"format":1,"territoryId":{{ForayZones.SouthHorn}},"asOf":"2026-12-28T10:00:00Z","kinds":{},"enemies":[]{{more}}}""";
        var pack = HudPack.Read(Encoding.UTF8.GetBytes(text), ForayZones.SouthHorn, out var error);
        Assert.Equal("", error);
        return pack!;
    }

    [Theory]
    [InlineData("", 60_000)]
    [InlineData(",\"pollSeconds\":180", 180_000)]
    [InlineData(",\"pollSeconds\":5", 30_000)]
    [InlineData(",\"pollSeconds\":99999", 600_000)]
    [InlineData(",\"pollSeconds\":\"90\"", 60_000)]
    [InlineData(",\"pollSeconds\":null", 60_000)]
    public void TheListSetsThePaceWithinBounds(string more, long ms) => Assert.Equal(ms, Pack(more).PollMs);

    [Theory]
    [InlineData("")]
    [InlineData(",\"leash\":5")]
    [InlineData(",\"leash\":{}")]
    [InlineData(",\"leash\":{\"v\":2,\"rules\":[]}")]
    [InlineData(",\"leash\":{\"v\":1,\"rules\":[{\"yalms\":\"far\"}]}")]
    [InlineData(",\"leash\":{\"v\":1,\"rules\":[{\"ids\":[\"a\"],\"yalms\":50}]}")]
    [InlineData(",\"leash\":{\"v\":1,\"rules\":[],\"areas\":[{\"x\":1}]}")]
    public void ABlockThatCanNotBeReadIsIgnoredAndTheListStays(string more) => Assert.Null(Pack(more).Leash);

    [Fact]
    public void TheFirstRuleThatFitsCountsAndTheRestFallsBack()
    {
        var leash = Pack(",\"leash\":{\"v\":1,\"rules\":[{\"ids\":[7],\"yalms\":\"none\"},{\"ids\":[8],\"yalms\":5},{\"from\":3,\"yalms\":1000}," +
            "{\"from\":1,\"to\":2,\"yalms\":50,\"close\":30,\"about\":38}]}").Leash!;
        Assert.False(leash.Of(7, 10)!.Value.Shown);
        Assert.Equal(LeashRules.LeastYalms, leash.Of(8, 10)!.Value.Limit);
        Assert.Equal(LeashRules.MostYalms, leash.Of(9, 3)!.Value.Limit);
        Assert.Equal(new TetherRule(50, 30, 38, true), leash.Of(9, 2));
        Assert.Null(leash.Of(9, 0)); // No level known: the plugin's table.
        Assert.Null(leash.TurnsBackSooner(9, 0, 0)); // No word on areas: the plugin's.
    }

    [Fact]
    public void AreasOfTheListTakeThePlaceOfThePlugins()
    {
        var leash = Pack(",\"leash\":{\"v\":1,\"rules\":[],\"areas\":[{\"x1\":0,\"z1\":0,\"x2\":10,\"z2\":10},{\"x\":100,\"z\":100,\"r\":5,\"id\":4}]}").Leash!;
        Assert.True(leash.TurnsBackSooner(1, 5, 5));
        Assert.True(leash.TurnsBackSooner(4, 103, 100));
        Assert.False(leash.TurnsBackSooner(1, 103, 100));
    }

    [Fact]
    public void TheHornKeepsItsDotsByThePaceInUse()
    {
        var feed = new CoverageFeed(new NoFetch(), null);
        Assert.Equal(120_000, feed.HornKeepMs);
        feed.PaceMs = 600_000;
        Assert.Equal(660_000, feed.HornKeepMs);
    }

    [Fact]
    public void TheLineIsSwitchedOnInEveryBuild()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "XivForays.Plugin.sln")))
            folder = folder.Parent!;
        var lines = File.ReadAllLines(Path.Combine(folder.FullName, "XivForays.Plugin", "Services", "CollectorOverlayService.Hud.cs"));
        var depth = 0;
        var found = 0;
        foreach (var line in lines.Select(l => l.Trim()))
        {
            if (line.StartsWith("#if", StringComparison.Ordinal))
                depth++;
            else if (line.StartsWith("#endif", StringComparison.Ordinal))
                depth--;
            else if (line.StartsWith("tetherOn =", StringComparison.Ordinal) && depth == 0)
                found++;
        }

        Assert.Equal(1, found);
    }

    private sealed class NoFetch : ICoverageFetcher
    {
        public Task<CoverageResponse> Get(string url, string? etag, string? lastModified, CancellationToken cancellationToken) =>
            Task.FromResult(default(CoverageResponse));
    }
}
