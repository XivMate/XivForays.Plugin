using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>An enemy that neither the player nor the party hit or killed pays the player nothing.</summary>
public sealed partial class OccultPayTests
{
    private const uint Mate = 0x10000002, Outsider = 0x10000003, Pet = 0x40000900;

    private readonly struct Pets : IDamageOwners
    {
        public bool TryOwner(uint entity, out uint owner)
        {
            owner = entity == Pet ? Mate : 0;
            return entity != 0x40000999;
        }
    }

    private static HitProof ProofOf(string fight, uint killer, uint second = 0, bool partyRead = true, bool capturing = true)
    {
        var damage = new DamageAccumulator();
        uint sequence = 0;
        void Hit(uint source, uint amount, bool first) => damage.Hit(Enemy,
            DamageAccumulator.ResolveSide(source, Me, [Mate], new Pets()), amount, 1000, first, ++sequence);
        switch (fight)
        {
            case "me, then a stranger": Hit(Me, 10, true); Hit(Outsider, 990, false); break;
            case "party": Hit(Mate, 10, true); break;
            case "party's pet": Hit(Pet, 10, true); break;
            case "stranger": Hit(Outsider, 1000, true); break;
            case "stranger, seen late": Hit(Outsider, 400, false); break;
            case "unreadable": Hit(0x40000999, 5, true); Hit(Outsider, 995, false); break;
            case "touched without damage": Hit(Me, 0, true); Hit(Outsider, 1000, false); break;
            case "reflected": damage.Reflect(Enemy, 1, 2); break;
            case "nothing": break;
            default: throw new ArgumentException(fight);
        }
        var side = HitRule.KillerSide(HitRule.Named(killer, second), Me, [Mate], new Pets());
        return HitRule.At(damage.Find(Enemy), damage.Reflected(Enemy, 1, 2), side, partyRead, capturing);
    }

    [Theory]
    [InlineData("me, then a stranger", Outsider, HitProof.Hit)]
    [InlineData("party", Outsider, HitProof.Hit)]
    [InlineData("party's pet", Outsider, HitProof.Hit)]
    [InlineData("reflected", Outsider, HitProof.Reflected)]
    [InlineData("reflected", 0u, HitProof.Reflected)]
    [InlineData("nothing", Me, HitProof.Killer)] // an instant kill
    [InlineData("nothing", Mate, HitProof.Killer)] // a party member's kill far away
    [InlineData("nothing", Pet, HitProof.Killer)]
    [InlineData("stranger", Outsider, HitProof.NotOurs)]
    [InlineData("stranger, seen late", Outsider, HitProof.SeenLate)] // the plugin was loaded in the middle of the fight
    [InlineData("nothing", Outsider, HitProof.SeenLate)] // just loaded, no hit seen
    [InlineData("unreadable", Outsider, HitProof.Unreadable)]
    [InlineData("touched without damage", Outsider, HitProof.Unreadable)]
    public void TheHitsAndTheKillerDecide(string fight, uint killer, object expected) =>
        Assert.Equal((HitProof)expected, ProofOf(fight, killer));

    [Fact]
    public void AnEmptyKillerFieldLeavesItToTheSecondAndMissingEvidenceIsNamed()
    {
        Assert.Equal(HitProof.Killer, ProofOf("nothing", 0xE0000000, Mate));
        Assert.Equal(HitProof.Unreadable, ProofOf("stranger", Outsider, partyRead: false));
        Assert.Equal(HitProof.NoCapture, ProofOf("nothing", Outsider, capturing: false));
        Assert.Equal(HitProof.Killer, ProofOf("nothing", Me, partyRead: false, capturing: false));
        Assert.All(Enum.GetValues<HitProof>(), p => Assert.Equal(p <= HitProof.Killer, HitRule.Links(p)));
    }

    [Fact]
    public void ReflectedDamageIsReadFromTheEnemysOwnActionAndEndsWithIt()
    {
        Assert.True(DamageAccumulator.Returns(3, 50, 0, 0x80));
        Assert.False(DamageAccumulator.Returns(3, 50, 0, 0)); // the enemy's hit on the player
        Assert.False(DamageAccumulator.Returns(4, 0, 0, 0x80));
        Assert.False(DamageAccumulator.Returns(14, 50, 0, 0x80));
        var damage = new DamageAccumulator();
        damage.Reflect(Enemy, 1, 2);
        Assert.Null(damage.Find(Enemy));
        Assert.False(damage.Reflected(Enemy, 3, 2));
        damage.Drop(Enemy);
        Assert.False(damage.Reflected(Enemy, 1, 2));
        damage.Reflect(Enemy, 1, 2);
        damage.Reset();
        Assert.False(damage.Reflected(Enemy, 1, 2));
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn, HitProof.Hit, true)]
    [InlineData(ForayZones.NorthHorn, HitProof.Reflected, true)]
    [InlineData(ForayZones.EurekaPagos, HitProof.Killer, true)]
    [InlineData(ForayZones.SouthHorn, HitProof.NotOurs, false)]
    [InlineData(ForayZones.EurekaPagos, HitProof.NotOurs, false)]
    [InlineData(ForayZones.NorthHorn, HitProof.SeenLate, false)]
    [InlineData(ForayZones.EurekaPagos, HitProof.Unreadable, false)]
    [InlineData(ForayZones.EurekaPagos, HitProof.NoCapture, false)]
    public void AnItemNamesTheDeadEnemyOnlyWithProof(uint zone, object value, bool linked)
    {
        var proof = (HitProof)value;
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, zone, 1);
        ledger.Add(1, 1_000_000, Enemy, 6, Outsider, Outsider, 0, 0, 0, 0, proof);
        ledger.Add(2, 1_000_500, Me, 517, 1232, 18020, 0, 0, 0, 0);
        var drop = PacketStamp.ForNotice(new Observation { Kind = ObservationKind.Loot, TerritoryId = zone, NoticeRow = 1232, GameId = 18020 },
            ledger.PairLoot(1232, 18020, 1_010_000), ledger.PathState, ledger.Why, ledger);
        Assert.Equal((linked ? 1L : null, (long?)1, (byte?)proof), (drop.PktOwnerSeq, drop.PktOrderDeathSeq, drop.HitProof));
        Assert.Equal([1L], drop.PktCandidates!);
        Assert.Equal((byte)(linked ? LinkVerdict.Linked : LinkVerdict.Open), drop.PktVerdict);
    }

    [Fact]
    public void AStrangersKillBesideMyCofferTakesNothingAndGivesNothingAway()
    {
        // Pagos, 12 Dec 2026 at 16:19:03: a stranger's kill, 94.5 ms later the item, 0.27 ms after that my coffer opens.
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, ForayZones.EurekaPagos, 1);
        ledger.Add(1, 1_000_000, Enemy, 6, Outsider, Outsider, 0, 0, 0, 0, ProofOf("stranger", Outsider));
        ledger.Add(2, 1_094_500, Me, 517, 1232, 18020, 0, 0, 0, 0);
        ledger.NoteOpening(3, 1_094_770, 0x40000500);
        var link = ledger.LinkOf(2)!;
        Assert.Equal((LinkVerdict.Open, null, HitProof.NotOurs), (link.Verdict, link.OwnerDeathSeq, link.Proof));
        Assert.Equal([1L], link.CandidateDeathSeqs);
    }

    [Theory]
    [InlineData(ObjectCategory.Self, true)]
    [InlineData(ObjectCategory.Party, true)]
    [InlineData(ObjectCategory.OtherPlayer, false)]
    public void WithoutPacketsOnlyMyOrMyPartysDefeatLineProvesAKill(object by, bool linked)
    {
        var rig = new Rig(ForayZones.NorthHorn);
        rig.Ledger.Disable("hook");
        rig.Defeat(1_000_000, by: (ObjectCategory)by);
        rig.Row(1_001_000, 1232, 18020, 0, 0, 0, 0);
        var drop = Assert.Single(rig.Finish(1_001_000));
        Assert.Equal((linked ? Track : (Guid?)null, (byte?)(linked ? HitProof.Killer : HitProof.NoCapture)), (drop.DefeatTrackId, drop.HitProof));
        Assert.Equal((byte)(linked ? LootSource.Enemy : LootSource.NotKnown), drop.LootSource);
    }
}
