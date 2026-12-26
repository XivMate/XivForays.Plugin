using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Capture revision 86: what a second reader found wrong in 84 and 85.</summary>
public sealed class FightRepairTests
{
    private const uint Enemy = 0x40000001;
    private static readonly Observation Death = new()
    {
        Kind = ObservationKind.DeathPacket, TerritoryId = ForayZones.Zadnor
    };

    private static Observation Close(FightBook book, int version = 1) =>
        DamageRecords.Fight(Death, book.Close(Enemy, 7, 5, version, true, 60_000_000), 0);

    [Fact]
    public void OverkillCannotExplainAnEarlierUnreportedFall()
    {
        var book = new FightBook(1);
        book.Add(Enemy, 7, 5, 1000, 1000, FightSide.Own, 1, FightBlow.Hit, 100, 1, true);
        book.Observe(Enemy, 7, 5, 900);
        book.Observe(Enemy, 7, 5, 400);
        book.Add(Enemy, 7, 5, 400, 1000, FightSide.Own, 1, FightBlow.Hit, 900, 1, true);
        var death = Close(book);
        Assert.Equal(1000, death.FightDamage![0]);
        Assert.Equal(500, death.FightMissing);
    }

    [Fact]
    public void TwoRemoteSlotsCannotHideTheLossOfALocalMember()
    {
        var party = new FightParty();
        party.Set([1, 2, 0], true);
        Assert.False(FightParty.Missing(0, 130, 975));
        Assert.False(party.Same([1, 0, 0]));
    }

    [Fact]
    public void UnreadableRosterDuringAReportedHealSurvivesRecovery()
    {
        var book = new FightBook(1);
        var party = new FightParty();
        party.Set([1, 2], true);
        book.Add(Enemy, 7, 5, 1000, 1000, FightSide.Own, 1, FightBlow.Hit, 200, party.Version, party.Read);
        party.Set([1, 0], false);
        book.PartyUnread(); // As the hook does after each look at a party it can't read.
        book.Heal(Enemy, 7, 5, 800, FightSide.Unknown, 2, 50, 7, 1000);
        party.Set([1, 2], true);
        Assert.Equal((byte?)0, Close(book, party.Version).FightRoster);
    }

    [Fact]
    public void OpenPickupKeepsItsGapWhenTheJournalNoLongerHasTheDeath()
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Guid.Empty, ForayZones.SouthHorn, 1);
        ledger.Add(1, 950_000, Enemy, 6, 0, 0, 0, 0, 0, 0);
        ledger.Add(2, 1_000_000, Enemy + 1, 6, 0, 0, 0, 0, 0, 0);
        ledger.Add(3, 1_017_500, 1, 517, 1232, 5, 1, 0, 0, 0);
        var row = new Observation { Kind = ObservationKind.Loot, TerritoryId = ForayZones.SouthHorn, NoticeRow = 1232 };
        var pair = new PacketLedger.NoticePairing(3, 1_017_500, ledger.LinkOf(3), false);
        var loot = PacketStamp.ForNotice(row, pair, PacketPath.On, PacketPathWhy.None, ledger);
        Assert.Null(loot.PktOwnerSeq);
        Assert.Equal(2L, loot.PktOrderDeathSeq);
        Assert.Equal(new long[] { 950_000, 1_000_000 }, loot.PktCandidateTicksUs);
        ledger.Reset("visit");
        var held = PacketLootRecords.AtEmit(loot, ledger);
        Assert.Equal(17.5, DamageRecords.Gap(held, ledger).PktGapMs);
    }

    [Fact]
    public void ARejectedSingleRecordHasADistinctTooLargeCountForTheHeartbeat()
    {
        var batcher = new ObservationBatcher();
        var queue = new UnsentQueue();
        var uploader = new ObservationUploader(batcher, queue, new UploadPolicy(),
            () => UploadScope.Everything, () => "1",
            (_, _, _) => Task.FromResult(UploadResult.Of(413)), () => 100_000, _ => { });
        uploader.Enable();
        batcher.Enqueue(Death);
        uploader.Tick(CancellationToken.None);
        Assert.Equal(0L, queue.Status.Records);
        // The sources used for recordsLost[2] and recordsLost[3] in ObservationService.Lost.
        Assert.Equal((0L, 1L), (batcher.DroppedRefused + queue.Status.RefusedRecords, batcher.DroppedTooLarge + queue.Status.TooLargeRecords));
    }

    private const uint Me = 0x10000001, Stranger = 0x10000004;
    private const long Second = 1_000_000;

    /// <summary>Both memories as the hook keeps them: a hit, then its health, target and the time once a frame.</summary>
    private sealed class Rig
    {
        public readonly FightBook Book = new();
        public readonly DamageAccumulator Damage = new();
        private uint sequence;

        public void Hit(FightSide side, uint root, uint amount, uint hp, long at)
        {
            Damage.Hit(Enemy, side == FightSide.Own ? DamageSide.Own : DamageSide.Other, amount, 1000, hp == 1000, ++sequence, 7, 5);
            Book.Add(Enemy, 7, 5, hp, 1000, side, root, FightBlow.Hit, amount, 1, true, sequence, 0, at);
        }

        public bool Frame(uint hp, bool target, long at)
        {
            Damage.Observe(Enemy, 7, 5, hp);
            Book.Observe(Enemy, 7, 5, hp, at);
            var gaveUp = Book.GaveUp(Enemy, 1000, target, at);
            if (gaveUp) Damage.Drop(Enemy);
            return gaveUp;
        }

        public HitProof Proof(DamageSide killer = DamageSide.Other) =>
            HitRule.At(Damage.Find(Enemy), Damage.Reflected(Enemy, 7, 5), killer, true, true);
    }

    [Fact]
    public void AnEnemyThatGaveUpStartsANewFightForTheSharesAndForTheProof()
    {
        var rig = new Rig();
        rig.Hit(FightSide.Own, Me, 600, 1000, 0);
        rig.Damage.Reflect(Enemy, 7, 5);
        Assert.False(rig.Frame(400, true, Second));
        Assert.False(rig.Frame(700, false, 5 * Second)); // On its way home, not whole yet.
        Assert.Equal(HitProof.Hit, rig.Proof());
        Assert.True(rig.Frame(1000, false, 8 * Second));
        Assert.False(rig.Frame(1000, false, 9 * Second));
        rig.Hit(FightSide.Other, Stranger, 1000, 1000, 20 * Second);
        Assert.Equal(HitProof.NotOurs, rig.Proof());
        Assert.Equal(HitProof.Killer, rig.Proof(DamageSide.Own));
        var death = Close(rig.Book);
        Assert.Equal([0, 0, 0, 1000, 0, 0], death.FightDamage!);
        Assert.Equal((1, 0, 0, 1000), (death.FightOthers, death.FightHealed, death.FightMissing, death.FightHpFirst));
        Assert.Equal(((byte?)1, (byte?)1, 8_000), (death.FightSeen, death.FightRoster, death.FightAgainMs));
        // Nothing is thrown away: the hits before it gave up are still listed, in front of fightAgainMs.
        Assert.Equal([0, 100, 600, 20_000, 230, 1000], death.FightHits!);
        Assert.Equal([5_000, 57, 300, 8_000, 57, 300], death.FightHeals!);
        PayloadPrivacyTests.AssertReviewed(death);
    }

    [Fact]
    public void WhoHitsItAgainAfterItGaveUpHasTheProofAgain()
    {
        var rig = new Rig();
        rig.Hit(FightSide.Own, Me, 600, 1000, 0);
        rig.Frame(400, true, Second);
        Assert.True(rig.Frame(1000, false, 8 * Second));
        rig.Hit(FightSide.Own, Me, 10, 1000, 9 * Second);
        rig.Hit(FightSide.Other, Stranger, 990, 990, 10 * Second);
        Assert.Equal(HitProof.Hit, rig.Proof());
        Assert.Equal([10, 0, 0, 990, 0, 0], Close(rig.Book).FightDamage!);
    }

    [Theory]
    [InlineData(true, 8)] // Healed to full in the fight: it still has a target.
    [InlineData(false, 2)] // A hit a moment ago may not show in its health yet.
    public void InDoubtTheFightGoesOnAndTheProofStays(bool target, int seconds)
    {
        var rig = new Rig();
        rig.Hit(FightSide.Own, Me, 100, 1000, 0);
        rig.Frame(900, true, Second);
        Assert.False(rig.Frame(1000, target, seconds * Second));
        rig.Hit(FightSide.Other, Stranger, 1000, 1000, 9 * Second);
        Assert.Equal(HitProof.Hit, rig.Proof());
        var death = Close(rig.Book);
        Assert.Equal((100, null), (death.FightDamage![0], death.FightAgainMs));
    }

    [Fact]
    public void AHitThatNeverShowedInItsHealthIsNoReset()
    {
        var rig = new Rig();
        rig.Hit(FightSide.Own, Me, 100, 1000, 0);
        Assert.False(rig.Frame(1000, false, 10 * Second));
        Assert.Equal(HitProof.Hit, rig.Proof());
    }

    [Fact]
    public void ABlowThatWasNotTheLastExplainsItsWholeAmount()
    {
        var book = new FightBook(1);
        book.Add(Enemy, 7, 5, 300, 1000, FightSide.Own, 1, FightBlow.Hit, 400, 1, true);
        book.Observe(Enemy, 7, 5, 350); // It had been healed meanwhile and lives.
        book.Add(Enemy, 7, 5, 350, 1000, FightSide.Own, 1, FightBlow.Hit, 350, 1, true);
        Assert.Equal(0, Close(book).FightMissing);
    }

    [Fact]
    public void ThePartyIsReadAgainAtOnceWhenSomebodyComesOrGoes()
    {
        Assert.False(FightParty.Due(500, 1000, 2, 2));
        Assert.True(FightParty.Due(500, 1000, 3, 2));
        Assert.True(FightParty.Due(500, 1000, 1, 2));
        Assert.True(FightParty.Due(1000, 1000, 2, 2));
    }

    [Fact]
    public void WhatAnEnemyDrainsFromEachPlayerIsAHealWithItsMaker()
    {
        EffectSums own = default;
        own.Add(3, 500, 0, 0); // Its hit on the player.
        own.Add(4, 150, 0, 0x80); // What it got back from it.
        own.Add(3, 70, 1, 0xC0); // What the player's thorns did to it, with the high byte.
        Assert.Equal((500u, 0u, 65_606u, 150u), (own.Hurt, own.Healed, own.BackHurt, own.BackHealed));

        var book = new FightBook(1);
        book.Add(Enemy, 7, 5, 1000, 1000, FightSide.Own, Me, FightBlow.Hit, 400, 1, true, 1);
        for (var twice = 0; twice < 2; twice++)
            foreach (var victim in new[] { Me, Stranger })
            {
                book.Add(Enemy, 7, 5, 600, 1000, FightSide.Own, Me, FightBlow.Back, 5, 1, true, 9, victim);
                book.Heal(Enemy, 7, 5, 600, FightSide.Npc, Enemy, 150, 9, 0, victim);
            }
        var death = Close(book);
        Assert.Equal([0, 246, 150, 0, 246, 150], death.FightHeals!);
        Assert.Equal(410, death.FightDamage![0]);
    }

#if XIVFORAYS_DEV
    [Theory]
    [InlineData(3, 500, 2, 0x40, 3, 131_572u)]
    [InlineData(4, 300, 0, 0, 4, 300u)] // A heal keeps its amount.
    [InlineData(4, 300, 1, 0x40, 4, 65_836u)]
    [InlineData(5, 500, 0, 0, 5, 500u)]
    [InlineData(6, 500, 1, 0x40, 6, 66_036u)]
    [InlineData(3, 500, 2, 0xC0, 131, 131_572u)] // Came back to the one who acted.
    [InlineData(4, 150, 0, 0x80, 132, 150u)]
    [InlineData(14, 48, 9, 0x40, 14, 48u)] // A status: its raw value.
    [InlineData(15, 48, 9, 0x80, 15, 48u)]
    [InlineData(0, 0, 0, 0, 0, 0u)]
    public void TheLocalRecordHasEveryAmount(int type, int value, int param3, int param4, int shown, uint amount) =>
        Assert.Equal(new ObserverEffect((byte)shown, amount), ObserverEffect.Read((byte)type, (ushort)value, (byte)param3, (byte)param4));
#endif
}
