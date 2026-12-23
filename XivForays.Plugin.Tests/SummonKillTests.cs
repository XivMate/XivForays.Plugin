using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

// The killer on the death packet can be a summoned creature. Case: observer-20261222.13, 22 Dec 22:49:45.350, item 30893,
// enemy 11872, killed by a party member's summon and left unlinked by the raw id (found by job 2027R).
public sealed class SummonKillTests
{
    private const uint Local = 16, Partner = 17, Stranger = 0x10000099, Summon = 0x40000777, Enemy = 0x40000001;
    private const uint Type = 11872, Item = 30893;
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);
    private static readonly BozjaParty Party = new(Local, 2, [Local, Partner]);

    private static (Observation Loot, BozjaPickups Route) Run(uint? owner, uint zone)
    {
        var cache = new SeenEnemyCache();
        cache.Reset(Visit);
        cache.Remember(Enemy, Type, 1, new Guid(7, 0, 0, new byte[8]));
        var sent = new List<Observation>();
        var gone = false;
        var route = new BozjaPickups(o => sent.Add(PacketStamp.AtEnqueue(o, PacketPath.On, PacketPathWhy.None)),
            fieldParty: () => Party, seenActor: cache.SeenActor,
            ownerOf: id => id == Summon && !gone ? owner : null, olderRuleZone: 975);
        const long death = 3_000_000;
        route.Follow(Visit, 1, 1_000_000);
        for (var us = 1_100_000L; us <= death; us += 100_000) route.Drain(us);
        var by = owner == Local ? ObjectCategory.Self : owner == Partner ? ObjectCategory.Party :
            owner == Stranger ? ObjectCategory.OtherPlayer : ObjectCategory.None;
        route.Packet(Visit, zone, 1, 10, death, Enemy, 6, Summon, Summon, 0,
            DeathPackets.Create(Visit, zone, 1, 0, 10, death, Type, by, null, null));
        // A summon can leave right after. Only the owner at the death counts.
        gone = true;
        if (owner == Local)
            route.NoteDefeat(new Observation
            {
                Kind = ObservationKind.SelfDefeat, VisitId = Visit, TerritoryId = zone, GameId = Type,
                EnemyMatch = (byte)EnemyMatch.ActorDeath, DefeatBy = (byte)ObjectCategory.Self,
                EnemyTrackId = new Guid(7, 0, 0, new byte[8]), PacketPath = (byte)PacketPath.On, PktSeq = 10, PktTickUs = death
            });
        route.Packet(Visit, zone, 1, 11, death + 300, Local, 517, 1232, Item, 0);
        route.TakeRow(new Observation
        {
            Kind = ObservationKind.Loot, VisitId = Visit, TerritoryId = zone, PartyTotal = 2, PartyWithin30 = 1
        }, 1232, Item, 1, death + 400, party: Party);
        for (var us = death + 100_000; us <= death + 2_000_000; us += 100_000) route.Drain(us);
        return (Assert.Single(sent), route);
    }

    [Theory]
    [InlineData(920u)]
    [InlineData(975u)]
    public void AnOwnSummonsKillIsOwn(uint zone)
    {
        var loot = Run(Local, zone).Loot;
        Assert.Equal(10L, loot.PktOwnerSeq);
        Assert.Equal((byte)LinkRule.Kind.Own, loot.LinkKind);
        Assert.Equal((byte)1, loot.KillerInParty);
    }

    [Theory]
    [InlineData(920u)]
    [InlineData(975u)]
    public void APartyMembersSummonsKillIsTheParty(uint zone)
    {
        var loot = Run(Partner, zone).Loot;
        Assert.Equal(10L, loot.PktOwnerSeq);
        Assert.Equal((byte)LinkRule.Kind.Party, loot.LinkKind);
        Assert.Equal((byte)1, loot.KillerInParty);
    }

    [Fact]
    public void AStrangersSummonsKillIsNotTheParty()
    {
        var loot = Run(Stranger, 975).Loot;
        Assert.Null(loot.PktOwnerSeq);
        Assert.Equal((byte)0, loot.KillerInParty);
    }

    // A creature whose owner can't be read is nobody's, not "another player's".
    [Fact]
    public void AnUnreadableOwnerIsNotNamed()
    {
        var loot = Run(null, 975).Loot;
        Assert.Null(loot.PktOwnerSeq);
        Assert.Null(loot.KillerInParty);
    }

    // The defeat notice reads the same resolved killer.
    [Fact]
    public void TheDefeatNoticeSeesTheOwnerToo()
    {
        var route = Run(Partner, 920).Route;
        var owned = Assert.Single(route.WithOwners([new LedgerDeath(10, 3_000_000) { Entity = Enemy, KillerEntity = Summon }])!);
        Assert.Equal(Partner, owned.KillerEntity);
        Assert.Equal((byte)1, Party.Stamp(new Observation(), [owned]).KillerInParty);
        Assert.Null(Party.Stamp(new Observation(), [owned with { KillerEntity = Summon }]).KillerInParty);
    }
}
