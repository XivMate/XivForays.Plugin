using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Occult Crescent collector capture (job 1826-B2). "Recorded" data below comes from the South Horn records of
/// 22 Nov to 22 Dec 2026. Those records hold no coffer notice (10985), no treasure buff, no carrot and no Demiatma,
/// so every notice, buff edge and journal here is assumed: these tests prove the rules, not the game.
/// </summary>
public class OccultCollectTests
{
    private static readonly Guid Visit = new(7, 0, 0, new byte[8]);

    // Recorded: a kind 11 pot coffer and the kind 7 end of the pot FATE before it (Unix ms).
    public static TheoryData<uint, int, uint, long, long> RecordedPotCoffers => new()
    {
        { 2014743, 1, 1977, 1795894976215, 1795895041433 },
        { 2014741, 3, 1977, 1795894976215, 1795895346335 },
        { 2014743, 1, 1976, 1795896784716, 1795896939108 },
        { 2014743, 1, 1977, 1795898611453, 1795898766200 },
        { 2014741, 3, 1977, 1795904156876, 1795904225429 },
        { 2014743, 1, 1976, 1795905969149, 1795906006296 },
        { 2014742, 2, 1977, 1795907802107, 1795907839511 },
        { 2014742, 2, 1976, 1796723838724, 1796723887780 }
    };

    // The same last check as the Eureka list: a full journal of 30 quests leaves only the listed ones on the record.
    [Theory]
    [InlineData(ForayZones.SouthHorn)]
    [InlineData(ForayZones.NorthHorn)]
    public void TheLastCheckBeforeTheQueueKeepsOnlyListedOccultQuests(ushort territory)
    {
        uint[] journal = [70855, 70991, 71039, .. Enumerable.Range(0, 27).Select(i => 69_000u + (uint)i)];
        var record = new Observation { Kind = ObservationKind.Loot, TerritoryId = territory, VisitId = Visit };

        Assert.Equal(new uint[] { 70855, 70991, 71039 },
            EurekaQuests.Keep(record with { ActiveRelicQuests = journal })!.ActiveRelicQuests);
        Assert.Equal(new uint[] { 70855, 70991, 71039 }, OccultQuests.Stamp(record,
            () => journal.Select(id => new QuestStep(id, 1)).ToArray()).ActiveRelicQuests);
        Assert.Null(EurekaQuests.Keep(record)!.ActiveRelicQuests);
    }

    [Theory]
    [MemberData(nameof(RecordedPotCoffers))]
    public void RecordedPotCofferIsOfferedToTheMatcherAndKeepsItsPotFate(uint baseId, int grade, uint fate,
        long fateEnd, long sighted)
    {
        Assert.Equal((byte)grade, FieldworkRows.BunnyCofferGrade(baseId));

        var hunt = new PotHunt();
        hunt.Buff(Visit, false, fateEnd - 1000);
        hunt.NoteFateEnd(Visit, fate, fateEnd);
        for (var at = fateEnd + 1000; at <= sighted; at += 5000)
            hunt.Buff(Visit, true, at);
        hunt.Buff(Visit, true, sighted);

        var records = new List<Observation>();
        var matcher = new BunnyCofferMatcher();
        var context = new Observation
        {
            VisitId = Visit, TerritoryId = ForayZones.SouthHorn, ObservedAtMs = sighted - 500
        };
        var notice = hunt.Stamp(BunnyNotice.Structured(context, sighted - 500, default, 10985, [])!.Value);
        matcher.Found(notice.Context, notice.MonoMs, records.Add);
        Assert.True(matcher.Seen(new CofferSighting(1, baseId, (byte)grade, Vector3.Zero, new Vector3(3, 0, 0),
            sighted, sighted)));
        matcher.Loot(47743, 1, sighted + 4000, false, false);
        matcher.EndVisit(sighted + 60_000, records.Add);

        var record = Assert.Single(records);
        Assert.Equal(fate, record.PotFateId);
        Assert.Null(record.PotContinuation);
        Assert.Equal(baseId, record.GameId);
        Assert.Equal(BunnyCofferOutcome.Opened, record.CofferOutcome);
    }

    private static PotHunt Hunting(params (uint Fate, long At)[] ends)
    {
        var hunt = new PotHunt();
        hunt.Buff(Visit, false, 0);
        foreach (var (fate, at) in ends)
            hunt.NoteFateEnd(Visit, fate, at);
        hunt.Buff(Visit, true, 100_000);
        return hunt;
    }

    [Fact]
    public void NoEndOrTwoPotFatesOrAnEndOutsideTheBoundsStaysUnlinked()
    {
        Assert.Null(Hunting().Note(Visit, 10985, 100_000).FateId);
        Assert.Null(Hunting((1976, 99_000), (1977, 101_000)).Note(Visit, 10985, 100_000).FateId);
        Assert.Null(Hunting((1976, 100_000 - PotHunt.FateBeforeBuffMs - 1)).Note(Visit, 10985, 100_000).FateId);
        Assert.Null(Hunting((1976, 100_000 + PotHunt.FateAfterBuffMs + 1)).Note(Visit, 10985, 100_000).FateId);
        Assert.Null(Hunting((1968, 99_000)).Note(Visit, 10985, 100_000).FateId);
    }

    // Recorded 1 to 17 Nov: the buff started 0 to 1 s after the last progress line of the pot FATE.
    [Theory]
    [InlineData(2072u)]
    [InlineData(2073u)]
    public void NorthHornPotFatesStartAHuntToo(uint fate) =>
        Assert.Equal(fate, Hunting((fate, 99_000), (2076, 98_000)).Note(Visit, 10985, 100_000).FateId);

    [Fact]
    public void BuffAlreadyUpAtTheFirstLookIsNeverLinked()
    {
        var hunt = new PotHunt();
        hunt.NoteFateEnd(Visit, 1976, 99_000);
        hunt.Buff(Visit, true, 100_000);
        Assert.Null(hunt.Note(Visit, 10985, 100_000).FateId);
    }

    [Fact]
    public void LostBuffAndAnotherVisitEndTheHunt()
    {
        var hunt = Hunting((1976, 99_000));
        Assert.Equal(1976u, hunt.Note(Visit, 10985, 100_000 + PotHunt.BuffGapMs).FateId);
        Assert.Null(hunt.Note(Visit, 10985, 100_001 + PotHunt.BuffGapMs).FateId);
        Assert.Null(hunt.Note(Guid.NewGuid(), 10985, 100_000).FateId);

        hunt.Buff(Visit, false, 200_000);
        hunt.Buff(Visit, true, 201_000);
        Assert.Null(hunt.Note(Visit, 10985, 201_000).FateId);
    }

    [Fact]
    public void RecordsAfterTheSecondCofferOfferAreMarked()
    {
        var hunt = Hunting((1977, 99_000));
        Assert.Equal((1977u, null), hunt.Note(Visit, 10986, 100_000));
        Assert.Equal((1977u, null), hunt.Note(Visit, 10994, 100_000));
        Assert.Equal((1977u, true), hunt.Note(Visit, 10985, 100_001));
        // A hint from before the offer that is only handled after it.
        Assert.Equal((1977u, null), hunt.Note(Visit, 10987, 99_999));
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn, 10996u)]
    [InlineData(ForayZones.EurekaPagos, 9002u)]
    public void CarrotBunnyAndEurekaNoticesAreNotStamped(uint territory, uint row)
    {
        var context = new Observation { VisitId = Visit, TerritoryId = territory };
        var notice = Hunting((1976, 99_000)).Stamp(BunnyNotice.Structured(context, 100_000, default, row, [])!.Value);
        Assert.Null(notice.Context.PotFateId);
    }

    private static QuestStep[] Journal => [new(65822, 1), new(70855, 2), new(69506, 3), new(70850, 255)];

    [Theory]
    [InlineData((int)ObservationKind.Loot)]
    [InlineData((int)ObservationKind.FateReward)]
    [InlineData((int)ObservationKind.CriticalEncounter)]
    public void OnlyListedQuestsLeave(int kind)
    {
        var record = new Observation { Kind = (ObservationKind)kind, TerritoryId = ForayZones.SouthHorn };
        var stamped = OccultQuests.Stamp(record, () => Journal);
        Assert.Equal([70855u, 70850u], stamped.ActiveRelicQuests);
        Assert.Null(stamped.ActiveQuests);
    }

    [Fact]
    public void UnreadableJournalAndOtherZonesAndKindsAreLeftAlone()
    {
        var loot = new Observation { Kind = ObservationKind.Loot, TerritoryId = ForayZones.SouthHorn };
        Assert.Null(OccultQuests.Stamp(loot, () => null).ActiveRelicQuests);
        Assert.Same(loot, OccultQuests.Stamp(loot, () => throw new InvalidOperationException()));
        Assert.Empty(OccultQuests.Stamp(loot, () => [new(65822, 1)]).ActiveRelicQuests!);

        var eureka = loot with { TerritoryId = ForayZones.EurekaPagos };
        Assert.Same(eureka, OccultQuests.Stamp(eureka, () => Journal));
        var kill = loot with { Kind = ObservationKind.SelfDefeat };
        Assert.Same(kill, OccultQuests.Stamp(kill, () => Journal));
    }

    [Fact]
    public void QuestListHasNoEurekaOrBozjaIds()
    {
        Assert.All(OccultQuests.Ids, id => Assert.InRange(id, 70845u, 71054u));
        Assert.Equal(21, OccultQuests.Ids.Count);
    }
}
