using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Job 1720H: the own High Morale buff (status 2365) rides on Bozja mettle rewards. Shapes from the 22 December
/// 2026 skirmish (16:13:08, FATE 1601, coin with mettle 6000) and critical engagement (16:18:09, CE 3, mettle 15000).</summary>
public sealed class MettleBuffTests
{
    private static readonly Guid Visit = new(2, 0, 0, new byte[8]);
    private const long At = 100_000_000;
    private static readonly int[][] Morale = [[2365, 0, 1500]];

    private static BozjaPickups Route(List<Observation> sent, PacketLedger ledger)
    {
        ledger.EnsureScope(Visit, 920, 1);
        var route = new BozjaPickups(o => sent.Add(PacketStamp.AtEnqueue(o, ledger.PathState, ledger.Why)));
        route.Follow(Visit, 1, At - 2_000_000);
        return route;
    }

    private static void Run(BozjaPickups route, long from, long to)
    {
        for (var us = from; us <= to; us += 100_000)
            route.Follow(Visit, 1, us);
    }

    private static Observation Record() => new() { VisitId = Visit, TerritoryId = 920, Kind = ObservationKind.Loot };

    private static List<Observation> Skirmish(uint mettle, int[][]? buffs)
    {
        var sent = new List<Observation>();
        var ledger = new PacketLedger();
        var route = Route(sent, ledger);
        Run(route, At - 1_900_000, At - 100_000);
        route.Follow(Visit, 1, At);
        route.NoteMettle(mettle, At, buffs);
        route.TakeRow(Record(), 2071, 31351, 1, At);
        ledger.Add(47176, At + 62_000, 0, 2357, 1601, 0, 0, 0, 0, 0);
        route.Packet(Visit, 920, 1, 47176, At + 62_000, 0, 2357, 1601, 0, 0);
        for (var us = At + 100_000; us <= At + 2_000_000; us += 100_000)
            route.Drain(us);
        return sent;
    }

    [Fact]
    public void SkirmishCoinCarriesTheBuffStateOfTheMettleRow()
    {
        var on = Assert.Single(Skirmish(6000, Morale));
        Assert.Equal((byte)LootSource.Skirmish, on.LootSource);
        Assert.Equal(6000u, on.MettleGain);
        Assert.Equal(Morale, on.MettleBuffs);

        var off = Assert.Single(Skirmish(6000, []));
        Assert.Equal(6000u, off.MettleGain);
        Assert.NotNull(off.MettleBuffs);
        Assert.Empty(off.MettleBuffs!);
    }

    [Fact]
    public void UnreadBuffsStayUnknownNotNone() =>
        Assert.Null(Assert.Single(Skirmish(6000, null)).MettleBuffs);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CriticalEngagementBlockCarriesTheBuffOnTheMettleItem(bool buffed)
    {
        var sent = new List<Observation>();
        var ledger = new PacketLedger();
        var route = Route(sent, ledger);
        Run(route, At - 1_900_000, At - 100_000);
        var seq = 44348L;
        foreach (var (row, item, quantity) in new[] { (1233u, 31357u, 2u), (1233u, 31351u, 3u), (1232u, 30351u, 0u) })
        {
            ledger.Add(seq, At - 17_000, 0, 517, row, item, quantity, 0, 0, 0);
            route.Packet(Visit, 920, 1, seq, At - 17_000, 0, 517, row, item, quantity);
            seq += 2;
        }
        route.Follow(Visit, 1, At);
        route.NoteMettle(15000, At, buffed ? Morale : []);
        foreach (var (row, item, quantity) in new[] { (1233u, 31357u, 2u), (1233u, 31351u, 3u), (1232u, 30351u, 1u) })
            route.TakeRow(Record(), row, item, quantity, At);
        route.NoteEncounterEnd(new Observation { VisitId = Visit, TerritoryId = 920, Kind = ObservationKind.CriticalEncounter, State = 0, GameId = 1 },
            new Observation { VisitId = Visit, TerritoryId = 920, Kind = ObservationKind.CriticalEncounter, State = 3, GameId = 1 }, 1, At + 22_000);
        for (var us = At + 100_000; us <= At + 2_000_000; us += 100_000)
            route.Drain(us);

        Assert.All(sent, i => Assert.Equal((byte)LootSource.CriticalEngagement, i.LootSource));
        var first = sent[0];
        Assert.Equal(15000u, first.MettleGain);
        Assert.Equal(buffed ? Morale : [], first.MettleBuffs);
    }

    // The buff is read in the callback of each item row. The mettle row reads its own for the item that takes the mettle.
    [Fact]
    public void EachRewardKeepsTheBuffReadWhenItArrivedAndAFailedReadStaysUnknown()
    {
        var sent = new List<Observation>();
        var route = Route(sent, new PacketLedger());
        Run(route, At - 1_900_000, At - 100_000);
        route.Follow(Visit, 1, At);
        route.NoteMettle(6000, At, Morale);
        route.TakeRow(Record(), 2071, 31351, 1, At, buffs: null);
        route.TakeRow(Record(), 2071, 30886, 1, At + 10, buffs: []);
        route.TakeRow(Record(), 2071, 30887, 1, At + 20, buffs: null);
        route.Packet(Visit, 920, 1, 47176, At + 62_000, 0, 2357, 1601, 0, 0);
        for (var us = At + 100_000; us <= At + 2_000_000; us += 100_000)
            route.Drain(us);

        Assert.All(sent, o => Assert.Equal((byte)LootSource.Skirmish, o.LootSource));
        Assert.Equal(Morale, sent.Single(o => o.GameId == 31351).MettleBuffs);
        Assert.Empty(sent.Single(o => o.GameId == 30886).MettleBuffs!);
        Assert.Null(sent.Single(o => o.GameId == 30887).MettleBuffs);
    }

    [Fact]
    public void APickupWithNoSkirmishOrEngagementCarriesNoBuffs()
    {
        var sent = new List<Observation>();
        var route = Route(sent, new PacketLedger());
        Run(route, At - 1_900_000, At);
        route.TakeRow(Record(), 1232, 30886, 1, At, buffs: Morale);
        for (var us = At + 100_000; us <= At + 2_000_000; us += 100_000)
            route.Drain(us);
        Assert.Null(Assert.Single(sent).MettleBuffs);
    }

    // Kind 24 leaves about 11 s after the reward, or on a zone change. It keeps what the reward window's callback read.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheFateRewardKeepsTheBuffReadWithItsWindow(bool readable)
    {
        var tracker = new FateRewardTracker();
        var context = Record() with { ObservedAtMs = 1_000_000 };
        var window = RewardWindowRead.FromFields(1601, true, 0, 0, 0, 0, 0, 0, [], []);
        tracker.NoteWindow(context, window, null, null, null, 1, readable ? Morale : null);
        // The game shows the same window again a second later, now with a readable list. That is not a second chance.
        tracker.NoteWindow(context with { ObservedAtMs = 1_001_000 }, window, null, null, null, 1, []);
        var sent = new List<Observation>();
        tracker.Tick(1_020_000, sent.Add);
        Assert.Equal(readable ? Morale : null, Assert.Single(sent).MettleBuffs);
    }

    [Fact]
    public void OnlyHighMoraleIsAMettleBuff()
    {
        var own = new (uint, int, float)[] { (1732, 0, 30f), (ContextRules.HighMoraleStatusId, 0, 12.34f), (49, 0, 5f) };
        Assert.Equal(new[] { new[] { 2365, 0, 123 } }, ContextRules.MettleBuffs(own));
        Assert.Empty(ContextRules.MettleBuffs([]));
        Assert.True(ContextRules.IsAllowedStatusName("High Morale"));
        Assert.Equal(46, ContextRules.CaptureRevision);
    }
}
