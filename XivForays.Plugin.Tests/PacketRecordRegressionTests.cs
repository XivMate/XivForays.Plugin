using System.Reflection;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

[Collection("Capture key")] // the capture sequence is global: these tests use small literal sequence numbers
public class PacketRecordRegressionTests
{
    public PacketRecordRegressionTests() => CaptureKeyFloor.Raise();

    private const uint Director = 0x80040001;
    private static readonly Guid Track = new(1, 0, 0, new byte[8]);
    private static void Death(PacketLedger ledger, long seq, long tick) =>
        ledger.Add(seq, tick, (uint)seq, 6, 99, 0, 0, 0, 0, 0);

    [Theory]
    [InlineData(10)] [InlineData(20)] [InlineData(22)] [InlineData(25)]
    public void VerdictIngredientsKeepPacketTicksCandidateOrderAndBothFateCategories(int kind)
    {
        var ledger = new PacketLedger();
        Death(ledger, 1, 100); Death(ledger, 2, 120);
        ledger.Add(3, 130, 0, 2353, 71, 5, 0, 0, 0, 0);
        ledger.Add(4, 140, 0, 2357, 72, 7, 0, 0, 0, 0);
        if (kind == 10) ledger.Add(5, 150, 0, 12, 7, 3000, 0, 0, 0, 0);
        else ledger.Add(5, 150, 0, 109, Director, kind == 25 ? 0x80000010u : 6u, 0, 10, 1, 0);
        var pair = kind == 10 ? ledger.PairChain(7, 160) : kind == 25 ? ledger.PairExp(1, 160) : ledger.PairLight(false, 160);
        var context = new Observation { Kind = (ObservationKind)kind, CaptureTickUs = 160 };
        var record = kind is 20 or 22
            ? PacketLightRecords.Stamp(context, (LightPairing)pair!, ledger.PathState, ledger.Why, ledger)
            : PacketStamp.ForNotice(context, pair, ledger.PathState, ledger.Why, ledger);
        Assert.Equal(150, record.PktTickUs);
        Assert.Equal(new long[] { 1, 2 }, record.PktCandidates);
        Assert.Equal(new long[] { 100, 120 }, record.PktCandidateTicksUs);
        Assert.Equal(new long[] { 3, 4 }, record.PktFateSeqs);
        Assert.Equal(new long[] { 130, 140 }, record.PktFateTicksUs);
        Assert.Equal(new ushort[] { 2353, 2357 }, record.PktFateCategories);
        Assert.Equal(new uint[] { 71, 72 }, record.PktFateIds);
        Assert.Equal(new uint[] { 5, 7 }, record.PktFateStates);
        Assert.Equal((byte)LinkVerdict.GroupedSeveralDeaths, record.PktVerdict);
        Assert.Equal(160, record.CaptureTickUs);
        Assert.NotSame(pair!.Link!.CandidateDeathSeqs, record.PktCandidates);
        Assert.NotSame(pair.Link.FateSeqs, record.PktFateSeqs);
        AssertNoPacketMetadata(PacketStamp.AtEnqueue(record, PacketPath.Off, PacketPathWhy.Gap));
    }

    [Fact]
    public void Sol1DistinctFateIngredientsMustBeDistinguishableOnWire()
    {
        static string Build(uint category, uint id, uint state, long tick)
        {
            var ledger = new PacketLedger(); Death(ledger, 1, 100);
            ledger.Add(2, tick, 0, category, id, state, 0, 0, 0, 0);
            ledger.Add(3, 130, 0, 109, Director, 0x80000010, 10, 100, 10, 0);
            var record = PacketStamp.ForNotice(new Observation(), ledger.PairExp(10, 140), ledger.PathState,
                ledger.Why, ledger, ledger.Entries.Single(e => e.Seq == 3));
            return JsonSerializer.Serialize(record, ObservationJson.Options);
        }
        var baseline = Build(2353, 71, 5, 110);
        Assert.NotEqual(baseline, Build(2357, 72, 7, 120));
        Assert.NotEqual(baseline, Build(2357, 71, 5, 110));
        Assert.NotEqual(baseline, Build(2353, 72, 5, 110));
        Assert.NotEqual(baseline, Build(2353, 71, 7, 110));
        Assert.NotEqual(baseline, Build(2353, 71, 5, 120));
    }

    [Theory]
    [InlineData(1)] [InlineData(2)]
    public void FateEvictedAtNoticeCapacityMustNotDisablePath(int fateCount)
    {
        var ledger = new PacketLedger();
        ledger.Add(1, 100, 0, 2353, 71, 5, 0, 0, 0, 0);
        if (fateCount == 2) ledger.Add(2, 105, 0, 2357, 72, 7, 0, 0, 0, 0);
        var rewardSeq = fateCount + 1;
        ledger.Add(rewardSeq, 110, 0, 109, Director, 0x80000010, 10, 100, 10, 0);
        for (var seq = rewardSeq + 1; seq <= PacketLedger.Capacity; seq++)
            ledger.Add(seq, 110 + seq, 0, 517, 0, 71, 1, 0, 0, 0);
        ledger.AddNotice(PacketLedger.Capacity + 1, 9051, 3000, [0, 10]);
        Assert.Equal(1, ledger.Stats.Overflow);
        Assert.Null(ledger.FateOf(1));
        if (fateCount == 2) Assert.NotNull(ledger.FateOf(2));
        var pair = ledger.PairExp(10, 3000);
        Assert.NotNull(pair);
        Assert.Equal(LinkVerdict.FateAssociated, pair.Link!.Verdict);
        Observation? record = null;
        Assert.True(ledger.Guard(() => record = PacketStamp.ForNotice(new Observation(), pair,
            ledger.PathState, ledger.Why, ledger)));
        Assert.False(ledger.Disabled);
        Assert.Equal(PacketPath.On, ledger.PathState);
        Assert.NotNull(record);
        Assert.Equal((byte)1, record.PacketPath);
        Assert.Equal(fateCount == 1 ? new long[] { 1 } : new long[] { 1, 2 }, record.PktFateSeqs);
        Assert.Equal(fateCount == 1 ? new long[] { 100 } : new long[] { 100, 105 }, record.PktFateTicksUs);
        Assert.Equal(fateCount == 1 ? new ushort[] { 2353 } : new ushort[] { 2353, 2357 }, record.PktFateCategories);
        Assert.Equal(fateCount == 1 ? new uint[] { 71 } : new uint[] { 71, 72 }, record.PktFateIds);
        Assert.Equal(fateCount == 1 ? new uint[] { 5 } : new uint[] { 5, 7 }, record.PktFateStates);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void FinalBoundaryRestoresExactAndSaturatedLightFallbacks(bool full)
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Track, full ? 8 : 0, full ? 93 : 0, 1);
        Death(ledger, 1, 100);
        ledger.Add(2, 110, 0, 109, Director, 6, full ? 9u : 0u, full ? 100u : 10u, 1, 0);
        var notice = PacketLightRecords.Stamp(new Observation(), ledger.PairLight(false, 120), ledger.PathState, ledger.Why, ledger);
        var pending = new PendingGain(0, 1800, notice, null, 9020, 1, []);
        var before = new GainSample(0, full ? 8 : 0, full ? 95 : 0, null, null, null, null, null);
        var after = new GainSample(1800, full ? 9 : 0, full ? 100 : 40, null, null, null, null, null);
        var fallback = GainRecords.Build(pending with { Context = new Observation() }, after, null, before);
        var stamped = GainRecords.Build(pending, after, null, before);
        Assert.Equal(full ? null : 10, stamped.GainAmount);
        Assert.Equal(full ? 107 : null, stamped.GainAtLeast);
        stamped = PacketStamp.LightIdentity(stamped, new Observation { GameId = 71, EnemyTrackId = Track, Form = 3 });
        stamped = PacketStamp.AtEmit(stamped, PacketPath.On, PacketPathWhy.None, Balance.Balanced);
        ledger.MarkGap("1");
        var result = PacketStamp.AtEnqueue(stamped, ledger.PathState, ledger.Why);
        Assert.Equal(fallback.GainAmount, result.GainAmount);
        Assert.Equal(fallback.GainAtLeast, result.GainAtLeast);
        Assert.Null(result.GameId); Assert.Null(result.DefeatTrackId); Assert.Null(result.Form);
        AssertNoPacketMetadata(result);
    }

    [Fact]
    public void FinalBoundaryRestoresKettleValuesAndEveryReplacedIdentityField()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Track, 0, 31, 1);
        Death(ledger, 1, 100);
        ledger.Add(2, 110, 0, 109, Director, 6, 0, 41, 1, 0);
        var notice = PacketLightRecords.Stamp(new Observation(), ledger.PairLight(false, 120), ledger.PathState, ledger.Why, ledger);
        var sampled = notice with
        {
            Kind = ObservationKind.KettleLight, LightYieldBefore = 1, LightBarBefore = 2,
            LightYieldAfter = 3, LightBarAfter = 4, LightDelta = 202, LightSource = 2, ForgeEmptied = false,
            GameId = 72, DefeatTrackId = Track, Form = 1, IsMutated = true, IsAdapted = false,
            EnemyCombatLevel = 60, EnemyElementalLevel = 50, EnemyKnowledgeLevel = 40, LightCandidateTracks = [Track]
        };
        var stamped = PacketLightRecords.Kettle(sampled, ledger.PathState, ledger.Why);
        stamped = PacketStamp.LightIdentity(stamped, new Observation { GameId = 73, Form = 2 });
        Assert.Equal(31, stamped.LightBarBefore); Assert.Equal(73u, stamped.GameId);
        ledger.Disable("hook");
        var result = PacketStamp.AtEnqueue(stamped, ledger.PathState, ledger.Why);
        Assert.Equal((1, 2, 3, 4, 202, (byte)2, false), (result.LightYieldBefore, result.LightBarBefore,
            result.LightYieldAfter, result.LightBarAfter, result.LightDelta, result.LightSource, result.ForgeEmptied));
        Assert.Equal((sampled.GameId, sampled.DefeatTrackId, sampled.Form, sampled.IsMutated, sampled.IsAdapted,
            sampled.EnemyCombatLevel, sampled.EnemyElementalLevel, sampled.EnemyKnowledgeLevel),
            (result.GameId, result.DefeatTrackId, result.Form, result.IsMutated, result.IsAdapted,
            result.EnemyCombatLevel, result.EnemyElementalLevel, result.EnemyKnowledgeLevel));
        Assert.Equal(sampled.LightCandidateTracks, result.LightCandidateTracks);
        AssertNoPacketMetadata(result);
    }

    [Theory]
    [InlineData(9)] [InlineData(13)]
    public void FinalBoundaryRestoresChainIncludingLootTier(int kind)
    {
        var ledger = new PacketLedger(); Death(ledger, 1, 100);
        ledger.Add(2, 110, 0, 12, 10, 3000, 0, 0, 0, 0);
        var original = new Observation { Kind = (ObservationKind)kind, TerritoryId = ForayZones.EurekaPyros,
            ChainNumber = 9, LootKillChainNumber = 8, ExpLinkCandidateOrdinals = [71] };
        if (kind == 13) original = PacketStamp.ForNotice(original, ledger.PairDefeat(120), ledger.PathState, ledger.Why, ledger);
        var stamped = PacketChainRecords.Apply(original, ledger, new Dictionary<long, long> { [71] = 1 });
        Assert.True(stamped.ChainFromPacket);
        ledger.Disable("hook");
        var result = PacketStamp.AtEnqueue(stamped, ledger.PathState, ledger.Why);
        Assert.Equal(original.ChainNumber, result.ChainNumber);
        Assert.Equal(original.LootKillChainNumber, result.LootKillChainNumber);
        Assert.Equal(original.LootChainTierCrossed, result.LootChainTierCrossed);
        AssertNoPacketMetadata(result);
    }

    [Fact]
    public void FinalBoundaryRestoresExpTotalsRequirementsLevelsAndFlagsAfterReplacement()
    {
        var ledger = new PacketLedger();
        ledger.Add(1, 100, 0, 109, Director, 0x80000010, 150, 1000, 50, 20);
        var original = new Observation { Kind = ObservationKind.ElementalExp, NoticeRow = 9051,
            ExpBefore = 10, ExpAfter = 999, ExpNeededBefore = 900, ExpNeededAfter = 2000,
            ExpLevelBefore = 9, ExpLevelAfter = 11, ExpLevelFrom = 9, ExpLevelTo = 11,
            PlayerElementalLevel = 10, ExpFlags = 128 | 32 };
        var stamped = PacketStamp.ForNotice(original, ledger.PairExp(50, 110), ledger.PathState, ledger.Why, ledger,
            ledger.Entries.Single(e => e.Seq == 1));
        stamped = PacketExpRecords.Apply(stamped, ledger);
        Assert.Equal(100u, stamped.ExpBefore); Assert.Equal(150u, stamped.ExpAfter);
        ledger.Disable("hook");
        var result = PacketStamp.AtEnqueue(stamped, ledger.PathState, ledger.Why);
        Assert.Equal((original.ExpBefore, original.ExpAfter, original.ExpNeededBefore, original.ExpNeededAfter,
            original.ExpLevelBefore, original.ExpLevelAfter, original.ExpLevelFrom, original.ExpLevelTo, original.ExpFlags),
            (result.ExpBefore, result.ExpAfter, result.ExpNeededBefore, result.ExpNeededAfter,
            result.ExpLevelBefore, result.ExpLevelAfter, result.ExpLevelFrom, result.ExpLevelTo, result.ExpFlags));
        AssertNoPacketMetadata(result);
    }

    [Fact]
    public void OnAtFinalBoundaryKeepsPacketValuesAndReleasesRuntimeFallbacks()
    {
        var ledger = new PacketLedger(); Death(ledger, 1, 100);
        ledger.Add(2, 110, 0, 12, 10, 3000, 0, 0, 0, 0);
        var original = PacketStamp.ForNotice(new Observation { Kind = ObservationKind.SelfDefeat,
            TerritoryId = ForayZones.EurekaPyros, ChainNumber = 9 }, ledger.PairDefeat(120), ledger.PathState, ledger.Why, ledger);
        var stamped = PacketChainRecords.Apply(original, ledger, new Dictionary<long, long>());
        var result = PacketStamp.AtEnqueue(stamped, PacketPath.On, PacketPathWhy.None);
        Assert.Equal(10u, result.ChainNumber); Assert.Equal(10u, result.PktChainNumber);
        Assert.Equal(100, result.PktTickUs);
        Assert.Null(result.PacketFallback); Assert.False(result.ChainFromPacket); Assert.Null(result.ChainBeforePacket);
    }

    [Fact]
    public void DefeatAndGroupedLootUseCandidateDeathBalancesAtEmission()
    {
        var ledger = new PacketLedger(); Death(ledger, 1, 100); Death(ledger, 2, 101);
        ledger.Add(3, 102, 0, 109, Director, 0x80000010, 10, 100, 10, 0);
        ledger.Add(4, 103, 0, 109, Director, 0x80000010, 30, 100, 10, 0);
        var map = new Dictionary<long, long> { [71] = 1, [72] = 2 };
        var defeat = PacketStamp.ForNotice(new Observation { Kind = ObservationKind.SelfDefeat }, ledger.PairDefeat(104),
            ledger.PathState, ledger.Why, ledger);
        var loot = new Observation { Kind = ObservationKind.Loot, ExpLinkCandidateOrdinals = [71, 72] };
        Assert.Null(PacketStamp.BalanceFor(defeat, ledger, map));
        Assert.Null(PacketStamp.BalanceFor(loot, ledger, map));
        ledger.Settle(1_000_000);
        foreach (var record in new[] { defeat, loot })
        {
            var result = PacketStamp.AtEmit(record, ledger.PathState, ledger.Why, PacketStamp.BalanceFor(record, ledger, map));
            Assert.Equal((byte)Balance.Imbalanced, result.PktBalance);
        }
        Assert.Null(PacketStamp.BalanceFor(loot with { ExpLinkCandidateOrdinals = [73] }, ledger, map));
        Assert.Equal(Balance.Imbalanced, PacketStamp.BalanceFor(loot with { ExpLinkCandidateOrdinals = [71, 73] }, ledger, map));
    }

    private static void AssertNoPacketMetadata(Observation record)
    {
        Assert.Equal((byte)0, record.PacketPath);
        Assert.Null(record.PacketFallback); Assert.False(record.ChainFromPacket);
        foreach (var property in typeof(Observation).GetProperties(BindingFlags.Instance | BindingFlags.Public)
                     .Where(p => p.Name.StartsWith("Pkt")))
            Assert.Null(property.GetValue(record));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(record, ObservationJson.Options));
        Assert.DoesNotContain(json.RootElement.EnumerateObject(), p => p.Name.StartsWith("pkt"));
    }
}
