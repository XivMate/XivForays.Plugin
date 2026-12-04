using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using static XivMate.DataGathering.Forays.Dalamud.Core.LootPairing;

namespace XivForays.Plugin.Tests;

/// <summary>The loot pairing of the structured row and the English chat fallback (job 0056C review): by visit, item, quantity and time.</summary>
public class LootPairingTests
{
    private static readonly Guid Visit = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private const long M0 = 1_000_000;

    [Fact]
    public void StructuredFirstThenFallbackIsOneRecord()
    {
        var p = new LootPairing();
        Assert.True(p.Records(Route.Structured, Visit, 5000, 2, M0));
        Assert.False(p.Records(Route.Fallback, Visit, 5000, 2, M0 + 5));
        Assert.Equal(0, p.Count);
    }

    [Fact]
    public void FallbackFirstThenStructuredIsOneRecord()
    {
        var p = new LootPairing();
        Assert.True(p.Records(Route.Fallback, Visit, 5000, 2, M0));
        Assert.False(p.Records(Route.Structured, Visit, 5000, 2, M0 + 5));
        Assert.Equal(0, p.Count);
    }

    [Theory]
    [InlineData(new[] { 1, 2, 1, 2 })] // S F S F
    [InlineData(new[] { 2, 1, 2, 1 })] // F S F S
    [InlineData(new[] { 1, 1, 2, 2 })] // S S F F
    [InlineData(new[] { 2, 2, 1, 1 })] // F F S S
    public void TwoIdenticalDropsInARowAreTwoRecordsInAnyOrder(int[] order)
    {
        var p = new LootPairing();
        var records = order.Select((path, i) => p.Records((Route)path, Visit, 5000, 1, M0 + i)).Count(r => r);
        Assert.Equal(2, records);
        Assert.Equal(0, p.Count);
    }

    [Fact]
    public void AnotherItemIsNeverSuppressed()
    {
        var p = new LootPairing();
        Assert.True(p.Records(Route.Structured, Visit, 5000, 1, M0));
        // The fallback line of a different drop (only that path saw it) still records.
        Assert.True(p.Records(Route.Fallback, Visit, 6000, 1, M0 + 5));
        Assert.True(p.Records(Route.Fallback, Visit, 5000, 3, M0 + 6)); // same item, other quantity
        Assert.True(p.Records(Route.Fallback, Guid.NewGuid(), 5000, 1, M0 + 7)); // other visit
        Assert.False(p.Records(Route.Fallback, Visit, 5000, 1, M0 + 8)); // the real pair
    }

    [Fact]
    public void AnUnreadFallbackQuantityPairsWithAnyQuantity()
    {
        var p = new LootPairing();
        Assert.True(p.Records(Route.Structured, Visit, 5000, 4, M0));
        Assert.False(p.Records(Route.Fallback, Visit, 5000, null, M0 + 5));
    }

    [Fact]
    public void HqOffsetIsIgnoredForThePair()
    {
        var p = new LootPairing();
        Assert.True(p.Records(Route.Structured, Visit, 1_005_000, 1, M0));
        Assert.False(p.Records(Route.Fallback, Visit, 5000, 1, M0 + 5));
    }

    [Fact]
    public void TokensExpireOnTheMonotonicClock()
    {
        var p = new LootPairing();
        Assert.True(p.Records(Route.Structured, Visit, 5000, 1, M0));
        Assert.True(p.Records(Route.Fallback, Visit, 5000, 1, M0 + LootPairing.TokenMs + 1));
    }

    [Fact]
    public void TokensAreCappedPerPath()
    {
        var p = new LootPairing();
        for (var i = 0; i < LootPairing.MaxTokens + 20; i++)
            p.Records(Route.Structured, Visit, (uint)(5000 + i), 1, M0);
        Assert.Equal(LootPairing.MaxTokens, p.Count);
    }
}
