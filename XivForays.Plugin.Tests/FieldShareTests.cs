using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Capture revision 79: who did how much on a Southern Front or Zadnor kill, only from the death it is tied to.</summary>
public sealed class FieldShareTests
{
    private const uint Local = 0x10000001, Partner = 0x10000002, Stranger = 0x10000003, Wivre = 12969, Name = 9521;
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);
    private static readonly string[] Shares =
        ["dmgOwn", "dmgParty", "dmgOther", "dmgUnknown", "dmgMaxHp", "outsiderTouched", "firstTouch", "outsiderActions", "dmgCoverage", "dmgPath", "dmgPathWhy"];

    /// <summary>What the hooks keep in the game: hits per enemy, settled under the number of its death message.</summary>
    private sealed class Field(uint zone = ForayZones.Zadnor)
    {
        public readonly PacketLedger Ledger = new();
        private readonly DamageAccumulator hits = new();
        private readonly Dictionary<long, DamageTotals?> settled = [];
        private readonly Dictionary<long, BozjaDefeats.PacketActor> actors = [];
        private readonly HashSet<long> bound = [];
        private long seq;

        public void Hit(uint enemy, DamageSide side, uint amount, uint maxHp = 100, bool first = false) =>
            hits.Hit(enemy, side, amount, maxHp, first);

        public Observation Death(long us, uint enemy, uint killer, DamageSide side, uint baseId = Wivre)
        {
            Ledger.EnsureScope(Visit, zone, 1);
            Ledger.Add(++seq, us, enemy, 6, killer, killer, 0, 0, 0, 0);
            settled[seq] = hits.Find(enemy)?.AtDeath(side, null);
            hits.Drop(enemy);
            var by = (byte)(killer == Local ? 1 : killer == Partner ? 2 : 3);
            actors[seq] = new(new Guid((int)seq, 0, 0, new byte[8]), baseId, Name, by);
            return DamageRecords.OnDeath(DeathPackets.Create(Visit, zone, 1, us / 1000, seq, us, baseId, (ObjectCategory)by, null, null,
                track: actors[seq].Track), settled[seq], 0);
        }

        public Observation Notice(long us, byte by = 1, byte why = 0, Func<Observation, Observation>? change = null)
        {
            var notice = BozjaDefeats.Notice(new Observation { VisitId = Visit, TerritoryId = zone }, by, 1, () => []);
            notice = BozjaDefeats.LinkByPacket(notice, Ledger.FieldDeathsNear(Visit, zone, 1, us)!, Name, false,
                d => actors[d.Seq], bound, _ => true);
            return DamageRecords.Field(change?.Invoke(notice) ?? notice, Ledger, s => settled.GetValueOrDefault(s), why);
        }
    }

    private static JsonElement Wire(Observation o) => JsonSerializer.SerializeToElement(o, ObservationJson.Options);

    private static void None(Observation o)
    {
        var wire = Wire(o);
        Assert.All(Shares, name => Assert.False(wire.TryGetProperty(name, out _), name));
    }

    private static Observation Sent(Observation o, PacketPath path = PacketPath.On) =>
        PacketStamp.AtEnqueue(o, path, path == PacketPath.On ? PacketPathWhy.None : PacketPathWhy.Gap);

    [Theory]
    [InlineData(ForayZones.BozjanSouthernFront)]
    [InlineData(ForayZones.Zadnor)]
    public void ATiedKillCarriesTheSharesOfItsOwnDeath(uint zone)
    {
        var field = new Field(zone);
        field.Hit(0x40000001, DamageSide.Own, 60, first: true);
        field.Hit(0x40000001, DamageSide.Party, 15);
        field.Hit(0x40000001, DamageSide.Other, 25);
        var death = field.Death(1_000_000, 0x40000001, Local, DamageSide.Own);
        var kill = Sent(field.Notice(1_000_100));
        Assert.Equal(1L, kill.PktSeq);
        foreach (var record in new[] { kill, Sent(death) })
        {
            Assert.Equal((60, 15, 25, 0, 100), (record.DmgOwn, record.DmgParty, record.DmgOther, record.DmgUnknown, record.DmgMaxHp));
            Assert.Equal((true, (byte?)1, 1, 1.0, (byte?)1, (byte?)0),
                (record.OutsiderTouched, record.FirstTouch, record.OutsiderActions, record.DmgCoverage, record.DmgPath, record.DmgPathWhy));
            PayloadPrivacyTests.AssertReviewed(record);
            Assert.All(Shares.Where(n => n != "outsiderTouched"), n => Assert.Equal(JsonValueKind.Number, Wire(record).GetProperty(n).ValueKind));
            foreach (var id in new[] { Local, Partner, Stranger, 0x40000001u }) Assert.DoesNotContain(id.ToString(), Wire(record).GetRawText());
        }
        Assert.Equal((13, 36), ((int)kill.Kind, (int)death.Kind));
    }

    [Fact]
    public void AStrangersDeathRightBeforeOursDoesNotPutItsDamageOnOurKill()
    {
        var field = new Field();
        field.Hit(0x40000001, DamageSide.Other, 100, first: true);
        field.Hit(0x40000002, DamageSide.Own, 100, first: true);
        var theirs = field.Death(1_000_000, 0x40000001, Stranger, DamageSide.Other);
        var ours = field.Death(1_000_050, 0x40000002, Local, DamageSide.Own);
        var kill = Sent(field.Notice(1_000_100));
        Assert.Equal(2L, kill.PktSeq);
        Assert.Equal((100, 0, false, 0), (kill.DmgOwn, kill.DmgOther, kill.OutsiderTouched, kill.OutsiderActions));
        Assert.Equal((100, 0), (ours.DmgOwn, ours.DmgOther));
        None(theirs); // Nobody of ours damaged it.

        // The same the other way round, and with the stranger's death right behind ours.
        field.Hit(0x40000003, DamageSide.Party, 100, first: true);
        field.Hit(0x40000004, DamageSide.Other, 100, first: true);
        field.Death(2_000_000, 0x40000003, Partner, DamageSide.Party);
        field.Death(2_000_050, 0x40000004, Stranger, DamageSide.Other);
        kill = field.Notice(2_000_100, by: 2);
        Assert.Equal((3L, 0, 100, 0), (kill.PktSeq, kill.DmgOwn, kill.DmgParty, kill.DmgOther));
    }

    [Fact]
    public void AKillThatIsNotTiedHasNone()
    {
        var field = new Field();
        field.Hit(0x40000001, DamageSide.Other, 100, first: true);
        field.Death(1_000_000, 0x40000001, Stranger, DamageSide.Other);
        var kill = field.Notice(1_000_100); // Only a stranger's death near it.
        Assert.Equal((byte)EnemyMatch.ActorDeathOpen, kill.EnemyMatch);
        None(kill);
        None(field.Notice(5_000_000)); // No death at all.
        // A packet number alone is no tie, and neither is another death's time.
        None(field.Notice(1_000_100, change: o => o with { PacketPath = 1, PktSeq = 1, PktTickUs = 1_000_000 }));
        field.Hit(0x40000002, DamageSide.Own, 100, first: true);
        field.Death(6_000_000, 0x40000002, Local, DamageSide.Own);
        None(field.Notice(6_000_100, change: o => o with { PktTickUs = o.PktTickUs + 1 }));
    }

    [Fact]
    public void ATieThatIsLostAfterwardsTakesTheSharesWithIt()
    {
        var field = new Field();
        field.Hit(0x40000001, DamageSide.Own, 100, first: true);
        var death = field.Death(1_000_000, 0x40000001, Local, DamageSide.Own);
        var kill = field.Notice(1_000_100);
        Assert.Equal(100, kill.DmgOwn);
        foreach (var path in new[] { PacketPath.Off, PacketPath.Degraded })
        {
            var lost = Sent(kill, path);
            Assert.Null(lost.EnemyTrackId);
            None(lost);
            Assert.Equal(100, Sent(death, path).DmgOwn); // The death message is its own evidence.
        }
        None(Sent(kill with { EnemyMatch = (byte)EnemyMatch.ActorDeathOpen }));
        None(Sent(kill with { EnemyTrackId = null }));
        None(Sent(kill with { PktSeq = null }));
    }

    [Fact]
    public void AKillAStrangerFinishedHasOurShareOnItsDeathRecord()
    {
        var field = new Field();
        field.Hit(0x40000001, DamageSide.Own, 30, first: true);
        field.Hit(0x40000001, DamageSide.Other, 70);
        var death = field.Death(1_000_000, 0x40000001, Stranger, DamageSide.Other);
        Assert.Equal((30, 70, true, (byte?)3), (death.DmgOwn, death.DmgOther, death.OutsiderTouched, death.DeathPacketDefeatBy));
        // Touched without damage is not hit, and a death without readable hits says nothing.
        field.Hit(0x40000002, DamageSide.Own, 0, first: true);
        field.Hit(0x40000002, DamageSide.Other, 100);
        None(field.Death(2_000_000, 0x40000002, Stranger, DamageSide.Other));
        None(field.Death(3_000_000, 0x40000003, Local, DamageSide.Own));
        // Elsewhere the death record stays as it was.
        var eureka = new Field(ForayZones.EurekaPagos);
        eureka.Hit(0x40000001, DamageSide.Own, 100, first: true);
        None(eureka.Death(1_000_000, 0x40000001, Local, DamageSide.Own));
    }

    [Fact]
    public void WhenThePartyHasJustChangedNothingIsSaid()
    {
        var field = new Field();
        // Sorted as a stranger's, but the record knows the killer as a party member.
        field.Hit(0x40000001, DamageSide.Other, 90, first: true);
        field.Hit(0x40000001, DamageSide.Own, 10);
        None(field.Death(1_000_000, 0x40000001, Partner, DamageSide.Other));
        var kill = field.Notice(1_000_100, by: 2);
        Assert.Equal(1L, kill.PktSeq);
        None(kill);
    }

    [Fact]
    public void ATiedKillWithoutReadableHitsSaysWhyAndGivesNoNumbers()
    {
        var field = new Field();
        field.Death(1_000_000, 0x40000001, Local, DamageSide.Own);
        var kill = field.Notice(1_000_100);
        Assert.Equal(((int?)null, (bool?)null, (byte?)0, (byte?)3), (kill.DmgOwn, kill.OutsiderTouched, kill.DmgPath, kill.DmgPathWhy));
        field.Hit(0x40000002, DamageSide.Own, 100, first: true);
        field.Death(2_000_000, 0x40000002, Local, DamageSide.Own);
        kill = field.Notice(2_000_100, why: 2);
        Assert.Equal(((int?)null, (byte?)2), (kill.DmgOwn, kill.DmgPathWhy));
    }
}
