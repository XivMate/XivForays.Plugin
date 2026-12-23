using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class CaptureRevision17Tests
{
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);

    private static Observation Notice(ObservationKind kind, long at, long ordinal, uint territory = ForayZones.BozjanSouthernFront) =>
        new() { Kind = kind, VisitId = Visit, TerritoryId = territory, ObservedAtMs = at, NoticeOrdinal = ordinal };

    private static Guid Track(uint number) => new((int)number, 0, 0, new byte[8]);

    private static Observation Defeat(long at, long ordinal, uint number, uint territory = ForayZones.BozjanSouthernFront) =>
        Notice(ObservationKind.SelfDefeat, at, ordinal, territory) with
        {
            GameId = 1, DefeatBy = (byte)ObjectCategory.Self, EnemyTrackId = Track(number), ChainNumber = number - 1
        };

    [Theory]
    [InlineData(ForayZones.BozjanSouthernFront, DropLinker.MaxDefeatAgeMs + 150, 8)]
    [InlineData(ForayZones.EurekaPyros, 150L, 0)]
    public void TenKillReplayKeepsTheOriginalLootLinkRules(uint territory, long separateKillGap, int linkedCount)
    {
        var linker = new DropLinker();
        var receiverChain = new ChainNow();
        var records = new List<Observation>();
        long at = 10_000;
        long ordinal = 0;

        void Receipt(uint kill, long receivedAt)
        {
            var chain = receiverChain.At(Visit, true, receivedAt);
            linker.Loot(Notice(ObservationKind.Loot, receivedAt, ++ordinal, territory) with
            {
                GameId = 2, Quantity = kill < 10 ? 5u : 10u, ChainNumber = chain.Number, ChainAgeMs = chain.AgeMs
            }, null, records.Add);
        }

        for (uint kill = 1; kill <= 10; kill++)
        {
            linker.Defeat(Defeat(at, ++ordinal, kill, territory), null, (d, _, _, _) => d, records.Add);
            linker.Chain(Notice(ObservationKind.Chain, at + 20, ++ordinal, territory) with { ChainNumber = kill },
                records.Add);
            receiverChain.Note(Visit, kill, at + 20);

            if (kill == 10)
                Receipt(9, at + 70);
            if (kill != 9)
                Receipt(kill, at + 100);
            // In the first replay, isolate the first eight matches and leave the last two defeats competing.
            at += kill == 9 ? 150 : separateKillGap;
        }

        var chains = records.Where(r => r.Kind == ObservationKind.Chain).ToArray();
        Assert.Equal(10, chains.Length);
        var loot = records.Where(r => r.Kind == ObservationKind.Loot).ToArray();
        Assert.Equal(10, loot.Length);
        Assert.Equal(linkedCount, loot.Count(r => r.DefeatTrackId.HasValue));
        for (var i = 0; i < loot.Length; i++)
        {
            var kill = (uint)i + 1;
            var chain = chains[i];
            var receipt = loot[i];
            Assert.Equal(kill, chain.ChainNumber);
            Assert.Equal(Track(kill), chain.DefeatTrackId);
            Assert.Null(chain.LootKillChainNumber);
            Assert.Null(chain.LootChainTierCrossed);
            Assert.Equal(kill == 9 ? 10u : kill, receipt.ChainNumber);
            Assert.Equal(kill < 10 ? 5u : 10u, receipt.Quantity);

            if (i < linkedCount)
            {
                Assert.Equal(chain.DefeatTrackId, receipt.DefeatTrackId);
                Assert.Equal(chain.ChainNumber, receipt.LootKillChainNumber);
                Assert.Equal(receipt.LootKillChainNumber < 10 ? 5u : 10u, receipt.Quantity);
                Assert.Null(receipt.LootChainTierCrossed);
            }
            else
            {
                Assert.Null(receipt.DefeatTrackId);
                Assert.Null(receipt.LootKillChainNumber);
                Assert.Null(receipt.LootChainTierCrossed);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LinkedReceiptUsesThePairedChainWhenTheReceiverHasReachedTheNextTier(bool held)
    {
        const long at = 10_000;
        var linker = new DropLinker();
        var records = new List<Observation>();
        DropLinker.Resolver resolve = (defeat, _, _, now) => !held || now >= at + 300 ? defeat : null;
        linker.Chain(Notice(ObservationKind.Chain, at - 150, 1) with { ChainNumber = 8 }, records.Add);
        linker.Defeat(Defeat(at, 2, 9), null, resolve, records.Add);
        linker.Chain(Notice(ObservationKind.Chain, at + 30, 3) with { ChainNumber = 9 }, records.Add);
        // The next chain notice advances the receiver's chain without a second local defeat candidate.
        linker.Chain(Notice(ObservationKind.Chain, at + 150, 4) with { ChainNumber = 10 }, records.Add);
        linker.Loot(Notice(ObservationKind.Loot, at + 200, 5) with { ChainNumber = 10, ChainAgeMs = 50, Quantity = 5 },
            null, records.Add);
        if (held)
        {
            Assert.DoesNotContain(records, r => r.Kind == ObservationKind.Loot);
            linker.Tick(at + 300, resolve, records.Add);
        }

        var chain = Assert.Single(records, r => r.Kind == ObservationKind.Chain && r.DefeatTrackId.HasValue);
        var receipt = Assert.Single(records, r => r.Kind == ObservationKind.Loot);
        Assert.Equal(chain.DefeatTrackId, receipt.DefeatTrackId);
        Assert.Equal(9u, receipt.LootKillChainNumber);
        Assert.Equal(true, receipt.LootChainTierCrossed);
        Assert.Equal(10u, receipt.ChainNumber);
        Assert.Equal(50u, receipt.ChainAgeMs);
        Assert.Equal(5u, receipt.Quantity);
        Assert.Equal(at + 200, receipt.ObservedAtMs);
        using var json = JsonSerializer.SerializeToDocument(receipt, ObservationJson.Options);
        Assert.Equal(9u, json.RootElement.GetProperty("lootKillChainNumber").GetUInt32());
        Assert.True(json.RootElement.GetProperty("lootChainTierCrossed").GetBoolean());
    }

    [Fact]
    public void LinkedTenthKillKeepsTheHigherQuantityAndOmitsTheCrossingFlag()
    {
        var linker = new DropLinker();
        var records = new List<Observation>();
        linker.Chain(Notice(ObservationKind.Chain, 850, 1) with { ChainNumber = 9 }, records.Add);
        linker.Defeat(Defeat(1000, 2, 10), null, (d, _, _, _) => d, records.Add);
        linker.Chain(Notice(ObservationKind.Chain, 1030, 3) with { ChainNumber = 10 }, records.Add);
        linker.Loot(Notice(ObservationKind.Loot, 1200, 4) with { ChainNumber = 10, Quantity = 10 }, null, records.Add);

        var receipt = Assert.Single(records, r => r.Kind == ObservationKind.Loot);
        Assert.Equal(Track(10), receipt.DefeatTrackId);
        Assert.Equal(10u, receipt.Quantity);
        using var json = JsonSerializer.SerializeToDocument(receipt, ObservationJson.Options);
        Assert.Equal(10u, json.RootElement.GetProperty("lootKillChainNumber").GetUInt32());
        Assert.False(json.RootElement.TryGetProperty("lootChainTierCrossed", out _));
    }

    [Fact]
    public void UnsettledChainNoticeUsesTheDefeatSample()
    {
        var linker = new DropLinker();
        var records = new List<Observation>();
        linker.Defeat(Defeat(1000, 1, 19) with { ChainNumber = null }, null, (d, _, _, _) => d, records.Add,
            defeatChainNumber: 19);
        linker.Chain(Notice(ObservationKind.Chain, 1030, 2) with { ChainNumber = 20 }, records.Add);
        linker.Loot(Notice(ObservationKind.Loot, 1200, 3) with { ChainNumber = 20 }, null, records.Add);

        Assert.Null(records[0].ChainNumber);
        Assert.Null(records[1].DefeatTrackId);
        Assert.Equal(19u, records[2].LootKillChainNumber);
        Assert.Equal(true, records[2].LootChainTierCrossed);
    }

    [Fact]
    public void HeldReceiptWithNoEnemyTrackOmitsBothFieldsFromJson()
    {
        var linker = new DropLinker();
        var records = new List<Observation>();
        static Observation? Unresolved(Observation defeat, uint? _, bool final, long now) => null;
        linker.Defeat(Defeat(1000, 1, 9) with { EnemyTrackId = null }, null, Unresolved, records.Add);
        linker.Loot(Notice(ObservationKind.Loot, 1200, 2) with { ChainNumber = 10 }, null, records.Add);
        linker.Tick(1000 + DropLinker.ResolveMs, Unresolved, records.Add);

        var receipt = Assert.Single(records, r => r.Kind == ObservationKind.Loot);
        Assert.Null(receipt.DefeatTrackId);
        using var json = JsonSerializer.SerializeToDocument(receipt, ObservationJson.Options);
        Assert.False(json.RootElement.TryGetProperty("lootKillChainNumber", out _));
        Assert.False(json.RootElement.TryGetProperty("lootChainTierCrossed", out _));
    }

    [Theory]
    [InlineData(9u, 10u, true)]
    [InlineData(19u, 20u, true)]
    [InlineData(29u, 30u, true)]
    [InlineData(30u, 29u, true)]
    [InlineData(0u, 9u, null)]
    [InlineData(10u, 19u, null)]
    [InlineData(20u, 29u, null)]
    [InlineData(30u, 31u, null)]
    [InlineData(30u, uint.MaxValue, null)]
    [InlineData(null, 10u, null)]
    [InlineData(9u, null, null)]
    [InlineData(null, null, null)]
    public void OnlyKnownDifferentTiersCross(uint? killChain, uint? receiptChain, bool? crossed) =>
        Assert.Equal(crossed, LootChainTiers.Crossed(killChain, receiptChain));
}
