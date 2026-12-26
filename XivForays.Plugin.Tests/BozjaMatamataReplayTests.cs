using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class BozjaMatamataReplayTests
{
    private const uint Zone = 920, Local = 16, Partner = 17, Base = 11803, Name = 9521, Skill = 30886;
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);
    private static readonly Observation Context = new() { VisitId = Visit, TerritoryId = Zone };

    // Relative microseconds for the two packs. Actor numbers and track keys are synthetic.
    private sealed record Kill(uint Killer, byte Visible, uint Quantity, long DeathUs, long AwardUs,
        long NoticeUs, long RowUs, long ChatUs);

    private static readonly Kill[] Pack =
    [
        new(Local,   1, 2,  1746806,  1746991,  1752037,  1752139,  1787909),
        new(Partner, 1, 3,  4067704,  4067895,  4071605,  4071695,  4072308),
        new(Partner, 1, 3,  6461916,  6462106,  6465441,  6465549,  6465966),
        new(Local,   3, 2, 11329195, 11329486, 11333543, 11333646, 11334007),
        new(Partner, 5, 3, 13047302, 13047536, 13052123, 13052228, 13052622),
        new(Local,   5, 1, 13291857, 13292049, 13294542, 13294639, 13314275),
        new(Local,   5, 1, 13422160, 13422457, 13424946, 13425045, 13425367),
        new(Local,   5, 1, 13681637, 13681966, 13684555, 13684666, 13685018),
        new(Local,   5, 1, 13973242, 13973657, 13977766, 13977903, 13978364),

        new(Local,   1, 3, 135375543, 135376146, 135384023, 135384253, 135384844),
        new(Partner, 8, 2, 141004074, 141004361, 141008089, 141008209, 141008678),
        new(Partner, 8, 2, 141173028, 141173313, 141176186, 141176305, 141176807),
        new(Partner, 8, 2, 141269403, 141269804, 141274013, 141274272, 141274846),
        new(Partner, 8, 3, 141399684, 141399962, 141402665, 141402764, 141403166),
        new(Partner, 8, 1, 141531088, 141531416, 141534177, 141534295, 141534691),
        new(Partner, 8, 2, 141664188, 141664472, 141667052, 141667149, 141667526),
        new(Partner, 8, 1, 141810608, 141810908, 141813575, 141813695, 141814192),
        new(Partner, 8, 3, 141943432, 141943739, 141947332, 141947469, 141948025)
    ];

    // Absolute packet ticks. Model the callbacks on the earlier pack's microsecond clock.
    private static Kill LaterKill(uint killer, uint quantity, long death, long award) =>
        new(killer, 8, quantity, death, award, death + 4_500, death + 4_600, death + 5_100);

    private static readonly Kill[] LaterPack =
    [
        LaterKill(Partner, 2, 492718566, 492718790),
        LaterKill(Partner, 1, 492843675, 492843992),
        LaterKill(Partner, 2, 492964302, 492968045),
        LaterKill(Partner, 1, 493098961, 493099370),
        LaterKill(Partner, 1, 493352621, 493353076),
        LaterKill(Partner, 3, 493513427, 493513758),
        LaterKill(Partner, 3, 493624770, 493625117),
        LaterKill(Local,   1, 494073650, 494073999)
    ];

    private sealed record Result(Observation Notice, Guid Track, long DeathSeq, long AwardSeq);

    private static (List<Result> Results, List<Observation> Loot) Replay(Kill[] pack)
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, Zone, 1);
        var loot = new List<Observation>();
        var expected = new List<(Guid Track, long Death, long Award)>();
        var sent = new List<Observation>();
        var bound = new HashSet<long>();
        var party = new BozjaParty(Local, 2, [Local, Partner]);
        var cache = new SeenEnemyCache();
        cache.Reset(Visit);
        BozjaPickups route = null!;
        route = new BozjaPickups(Enqueue, reserveDeath: bound.Add, fieldParty: () => party, seenActor: cache.SeenActor, olderRuleZone: 975);
        var start = Math.Max(0, pack[0].DeathUs - 2_000_000);
        route.Follow(Visit, 1, start);
        void Enqueue(Observation record)
        {
            var queued = PacketStamp.AtEnqueue(record, ledger.PathState, ledger.Why);
            if (queued.Kind == ObservationKind.Loot) loot.Add(queued);
            else
            {
                sent.Add(queued);
                route.NoteDefeat(queued);
            }
        }
        long seq = 0, nextDrain = start + 100_000;
        void Advance(long until)
        {
            for (; nextDrain <= until; nextDrain += 100_000)
                route.Drain(nextDrain);
        }
        long Packet(long us, uint actor, uint category, uint a1, uint a2, uint a3)
        {
            Advance(us);
            ledger.Add(++seq, us, actor, category, a1, a2, a3, 0, 0, 0);
            route.Packet(Visit, Zone, 1, seq, us, actor, category, a1, a2, a3);
            return seq;
        }

        for (var i = 0; i < pack.Length; i++)
        {
            var k = pack[i];
            var entity = 0x40000001u + (uint)i;
            var track = new Guid(i + 10, 0, 0, new byte[8]);
            var own = k.Killer == Local;
            var row = k.Quantity == 1 ? 1232u : 1233u;
            var ordinal = 913 + 3 * i;
            cache.Remember(entity, Base, Name, track);
            var death = Packet(k.DeathUs, entity, 6, k.Killer, k.Killer, 0);
            var award = Packet(k.AwardUs, Local, 517, row, Skill, row == 1232 ? 0 : k.Quantity);
            Advance(k.NoticeUs);
            var notice = BozjaDefeats.Notice(Context with { NoticeOrdinal = ordinal },
                (byte)(own ? ObjectCategory.Self : ObjectCategory.Party), k.Visible, () => []);
            var deaths = ledger.FieldDeathsNear(Visit, Zone, 1, k.NoticeUs);
            Assert.NotNull(deaths);
            Assert.Equal(death, Assert.Single(deaths).Seq);
            // The live track lookup failed. Only the last live numeric actor rows remain.
            notice = BozjaDefeats.LinkByDeath(notice, deaths, Local, Name, 2, false,
                _ => null, s => !bound.Contains(s), _ => throw new InvalidOperationException(), _ => null);
            notice = party.Stamp(notice, deaths);
            notice = BozjaDefeats.NameFromDeaths(notice, Name, deaths, id => cache.SeenEntity(Visit, id));
            Assert.Equal((byte)EnemyMatch.ActorDeathOpen, notice.EnemyMatch);
            Assert.Equal(Base, notice.GameId);
            expected.Add((track, death, award));
            var pending = BozjaDefeats.AwaitPickup(notice, deaths, Local, false, party, id => cache.SeenActor(Visit, id), Name);
            if (pending == null) Enqueue(notice);
            else route.HoldDefeat(pending, k.NoticeUs);

            var receipt = Context with { Kind = ObservationKind.Loot, ActiveRelicQuests = [], PartyTotal = 2, PartyWithin30 = 1 };
            Advance(k.RowUs);
            route.Follow(Visit, 1, k.RowUs);
            route.TakeRow(receipt with { NoticeOrdinal = ordinal + 1 }, row, Skill, k.Quantity, k.RowUs, party: party);
            Advance(k.ChatUs);
            route.Follow(Visit, 1, k.ChatUs);
            route.TakeChat(receipt with { NoticeOrdinal = ordinal + 2 }, Skill, k.Quantity, k.ChatUs);
        }
        Advance(pack[^1].ChatUs + BozjaPickups.PairUs + 100_000);
        Assert.Equal(0, route.PendingCount);
        Assert.Equal(pack.Length, sent.Count);
        var results = expected.Select((e, i) => new Result(Assert.Single(sent, n => n.NoticeOrdinal == 913 + 3 * i),
            e.Track, e.Death, e.Award)).ToList();
        return (results, loot);
    }

    [Fact]
    public void BothPacksLinkSevenOwnAndElevenPartyAwards()
    {
        var (results, loot) = Replay(Pack);
        Assert.Equal(6, results.Take(9).Count(r => r.Notice.EnemyMatch == (byte)EnemyMatch.ActorDeath));
        Assert.Single(results.Skip(9), r => r.Notice.EnemyMatch == (byte)EnemyMatch.ActorDeath);
        Assert.Equal(11, results.Count(r => r.Notice.EnemyMatch == (byte)EnemyMatch.ActorDeathOpen));
        Assert.Equal(18, loot.Count);
        Assert.Equal(7, loot.Count(o => o.LinkKind == 1));
        Assert.Equal(11, loot.Count(o => o.LinkKind == 2));
        AssertLinks(Pack, results, loot);
    }

    [Fact]
    public void LaterPackLinksSevenPartyAwardsThenOneOwnAward()
    {
        var (results, loot) = Replay(LaterPack);
        Assert.Equal(8, loot.Count);
        Assert.All(loot.Take(7), row => Assert.Equal((byte)2, row.LinkKind));
        Assert.Equal((byte)1, loot[^1].LinkKind);
        AssertLinks(LaterPack, results, loot);
    }

    private static void AssertLinks(Kill[] pack, List<Result> results, List<Observation> loot)
    {
        for (var i = 0; i < pack.Length; i++)
        {
            var (notice, track, death, award) = results[i];
            var row = Assert.Single(loot, o => o.NoticeOrdinal == notice.NoticeOrdinal + 1);
            Assert.Equal(Skill, row.GameId);
            Assert.Equal(pack[i].Quantity, row.Quantity);
            Assert.Equal(pack[i].Quantity == 1 ? 1232u : 1233u, row.NoticeRow);
            Assert.Equal(award, row.PktSeq);
            Assert.Equal(pack[i].AwardUs, row.PktTickUs);
            Assert.Equal(death, row.PktOrderDeathSeq);
            Assert.Equal(death, row.PktOwnerSeq);
            Assert.Equal(track, row.DefeatTrackId);
            Assert.Equal((byte)LootSource.Enemy, row.LootSource);
            Assert.Equal((byte)LinkVerdict.Linked, row.PktVerdict);
            Assert.Equal("link-v4", row.LinkRule);
            Assert.Equal((byte)1, row.LinkTable);
            Assert.Equal((byte)(pack[i].Killer == Partner ? 2 : 1), row.LinkKind);
            Assert.Equal((byte)2, notice.PartySize);
            Assert.Equal((byte)1, notice.KillerInParty);
            Assert.Equal((byte)2, row.PartySize);
            Assert.Equal((byte)1, row.KillerInParty);
            if (pack[i].Killer == Partner)
            {
                Assert.Equal((byte)EnemyMatch.ActorDeathOpen, notice.EnemyMatch);
                Assert.Null(notice.EnemyTrackId);
                Assert.Null(notice.PktSeq);
                continue;
            }
            Assert.Equal((byte)EnemyMatch.ActorDeath, notice.EnemyMatch);
            Assert.Equal(Base, notice.GameId);
            Assert.Equal(track, notice.EnemyTrackId);
            Assert.Equal(death, notice.PktSeq);
            Assert.Equal(pack[i].DeathUs, notice.PktTickUs);
        }
    }

    [Fact]
    public void DelayedChatBeforeThreeMoreSingleItemsLeavesOnlyTheNumericRows()
    {
        var (_, loot) = Replay(Pack);
        Assert.DoesNotContain(loot, o => o.NoticeOrdinal == 930);
        Assert.Equal(18, loot.Count);
        Assert.All(loot, o => Assert.NotNull(o.NoticeRow));
    }

    private static readonly BozjaParty Together = new(Local, 2, [Local, Partner]);
    private static readonly Guid PartyTrack = new(23, 0, 0, new byte[8]);

    // These tests describe link-v3, which other items keep, so Zadnor is set back to it here. The drop rule: DropRuleTests.
    private static Observation PartyReward(BozjaParty? atDeath, long gap = 300, uint item = Skill,
        bool intervening = false, bool seen = true, uint recipient = Local, bool cluster = false,
        uint baseId = Base, uint[]? activeRelicQuests = null)
    {
        const uint entity = 0x40000001;
        const long death = 1_000_000;
        var cache = new SeenEnemyCache();
        cache.Reset(Visit);
        if (seen) cache.Remember(entity, baseId, Name, PartyTrack);
        var roster = atDeath;
        var sent = new List<Observation>();
        var route = new BozjaPickups(o =>
        {
            if (o.LinkKind == 2)
            {
                Assert.Null(BozjaPickups.AtEnqueue(o with { LinkKind = 1 }).LinkKind);
                Assert.Null(BozjaPickups.AtEnqueue(o with { KillerInParty = 0 }).LinkKind);
                Assert.Null(PacketStamp.AtEnqueue(o, PacketPath.Degraded, PacketPathWhy.Gap).LinkKind);
            }
            sent.Add(PacketStamp.AtEnqueue(o, PacketPath.On, PacketPathWhy.None));
        }, fieldParty: () => roster, seenActor: cache.SeenActor, olderRuleZone: 975);
        route.Follow(Visit, 1, 0);
        route.Packet(Visit, 975, 1, 1, death, entity, 6, Partner, 0, 0);
        // Reverse membership and reuse the entity before the award. Neither can change the death.
        roster = atDeath == Together ? new BozjaParty(Local, 0, []) : Together;
        cache.Remember(entity, Base, Name, Visit);
        if (intervening)
            route.Packet(Visit, 975, 1, 2, death + 1, entity + 1, 6, 18, 0, 0);
        var award = death + gap;
        for (var us = death + 100_000; us < award; us += 100_000) route.Drain(us);
        var row = cluster ? BozjaPickups.ClusterRow : 1232u;
        route.Packet(Visit, 975, 1, 3, award, recipient, 517, row, cluster ? 1u : item, cluster ? item : 0u);
        route.Follow(Visit, 1, award + 100);
        var receipt = Context with { TerritoryId = 975, Kind = ObservationKind.Loot, ActiveRelicQuests = activeRelicQuests };
        route.TakeRow(receipt, row, item, 1, award + 100, party: roster);
        for (var us = award + 100_000; us <= award + 1_100_000; us += 100_000) route.Drain(us);
        return Assert.Single(sent);
    }

    [Fact]
    public void PartyLegionKillLinksUnlistedMemoryAndKeepsRelicQuestOnWire()
    {
        const uint legionNimrod = 11801, memory = 31573;
        Assert.Equal(LinkRule.TableVerdict.Disagrees, DropTable.Embedded.Check(legionNimrod, memory));
        var row = PartyReward(Together, item: memory, baseId: legionNimrod, activeRelicQuests: [69506]);

        Assert.Equal((byte)LinkVerdict.Linked, row.PktVerdict);
        Assert.Equal(PartyTrack, row.DefeatTrackId);
        Assert.Equal(1L, row.PktOwnerSeq);
        var wire = JsonSerializer.SerializeToElement(row, ObservationJson.Options);
        Assert.Equal(LinkRule.V3, wire.GetProperty("linkRule").GetString());
        Assert.Equal((byte)LinkRule.Kind.Party, wire.GetProperty("linkKind").GetByte());
        Assert.Equal((byte)LinkRule.TableVerdict.TableUnknown, wire.GetProperty("linkTable").GetByte());
        Assert.Equal("[69506]", wire.GetProperty("activeRelicQuests").GetRawText());
    }

    [Fact]
    public void PartyLinkFreezesRosterAndActorAtDeathEvenAtTheCeiling()
    {
        var row = PartyReward(Together, gap: 2_000_000);
        Assert.Equal((byte)1, row.PartySize);
        Assert.Equal((byte)1, row.KillerInParty);
        Assert.Equal(PartyTrack, row.DefeatTrackId);
        Assert.Equal(1L, row.PktOrderDeathSeq);
        Assert.Equal(1L, row.PktOwnerSeq);
        Assert.Null(row.PktCandidates);
        var wire = JsonSerializer.SerializeToElement(row, ObservationJson.Options);
        Assert.Equal(2, wire.GetProperty("linkKind").GetInt32());
        Assert.False(wire.TryGetProperty("partySize", out _));
        Assert.False(wire.TryGetProperty("fieldLootDeath", out _));
#if XIVFORAYS_DEV
        var line = ObserverLine.Record(new ObserverEvent(1, 2, 3, 4), (int)ObservationKind.Loot, details: row);
        Assert.Contains(" linkKind=2", line);
#endif
    }

    [Fact]
    public void LaterMembershipCannotQualifyAnOutsiderOrAnIncompleteRoster()
    {
        var outside = PartyReward(new BozjaParty(Local, 2, [Local, 18]));
        Assert.Equal((byte)0, outside.KillerInParty);
        AssertOpen(outside);
        foreach (var row in new[] { PartyReward(null), PartyReward(new BozjaParty(Local, 3, [Local, Partner])) })
        {
            Assert.Null(row.KillerInParty);
            AssertOpen(row);
        }
    }

    [Fact]
    public void PartyCreditRequiresTheImmediateDeathTrackWindowTableAndLocalItemAward()
    {
        var blocked = PartyReward(Together, intervening: true);
        Assert.Equal(2L, blocked.PktOrderDeathSeq);
        AssertOpen(blocked);
        AssertOpen(PartyReward(Together, gap: 2_000_001));
        AssertOpen(PartyReward(Together, seen: false));
        AssertOpen(PartyReward(Together, item: Skill + 1));
        AssertOpen(PartyReward(Together, recipient: Partner));
        AssertOpen(PartyReward(Together, recipient: 18));
        AssertOpen(PartyReward(Together, cluster: true));
    }

    private static void AssertOpen(Observation row)
    {
        Assert.Equal(3L, row.PktSeq);
        Assert.Equal((byte)LootSource.NotKnown, row.LootSource);
        Assert.Equal((byte)LinkVerdict.Open, row.PktVerdict);
        Assert.Null(row.PktOwnerSeq);
        Assert.Null(row.DefeatTrackId);
        Assert.Null(row.LinkRule);
        Assert.Null(row.LinkKind);
        Assert.Null(row.LinkTable);
    }

    [Fact]
    public void PickupChoosesOnlyItsOrderedLocalDeathAndChecksNumericType()
    {
        const uint entity = 0x40000001;
        var first = new LedgerDeath(1, 1000) { Entity = entity, KillerEntity = Local };
        var second = new LedgerDeath(2, 1100) { Entity = entity + 1, KillerEntity = Local };
        var party = new BozjaParty(Local, 2, [Local, Partner]);
        var open = BozjaDefeats.Notice(Context, 1, 3, () => []) with { GameId = Base };
        var cache = new SeenEnemyCache();
        cache.Reset(Visit);
        var track = new Guid(3, 0, 0, new byte[8]);
        cache.Remember(entity, Base + 1, Name, new Guid(2, 0, 0, new byte[8]));
        cache.Remember(entity + 1, Base, Name, track);
        BozjaDefeats.Pending? Hold(uint? type, bool alliance = false) => BozjaDefeats.AwaitPickup(open,
            [first, second], Local, alliance, party, id => cache.SeenActor(Visit, id), type);
        Assert.Null(Hold(Name + 1));
        Assert.Null(Hold(Name, true));
        var pending = Hold(null);
        Assert.NotNull(pending);
        cache.Reset(Guid.Empty);
        var reserved = new HashSet<long>();
        Observation Resolve(long seq, long us, uint killer = Local, uint recipient = Local) =>
            BozjaDefeats.ByPickup(pending, seq, us, killer, recipient, Skill, reserved.Add);
        Assert.Same(open, Resolve(1, 1000));
        Assert.Same(open, Resolve(2, 1000));
        Assert.Same(open, Resolve(2, 1100, Partner));
        Assert.Same(open, Resolve(2, 1100, recipient: Partner));
        // An item it is not listed with names the kill only straight behind the death.
        Observation Unlisted(bool straight) =>
            BozjaDefeats.ByPickup(pending, 2, 1100, Local, Local, 30888, new HashSet<long>().Add, straight: straight);
        Assert.Same(open, Unlisted(false));
        Assert.Equal(track, Unlisted(true).EnemyTrackId);
        Assert.Empty(reserved);
        Assert.Equal(track, Resolve(2, 1100).EnemyTrackId);
        Assert.Same(open, Resolve(2, 1100));
    }

    [Fact]
    public void RosterEvidenceUsesThePacketKillerAndClearsOnAGap()
    {
        var party = new BozjaParty(Local, 2, [Local, Partner]);
        var death = new LedgerDeath(1, 1000) { Entity = 0x40000001, KillerEntity = 18 };
        var open = BozjaDefeats.Notice(Context, 2, 1, () => []);
        var outside = party.Stamp(open, [death]);
        Assert.Equal((byte)0, outside.KillerInParty);
        Assert.Null(party.Stamp(open, [death with { KillerEntity = 0 }]).KillerInParty);
        Assert.Null(party.Stamp(open, [death, death with { Seq = 2 }]).KillerInParty);
        Assert.Null(new BozjaParty(Local, 2, [Local, Local]).ContainsKiller(Local));
        Assert.Null(new BozjaParty(Local, 2, [Local]).Size);
        var cleared = PacketStamp.AtEnqueue(outside, PacketPath.Degraded, PacketPathWhy.Gap);
        Assert.Null(cleared.KillerInParty);
        Assert.Equal((byte)2, cleared.PartySize);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void MissingOrInterruptedPickupLeavesOneOpenNoticeUnlessOptedOut(bool row, bool optedOut)
    {
        var sent = new List<Observation>();
        var changes = 0;
        var route = new BozjaPickups(sent.Add, optOuts: () => changes, reserveDeath: _ => true, olderRuleZone: 975);
        var party = new BozjaParty(Local, 2, [Local, Partner]);
        var death = new LedgerDeath(1, 1_000_000) { Entity = 0x40000001, KillerEntity = Local };
        var open = BozjaDefeats.Notice(Context, 1, 1, () => []) with { GameId = Base };
        var pending = BozjaDefeats.AwaitPickup(open, [death], Local, false, party, _ => (Base, Name, Visit), Name);
        Assert.NotNull(pending);
        route.Follow(Visit, 1, 0);
        route.Packet(Visit, Zone, 1, 1, death.TickUs, death.Entity, 6, Local, 0, 0);
        route.Packet(Visit, Zone, 1, 2, 1_000_100, Local, 517, 1232, Skill, 0);
        route.HoldDefeat(pending, 1_000_200);
        if (row)
        {
            route.TakeRow(Context with { Kind = ObservationKind.Loot }, 1232, Skill, 1, 1_000_300, party: party);
            route.Gap();
        }
        if (optedOut) changes++;
        route.Follow(Visit, 1, 1_600_000);
        route.Drain(1_600_000);
        route.Drain(2_100_000);
        Assert.Equal(0, route.PendingCount);
        if (optedOut) Assert.Empty(sent);
        else
        {
            Assert.Same(open, Assert.Single(sent, o => o.Kind == ObservationKind.SelfDefeat));
            Assert.All(sent, o => Assert.Null(o.PktSeq));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EqualRowsFollowedByTwoDelayedCopiesSendOnlyTheRows(bool flush)
    {
        var sent = new List<Observation>();
        var route = new BozjaPickups(sent.Add, olderRuleZone: 975);
        var receipt = Context with { Kind = ObservationKind.Loot };
        route.Follow(Visit, 1, 0);
        route.TakeRow(receipt, 1232, Skill, 1, 0);
        route.Follow(Visit, 1, 5000);
        route.TakeRow(receipt, 1232, Skill, 1, 5000);
        route.Follow(Visit, 1, 25_000);
        route.TakeChat(receipt, Skill, 1, 25_000);
        route.Follow(Visit, 1, 30_000);
        route.TakeChat(receipt, Skill, 1, 30_000);
        if (flush) route.Flush(40_000);
        else
            for (var us = 100_000; us <= 3_100_000; us += 100_000)
                route.Drain(us);
        Assert.Equal(2, sent.Count);
        Assert.All(sent, o => Assert.Equal(1232u, o.NoticeRow));
    }

    [Fact]
    public void SharedDamageCannotBypassThePickupCheck()
    {
        const uint entity = 0x40000001;
        var enemy = new BozjaDefeats.Candidate(new Guid(2, 0, 0, new byte[8]), entity, Base, Name, 2, 2);
        var notice = BozjaDefeats.Notice(Context, 1, 3, () => []);
        var death = new LedgerDeath(1, 1000) { Entity = entity, KillerEntity = Local };
        var shared = new DamageTotals(30, 20, 0, 0, 100, true, DamageSide.Own, FirstTouch: 1, Touches: 2);
        Observation Link(DamageTotals? hits, uint? name = Name, int size = 2, bool alliance = false,
            bool available = true, uint killer = Local, byte claim = 2, bool competing = false) =>
            BozjaDefeats.LinkByDeath(notice, competing ? [death, new LedgerDeath(2, 2000)
                { Entity = entity + 1, KillerEntity = Partner }] : [death with { KillerEntity = killer }],
                Local, name, size, alliance, id => enemy with { Entity = id, Claim = claim },
                _ => available, _ => true, _ => hits);

        Assert.Same(notice, Link(shared));
        foreach (var open in new[]
        {
            Link(shared, name: null), Link(shared, name: Name + 1), Link(shared, size: 0), Link(shared, size: 3),
            Link(shared, alliance: true), Link(shared, available: false), Link(shared, killer: Partner),
            Link(shared, killer: 0), Link(shared, claim: 3), Link(shared, competing: true), Link(null, competing: true),
            Link(shared with { OutsiderActions = 1 }), Link(shared with { ClaimOutsider = true }),
            Link(shared with { UnresolvedTouch = true }), Link(shared with { Unknown = 1 }),
            Link(shared with { Other = 1 }), Link(shared with { FirstTouch = 3 }), Link(shared with { Killer = DamageSide.Party })
        })
            Assert.Same(notice, open);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DelayedChatStillRequiresUniquenessInBothDirections(bool extraRow)
    {
        var sent = new List<Observation>();
        var route = new BozjaPickups(sent.Add, olderRuleZone: 975);
        var receipt = Context with { Kind = ObservationKind.Loot };
        route.Follow(Visit, 1, 0);
        route.TakeRow(receipt, 1232, Skill, 1, 0);
        route.Follow(Visit, 1, 20_000);
        route.TakeChat(receipt, Skill, 1, 20_000);
        route.Follow(Visit, 1, 40_000);
        if (extraRow) route.TakeRow(receipt, 1232, Skill, 1, 40_000);
        else route.TakeChat(receipt, Skill, 1, 40_000);
        for (var us = 100_000; us <= 3_100_000; us += 100_000)
            route.Drain(us);
        Assert.Equal(3, sent.Count);
    }
}
