using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class OccultRewardsTests
{
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);
    private static readonly Guid Track = new(2, 0, 0, new byte[8]);
    private const long At = 10_000;
    private readonly DropLinker linker = new();
    private readonly List<Observation> sent = [];

    private static Observation Loot(long at = At, uint territory = ForayZones.SouthHorn) => new()
    {
        Kind = ObservationKind.Loot, VisitId = Visit, TerritoryId = territory,
        ObservedAtMs = at, GameId = 50059, Quantity = 5
    };

    private static Observation Found(Observation defeat, uint? name, bool final, long now) =>
        defeat with { EnemyTrackId = Track, EnemyMatch = (byte)EnemyMatch.NameUnique };

    private void Defeat(long at, uint territory = ForayZones.SouthHorn) =>
        linker.Defeat(new Observation
        {
            Kind = ObservationKind.SelfDefeat, VisitId = Visit, TerritoryId = territory,
            ObservedAtMs = at, NoticeRow = 557, DefeatBy = 1, NoticeOrdinal = at
        }, 21, Found, sent.Add);

    private Observation Finish()
    {
        linker.Tick(At + 251, Found, sent.Add);
        return Assert.Single(sent, r => r.Kind == ObservationKind.Loot);
    }

    private static void Unknown(Observation loot, int candidates = 0)
    {
        Assert.Equal((byte)LootSource.NotKnown, loot.LootSource);
        Assert.Equal((byte)ExpLinkMethod.Open, loot.ExpLinkMethod);
        Assert.Equal(candidates, loot.ExpLinkCandidates);
        Assert.Null(loot.DefeatTrackId);
        Assert.Null(loot.DefeatBy);
        Assert.Null(loot.DefeatAgeMs);
        Assert.Null(loot.FateRewardId);
        Assert.Null(loot.EncounterId);
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn, 1000)]
    [InlineData(ForayZones.NorthHorn, 5000)]
    public void LoneDefeatKeepsItsLink(uint territory, int age)
    {
        Defeat(At - age, territory);
        linker.Loot(Loot(At, territory), null, sent.Add);
        var item = Finish();
        Assert.Equal((byte)LootSource.Enemy, item.LootSource);
        Assert.Equal((byte)ExpLinkMethod.SoleCandidate, item.ExpLinkMethod);
        Assert.Equal(1, item.ExpLinkCandidates);
        Assert.Equal(Track, item.DefeatTrackId);
        Assert.Equal((uint)age, item.DefeatAgeMs);
        Assert.Equal(At, item.ObservedAtMs);
    }

    [Fact]
    public void TwoDefeatsKeepBothOrdinals()
    {
        Defeat(At - 500);
        Defeat(At - 100);
        linker.Loot(Loot(), null, sent.Add);
        var item = Finish();
        Unknown(item, 2);
        Assert.Equal(new[] { At - 500, At - 100 }, item.ExpLinkCandidateOrdinals);
    }

    [Theory]
    [InlineData(-250, false)]
    [InlineData(250, true)]
    public void OneFateOnEitherSideCreditsTheEnd(int offset, bool hint)
    {
        if (offset < 0)
            linker.NoteFateEnd(Visit, 7, At + offset);
        linker.Loot(Loot(), hint ? 7u : null, sent.Add);
        if (offset > 0)
        {
            linker.Tick(At + 249, Found, sent.Add);
            Assert.Empty(sent);
            linker.NoteFateEnd(Visit, 7, At + offset);
        }
        var item = Finish();
        Assert.Equal((byte)LootSource.Skirmish, item.LootSource);
        Assert.Equal(7u, item.FateRewardId);
        Assert.Null(item.FateRewardCandidateId);
        Assert.Null(item.EncounterId);
        Assert.Null(item.DefeatTrackId);
    }

    [Fact]
    public void TwoFatesLeaveOnlyTheCandidate()
    {
        linker.NoteFateEnd(Visit, 7, At - 200);
        linker.Loot(Loot(), 7, sent.Add);
        linker.NoteFateEnd(Visit, 8, At + 5);
        var item = Finish();
        Unknown(item);
        Assert.Equal(7u, item.FateRewardCandidateId);
    }

    [Fact]
    public void OneBattleEndCreditsOnlyTheEncounter()
    {
        linker.Loot(Loot(), null, sent.Add);
        linker.NoteEncounterEnd(Visit, 12, At + 100, true);
        var item = Finish();
        Assert.Equal((byte)LootSource.CriticalEngagement, item.LootSource);
        Assert.Equal(12u, item.EncounterId);
        Assert.Null(item.FateRewardId);
        Assert.Null(item.DefeatTrackId);
        Assert.False(FateRewardTracker.IsRewardLoot(item));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnotherEndBlocksBattleCredit(bool fate)
    {
        linker.NoteEncounterEnd(Visit, 12, At - 100, true);
        linker.Loot(Loot(), null, sent.Add);
        if (fate)
            linker.NoteFateEnd(Visit, 7, At + 100);
        else
            linker.NoteEncounterEnd(Visit, 13, At + 100, true);
        Unknown(Finish());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void CancelledEncounterCannotWinOrBeIgnored(bool anotherBattle, bool fate)
    {
        linker.NoteEncounterEnd(Visit, 12, At - 100, false);
        if (anotherBattle)
            linker.NoteEncounterEnd(Visit, 13, At - 50, true);
        if (fate)
            linker.NoteFateEnd(Visit, 7, At - 10);
        linker.Loot(Loot(), null, sent.Add);
        Unknown(Finish());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LateEndVetoesTheDefeat(bool fate)
    {
        Defeat(At - 1000);
        linker.Loot(Loot(), null, sent.Add);
        if (fate)
            linker.NoteFateEnd(Visit, 7, At + 100);
        else
            linker.NoteEncounterEnd(Visit, 12, At + 100, true);
        Unknown(Finish(), 1);
    }

    [Fact]
    public void FinishingHintAloneStillBlocksEnemyCredit()
    {
        Defeat(At - 1000);
        linker.Loot(Loot(), 7, sent.Add);
        var item = Finish();
        Unknown(item, 1);
        Assert.Equal(7u, item.FateRewardCandidateId);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(28u)]
    public void CurrencyIsNeverAnItemReward(uint id)
    {
        linker.NoteFateEnd(Visit, 7, At);
        linker.Loot(Loot() with { GameId = id }, null, sent.Add);
        Unknown(Finish());
    }

    [Fact]
    public void NoEvidenceInTheWindow()
    {
        Defeat(At - 5001);
        linker.NoteFateEnd(Visit, 7, At - 251);
        linker.Loot(Loot(), null, sent.Add);
        linker.NoteEncounterEnd(Visit, 12, At + 251, true);
        Unknown(Finish());
    }

    [Fact]
    public void RecordingChangeDropsPendingLootAndEndHistory()
    {
        linker.FollowRecordingVersion(1);
        linker.NoteFateEnd(Visit, 7, At);
        linker.Loot(Loot(), null, sent.Add);
        linker.FollowRecordingVersion(2);
        Assert.Equal(0, linker.PendingCount);
        linker.Loot(Loot(), null, sent.Add);
        Unknown(Finish());
    }

    [Fact]
    public void EnemyCanResolveAfterTheEndWindowCloses()
    {
        var defeat = new Observation
        {
            Kind = ObservationKind.SelfDefeat, VisitId = Visit, TerritoryId = ForayZones.SouthHorn,
            ObservedAtMs = At - 100, DefeatBy = 1
        };
        DropLinker.Resolver waiting = (_, _, _, _) => null;
        linker.Defeat(defeat, 21, waiting, sent.Add);
        linker.Loot(Loot(), null, sent.Add);
        linker.Tick(At + 300, waiting, sent.Add);
        Assert.Empty(sent);
        linker.Tick(At + 500, Found, sent.Add);
        var item = Assert.Single(sent, r => r.Kind == ObservationKind.Loot);
        Assert.Equal((byte)LootSource.Enemy, item.LootSource);
        Assert.Equal(Track, item.DefeatTrackId);
        Assert.Equal(At, item.ObservedAtMs);
    }

    [Fact]
    public void LostEndCannotTurnAConflictIntoEnemyCredit()
    {
        Defeat(At - 1000);
        linker.NoteFateEnd(Visit, 7, At);
        linker.Loot(Loot(), null, sent.Add);
        for (uint id = 1; id <= 64; id++)
            linker.NoteFateEnd(Visit, id, At + 251);
        Unknown(Finish(), 1);
    }

    [Fact]
    public void VisitChangeOpensPendingLootAndForgetsEnds()
    {
        linker.NoteFateEnd(Visit, 7, At);
        linker.Loot(Loot(), null, sent.Add);
        linker.FlushOtherVisits(Guid.Empty, sent.Add);
        Unknown(Assert.Single(sent));
        sent.Clear();
        linker.Loot(Loot() with { VisitId = Guid.Empty }, null, sent.Add);
        Unknown(Finish());
    }

    [Theory]
    [InlineData(ForayZones.EurekaAnemos, true)]
    [InlineData(ForayZones.BozjanSouthernFront, false)]
    [InlineData(ForayZones.DelubrumReginae, false)]
    public void OtherTerritoriesKeepTheirExistingDropLinkerPath(uint territory, bool open)
    {
        Defeat(At - 100, territory);
        linker.Loot(Loot(At, territory), null, sent.Add);
        var item = Assert.Single(sent, r => r.Kind == ObservationKind.Loot);
        Assert.Null(item.LootSource);
        Assert.Equal((byte)(open ? ExpLinkMethod.Open : ExpLinkMethod.SoleCandidate), item.ExpLinkMethod);
        Assert.Equal(open ? (Guid?)null : Track, item.DefeatTrackId);
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn)]
    [InlineData(ForayZones.NorthHorn)]
    [InlineData(ForayZones.DelubrumReginae)]
    [InlineData(ForayZones.DelubrumReginaeSavage)]
    public void NumericPickupWithoutChatUsesTheExistingEnemyLink(uint territory)
    {
        var intake = new LootIntake(new LootPairing());
        Defeat(At - 100, territory);
        var result = intake.Row(Visit, 1233, i => i == 0 ? 50059 : 5, territory, At)!.Value;
        Assert.True(result.Record);
        linker.Loot(Loot(At, territory) with
        {
            NoticeRow = 1233, GameId = result.ItemId, Quantity = result.Quantity
        }, null, sent.Add);
        var item = Finish();
        Assert.Equal(Track, item.DefeatTrackId);
        Assert.Equal(5u, item.Quantity);
        Assert.Null(item.PktOwnerSeq);
        Assert.Equal(LootIntake.ChatOutcome.Paired,
            intake.Chat(Visit, true, [50059], "5", null, null, At + 10).Outcome);
    }

    [Theory]
    [InlineData(2071u)]
    [InlineData(2072u)]
    public void LateRewardRowCannotBecomeAnEnemyDrop(uint row)
    {
        Defeat(At - 100);
        linker.Loot(Loot() with { NoticeOrdinal = 4, Quantity = null }, null, sent.Add);
        Assert.False(linker.RevisePickup(Guid.Empty, 4, row, 50059, 1));
        Assert.True(linker.RevisePickup(Visit, 4, row, 50059, 1));
        Assert.False(linker.RevisePickup(Visit, 4, row, 50059, 1));
        var result = Finish();
        Assert.Equal(row, result.NoticeRow);
        Assert.Equal(1u, result.Quantity);
        Unknown(result, 1);
    }

    [Theory]
    [InlineData(1232u, false)]
    [InlineData(1233u, false)]
    [InlineData(2071u, true)]
    [InlineData(2072u, true)]
    public void OnlyRewardRowsCanClaimTheSingleFateEnd(uint row, bool reward)
    {
        linker.NoteFateEnd(Visit, 7, At);
        linker.Loot(Loot() with { NoticeRow = row }, null, sent.Add);
        var result = Finish();
        Assert.Equal(reward ? 7u : (uint?)null, result.FateRewardId);
        Assert.Equal(reward, FateRewardTracker.IsRewardLoot(result));
    }

    [Fact]
    public void FieldZonesStayOnTheirDedicatedRoute()
    {
        var intake = new LootIntake(new LootPairing());
        foreach (var zone in new[] { ForayZones.BozjanSouthernFront, ForayZones.Zadnor })
            Assert.Null(intake.Row(Visit, 1232, _ => 42, zone, At));
    }

    [Fact]
    public void TonightThreeChatPickupsBeforeRow557StayUnknown()
    {
        var intake = new LootIntake(new LootPairing());
        linker.NoteFateEnd(Visit, 7, -287_000);
        void Chat(long at, uint id, uint quantity)
        {
            var read = intake.Chat(Visit, true, [id], $"You obtain {quantity} items.", null, null, at);
            Assert.Equal(LootIntake.ChatOutcome.Taken, read.Outcome);
            linker.Loot(Loot(at) with { GameId = read.ItemId, Quantity = read.Quantity }, null, sent.Add);
        }
        Chat(0, 50059, 5);
        Chat(100, 47728, 1);
        Chat(200, 50059, 5);
        Defeat(1900);
        linker.Tick(2000, Found, sent.Add);
        var loot = sent.Where(r => r.Kind == ObservationKind.Loot).ToArray();
        Assert.Equal(new uint?[] { 50059, 47728, 50059 }, loot.Select(r => r.GameId));
        Assert.Equal(new uint?[] { 5, 1, 5 }, loot.Select(r => r.Quantity));
        Assert.All(loot, item => Unknown(item));
    }

    [Fact]
    public void TonightRow557OneSecondBeforeChatCreditsEnemy()
    {
        Defeat(0);
        linker.Loot(Loot(1000), null, sent.Add);
        var item = Finish();
        Assert.Equal((byte)LootSource.Enemy, item.LootSource);
        Assert.Equal(Track, item.DefeatTrackId);
        Assert.Equal(1000u, item.DefeatAgeMs);
    }
}
