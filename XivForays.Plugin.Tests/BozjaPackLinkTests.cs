using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class BozjaPackLinkTests
{
    // These tests describe link-v3, which other items keep, so Zadnor is set back to it here. The drop rule: DropRuleTests.
    private const uint Zone = 975, Local = 16, Other = 17, Base = 11803, Name = 9521, Item = 30886;
    private const uint Slasher = 11799, Nimrod = 11801, SlasherName = 9517, NimrodName = 9519;
    private const uint Memory = 31573, Cluster = 31135;
    private const long Start = 2_000_000;
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);
    private static readonly DamageTotals Own = new(100, 0, 0, 0, 100, true, DamageSide.Own, FirstTouch: 1, Touches: 1);

    private sealed class Replay
    {
        private readonly PacketLedger ledger = new();
        private readonly BozjaPickups route;
        private readonly BozjaParty? party;
        private readonly SeenEnemyCache cache = new();
        private readonly Dictionary<uint, BozjaDefeats.Candidate> enemies = [];
        private readonly HashSet<Guid> claimed = [];
        private readonly HashSet<long> bound = [];
        private readonly Observation context = new() { VisitId = Visit, TerritoryId = Zone };
        private long seq, nextDrain = 100_000;
        public readonly List<Observation> Sent = [];

        public Replay(int size = 0)
        {
            ledger.EnsureScope(Visit, Zone, 1);
            cache.Reset(Visit);
            if (size > 0)
                party = new BozjaParty(Local, size, Enumerable.Range((int)Local, size).Select(i => (uint)i));
            route = new BozjaPickups(o => Sent.Add(PacketStamp.AtEnqueue(o, ledger.PathState, ledger.Why)),
                fieldParty: () => party, seenActor: cache.SeenActor, olderRuleZone: 975);
            route.Follow(Visit, 1, 0);
        }

        public void Advance(long until)
        {
            for (; nextDrain <= until; nextDrain += 100_000)
                route.Drain(nextDrain);
        }

        private long Packet(long us, uint entity, uint category, uint a1, uint a2 = 0, uint a3 = 0)
        {
            Advance(us);
            ledger.Add(++seq, us, entity, category, a1, a2, a3, 0, 0, 0);
            var packet = category == 6 && party != null
                ? DeathPackets.Create(Visit, Zone, 1, us / 1000, seq, us, enemies[entity].GameId,
                    a1 == Local ? ObjectCategory.Self : ObjectCategory.Party, Vector3.Zero, new Vector3(1.8f, 0, 0))
                : null;
            route.Packet(Visit, Zone, 1, seq, us, entity, category, a1, a2, a3, packet);
            return seq;
        }

        public (long Seq, Guid Track) Death(long us, uint killer = Local, byte? claim = 1, byte? type = 1,
            uint name = Name, uint gameId = Base, long? deathSeq = null)
        {
            var entity = 0x40000001u + (uint)enemies.Count;
            var track = new Guid(10 + enemies.Count, 0, 0, new byte[8]);
            enemies.Add(entity, new(track, entity, gameId, name, claim, type));
            cache.Remember(entity, gameId, name, track);
            if (deathSeq is { } packet) seq = packet - 1;
            return (Packet(us, entity, 6, killer), track);
        }

        private Observation Snapshot(Observation record) =>
            NoticeSnapshot.Apply(record, Vector3.Zero, new Vector3?[party!.Size!.Value - 1], true);

        public Observation PacketNotice(long us, uint name, ObjectCategory by = ObjectCategory.Self)
        {
            Advance(us);
            var notice = Snapshot(BozjaDefeats.Notice(context with { CaptureSeq = ++seq, CaptureTickUs = us },
                (byte)by, 0, () => []));
            var deaths = ledger.FieldDeathsNear(Visit, Zone, 1, us);
            Assert.NotNull(deaths);
            notice = BozjaDefeats.NameFromDeaths(notice, name, deaths, entity => cache.SeenEntity(Visit, entity));
            notice = BozjaDefeats.LinkByPacket(notice, deaths, name, false, route.ActorAtDeath, bound, claimed.Add);
            notice = PacketStamp.AtEnqueue(party!.Stamp(notice, deaths), ledger.PathState, ledger.Why);
            route.NoteDefeat(notice);
            return notice;
        }

        public long FieldAward(long us, uint item) => item == Cluster
            ? Packet(us, Local, 517, 4576, 1, item)
            : Packet(us, Local, 517, 1232, item);

        public void FieldRow(long us, uint item)
        {
            Advance(us);
            route.Follow(Visit, 1, us);
            var row = item == Cluster ? 4576u : 1232u;
            var pickup = BozjaPickups.Loot(row, i => (int)(row == 4576 && i == 0 ? 1u : item))!.Value;
            var record = Snapshot(context with { Kind = ObservationKind.Loot, CaptureSeq = ++seq, CaptureTickUs = us,
                ActiveRelicQuests = item == Memory ? [69506] : [] });
            route.TakeRow(record, row, pickup.ItemId, pickup.Quantity, us, party: party);
        }

        public Observation Notice(long us, byte visible = 3, int group = 1, DamageTotals? hits = null)
        {
            Advance(us);
            var notice = BozjaDefeats.Notice(context with { CaptureSeq = ++seq, CaptureTickUs = us },
                (byte)ObjectCategory.Self, visible, () => []);
            if (visible == 1)
            {
                var only = Assert.Single(enemies.Values);
                notice = BozjaDefeats.Link(notice, only, Name, group, false, Local,
                    ledger.SoleFieldDeath(Visit, Zone, 1, us), hits, claimed.Add);
                Assert.Equal((byte)EnemyMatch.ActorDeathOpen, notice.EnemyMatch);
            }
            var deaths = ledger.FieldDeathsNear(Visit, Zone, 1, us);
            Assert.NotNull(deaths);
            var kill = BozjaDefeats.LinkByDeath(notice, deaths, Local, Name, group, false,
                entity => enemies[entity], s => !bound.Contains(s), claimed.Add, _ => hits);
            if (kill.PktSeq is { } packet) Assert.True(bound.Add(packet));
            kill = PacketStamp.AtEnqueue(kill, ledger.PathState, ledger.Why);
            route.NoteDefeat(kill);
            return kill;
        }

        public long Award(long us, uint quantity) =>
            Packet(us, Local, 517, quantity == 1 ? 1232u : 1233u, Item, quantity);

        public void Row(long us, uint quantity, int group = 1)
        {
            Advance(us);
            route.Follow(Visit, 1, us);
            route.TakeRow(context with { Kind = ObservationKind.Loot, CaptureSeq = ++seq, CaptureTickUs = us },
                quantity == 1 ? 1232u : 1233u, Item, quantity, us, group);
        }
    }

    private static void Bound(Observation notice, (long Seq, Guid Track) death, long tick, uint gameId,
        ObjectCategory by = ObjectCategory.Self)
    {
        Assert.Equal((byte)EnemyMatch.ActorDeath, notice.EnemyMatch);
        Assert.Equal((byte)by, notice.DefeatBy);
        Assert.Equal((byte)by, notice.DeathPacketDefeatBy);
        Assert.Equal(gameId, notice.GameId);
        Assert.Equal(death.Seq, notice.PktSeq);
        Assert.Equal(tick, notice.PktTickUs);
        Assert.Equal(death.Track, notice.EnemyTrackId);
        Assert.Equal(notice.PartyTotal, notice.PartySize);
    }

    // Synthetic ticks within each minute, retaining the two reported death sequences,
    // the Slasher burst and the final Nimrod time. No visible corpse or damage evidence.
    [Fact]
    public void Pack1641LinksPartyMemoryAndOwnClusterAndBindsEveryOwnDefeat()
    {
        var replay = new Replay(2);
        var partner = replay.Death(Start, Other, name: NimrodName, gameId: Nimrod, deathSeq: 2826);
        var memory = replay.FieldAward(Start + 300, Memory);
        Bound(replay.PacketNotice(Start + 4_500, NimrodName, ObjectCategory.Party), partner, Start, Nimrod, ObjectCategory.Party);
        replay.FieldRow(Start + 4_600, Memory);

        // Split the 18 own defeats across the two packs. Fill the four unspecified
        // deaths here with synthetic Nimrods, leaving the four Slashers distinct.
        foreach (var us in new long[] { 8_000_000, 10_000_000, 13_000_000, 18_000_000 })
        {
            var death = replay.Death(us, name: NimrodName, gameId: Nimrod);
            Bound(replay.PacketNotice(us + 4_500, NimrodName), death, us, Nimrod);
        }
        foreach (var us in new long[] { 24_000_000, 24_015_000, 27_000_000, 29_000_000 })
        {
            var death = replay.Death(us, name: SlasherName, gameId: Slasher);
            Bound(replay.PacketNotice(us + 4_500, SlasherName), death, us, Slasher);
        }
        const long last = 51_028_000;
        var own = replay.Death(last, name: NimrodName, gameId: Nimrod, deathSeq: 3324);
        var cluster = replay.FieldAward(last + 300, Cluster);
        Bound(replay.PacketNotice(last + 4_500, NimrodName), own, last, Nimrod);
        replay.FieldRow(last + 4_600, Cluster);
        replay.Advance(last + 1_100_000);

        void Check(Observation row, uint item, uint template, long award, long owner, Guid track, byte kind, byte table)
        {
            Assert.Equal(template, row.NoticeRow);
            Assert.Equal(item, row.GameId);
            Assert.Equal(1u, row.Quantity);
            Assert.Equal(award, row.PktSeq);
            Assert.Equal(owner, row.PktOrderDeathSeq);
            Assert.Equal(owner, row.PktOwnerSeq);
            Assert.Equal(track, row.DefeatTrackId);
            Assert.Equal((byte)LootSource.Enemy, row.LootSource);
            Assert.Equal((byte)LinkVerdict.Linked, row.PktVerdict);
            Assert.Equal((byte)ExpLinkMethod.SoleCandidate, row.ExpLinkMethod);
            Assert.Equal(LinkRule.V3, row.LinkRule);
            Assert.Equal(kind, row.LinkKind);
            Assert.Equal(table, row.LinkTable);
            Assert.Equal((byte)2, row.PartyTotal);
            Assert.Equal(row.PartyTotal, row.PartySize);
        }
        Assert.Collection(replay.Sent,
            row => Check(row, Memory, 1232, memory, 2826, partner.Track, 2, 2),
            row => Check(row, Cluster, 4576, cluster, 3324, own.Track, 1, 1));
    }

    [Fact]
    public void Pack1643BindsNineOwnAndSevenPartyDeathsWithoutPickups()
    {
        var replay = new Replay(2);
        var notices = new List<Observation>();
        for (var i = 0; i < 16; i++)
        {
            var us = Start + i * 15_000;
            var party = i < 14 && i % 2 == 1;
            var by = party ? ObjectCategory.Party : ObjectCategory.Self;
            var death = replay.Death(us, party ? Other : Local, name: SlasherName, gameId: Slasher);
            var notice = replay.PacketNotice(us + 4_500, SlasherName, by);
            Bound(notice, death, us, Slasher, by);
            notices.Add(notice);
        }
        replay.Advance(Start + 2_000_000);
        Assert.Equal(9, notices.Count(n => n.DeathPacketDefeatBy == 1));
        Assert.Equal(7, notices.Count(n => n.DeathPacketDefeatBy == 2));
        Assert.Distinct(notices.Select(n => n.PktSeq));
        Assert.Empty(replay.Sent);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(8)]
    public void NearestUnboundPacketMustMatchTypeAndKiller(int size)
    {
        var replay = new Replay(size);
        var first = replay.Death(Start);
        var next = replay.Death(Start + 1_000);
        replay.Death(Start + 2_000, name: NimrodName, gameId: Nimrod);
        if (size > 1) replay.Death(Start + 3_000, Other);
        Bound(replay.PacketNotice(Start + 4_000, Name), next, Start + 1_000, Base);
        Bound(replay.PacketNotice(Start + 5_000, Name), first, Start, Base);
        var open = replay.PacketNotice(Start + 6_000, Name);
        Assert.Equal((byte)EnemyMatch.ActorDeathOpen, open.EnemyMatch);
        Assert.Null(open.PktSeq);
        Assert.Null(replay.PacketNotice(Start + 70_000, NimrodName).PktSeq);
    }

    [Fact]
    public void PartyClustersUseEachDeathOnceAndKeepUnlistedPairings()
    {
        // The order in the 21 and 22 Dec 2026 logs: each award follows its own death, before the next death. None of the
        // 616 awards came as two deaths and then their two awards. The late third award (744 ms after a death that had
        // already paid) is spaced as at 178684 in observer-20261222.6.
        var replay = new Replay(2);
        (long Seq, Guid Track) Kill(long us, uint name, uint gameId)
        {
            var death = replay.Death(us, Other, name: name, gameId: gameId);
            replay.FieldAward(us + 300, Cluster);
            replay.FieldRow(us + 400, Cluster);
            return death;
        }
        var first = Kill(Start, Name, Base);
        var second = Kill(Start + 492_000, SlasherName, Slasher);
        replay.FieldAward(Start + 492_000 + 744_000, Cluster);
        replay.FieldRow(Start + 492_000 + 744_100, Cluster);
        replay.Advance(Start + 2_400_000);
        Assert.Equal(3, replay.Sent.Count);
        Assert.Equal(first.Seq, replay.Sent[0].PktOwnerSeq);
        Assert.Equal((byte)LinkRule.TableVerdict.TableUnknown, replay.Sent[0].LinkTable);
        Assert.Equal(second.Seq, replay.Sent[1].PktOwnerSeq);
        Assert.Equal((byte)LinkRule.TableVerdict.Agrees, replay.Sent[1].LinkTable);
        Assert.All(replay.Sent.Take(2), row => Assert.Equal((byte)LinkRule.Kind.Party, row.LinkKind));
        Assert.Null(replay.Sent[2].PktOwnerSeq);
        Assert.Null(replay.Sent[2].DefeatTrackId);
    }

    [Theory]
    [InlineData(100_000, true)]
    [InlineData(100_001, false)]
    public void ASecondAwardBelongsToAPaidDeathOnlyInTheSameBurst(long afterDeath, bool linked)
    {
        var replay = new Replay(2);
        var unpaid = replay.Death(Start, Other, name: SlasherName, gameId: Slasher);
        var paid = replay.Death(Start + 10_000, Other, name: SlasherName, gameId: Slasher);
        foreach (var us in new[] { Start + 10_300, Start + 10_000 + afterDeath })
        {
            replay.FieldAward(us, Cluster);
            replay.FieldRow(us + 100, Cluster);
        }
        replay.Advance(Start + 1_400_000);
        Assert.Equal(2, replay.Sent.Count);
        Assert.Equal(paid.Seq, replay.Sent[0].PktOwnerSeq);
        Assert.Equal(linked ? paid.Seq : (long?)null, replay.Sent[1].PktOwnerSeq);
        Assert.DoesNotContain(replay.Sent, row => row.PktOwnerSeq == unpaid.Seq);
    }

    [Theory]
    [InlineData(31573u, 2)]
    [InlineData(31574u, 2)]
    [InlineData(31575u, 2)]
    [InlineData(31576u, 3)] // Bitter Memory of the Dying belongs to another quest, 69507
    [InlineData(31351u, 3)] // Bozjan Coin
    [InlineData(31357u, 3)] // Southern Front Lockbox
    public void TheMemoryQuestExcusesOnlyItsOwnItems(uint item, int verdict)
    {
        Assert.Equal((LinkRule.TableVerdict)verdict, DropTable.Embedded.Check(Nimrod, item, [DropTable.MemoryQuest]));
        Assert.Equal(LinkRule.TableVerdict.Disagrees, DropTable.Embedded.Check(Nimrod, item, []));
    }

    [Fact]
    public void ClassifiedPacketCannotCrossAnAllianceOrChangeKillerOrType()
    {
        var notice = BozjaDefeats.Notice(new Observation { VisitId = Visit, TerritoryId = Zone, CaptureSeq = 8 },
            1, 0, () => []) with { GameId = Nimrod };
        var actor = new BozjaDefeats.PacketActor(Visit, Nimrod, NimrodName, 1);
        var death = new LedgerDeath(7, Start) { Entity = 0x40000001, KillerEntity = Local };
        var bound = new HashSet<long>();
        Observation TryBind(BozjaDefeats.PacketActor? frozen, bool alliance = false, long seq = 7) =>
            BozjaDefeats.LinkByPacket(notice, [death with { Seq = seq }], NimrodName, alliance, _ => frozen, bound,
                _ => throw new InvalidOperationException("An incompatible packet must not claim a track."));

        Assert.Same(notice, TryBind(null));
        Assert.Same(notice, TryBind(actor, alliance: true));
        Assert.Same(notice, TryBind(actor, seq: 8));
        Assert.Same(notice, TryBind(actor with { By = 2 }));
        Assert.Same(notice, TryBind(actor with { GameId = Slasher }));
        Assert.Same(notice, TryBind(actor with { NameId = SlasherName }));
        Assert.Empty(bound);
    }

    private static void Linked(Observation loot, (long Seq, Guid Track) death, long award, uint quantity)
    {
        Assert.Equal(Item, loot.GameId);
        Assert.Equal(quantity, loot.Quantity);
        Assert.Equal(award, loot.PktSeq);
        Assert.Equal(death.Seq, loot.PktOrderDeathSeq);
        Assert.Equal(death.Seq, loot.PktOwnerSeq);
        Assert.Equal(death.Track, loot.DefeatTrackId);
        Assert.Equal((byte)LootSource.Enemy, loot.LootSource);
        Assert.NotNull(loot.DefeatAgeMs);
        Assert.Equal((byte)LinkVerdict.Linked, loot.PktVerdict);
        Assert.Equal(LinkRule.V3, loot.LinkRule);
        Assert.False(loot.PktAmbiguous);
    }

    [Fact]
    public void NineSoloMatamataLinkEachStackToItsOwnTrack()
    {
        uint[] quantities = [1, 2, 2, 3, 2, 1, 2, 3, 2];
        var replay = new Replay();
        var expected = new List<((long Seq, Guid Track) Death, long Award)>();
        for (var i = 0; i < quantities.Length; i++)
        {
            var us = Start + i * 1_100_000L;
            var death = replay.Death(us);
            var award = replay.Award(us + 5_000, quantities[i]);
            var kill = replay.Notice(us + 12_000, (byte)(2 + i % 3));
            Assert.Equal((byte)EnemyMatch.ActorDeath, kill.EnemyMatch);
            Assert.Equal(death.Track, kill.EnemyTrackId);
            Assert.Equal(Base, kill.GameId);
            Assert.Equal(death.Seq, kill.PktSeq);
            Assert.Equal(us, kill.PktTickUs);
            replay.Row(us + 30_000, quantities[i]);
            expected.Add((death, award));
        }
        replay.Advance(Start + 10_000_000);
        Assert.Equal(quantities.Length, replay.Sent.Count);
        for (var i = 0; i < quantities.Length; i++)
            Linked(replay.Sent[i], expected[i].Death, expected[i].Award, quantities[i]);
    }

    [Fact]
    public void OverlappingDeathsAndEqualAwardsEachBindOnceInOrder()
    {
        var replay = new Replay();
        var first = replay.Death(Start);
        var a = replay.Award(Start + 1_000, 2);
        var second = replay.Death(Start + 10_000);
        var b = replay.Award(Start + 11_000, 2);
        Assert.Equal(first.Track, replay.Notice(Start + 20_000).EnemyTrackId);
        Assert.Equal(second.Track, replay.Notice(Start + 21_000).EnemyTrackId);
        Assert.Null(replay.Notice(Start + 22_000).PktSeq);
        replay.Row(Start + 30_000, 2);
        replay.Row(Start + 31_000, 2);
        replay.Advance(Start + 1_200_000);
        Assert.Collection(replay.Sent, o => Linked(o, first, a, 2), o => Linked(o, second, b, 2));
    }

    [Fact]
    public void SameTypePartyDeathBlocksTheNextNoticeAndCannotOwnOurAward()
    {
        var replay = new Replay();
        var first = replay.Death(Start, type: 2);
        var a = replay.Award(Start + 1_000, 2);
        Assert.Equal(first.Track, replay.Notice(Start + 2_000, group: 2, hits: Own).EnemyTrackId);
        replay.Row(Start + 3_000, 2, 2);
        var other = replay.Death(Start + 30_000, Other, type: 2);
        replay.Award(Start + 31_000, 2);
        replay.Row(Start + 32_000, 2, 2);
        var later = replay.Death(Start + 40_000, type: 2);
        var blocked = replay.Notice(Start + 42_000, group: 2, hits: Own);
        Assert.Null(blocked.EnemyTrackId);
        Assert.Null(blocked.PktSeq);
        replay.Award(Start + 43_000, 2);
        replay.Row(Start + 44_000, 2, 2);
        replay.Advance(Start + 1_200_000);
        Assert.Equal(3, replay.Sent.Count);
        Linked(replay.Sent[0], first, a, 2);
        Assert.Equal(other.Seq, replay.Sent[1].PktOrderDeathSeq);
        Assert.Equal(later.Seq, replay.Sent[2].PktOrderDeathSeq);
        Assert.All(replay.Sent.Skip(1), o =>
        {
            Assert.Null(o.DefeatTrackId);
            Assert.Null(o.PktOwnerSeq);
            Assert.Equal((byte)LootSource.NotKnown, o.LootSource);
        });
    }

    [Fact]
    public void DifferentTypeCanBeSkippedButPartyEvidenceIsStillRequired()
    {
        var replay = new Replay();
        replay.Death(Start, Other, type: 2, name: Name + 1);
        var own = replay.Death(Start + 10_000, type: 2);
        Assert.Null(replay.Notice(Start + 11_000, group: 2).EnemyTrackId);
        Assert.Equal(own.Track, replay.Notice(Start + 12_000, group: 2, hits: Own).EnemyTrackId);
    }

    [Fact]
    public void SoloAfterReloadUsesTrackedEntityWithoutDeathClaim()
    {
        var replay = new Replay();
        var death = replay.Death(Start, claim: null, type: null);
        var kill = replay.Notice(Start + 10_000, visible: 1);
        Assert.Equal(death.Track, kill.EnemyTrackId);
        Assert.Equal((byte)ObjectCategory.Self, kill.DeathPacketDefeatBy);
        var award = replay.Award(Start + 11_000, 1);
        replay.Row(Start + 15_000, 1);
        replay.Advance(Start + 1_200_000);
        Linked(Assert.Single(replay.Sent), death, award, 1);
    }
}
