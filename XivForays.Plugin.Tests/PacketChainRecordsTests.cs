using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class PacketChainRecordsTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void LightDisplayUsesOwnKillPacketWithoutChangingEnqueueInput(int number)
    {
        var ledger = new PacketLedger();
        Death(ledger);
        Chain(ledger, number: (uint)number);
        var record = Reward(ledger, ObservationKind.LightGain) with { ChainNumber = 1, GainSource = GainSources.Kill };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(record, ObservationJson.Options);
        var upload = JsonSerializer.SerializeToUtf8Bytes(PacketChainRecords.Apply(record, ledger, Defeats), ObservationJson.Options);
        var stats = ledger.Stats;
        var entries = ledger.Entries;
        Observation display = record;
        Assert.True(ledger.Guard(() => display = PacketChainRecords.ForDisplay(record, ledger)));
        Assert.Equal((uint)number, display.ChainNumber);
        Assert.Equal(record with { ChainNumber = (uint)number }, display);
        Assert.Contains($" chain {number} ", LightGainLog.Line(display));
        Assert.Equal(bytes, JsonSerializer.SerializeToUtf8Bytes(record, ObservationJson.Options));
        Assert.Equal(upload, JsonSerializer.SerializeToUtf8Bytes(PacketChainRecords.Apply(record, ledger, Defeats), ObservationJson.Options));
        Assert.Equal(1u, record.ChainNumber);
        Assert.False(record.ChainFromPacket);
        Assert.Equal(stats, ledger.Stats);
        Assert.Equal(entries, ledger.Entries);
        // The shared ownership lookup must not create a ledger link or notice pairing for chain zero.
        if (number == 0) Assert.Null(ledger.RewardsOf(1).Chain);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LightDisplayFallsBackWhenPathOffOrRewardUnlinked(bool off)
    {
        var ledger = new PacketLedger();
        Death(ledger);
        Chain(ledger, number: 0);
        var record = Reward(ledger, ObservationKind.LightGain) with { ChainNumber = 1 };
        if (off) ledger.Disable("hook");
        else record = record with { PktVerdict = (byte)LinkVerdict.Open, PktOwnerSeq = null };
        Assert.Equal(record, PacketChainRecords.ForDisplay(record, ledger));
    }

    [Fact]
    public void FateOnlyLightDisplayNeverAcquiresAKillChain()
    {
        var ledger = new PacketLedger();
        Death(ledger);
        Chain(ledger, number: 0);
        var record = Reward(ledger, ObservationKind.LightGain) with
            { ChainNumber = null, GainSource = GainSources.Fate, FateRewardId = 71 };
        Assert.Null(PacketChainRecords.ForDisplay(record, ledger).ChainNumber);
        Assert.Null(record.ChainNumber);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisplayChainCannotChooseBetweenDeathsOrFateEvidence(bool fate)
    {
        var ledger = new PacketLedger();
        Death(ledger);
        if (fate) ledger.Add(3, 105, 0, 2353, 71, 1, 0, 0, 0, 0);
        else Death(ledger, 3, 105);
        Chain(ledger, number: 0);
        Assert.Null(ledger.ChainForDisplay(1));
    }

    [Fact]
    public void DisplayChainConsumesEachKillsChainOnceIncludingZero()
    {
        var ledger = new PacketLedger();
        Death(ledger);
        Chain(ledger, number: 0);
        Death(ledger, 3, 115);
        Chain(ledger, 4, 120, 1);
        Assert.Equal(0u, ledger.ChainForDisplay(1)?.Number);
        Assert.Equal(1u, ledger.ChainForDisplay(3)?.Number);
        // The ordinary positive-chain link stays grouped; the display lookup does not mutate it.
        Assert.Equal(LinkVerdict.GroupedSeveralDeaths, ledger.LinkOf(4)?.Verdict);
    }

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
    private static Observation Reward(PacketLedger ledger, ObservationKind kind, long tick = 120, long seq = 4)
    {
        ledger.Add(seq, tick, 0, 109, Director, kind == ObservationKind.ElementalExp ? 0x80000010u : 6u,
            0, 10, 1, 0);
        var pair = kind == ObservationKind.ElementalExp ? ledger.PairExp(1, tick + 10) : ledger.PairLight(false, tick + 10);
        return PacketStamp.ForNotice(new Observation { Kind = kind, ChainNumber = 9 }, pair, ledger.PathState, ledger.Why, ledger);
    }

    [Theory]
    [InlineData(9)] [InlineData(13)] [InlineData(20)] [InlineData(22)] [InlineData(25)]
    public void UnlinkedChainZeroCorrectsOwnKillAndRestoresAtEnqueueWhenOff(int kind)
    {
        var ledger = new PacketLedger();
        Death(ledger);
        Chain(ledger, number: 0);
        var record = kind == 9 ? new Observation { Kind = ObservationKind.Loot, ChainNumber = 10,
            LootKillChainNumber = 1, LootChainTierCrossed = true, ExpLinkCandidateOrdinals = [71] } :
            (kind == 13 ? Defeat(ledger) : Reward(ledger, (ObservationKind)kind)) with { ChainNumber = 1 };
        Assert.Null(ledger.LinkOf(2));
        Assert.Null(ledger.RewardsOf(1).Chain);

        var result = PacketChainRecords.Apply(record, ledger, Defeats);

        Assert.Equal(0u, kind == 9 ? result.LootKillChainNumber : result.ChainNumber);
        Assert.True(result.ChainFromPacket);
        Assert.Equal(1u, result.ChainBeforePacket);
        Assert.Equal(0u, result.PktChainNumber);
        Assert.Equal(3000u, result.PktChainSecondsX100);
        Assert.Equal(result, PacketChainRecords.Apply(result, ledger, Defeats));
        Assert.Equal(record, PacketChainRecords.Restore(result));
        ledger.Disable("hook");
        Assert.Equal(record, PacketChainRecords.Apply(result, ledger, Defeats));
        var enqueued = PacketStamp.AtEnqueue(result, ledger.PathState, ledger.Why);
        Assert.Equal(kind == 9 ? record.LootKillChainNumber : record.ChainNumber,
            kind == 9 ? enqueued.LootKillChainNumber : enqueued.ChainNumber);
        Assert.Equal(record.LootChainTierCrossed, enqueued.LootChainTierCrossed);
        Assert.False(enqueued.ChainFromPacket);
        Assert.Null(enqueued.PktChainNumber);
        Assert.Null(enqueued.PktChainSecondsX100);
        Assert.Equal((byte)PacketPath.Off, enqueued.PacketPath);
    }

    [Theory]
    [InlineData(9, 0)] [InlineData(9, 1)]
    [InlineData(13, 0)] [InlineData(13, 1)]
    [InlineData(20, 0)] [InlineData(20, 1)]
    [InlineData(22, 0)] [InlineData(22, 1)]
    [InlineData(25, 0)] [InlineData(25, 1)]
    public void BurstRecordsUseEachDeathsOwnChainIncludingConsecutiveZeros(int kind, int secondNumber)
    {
        var ledger = new PacketLedger();
        Death(ledger);
        Chain(ledger, number: 0);
        var first = kind == 9 ? new Observation { Kind = ObservationKind.Loot, LootKillChainNumber = 9,
            ExpLinkCandidateOrdinals = [71] } : kind == 13 ? Defeat(ledger) :
            Reward(ledger, (ObservationKind)kind, 120, 3);
        Death(ledger, 5, 140);
        Chain(ledger, 6, 150, (uint)secondNumber);
        var second = kind == 9 ? first with { ExpLinkCandidateOrdinals = [72] } : kind == 13 ?
            PacketStamp.ForNotice(new Observation { Kind = ObservationKind.SelfDefeat,
                TerritoryId = ForayZones.EurekaPyros, ChainNumber = 9 }, ledger.PairDefeat(160),
                ledger.PathState, ledger.Why, ledger) : Reward(ledger, (ObservationKind)kind, 160, 7);
        var map = new Dictionary<long, long> { [71] = 1, [72] = 5 };
        if (kind is 20 or 22 or 25)
        {
            Assert.Equal((byte)LinkVerdict.Linked, second.PktVerdict);
            Assert.Equal(5, second.PktOwnerSeq);
        }
        var firstResult = PacketChainRecords.Apply(first, ledger, map);
        var secondResult = PacketChainRecords.Apply(second, ledger, map);
        Assert.Equal(0u, kind == 9 ? firstResult.LootKillChainNumber : firstResult.ChainNumber);
        Assert.True(firstResult.ChainFromPacket);
        // A numbered chain packet that is not linked (grouped across the burst) is never taken by the fallback.
        if (secondNumber > 0) Assert.Equal(second, secondResult);
        else
        {
            Assert.Equal(0u, kind == 9 ? secondResult.LootKillChainNumber : secondResult.ChainNumber);
            Assert.True(secondResult.ChainFromPacket);
        }
    }

    [Theory]
    [InlineData(9, 0)] [InlineData(9, 2353)] [InlineData(9, 2357)]
    [InlineData(13, 0)] [InlineData(13, 2353)] [InlineData(13, 2357)]
    [InlineData(20, 0)] [InlineData(20, 2353)] [InlineData(20, 2357)]
    [InlineData(22, 0)] [InlineData(22, 2353)] [InlineData(22, 2357)]
    [InlineData(25, 0)] [InlineData(25, 2353)] [InlineData(25, 2357)]
    public void ChainZeroFallbackRejectsAmbiguousDeathsAndFatesEvenForLinkedRewards(int kind, int fateCategory)
    {
        var ledger = new PacketLedger();
        Death(ledger);
        var record = kind == 9 ? new Observation { Kind = ObservationKind.Loot, LootKillChainNumber = 1,
            ExpLinkCandidateOrdinals = [71] } : kind == 13 ? Defeat(ledger) :
            Reward(ledger, (ObservationKind)kind, 101);
        if (fateCategory == 0) Death(ledger, 5, 125);
        else ledger.Add(5, 125, 0, (uint)fateCategory, 71, 1, 0, 0, 0, 0);
        Chain(ledger, 6, 130, 0);
        if (kind is 20 or 22 or 25)
        {
            Assert.Equal((byte)LinkVerdict.Linked, record.PktVerdict);
            Assert.Equal(1, record.PktOwnerSeq);
        }
        Assert.Null(ledger.ChainForDisplay(1));
        Assert.Equal(record, PacketChainRecords.Apply(record, ledger, Defeats));
    }

    [Fact]
    public void FateSourceLightKeepsItsChainEvenWithAnUnlinkedChainZeroPacketNearby()
    {
        var ledger = new PacketLedger();
        Death(ledger);
        Chain(ledger, number: 0);
        var record = Reward(ledger, ObservationKind.LightGain) with { ChainNumber = null, GainSource = GainSources.Fate };
        Assert.Equal(record, PacketChainRecords.Apply(record, ledger, Defeats));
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
        Assert.Equal(LinkVerdict.Linked, ledger.LinkOf(2)?.Verdict);
        var result = PacketChainRecords.Apply(loot, ledger, map);
        Assert.Equal(10u, result.LootKillChainNumber);
        Assert.Equal(9u, result.ChainNumber);
        Assert.Equal(10u, result.PktChainNumber);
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
        Assert.True(result.ChainFromPacket);
        Assert.Equal(9u, result.ChainBeforePacket);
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
