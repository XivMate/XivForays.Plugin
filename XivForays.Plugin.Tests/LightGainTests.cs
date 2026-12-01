using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class LightGainTests
{
    [Theory]
    [InlineData(9020u, 1)]
    [InlineData(9021u, 2)]
    [InlineData(9026u, 7)]
    [InlineData(9027u, 8)]
    [InlineData(3743u, 9)]
    public void LightRowsMapToTypes(uint row, int type) => Assert.Equal((byte)type, LightGainRows.Type(row));

    [Theory]
    [InlineData(9019u)]
    [InlineData(9028u)]
    [InlineData(3741u)]
    [InlineData(0u)]
    public void OtherRowsAreNotLight(uint row) => Assert.Null(LightGainRows.Type(row));

    [Fact]
    public void KettleOnlyInPagosAndPyros()
    {
        Assert.True(LightGainRows.InKettleZone(ForayZones.EurekaPagos));
        Assert.True(LightGainRows.InKettleZone(ForayZones.EurekaPyros));
        Assert.False(LightGainRows.InKettleZone(ForayZones.EurekaAnemos));
        Assert.False(LightGainRows.InKettleZone(ForayZones.EurekaHydatos));
    }

    private static GainKill Kill(long at, uint id) => new(at, id, false, false, 0, 1, Guid.NewGuid());

    [Fact]
    public void KillLinksWithinThreeSecondsBefore()
    {
        var kills = new GainKills();
        kills.Add(Kill(10_000, 1));
        kills.Add(Kill(11_000, 2));
        var link = kills.Find(12_500);
        Assert.NotNull(link);
        Assert.Equal(2u, link!.Value.Kill.GameId);
        Assert.Equal(1500u, link.Value.GapMs);
    }

    [Fact]
    public void KillBoundariesAreInclusiveAtZeroAndThreeThousand()
    {
        var kills = new GainKills();
        kills.Add(Kill(10_000, 1));
        Assert.NotNull(kills.Find(10_000));
        Assert.NotNull(kills.Find(13_000));
        Assert.Null(kills.Find(13_001));
        Assert.Null(kills.Find(9_999));
    }

    [Fact]
    public void ChainNoticeAfterTheLightNoticeIsAttached()
    {
        var chains = new ChainNotices();
        chains.Add(7, 10_900);
        chains.Add(8, 14_000);
        var found = chains.Find(10_000, 10_000);
        Assert.Equal(7u, found!.Value.Number);
        Assert.Equal(900, found.Value.GapMs);
    }

    [Fact]
    public void ChainNoticeBeforeTheKillIsAttachedAndFarOnesAreNot()
    {
        var chains = new ChainNotices();
        chains.Add(30, 9_000);
        Assert.Equal(30u, chains.Find(10_000, 10_500)!.Value.Number);
        Assert.Null(chains.Find(13_001, 13_001));
    }

    [Fact]
    public void KillAfterTheLightNoticeIsFoundByFindAfter()
    {
        var kills = new GainKills();
        kills.Add(Kill(10_800, 5));
        Assert.Null(kills.Find(10_000));
        Assert.Equal(5u, kills.FindAfter(10_000, 1800)!.Value.Kill.GameId);
        Assert.Equal(800u, kills.FindAfter(10_000, 1800)!.Value.GapMs);
        Assert.Null(kills.FindAfter(10_000, 500));
    }

    [Fact]
    public void UpsertFillsTheEntryOfTheSameDefeat()
    {
        var kills = new GainKills();
        kills.Upsert(new GainKill(10_000, null, null, null, null, 1, null, 77));
        kills.Upsert(Kill(10_000, 5));
        var link = kills.Find(10_500)!.Value.Kill;
        Assert.Equal(5u, link.GameId);
        Assert.Equal(77u, link.NameId);
    }

    [Fact]
    public void NoKillMeansNoLink()
    {
        Assert.Null(new GainKills().Find(5000));
    }

    [Fact]
    public void BeforeSampleIsNewestAtOrBeforeCutoff()
    {
        var samples = new GainSamples();
        samples.Add(new GainSample(1000, 1, 10, 100, 500, 5, 5, false));
        samples.Add(new GainSample(2000, 1, 22, 150, 500, 5, 5, false));
        samples.Add(new GainSample(3000, 1, 35, 200, 500, 5, 5, false));
        Assert.Equal(22, samples.Before(2500)!.Value.Bar);
        Assert.Equal(10, samples.Before(1000)!.Value.Bar);
        Assert.Null(samples.Before(999));
    }

    [Fact]
    public void NoticeNetDedupesAndThrottlesAndSkipsLightRows()
    {
        var net = new NoticeNet();
        Assert.False(net.Accept(9020, [], 0));
        Assert.True(net.Accept(500, [1, 2], 0));
        Assert.False(net.Accept(500, [1, 2], 1000));
        Assert.True(net.Accept(500, [1, 3], 1000));
        Assert.True(net.Accept(500, [1, 2], NoticeNet.DedupeMs + 1));
        var fresh = new NoticeNet();
        var accepted = 0;
        for (uint row = 1; row <= 40; row++)
            if (fresh.Accept(row, [], 100))
                accepted++;
        Assert.Equal(NoticeNet.MaxPerWindow, accepted);
    }

    [Fact]
    public void ExpBuffsAreAllowListed()
    {
        Assert.True(ContextRules.IsAllowedStatusName("Elemental EXP Up"));
        Assert.True(ContextRules.IsAllowedStatusName("Elemental Blessing: EXP"));
        Assert.True(ContextRules.IsAllowedStatusName("Elemental Harmony"));
        Assert.False(ContextRules.IsAllowedStatusName("Medicated"));
    }

    [Fact]
    public void LogLineIsNumbersOnly()
    {
        var o = new Observation
        {
            Kind = ObservationKind.LightGain, NoticeRow = 9021, GainType = 2, GainBarBefore = 25, GainBarAfter = 37,
            GainYieldBefore = 3, GainYieldAfter = 3, GameId = 77, GainKillGapMs = 420, ChainNumber = 12,
            Situation = new PlayerContext { Statuses = [[1732, 0, 0], [1461, 0, 100]], GroupSize = 2 }
        };
        var line = LightGainLog.Line(o);
        Assert.Contains("amount 12", line);
        Assert.Contains("buffs 1732,1461", line);
        Assert.Contains("gap 420 ms", line);
    }

    [Fact]
    public void KindNumbersAreStable()
    {
        Assert.Equal(22, (int)ObservationKind.LightGain);
        Assert.Equal(23, (int)ObservationKind.Notice);
    }

    // ---- Job 2336L: the Horus FATE completion and the kettle wrap, replayed in the order seen on 20 Nov (23:33:50 UTC).

    private const long Notice = 5_000_000;

    private static PendingGain Pending(uint row = 9022, byte type = 3) =>
        new(Notice, Notice + 1800, new Observation { Kind = ObservationKind.LightGain, TerritoryId = ForayZones.EurekaPyros }, null, row, type, []);

    private static GainSample Sample(long at, int yield, int bar) => new(at, yield, bar, null, null, null, null, null);

    [Fact]
    public void FateCompletionNotedSeventyMsAfterTheNoticeStillLinks()
    {
        var fates = new GainFates();
        fates.Upsert(new GainFate(Notice + 67, 1359, 1)); // reward window opened 67 ms after the light notice
        var found = fates.Find(Notice);
        Assert.NotNull(found);
        Assert.Equal(1359u, found!.Value.Fate.FateId);
        Assert.Equal((byte)1, found.Value.Fate.Rank);
        Assert.Equal(-67, found.Value.GapMs);
    }

    [Fact]
    public void FatePolledBeforeTheNoticeLinksAndRankIsMergedLater()
    {
        var fates = new GainFates();
        fates.Upsert(new GainFate(Notice - 900, 1359)); // the FATE table poll, once a second
        fates.Upsert(new GainFate(Notice + 67, 1359, 1)); // the reward window, same FATE
        var found = fates.Find(Notice)!.Value;
        Assert.Equal(Notice - 900, found.Fate.AtMs);
        Assert.Equal((byte)1, found.Fate.Rank);
        Assert.Equal(900, found.GapMs);
    }

    [Fact]
    public void FateOutsideTheWindowDoesNotLink()
    {
        var fates = new GainFates();
        fates.Upsert(new GainFate(Notice - GainFates.BeforeMs - 1, 7));
        fates.Upsert(new GainFate(Notice + GainFates.AfterMs + 1, 8));
        Assert.Null(fates.Find(Notice));
    }

    [Fact]
    public void FateGainReplayNamesTheFateAndNotNone()
    {
        // 23:33:50: bright light, no kill in 3 s, yield 1 bar 47 before, yield 2 bar 29 after, then the gold reward window.
        var fate = (new GainFate(Notice + 67, 1359, 1), -67L);
        var record = GainRecords.Build(Pending(), Sample(Notice + 1800, 2, 29), null, Sample(Notice - 700, 1, 47), fate);
        Assert.Equal(GainSources.Fate, record.GainSource);
        Assert.Equal(1359u, record.FateRewardId);
        Assert.Equal((byte)1, record.GainFateRank);
        Assert.Equal(-67, record.GainFateGapMs);
        Assert.Null(record.GameId);
        Assert.Equal(82, record.GainAmount);
        Assert.Null(record.GainAtLeast);
        var line = LightGainLog.Line(record);
        Assert.Contains("amount 82", line);
        Assert.Contains("source FATE", line);
        Assert.Contains("fate 1359 gold", line);
        Assert.Contains("kill none", line);
    }

    [Fact]
    public void KillGainIsSourceKillAndKillPlusFateIsBoth()
    {
        var kill = (new GainKill(Notice - 100, 77, false, false, 0, 1, Guid.NewGuid()), 100u);
        var killOnly = GainRecords.Build(Pending(9020, 1), Sample(Notice + 1800, 0, 62), kill, Sample(Notice - 700, 0, 49), null);
        Assert.Equal(GainSources.Kill, killOnly.GainSource);
        Assert.Null(killOnly.FateRewardId);
        Assert.Equal(13, killOnly.GainAmount);
        var both = GainRecords.Build(Pending(), Sample(Notice + 1800, 0, 62), kill, Sample(Notice - 700, 0, 49), (new GainFate(Notice, 5, 2), 0L));
        Assert.Equal(GainSources.Both, both.GainSource);
        Assert.Equal(77u, both.GameId);
        Assert.Equal(5u, both.FateRewardId);
    }

    [Fact]
    public void NothingLinkedIsSourceNone()
    {
        var record = GainRecords.Build(Pending(9020, 1), Sample(Notice + 1800, 0, 20), null, Sample(Notice - 700, 0, 10), null);
        Assert.Equal(GainSources.None, record.GainSource);
        Assert.Equal(10, record.GainAmount);
    }

    [Theory]
    [InlineData(0, 85, 1, 2, 17)] // 23:19:48 feeble kill: bar 85 wraps to 2 with the yield 0 to 1
    [InlineData(1, 47, 2, 29, 82)] // 23:33:50 Horus FATE, bright
    [InlineData(4, 65, 5, 18, 53)] // 22:39 bright: inside the bright range seen without a wrap (50 to 90)
    public void WrapIsExactWithOneHundredBarPointsPerYield(int y0, int b0, int y1, int b1, int expected)
    {
        var gain = KettleLightChain.Gain(new KettleReading(y0, b0), new KettleReading(y1, b1), KettleLightChain.BarCap);
        Assert.Equal(expected, gain.Amount);
        Assert.Null(gain.AtLeast);
    }

    [Fact]
    public void FillingTheKettleGivesOnlyALowerBound()
    {
        // 22:59:54 bright 98 -> yield 9 bar 100: the bar is held at 100, whatever was left over is lost.
        var gain = KettleLightChain.Gain(new KettleReading(8, 98), new KettleReading(9, 100), 100);
        Assert.Null(gain.Amount);
        Assert.Equal(2, gain.AtLeast);
        var full = KettleLightChain.Gain(new KettleReading(9, 100), new KettleReading(9, 100), 100);
        Assert.Equal(0, full.Amount);
    }

    [Fact]
    public void ForgeDropAndMissingReadingsAreNotGains()
    {
        Assert.Equal(new GainAmount(null, null), KettleLightChain.Gain(new KettleReading(9, 100), new KettleReading(0, 0), 100));
        Assert.Equal(new GainAmount(null, null), KettleLightChain.Gain(null, new KettleReading(1, 5), 100));
        Assert.Equal(new GainAmount(null, null), KettleLightChain.Gain(new KettleReading(1, 5), new KettleReading(2, 5), null));
    }

    [Fact]
    public void WrappedKillGainIsNotWrapQuestionMark()
    {
        var wrapped = GainRecords.Build(Pending(9020, 1), Sample(Notice + 1800, 1, 2), null, Sample(Notice - 700, 0, 85), null);
        Assert.Equal(17, wrapped.GainAmount);
        Assert.Contains("amount 17", LightGainLog.Line(wrapped));
    }

    [Fact]
    public void KettleFillingGainIsShownAsAtLeast()
    {
        var full = GainRecords.Build(Pending(), Sample(Notice + 1800, 9, 100), null, Sample(Notice - 700, 8, 98), null);
        Assert.Null(full.GainAmount);
        Assert.Equal(2, full.GainAtLeast);
        Assert.Contains("(at least 2)", LightGainLog.Line(full));
    }

    [Fact]
    public void TableAndCsvShowTheFateAndTheTier()
    {
        var row = new LightRow(DateTimeOffset.UtcNow, null, null, 3, 82, false, "", false, false, null, null, 3, "", "1732", 47, 29, 1, 2, null, null, null, null,
            null, 9022, GainSources.Fate, 1359, 1, "Horus, the Test", null);
        Assert.Equal("FATE Horus, the Test (gold)", row.EnemyText);
        Assert.Equal("82", row.AmountText);
        Assert.Equal(LightRow.CsvHeader.Split(',').Length + 1, row.Csv().Split(',').Length); // the name holds one quoted comma
        Assert.Equal("FATE id 1359", (row with { FateName = "", FateRank = null }).EnemyText);
        Assert.Equal(">=2", (row with { Amount = null, AmountMin = 2, Wrapped = true }).AmountText);
        Assert.Equal("none", (row with { FateId = null, Source = 0 }).EnemyText);
        Assert.Equal("emptied 8>0", (row with { Type = 9, Amount = null, Wrapped = true, YieldBefore = 8, YieldAfter = 0 }).AmountText);
        Assert.Equal("wrap?", (row with { Type = 1, Amount = null, Wrapped = true, YieldBefore = 8, YieldAfter = 0 }).AmountText);
    }

    [Fact]
    public void KettleLinkerCountsAFateNotedAfterTheLightChange()
    {
        var late = LightLinker.Link(10_000, [], [new LightFate(10_800, 1359, 1)]);
        Assert.Equal(LightLinkKind.Fate, late.Kind);
        Assert.Equal(0u, late.AgeMs);
        Assert.Equal(LightLinkKind.None, LightLinker.Link(10_000, [], [new LightFate(10_000 + LightLinker.FateLateMs + 1, 1359, 1)]).Kind);
    }
}
