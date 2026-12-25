using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Capture revision 84: the whole fight on every death record. Amounts of the reflect test are those of a real one.</summary>
public sealed class FightBookTests
{
    private const uint Me = 0x10000001, Friend = 0x10000002, Ally = 0x10000003, Stranger = 0x10000004, Second = 0x10000005;
    private const uint MyPet = 0x40000011, TheirChocobo = 0x40000014, Lost = 0x40000099, Beast = 0x40000050, Enemy = 0x40000001;

    private readonly struct World : IFightWorld
    {
        public bool TryOwner(uint entity, out uint owner)
        {
            owner = entity switch { MyPet => Me, TheirChocobo => Stranger, _ => 0xE0000000 };
            return entity != Lost;
        }
        public bool InAlliance(uint player) => player == Ally;
    }

    private sealed class Rig(params uint[] party)
    {
        public readonly FightBook Book = new();
        public readonly FightParty Party = Make(party);
        public uint Player = Me, Hp = 1000, MaxHp = 1000;
        private uint sequence;

        private static FightParty Make(uint[] ids) { var p = new FightParty(); p.Set(ids, true); return p; }

        public void Blow(uint by, uint amount, FightBlow blow = FightBlow.Hit, uint? sequenceNow = null)
        {
            var side = FightBook.Side(by, Player, Party.Ids, Party.Read, new World(), out var root);
            Book.Add(Enemy, 7, 5, Hp, MaxHp, side, root, blow, amount, Party.Version, Party.Read,
                blow == FightBlow.Tick ? 0 : sequenceNow ?? ++sequence, blow == FightBlow.Back ? by : 0);
            Hp -= Math.Min(Hp, amount);
        }

        public Observation Death(uint zone = ForayZones.Zadnor) => DamageRecords.Fight(new Observation
            { Kind = ObservationKind.DeathPacket, TerritoryId = zone }, Book.Close(Enemy, 7, 5, Party.Version, Party.Read), 0);
    }

    [Fact]
    public void HisTestTwoPartiesReflectHalfEach()
    {
        // An Ice Sprite with 550,662 health: a party outside mine sends back 51 percent, I send back 52. Seen from three plugins.
        foreach (var (player, party, mine) in new[]
            { (Me, Array.Empty<uint>(), FightSide.Own), (Stranger, new[] { Stranger, Second }, FightSide.Other), (Second, new[] { Stranger, Second }, FightSide.Other) })
        {
            var rig = new Rig(party) { Player = player, Hp = 550_662, MaxHp = 550_662 };
            rig.Blow(Me, 4_045);
            rig.Blow(Stranger, 280_838, FightBlow.Back);
            rig.Blow(Me, 286_344, FightBlow.Back);
            var death = rig.Death();
            var theirs = player == Me ? FightSide.Other : player == Stranger ? FightSide.Own : FightSide.Party;
            Assert.Equal(290_389, death.FightDamage![(int)mine]);
            Assert.Equal(280_838, death.FightDamage[(int)theirs]);
            Assert.Equal((0.527, 0.51), (death.FightShares![(int)mine], death.FightShares[(int)theirs]));
            Assert.Equal((286_344, 280_838), (death.FightBack![(int)mine], death.FightBack[(int)theirs]));
            Assert.Equal((1, (byte?)1, (byte?)1, 0, 0), (death.FightOthers, death.FightSeen, death.FightRoster, death.FightHealed, death.FightMissing));
            Assert.Null(death.FightTicks);
        }
    }

    [Fact]
    public void EveryKindOfDamageGoesToItsSide()
    {
        var rig = new Rig(Friend);
        rig.Blow(Me, 100);
        rig.Blow(MyPet, 10);
        rig.Blow(Me, 5, FightBlow.Tick);
        rig.Blow(Friend, 200);
        rig.Blow(Friend, 20, FightBlow.Back);
        rig.Blow(Ally, 30);
        rig.Blow(Stranger, 40);
        rig.Blow(TheirChocobo, 4);
        rig.Blow(Second, 6, FightBlow.Tick);
        rig.Blow(Beast, 50);
        rig.Blow(Lost, 7);
        rig.Blow(0xE0000000, 8, FightBlow.Tick);
        var death = rig.Death(ForayZones.EurekaPagos);
        Assert.Equal([115, 220, 30, 50, 50, 15], death.FightDamage!);
        Assert.Equal([0.115, 0.22, 0.03, 0.05, 0.05, 0.015], death.FightShares!);
        Assert.Equal([0, 20, 0, 0, 0, 0], death.FightBack!);
        Assert.Equal([5, 0, 0, 6, 0, 8], death.FightTicks!);
        Assert.Equal(3, death.FightOthers); // The ally, the stranger with the chocobo, the second one.
        Assert.Equal(520, death.FightMissing); // A fall, or hits out of range.
    }

    [Theory]
    [InlineData(3, 0, 500u)] [InlineData(5, 0, 500u)] [InlineData(6, 0, 500u)] [InlineData(3, 0x40, 131_572u)]
    [InlineData(4, 0, 0u)] [InlineData(7, 0, 0u)] [InlineData(14, 0, 0u)]
    public void PlainBlockedAndParriedAreDamageHealsAreNot(int type, int flags, uint amount) =>
        Assert.Equal(amount, FightBook.Amount((byte)type, 500, 2, (byte)flags));

    [Fact]
    public void AMessageThatComesTwiceCountsOnceButEveryoneWhoReflectsItCounts()
    {
        var rig = new Rig(Friend);
        rig.Blow(Me, 100, sequenceNow: 9);
        rig.Blow(Me, 100, sequenceNow: 9);
        rig.Blow(Me, 50, FightBlow.Back, 10);
        rig.Blow(Friend, 60, FightBlow.Back, 10);
        rig.Blow(Stranger, 70, FightBlow.Back, 10);
        rig.Blow(Stranger, 70, FightBlow.Back, 10);
        Assert.Equal([150, 60, 0, 70, 0, 0], rig.Death().FightDamage!);
    }

    [Fact]
    public void APartyThatCannotBeReadMakesUnknownAndNeverStrangers()
    {
        var rig = new Rig();
        rig.Party.Set([0xE0000000], false);
        rig.Blow(Me, 100);
        rig.Blow(Stranger, 100);
        var death = rig.Death();
        Assert.Equal([100, 0, 0, 0, 0, 100], death.FightDamage!);
        Assert.Equal((0, (byte?)0), (death.FightOthers, death.FightRoster));
        Assert.True(FightParty.Missing(0, 975, 975));
        Assert.True(FightParty.Missing(0xE0000000, 0, 975));
        Assert.False(FightParty.Missing(0, 130, 975)); // In town, so no hit of theirs can be meant.
        Assert.False(FightParty.Missing(Friend, 975, 975));
    }

    [Fact]
    public void SomebodyComingOrGoingDuringTheFightIsSaid()
    {
        var rig = new Rig(Me, Friend);
        rig.Blow(Friend, 100);
        rig.Party.Set([Friend, Me], true); // Another order is the same party.
        rig.Blow(Friend, 100);
        Assert.Equal((byte?)1, rig.Death().FightRoster);
        rig.Hp = 1000;
        rig.Blow(Friend, 100);
        rig.Party.Set([Me], true);
        rig.Blow(Friend, 100);
        var death = rig.Death();
        Assert.Equal([0, 100, 0, 100, 0, 0], death.FightDamage!);
        Assert.Equal((byte?)2, death.FightRoster);
    }

    [Fact]
    public void HealthAtFirstSightAndHealingAreKept()
    {
        var rig = new Rig { Hp = 600 };
        rig.Blow(Me, 200);
        rig.Book.Observe(Enemy, 7, 5, 400);
        rig.Book.Observe(Enemy, 7, 5, 700); // Healed by 300.
        rig.Hp = 700;
        rig.Blow(Me, 700);
        var death = rig.Death();
        Assert.Equal((600, 300, 0, (byte?)2), (death.FightHpFirst, death.FightHealed, death.FightMissing, death.FightSeen));
        Assert.Equal(0.9, death.FightShares![0]);
    }

    [Fact]
    public void AnotherEnemyUnderTheSameIdStartsEmpty()
    {
        var rig = new Rig();
        rig.Blow(Stranger, 400);
        rig.Book.Observe(Enemy, 7, 5, 0);
        rig.Book.Observe(Enemy, 7, 5, 1000);
        rig.Hp = 1000;
        rig.Blow(Me, 1000);
        var death = rig.Death();
        Assert.Equal([1000, 0, 0, 0, 0, 0], death.FightDamage!);
        Assert.Equal(0, death.FightOthers);
        rig.Blow(Me, 10);
        Assert.Null(rig.Book.Close(Enemy, 8, 5, 1, true));
    }

    [Fact]
    public void TheRecordSaysWhenNothingWasSeenAndCarriesNoIds()
    {
        var rig = new Rig();
        var none = rig.Death();
        Assert.Equal(((byte?)0, (int[]?)null), (none.FightSeen, none.FightDamage));
        rig.Blow(Stranger, 1000, FightBlow.Back);
        var totals = rig.Book.Close(Enemy, 7, 5, rig.Party.Version, true);
        var death = new Observation { Kind = ObservationKind.DeathPacket };
        Assert.Same(death, DamageRecords.Fight(death, totals, 1));
        var kill = new Observation { Kind = ObservationKind.SelfDefeat };
        Assert.Same(kill, DamageRecords.Fight(kill, totals, 0));
        var sent = DamageRecords.Fight(death, totals, 0);
        PayloadPrivacyTests.AssertReviewed(sent);
        var json = JsonSerializer.Serialize(sent, ObservationJson.Options);
        Assert.Contains("\"fightDamage\":[0,0,0,1000,0,0]", json);
        foreach (var id in new[] { Me, Stranger, Enemy }) Assert.DoesNotContain(id.ToString(), json);
    }

    [Fact]
    public void AHundredStrangersAndThousandsOfEnemiesStayBoundedWithoutAllocating()
    {
        var book = new FightBook(8);
        void Loop()
        {
            for (uint i = 0; i < 20_000; i++)
                book.Add(0x40000000 + i % 20, 1, 1, 100, 100, FightSide.Other, 0x10000000 + i % 100, FightBlow.Hit, 1, 1, true, i + 1);
        }
        Loop(); book.Reset(); Loop(); book.Reset();
        var before = GC.GetAllocatedBytesForCurrentThread();
        Loop();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(8, book.Count);
        book.Reset();
        for (uint i = 0; i < 100; i++)
            book.Add(Enemy, 1, 1, 100, 100, FightSide.Other, 0x10000000 + i, FightBlow.Hit, 1, 1, true);
        Assert.Equal(FightBook.MaxOthers, book.Close(Enemy, 1, 1, 1, true)!.Others);
    }

    [Fact]
    public void EveryLinkKeepsItsMeasuredGap()
    {
        var ledger = new PacketLedger();
        ledger.Add(1, 1_000_000, Enemy, 6, Me, Me, 0, 0, 0, 0);
        var loot = new Observation { Kind = ObservationKind.Loot, PktSeq = 2, PktTickUs = 1_001_736, PktOwnerSeq = 1 };
        Assert.Equal(1.736, DamageRecords.Gap(loot, ledger).PktGapMs);
        Assert.Equal(17.5, DamageRecords.Gap(loot with { PktTickUs = 1_017_500, PktOwnerSeq = null, PktOrderDeathSeq = 1 }, ledger).PktGapMs); // Open too.
        Assert.Null(DamageRecords.Gap(loot with { PktOwnerSeq = null }, ledger).PktGapMs);
        Assert.Null(DamageRecords.Gap(loot with { PktOwnerSeq = 5 }, ledger).PktGapMs);
        Assert.Null(DamageRecords.Gap(loot with { Kind = ObservationKind.Chain }, ledger).PktGapMs);
        Assert.Null(PacketStamp.Clear(DamageRecords.Gap(loot, ledger)).PktGapMs);
    }
}
