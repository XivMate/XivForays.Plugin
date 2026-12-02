using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class PacketChainRecordsTests
{
    private const uint Director = 0x80040001;
    private static readonly Dictionary<long, long> Defeats = new() { [71] = 1 };
    private static void Death(PacketLedger ledger, long seq = 1, long tick = 100) =>
        ledger.Add(seq, tick, (uint)seq, 6, 99, 0, 0, 0, 0, 0);
    private static void Chain(PacketLedger ledger, long seq = 2, long tick = 110, uint number = 10) =>
        ledger.Add(seq, tick, 0, 12, number, 3000, 0, 0, 0, 0);
    private static Observation Defeat(PacketLedger ledger) => PacketStamp.ForNotice(new Observation
    {
        Kind = ObservationKind.SelfDefeat, TerritoryId = ForayZones.EurekaPyros,
        ChainNumber = 9, NoticeOrdinal = 71
    }, ledger.PairDefeat(120), ledger.PathState, ledger.Why, ledger);
    private static Observation Reward(PacketLedger ledger, ObservationKind kind, long tick = 120)
    {
        ledger.Add(4, tick, 0, 109, Director, kind == ObservationKind.ElementalExp ? 0x80000010u : 6u,
            0, 10, 1, 0);
        var pair = kind == ObservationKind.ElementalExp ? ledger.PairExp(1, tick + 10) : ledger.PairLight(false, tick + 10);
        return PacketStamp.ForNotice(new Observation { Kind = kind, ChainNumber = 9 }, pair, ledger.PathState, ledger.Why, ledger);
    }

    [Fact]
    public void LootBeforeChainNoticeAndPacketUsesItsCandidateDeathWhenFinished()
    {
        var ledger = new PacketLedger();
        Death(ledger);
        var defeat = Defeat(ledger);
        var map = new Dictionary<long, long> { [defeat.NoticeOrdinal!.Value] = defeat.PktSeq!.Value };
        var loot = new Observation { Kind = ObservationKind.Loot, ChainNumber = 9,
            ExpLinkMethod = (byte)ExpLinkMethod.Open, ExpLinkCandidates = 1, ExpLinkCandidateOrdinals = [71] };
        Assert.Equal(loot, PacketChainRecords.Apply(loot, ledger, map));
        Chain(ledger, tick: 130);
        ledger.PairChain(10, 140);
        var result = PacketChainRecords.Apply(loot, ledger, map);
        Assert.Equal(10u, result.LootKillChainNumber);
        Assert.Equal(9u, result.ChainNumber);
        Assert.True(result.LootChainTierCrossed);
        Assert.Equal(loot.ExpLinkMethod, result.ExpLinkMethod);
        Assert.Equal(loot.ExpLinkCandidateOrdinals, result.ExpLinkCandidateOrdinals);
        Assert.Null(result.DefeatTrackId);
        Assert.Null(result.PktSeq);
    }

    [Theory]
    [InlineData(13)] [InlineData(20)] [InlineData(22)] [InlineData(25)]
    public void SameKillPacketOneAheadReplacesTheOldChain(int kind)
    {
        var ledger = new PacketLedger(); Death(ledger); Chain(ledger);
        var record = kind == 13 ? Defeat(ledger) : Reward(ledger, (ObservationKind)kind);
        var result = PacketChainRecords.Apply(record, ledger, Defeats);
        Assert.Equal(10u, result.ChainNumber);
        Assert.Equal(10u, result.PktChainNumber);
        Assert.Equal(3000u, result.PktChainSecondsX100);
        Assert.Equal(result, PacketChainRecords.Apply(result, ledger, Defeats));
        var json = JsonSerializer.Serialize(result, ObservationJson.Options);
        Assert.DoesNotContain("chainBeforePacket", json);
        Assert.DoesNotContain("chainFromPacket", json);
    }

    [Theory]
    [InlineData(20)] [InlineData(22)] [InlineData(25)]
    public void GroupedRewardKeepsTheOldChainEvenWhenOneCandidateOwnsAChain(int kind)
    {
        var ledger = new PacketLedger(); Death(ledger); Chain(ledger);
        Death(ledger, 3, 115);
        var record = Reward(ledger, (ObservationKind)kind);
        Assert.Equal((byte)LinkVerdict.GroupedSeveralDeaths, record.PktVerdict);
        Assert.Equal(record, PacketChainRecords.Apply(record, ledger, Defeats));
    }

    [Theory]
    [InlineData(20)] [InlineData(22)] [InlineData(25)]
    public void LinkedRewardCannotTakeAnotherDeathsChain(int kind)
    {
        var ledger = new PacketLedger(); Death(ledger); Chain(ledger);
        ledger.Add(3, 115, 0, 109, Director, kind == 25 ? 0x80000010u : 6u, 0, 10, 1, 0);
        // Pair the first reward first: notices take the oldest unpaired packet of that kind.
        var firstReward = kind == 25 ? ledger.PairExp(1, 115) : ledger.PairLight(false, 115);
        Assert.Equal(3, firstReward?.PacketSeq);
        Assert.Equal(1, firstReward?.Link?.OwnerDeathSeq);
        Death(ledger, 5, 116);
        var record = Reward(ledger, (ObservationKind)kind);
        Assert.Equal((byte)LinkVerdict.Linked, record.PktVerdict);
        Assert.Equal(4, record.PktSeq);
        Assert.Equal(5, record.PktOwnerSeq);
        Assert.Equal(1, ledger.LinkOf(2)?.OwnerDeathSeq);
        Assert.Equal(9u, record.ChainNumber);
        Assert.Equal(record, PacketChainRecords.Apply(record, ledger, Defeats));
    }

    [Theory]
    [InlineData(13)] [InlineData(20)] [InlineData(22)] [InlineData(25)]
    public void AbsentOrOffChainPathKeepsTheOldValue(int kind)
    {
        var ledger = new PacketLedger(); Death(ledger);
        var record = kind == 13 ? Defeat(ledger) : Reward(ledger, (ObservationKind)kind);
        Assert.Equal(record, PacketChainRecords.Apply(record, ledger, Defeats));
        Chain(ledger, seq: 6, tick: 150);
        ledger.MarkGap("1");
        Assert.Equal(record, PacketChainRecords.Apply(record, ledger, Defeats));
    }

    [Fact]
    public void DefeatResolveRetriesDeathLookupAfterNotice()
    {
        var ledger = new PacketLedger(); Death(ledger);
        var notice = Defeat(ledger);
        var linker = new DropLinker();
        var records = new List<Observation>();
        linker.Defeat(notice, null, (record, _, _, _) =>
        {
            Assert.Equal(9u, PacketChainRecords.Apply(record, ledger, Defeats).ChainNumber);
            return null;
        }, records.Add);
        Assert.Empty(records);
        Chain(ledger, tick: 140);
        linker.Tick(100, (record, _, _, _) => PacketChainRecords.Apply(record, ledger, Defeats), records.Add);
        var resolved = Assert.Single(records);
        Assert.Equal(10u, resolved.ChainNumber);
        Assert.Equal(3000u, resolved.PktChainSecondsX100);
        Assert.Equal(notice.PktSeq, resolved.PktSeq);
    }

    [Fact]
    public void GroupedChainDoesNotChangeDefeatOrLoot()
    {
        var ledger = new PacketLedger(); Death(ledger); Death(ledger, 3, 105); Chain(ledger);
        var defeat = Defeat(ledger);
        Assert.Equal(defeat, PacketChainRecords.Apply(defeat, ledger, Defeats));
        var loot = new Observation { Kind = ObservationKind.Loot, LootKillChainNumber = 9,
            ExpLinkCandidateOrdinals = [71] };
        Assert.Equal(loot, PacketChainRecords.Apply(loot, ledger, Defeats));
    }

    [Fact]
    public void LootWithSeveralCandidatesOrUnknownDeathKeepsTheOldValue()
    {
        var ledger = new PacketLedger(); Death(ledger); Chain(ledger);
        foreach (var ordinals in new[] { new long[] { 71, 72 }, new long[] { 72 }, Array.Empty<long>() })
        {
            var loot = new Observation { Kind = ObservationKind.Loot, LootKillChainNumber = 9, ExpLinkCandidateOrdinals = ordinals };
            Assert.Equal(loot, PacketChainRecords.Apply(loot, ledger, Defeats));
        }
        ledger.Reset("1");
        var stale = new Observation { Kind = ObservationKind.Loot, ExpLinkCandidateOrdinals = [71] };
        Assert.Equal(stale, PacketChainRecords.Apply(stale, ledger, Defeats));
    }

    [Theory]
    [InlineData(9)] [InlineData(13)] [InlineData(20)] [InlineData(22)] [InlineData(25)]
    public void PathFailureAfterCorrectionRestoresTheOriginalValue(int kind)
    {
        var ledger = new PacketLedger(); Death(ledger); Chain(ledger);
        var record = kind == 9 ? new Observation { Kind = ObservationKind.Loot, ChainNumber = 9,
            LootKillChainNumber = 8, ExpLinkCandidateOrdinals = [71] } :
            kind == 13 ? Defeat(ledger) : Reward(ledger, (ObservationKind)kind);
        var corrected = PacketChainRecords.Apply(record, ledger, Defeats);
        Assert.True(corrected.ChainFromPacket);
        ledger.Disable("hook");
        Assert.Equal(record, PacketChainRecords.Apply(corrected, ledger, Defeats));
    }

    [Fact]
    public void ChainDifferencesAreSessionCountersInTheDebugLine()
    {
        var ledger = new PacketLedger();
        ledger.NoteChainDifference(); ledger.NoteChainDifference();
        ledger.Reset("1");
        Assert.Equal(2, ledger.Stats.ChainDiffs);
        Assert.Contains("chainDiffs 2", DebugStatus.Ledger(ledger.Stats));
    }
}
