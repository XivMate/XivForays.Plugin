using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Damage of each party member on an enemy: kept beside the side totals, which stay as they were.</summary>
public class PartyDamageTests
{
    private const uint Me = 0x10000001, Tank = 0x10000002, Healer = 0x10000003, Pet = 0x40000009, Enemy = 0x40000001;

    private readonly struct Owners : IDamageOwners
    {
        public bool TryOwner(uint entity, out uint owner)
        {
            owner = entity == Pet ? Healer : 0xE0000000;
            return true;
        }
    }

    [Fact]
    public void APetsHitsAreItsOwners()
    {
        Assert.Equal(DamageSide.Party, DamageAccumulator.ResolveSide(Pet, Me, [Me, Tank, Healer], new Owners(), out var pet));
        Assert.Equal(Healer, pet);
        Assert.Equal(DamageSide.Party, DamageAccumulator.ResolveSide(Tank, Me, [Me, Tank], new Owners(), out var tank));
        Assert.Equal(Tank, tank);
    }

    [Fact]
    public void MembersRowsAddUpToThePartyDamageAndTheTotalsAreUnchanged()
    {
        var with = new DamageAccumulator();
        var without = new DamageAccumulator();
        foreach (var (side, amount, sequence, member) in new[]
            { (DamageSide.Own, 50u, 1u, Me), (DamageSide.Party, 100u, 2u, Tank), (DamageSide.Party, 30u, 3u, Healer),
              (DamageSide.Party, 100u, 2u, Tank), (DamageSide.Party, 5u, 4u, Tank), (DamageSide.Other, 9u, 5u, 0u) })
        {
            with.Hit(Enemy, side, amount, 1000, true, sequence, member: member);
            without.Hit(Enemy, side, amount, 1000, true, sequence);
        }
        var totals = with.Find(Enemy)!.Value;
        Assert.Equal(without.Find(Enemy), totals);
        var rows = DamageRecords.MemberDamage([(Tank, 19, 40), (Healer, 24, 41), (0xE0000000, 25, 12)], with.Shares(Enemy), totals.Party);
        Assert.Equal(new int[][] { [19, 40, 105], [24, 41, 30], [25, 12, 0] }, rows);
        // The healer has left the party since: what they dealt is still counted, for nobody.
        rows = DamageRecords.MemberDamage([(Tank, 19, 40)], with.Shares(Enemy), totals.Party);
        Assert.Equal(new int[][] { [0, 0, 30], [19, 40, 105] }, rows);
        Assert.Null(DamageRecords.MemberDamage([], [], 0));

        var defeat = new Observation { Kind = ObservationKind.SelfDefeat, TerritoryId = ForayZones.EurekaPagos };
        var stamped = DamageRecords.Apply(defeat, totals with { Members = rows }, 0);
        Assert.Equal(rows, stamped.PartyDamage);
        Assert.Equal(135, stamped.DmgParty);
        Assert.Null(DamageRecords.Apply(defeat with { Kind = ObservationKind.Loot }, totals with { Members = rows }, 0).PartyDamage);
        Assert.Null(DamageRecords.Apply(stamped, totals, 2).PartyDamage);
        Assert.Null(DamageRecords.WithoutAttribution(stamped).PartyDamage);
    }

    [Fact]
    public void ANewEnemyUnderTheSameIdStartsWithoutTheOldDamage()
    {
        var damage = new DamageAccumulator();
        damage.Hit(Enemy, DamageSide.Party, 7, 100, true, 1, 1, 2, member: Tank);
        damage.Hit(Enemy, DamageSide.Party, 3, 100, true, 2, 8, 2, member: Healer);
        Assert.Equal((Healer, 3L), damage.Shares(Enemy)[0]);
        damage.Drop(Enemy);
        Assert.True(damage.Shares(Enemy).IsEmpty);
        damage.Hit(Enemy, DamageSide.Party, 1, 100, true, 3, 8, 2, member: Tank);
        Assert.Equal((0u, 0L), damage.Shares(Enemy)[1]);
    }
}
