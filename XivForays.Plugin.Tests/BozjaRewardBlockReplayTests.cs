using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Replays the 21 December 2026 23:14 to 23:25 observer blocks (Southern Front): offsets are the observer's wall
/// times relative to the reward notice. One record per item, credited to its critical engagement or skirmish,
/// never to an enemy, with the mettle gain row (log row 9635) on the first credited item.
/// </summary>
public sealed class BozjaRewardBlockReplayTests
{
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);
    private const long At = 100_000_000;

    private static BozjaPickups Route(List<Observation> sent, PacketLedger ledger)
    {
        ledger.EnsureScope(Visit, 920, 1);
        var route = new BozjaPickups(o => sent.Add(PacketStamp.AtEnqueue(o, ledger.PathState, ledger.Why)));
        route.Follow(Visit, 1, At - 2_000_000);
        return route;
    }

    // The line clock moves in steps of at most 100 ms, as it does live; a longer jump counts as a stall.
    private static long clock = 0;
    private static void Step(BozjaPickups route, long to)
    {
        for (var us = Math.Max(clock, At - 2_000_000) + 100_000; us <= to; us += 100_000)
            route.Follow(Visit, 1, clock = us);
    }

    private static void Drain(BozjaPickups route)
    {
        for (var us = At + 100_000; us <= At + 2_000_000; us += 100_000)
            route.Drain(us);
    }

    private static Observation Record() => new() { VisitId = Visit, TerritoryId = 920, Kind = ObservationKind.Loot };

    [Fact]
    public void CriticalEngagementBlockCreditsEveryItemAndTheMettle()
    {
        var sent = new List<Observation>();
        var ledger = new PacketLedger();
        var route = Route(sent, ledger);
        // 23:17:25: the awards (1233 x2, 1233 x3, 1232 Field Notes), then the rows and mettle 15,000 17 ms later.
        clock = 0;
        Step(route, At - 100_000);
        var seq = 44348L;
        foreach (var (row, item, quantity, packetQuantity) in new[]
                     { (1233u, 31357u, 2u, 2u), (1233u, 31351u, 3u, 3u), (1232u, 30351u, 1u, 0u) })
        {
            ledger.Add(seq, At - 17_000, 0, 517, row, item, packetQuantity, 0, 0, 0);
            route.Packet(Visit, 920, 1, seq, At - 17_000, 0, 517, row, item, packetQuantity);
            seq += 2;
        }
        route.Follow(Visit, 1, At);
        route.NoteMettle(15000, At);
        foreach (var (row, item, quantity) in new[] { (1233u, 31357u, 2u), (1233u, 31351u, 3u), (1232u, 30351u, 1u) })
            route.TakeRow(Record(), row, item, quantity, At);
        // The engagement goes inactive 22 ms after the notices.
        route.NoteEncounterEnd(new Observation { VisitId = Visit, TerritoryId = 920, Kind = ObservationKind.CriticalEncounter, State = 0, GameId = 1 },
            new Observation { VisitId = Visit, TerritoryId = 920, Kind = ObservationKind.CriticalEncounter, State = 3, GameId = 1 }, 1, At + 22_000);
        Drain(route);

        Assert.Equal(new uint?[] { 31357, 31351, 30351 }, sent.Select(i => i.GameId));
        Assert.Equal(new uint?[] { 2, 3, 1 }, sent.Select(i => i.Quantity));
        Assert.All(sent, i =>
        {
            Assert.Equal((byte)LootSource.CriticalEngagement, i.LootSource);
            Assert.Equal(1u, i.EncounterId);
            Assert.Null(i.DefeatTrackId);
            Assert.Null(i.EnemyTrackId);
            Assert.Null(i.FateRewardId);
        });
        Assert.Equal(new uint?[] { 15000, null, null }, sent.Select(i => i.MettleGain));
    }

    [Theory]
    [InlineData(1603u, 30886u, 3600u, 1621u)]
    [InlineData(1623u, 30893u, 15600u, 0u)]
    public void SkirmishBlockCreditsBothItemsToTheSkirmishAndKeepsTheMettle(uint fate, uint second, uint mettle, uint earlier)
    {
        var sent = new List<Observation>();
        var ledger = new PacketLedger();
        var route = Route(sent, ledger);
        // A different skirmish ended well before this block: it must not make the block ambiguous.
        clock = 0;
        if (earlier != 0)
        {
            Step(route, At - 1_500_000);
            ledger.Add(47017, At - 1_468_000, 0, 2357, earlier, 0, 0, 0, 0, 0);
            route.Packet(Visit, 920, 1, 47017, At - 1_468_000, 0, 2357, earlier, 0, 0);
        }
        Step(route, At - 100_000);
        route.Follow(Visit, 1, At);
        route.NoteMettle(mettle, At);
        route.TakeRow(Record(), 2071, 31351, 1, At);
        route.TakeRow(Record(), 2071, second, 1, At);
        // The skirmish end follows the notices by 62 ms.
        ledger.Add(47176, At + 62_000, 0, 2357, fate, 0, 0, 0, 0, 0);
        route.Packet(Visit, 920, 1, 47176, At + 62_000, 0, 2357, fate, 0, 0);
        Drain(route);

        Assert.Equal(new uint?[] { 31351, second }, sent.Select(i => i.GameId));
        Assert.Equal(new uint?[] { 1, 1 }, sent.Select(i => i.Quantity));
        Assert.All(sent, i =>
        {
            Assert.Equal((byte)LootSource.Skirmish, i.LootSource);
            Assert.Equal(fate, i.FateRewardId);
            Assert.Null(i.EncounterId);
            Assert.Null(i.DefeatTrackId);
            Assert.Null(i.EnemyTrackId);
            Assert.Null(i.PktOwnerSeq);
        });
        Assert.Equal(new uint?[] { mettle, null }, sent.Select(i => i.MettleGain));
    }

    [Fact]
    public void TwoSkirmishEndsBesideTheRowStayUnassigned()
    {
        var sent = new List<Observation>();
        var ledger = new PacketLedger();
        var route = Route(sent, ledger);
        route.Follow(Visit, 1, At);
        route.TakeRow(Record(), 2071, 31351, 1, At);
        foreach (var (seq, id, us) in new[] { (1L, 1603u, At + 40_000), (2L, 1604u, At + 80_000) })
        {
            ledger.Add(seq, us, 0, 2357, id, 0, 0, 0, 0, 0);
            route.Packet(Visit, 920, 1, seq, us, 0, 2357, id, 0, 0);
        }
        Drain(route);
        var only = Assert.Single(sent);
        Assert.Null(only.FateRewardId);
        Assert.Equal((byte)LootSource.NotKnown, only.LootSource);
    }

    private static Observation Edge(byte state, uint id) => new()
        { VisitId = Visit, TerritoryId = 920, Kind = ObservationKind.CriticalEncounter, State = state, GameId = id };

    // Made up: no recorded engagement paid mettle without an item.
    [Theory]
    [InlineData("alone", true)]
    [InlineData("item", false)]
    [InlineData("two ends", false)]
    [InlineData("no end", false)]
    [InlineData("no battle", false)]
    [InlineData("skirmish", false)]
    [InlineData("two gains", false)]
    [InlineData("gap", false)]
    public void AnEngagementThatPaysOnlyMettleIsRecordedOnce(string beside, bool recorded)
    {
        var sent = new List<Observation>();
        var route = Route(sent, new PacketLedger());
        clock = 0;
        Step(route, At);
        route.NoteMettle(15000, At, [], Record());
        if (beside == "item")
            route.TakeRow(Record(), 1233, 31357, 2, At);
        if (beside == "two gains")
            route.NoteMettle(6000, At + 500_000, [], Record());
        if (beside == "skirmish")
            route.Packet(Visit, 920, 1, 9, At + 60_000, 0, 2357, 1603, 0, 0);
        if (beside == "gap")
            route.Gap();
        if (beside != "no end")
            route.NoteEncounterEnd(Edge(0, 1), Edge((byte)(beside == "no battle" ? 2 : 3), 1), 1, At + 22_000);
        if (beside == "two ends")
            route.NoteEncounterEnd(Edge(0, 2), Edge(3, 2), 1, At + 300_000);
        Drain(route);
        Drain(route);
        var gains = sent.Where(o => o.Kind == ObservationKind.Notice).ToArray();
        if (!recorded)
        {
            // No source, and no gain that a sum could count: only the raw line, once.
            Assert.Equal(beside == "two gains" ? [15000, 6000] : [15000], gains.Select(g => g.NoticeParams![1]));
            Assert.All(gains, g => Assert.True(g is { NoticeRow: 9635, LootSource: null, EncounterId: null, MettleGain: null }));
            return;
        }
        var gain = Assert.Single(gains);
        Assert.Equal((9635u, 15000u, (byte)LootSource.CriticalEngagement, 1u),
            (gain.NoticeRow!.Value, gain.MettleGain!.Value, gain.LootSource!.Value, gain.EncounterId!.Value));
        Assert.Equal([0, 15000, 0], gain.NoticeParams);
        Assert.Empty(gain.MettleBuffs!);
    }
}
