using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

// Review 1826-B4. These tests state what the records should say. A skipped test is a finding still open.
// Packet ticks, sequences, items and quantities marked "real" come from observer-20261222.6 (zone 920).
public sealed class LinkReview1826Tests
{
    // These tests describe link-v3, which other items keep, so Zadnor is set back to it here. The drop rule: DropRuleTests.
    private const uint Zone = 975, Local = 16, Partner = 17;
    private const uint Irregular = 11869, Sprite = 11849, Nimrod = 11801;
    private const uint Support = 30890, Care = 30888, Cluster = 31135;
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);

    private sealed class Rig
    {
        private readonly BozjaPickups route;
        private readonly BozjaParty party = new(Local, 2, [Local, Partner]);
        private readonly SeenEnemyCache cache = new();
        private long now;
        public readonly List<Observation> Sent = [];

        public Rig(long start)
        {
            cache.Reset(Visit);
            route = new BozjaPickups(o => Sent.Add(BozjaPickups.AtEnqueue(o)), fieldParty: () => party,
                seenActor: cache.SeenActor, olderRuleZone: 975);
            now = start - 2_000_000;
            route.Follow(Visit, 1, now);
        }

        public void Until(long us)
        {
            for (; now + 100_000 < us; now += 100_000)
            {
                route.Follow(Visit, 1, now + 100_000);
                route.Drain(now + 100_000);
            }
        }

        // An own death with its defeat notice bound, as LinkByPacket leaves it, or a party member's death.
        public Guid Death(long us, long seq, uint entity, uint enemy, uint killer = Local)
        {
            Until(us);
            var track = new Guid((int)entity, 0, 0, new byte[8]);
            cache.Remember(entity, enemy, 1, track);
            route.Packet(Visit, Zone, 1, seq, us, entity, 6, killer, 0, 0);
            if (killer == Local)
                route.NoteDefeat(new Observation
                {
                    Kind = ObservationKind.SelfDefeat, VisitId = Visit, TerritoryId = Zone, GameId = enemy,
                    EnemyMatch = (byte)EnemyMatch.ActorDeath, DefeatBy = (byte)ObjectCategory.Self,
                    EnemyTrackId = track, PacketPath = (byte)PacketPath.On, PktSeq = seq, PktTickUs = us
                });
            return track;
        }

        public void Pickup(long us, long seq, uint item, uint quantity = 1, uint[]? quests = null)
        {
            var row = item == Cluster ? 4576u : quantity == 1 ? 1232u : 1233u;
            Until(us);
            if (item == Cluster)
                route.Packet(Visit, Zone, 1, seq, us, Local, 517, row, quantity, item);
            else
                route.Packet(Visit, Zone, 1, seq, us, Local, 517, row, item, row == 1232 ? 0 : quantity);
            route.TakeRow(new Observation
            {
                Kind = ObservationKind.Loot, VisitId = Visit, TerritoryId = Zone, ActiveRelicQuests = quests
            }, row, item, quantity, us + 200);
        }

        // A skirmish ends somewhere in the zone. The packet names no place.
        public void SkirmishEnd(long us, long seq, uint fate)
        {
            Until(us);
            route.Packet(Visit, Zone, 1, seq, us, Local, 2357, fate, 0, 0);
        }

        // An engagement somewhere in the zone goes from battle to inactive.
        public void EngagementEnd(long us, uint id)
        {
            Until(us);
            var end = new Observation
            {
                VisitId = Visit, TerritoryId = Zone, Kind = ObservationKind.CriticalEncounter, State = 0, GameId = id
            };
            route.NoteEncounterEnd(end, end with { State = 3 }, 1, us);
        }

        public void Mettle(uint amount, long us)
        {
            Until(us);
            route.NoteMettle(amount, us);
        }

        public Observation Only(uint item) => Assert.Single(Sent, o => o.GameId == item);
    }

    // Real: 178594 dies (Support at once), 178627 dies 492 ms later (Support at once), a Cluster follows 744 ms after that.
    // One change: the first enemy drops nothing. The Cluster must not move back onto it.
    [Fact]
    public void SecondRewardOfOneKillIsNotCreditedToTheKillBeforeIt()
    {
        var rig = new Rig(5_783_986_181);
        var earlier = rig.Death(5_783_986_181, 178594, 1073799806, Irregular);
        rig.Death(5_784_477_887, 178627, 1073799802, Irregular);
        rig.Pickup(5_784_478_235, 178629, Support);
        rig.Pickup(5_785_222_068, 178684, Cluster);
        rig.Until(5_788_000_000);

        Assert.NotEqual(earlier, rig.Only(Cluster).DefeatTrackId);
    }

    // The control: with both awards as really sent, the first enemy is spent and the Cluster stays off it.
    [Fact]
    public void TheSameRealRecordsUnchangedDoNotCreditTheFirstKill()
    {
        var rig = new Rig(5_783_986_181);
        var earlier = rig.Death(5_783_986_181, 178594, 1073799806, Irregular);
        rig.Pickup(5_783_986_492, 178596, Support);
        rig.Death(5_784_477_887, 178627, 1073799802, Irregular);
        rig.Pickup(5_784_478_235, 178629, Support);
        rig.Pickup(5_785_222_068, 178684, Cluster);
        rig.Until(5_788_000_000);

        Assert.NotEqual(earlier, rig.Only(Cluster).DefeatTrackId);
    }

    // The same with a party member's kill as the earlier one: the player's own drop, then its Cluster.
    [Fact]
    public void SecondRewardIsNotCreditedToAPartyMembersEarlierKill()
    {
        var rig = new Rig(10_000_000);
        var partners = rig.Death(10_000_000, 100, 0x40000001, Nimrod, Partner);
        rig.Death(10_300_000, 200, 0x40000002, Irregular);
        rig.Pickup(10_300_300, 201, Support);
        rig.Pickup(10_900_000, 260, Cluster);
        rig.Until(14_000_000);

        Assert.NotEqual(partners, rig.Only(Cluster).DefeatTrackId);
    }

    // Real spacing (143035 to 143070): a Care award 655 ms after a kill, with no death of its own. Quest 69506 is
    // active. Here the enemy is one that does not drop Care and dropped nothing else.
    [Fact]
    public void MemoryQuestDoesNotSwitchTheDropTableOffForOrdinaryItems()
    {
        var rig = new Rig(4_265_153_505);
        var kill = rig.Death(4_265_153_505, 143035, 1073798026, Irregular);
        rig.Pickup(4_265_808_418, 143070, Care, 2, [69506]);
        rig.Until(4_269_000_000);

        Assert.NotEqual(kill, rig.Only(Care).DefeatTrackId);
    }

    [Fact]
    public void WithoutTheQuestTheTableKeepsThatAwardOff()
    {
        var rig = new Rig(4_265_153_505);
        var kill = rig.Death(4_265_153_505, 143035, 1073798026, Irregular);
        rig.Pickup(4_265_808_418, 143070, Care, 2);
        rig.Until(4_269_000_000);

        Assert.NotEqual(kill, rig.Only(Care).DefeatTrackId);
    }

    // Held up: two kills in the same millisecond, each award directly after its own death.
    [Fact]
    public void SameMillisecondPackInterleavedKeepsEachDrop()
    {
        var rig = new Rig(10_000_000);
        var first = rig.Death(10_000_000, 100, 0x40000001, Sprite);
        rig.Pickup(10_000_100, 101, Care, 2);
        var second = rig.Death(10_000_200, 102, 0x40000002, Irregular);
        rig.Pickup(10_000_300, 103, Support);
        rig.Until(14_000_000);

        Assert.Equal(first, rig.Only(Care).DefeatTrackId);
        Assert.Equal(second, rig.Only(Support).DefeatTrackId);
    }

    // Held up: a stranger's kill between the player's kill and a later award blocks the link.
    [Fact]
    public void AStrangersKillNextToYoursBlocksTheLink()
    {
        var rig = new Rig(10_000_000);
        rig.Death(10_000_000, 100, 0x40000001, Irregular);
        rig.Death(10_000_200, 101, 0x40000002, Irregular, 0x10001234);
        rig.Pickup(10_000_400, 102, Support);
        rig.Until(14_000_000);

        Assert.Null(rig.Only(Support).DefeatTrackId);
    }

    // Rests on a game assumption (a reward can arrive with no death packet of its own, here from a party member's kill
    // out of range). 800 ms is inside the spacing seen for such awards; packet-order pairs are nearly all under 100 ms.
    [Fact(Skip = "Known open: review 1826-B4 finding 3 (an award with no death of its own can take a kill up to 2 s back).")]
    public void AnAwardLongAfterAPartyKillWithNoDeathOfItsOwnStaysOpen()
    {
        var rig = new Rig(10_000_000);
        var partners = rig.Death(10_000_000, 100, 0x40000001, Nimrod, Partner);
        rig.Pickup(10_800_000, 160, Cluster);
        rig.Until(14_000_000);

        Assert.NotEqual(partners, rig.Only(Cluster).DefeatTrackId);
    }

    // Finding 3 keeps the 2 s ceiling, so every linked pickup says how long after the death its award came. 69 ms is the real
    // Psoglav award of 22 Dec 13:12 (ticks 1716859989 and 1716928948).
    [Theory]
    [InlineData(300, 1u)]
    [InlineData(68_959, 69u)]
    [InlineData(150_001, 151u)]
    [InlineData(1_900_000, 1900u)]
    public void EveryLinkedPickupCarriesItsDeathToAwardGap(long gapUs, uint ageMs)
    {
        foreach (var killer in new[] { Local, Partner })
        {
            var rig = new Rig(1_716_859_989);
            var kill = rig.Death(1_716_859_989, 15730, 0x40000001, Nimrod, killer);
            rig.Pickup(1_716_859_989 + gapUs, 15740, Cluster);
            rig.Until(1_716_859_989 + 5_000_000);

            var pickup = rig.Only(Cluster);
            Assert.Equal(kill, pickup.DefeatTrackId);
            Assert.Equal(ageMs, pickup.DefeatAgeMs);
            Assert.Equal(1_716_859_989 + gapUs, pickup.PktTickUs);
        }
    }

    [Fact]
    public void AnUnlinkedPickupCarriesNoGap()
    {
        var rig = new Rig(10_000_000);
        rig.Death(10_000_000, 100, 0x40000001, Irregular, 0x10001234);
        rig.Pickup(10_000_400, 102, Support);
        rig.Until(14_000_000);

        Assert.Null(rig.Only(Support).DefeatAgeMs);
    }

    // The two later routes to a death obey the same rule as the packet route.
    [Theory]
    [InlineData(Sprite, true)]
    [InlineData(Irregular, false)]
    public void TheDamageAndPickupRoutesAlsoLeaveMixedTypesUnknown(uint second, bool binds)
    {
        var notice = BozjaDefeats.Open(new Observation
        {
            Kind = ObservationKind.SelfDefeat, VisitId = Visit, TerritoryId = Zone, CaptureSeq = 8,
            NoticeRow = LogNotices.DefeatRow, NoticeDefeatBy = 1, DefeatBy = 1
        }, 2);
        LedgerDeath[] deaths =
        [
            new(6, 1_000_000) { Entity = 0x40000001, KillerEntity = Local },
            new(7, 1_000_120) { Entity = 0x40000002, KillerEntity = Local }
        ];
        uint Base(uint entity) => entity == 0x40000001 ? Sprite : second;
        Guid Track(uint entity) => new((int)entity, 0, 0, new byte[8]);

        var byDamage = BozjaDefeats.LinkByDeath(notice, deaths, Local, 9000, 1, false,
            entity => new BozjaDefeats.Candidate(Track(entity), entity, Base(entity), 9000, 1, 1), _ => true, _ => true, _ => null);
        var byPickup = BozjaDefeats.AwaitPickup(notice, deaths, Local, false, new BozjaParty(Local, 0, []),
            entity => (Base(entity), 9000, Track(entity)), 9000);

        Assert.Equal(binds, byDamage.EnemyTrackId != null);
        Assert.Equal(binds, byPickup != null);
    }

    // Two own kills of one name but two bases, both packets ahead of the first notice. The notice cannot tell them
    // apart, so it must not take either.
    [Fact]
    public void ANoticeDoesNotPickBetweenSameNameEnemiesOfDifferentBases()
    {
        var notice = BozjaDefeats.Open(new Observation
        {
            Kind = ObservationKind.SelfDefeat, VisitId = Visit, TerritoryId = Zone, CaptureSeq = 8,
            NoticeRow = LogNotices.DefeatRow, NoticeDefeatBy = 1, DefeatBy = 1
        }, 2);
        LedgerDeath[] deaths =
        [
            new(6, 1_000_000) { Entity = 0x40000001, KillerEntity = Local },
            new(7, 1_000_120) { Entity = 0x40000002, KillerEntity = Local }
        ];
        var actors = new Dictionary<long, BozjaDefeats.PacketActor>
        {
            [6] = new(new Guid(6, 0, 0, new byte[8]), Sprite, 9000, 1),
            [7] = new(new Guid(7, 0, 0, new byte[8]), Irregular, 9000, 1)
        };

        var bound = BozjaDefeats.LinkByPacket(notice, deaths, 9000, false, d => actors[d.Seq], [], _ => true);

        Assert.Null(bound.EnemyTrackId);
    }

    // Real, observer-20261222.11 at 19:31:05: skirmish 1604 ends 460 y away, 59 ms before the kill. Both drops were
    // the player's own and came 0.5 and 0.6 ms after the death (job 2017K).
    [Fact]
    public void ADistantSkirmishEndJustBeforeAnOwnKillKeepsBothDrops()
    {
        var rig = new Rig(2_122_848_371);
        rig.SkirmishEnd(2_122_848_371, 24602, 1604);
        var kill = rig.Death(2_122_907_710, 24603, 1073749005, Irregular);
        rig.Pickup(2_122_908_253, 24605, Support, quests: [69506]);
        rig.Pickup(2_122_908_326, 24607, 31575, quests: [69506]);
        rig.Until(2_125_000_000);

        Assert.Equal(kill, rig.Only(Support).DefeatTrackId);
        Assert.Equal(kill, rig.Only(31575).DefeatTrackId);
    }

    // Real, the same log. At 19:48:44 skirmish 1619 ends 0.034 ms after the award, at 19:19:55 skirmish 1602 ends
    // 77 ms after the row.
    [Theory]
    [InlineData(3_182_430_775, 3_182_431_092, 3_182_431_126, 11815, 30885, 3)]
    [InlineData(1_453_074_554, 1_453_075_139, 1_453_157_400, Irregular, Support, 1)]
    public void ADistantSkirmishEndJustAfterTheAwardKeepsTheDrop(long death, long award, long end, uint enemy, uint item,
        uint quantity)
    {
        var rig = new Rig(death);
        var kill = rig.Death(death, 100, 0x40000001, enemy);
        rig.Pickup(award, 102, item, quantity);
        rig.SkirmishEnd(end, 103, 1619);
        rig.Until(death + 3_000_000);

        Assert.Equal(kill, rig.Only(item).DefeatTrackId);
        Assert.Equal((byte)LootSource.Enemy, rig.Only(item).LootSource);
        Assert.Null(rig.Only(item).FateRewardId);
    }

    // The other checks still decide beside a skirmish end. Clusters keep the block: no table can vote on them.
    [Theory]
    [InlineData(Care, 59_586, false)] // the table disagrees, spaced as the partner's reward at 20:07:28
    [InlineData(Support, 300, true)] // another player's death in between
    [InlineData(Cluster, 300, false)]
    public void ASkirmishEndOpensNoOtherDoor(uint item, long gap, bool stranger)
    {
        const long death = 10_000_000;
        var rig = new Rig(death);
        rig.Death(death, 100, 0x40000001, Irregular);
        if (stranger) rig.Death(death + 100, 101, 0x40000002, Irregular, 99);
        rig.SkirmishEnd(death + 200, 102, 1604);
        rig.Pickup(death + gap, 103, item, 2);
        rig.Until(death + 3_000_000);

        Assert.Null(rig.Only(item).DefeatTrackId);
        Assert.Equal((byte)LootSource.NotKnown, rig.Only(item).LootSource);
    }

    // Real, observer-20261222.11 at 19:20:34: two drops of a friend's far kills beside the end of engagement 3, with
    // no lockbox, coin or mettle. The older one is 22 Dec 15:01:05, engagement 15 (job 2017K).
    [Fact]
    public void AFriendsFarKillsBesideAnEngagementEndAreNotItsReward()
    {
        var rig = new Rig(1_491_932_245);
        rig.Pickup(1_491_932_245, 13009, Care, 3, [69506]);
        rig.EngagementEnd(1_492_031_990, 3);
        rig.Pickup(1_492_195_715, 13028, Care, 3, [69506]);
        rig.Until(1_495_000_000);

        Assert.Equal(2, rig.Sent.Count);
        Assert.All(rig.Sent, AssertNoSource);

        rig = new Rig(4_442_817_820);
        rig.Pickup(4_442_817_820, 147494, Care, 2);
        rig.EngagementEnd(4_442_883_997, 15);
        rig.Until(4_446_000_000);
        AssertNoSource(rig.Only(Care));
    }

    // Real, 20:14:02: the reward of engagement 7, a memory between its lockbox and its coin. The mettle row is optional,
    // as for a player at the mettle cap. The engagement went inactive 622 ms later.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheRealRewardBlockKeepsTheMemoryBetweenLockboxAndCoin(bool mettle)
    {
        var rig = new Rig(4_700_532_101);
        if (mettle) rig.Mettle(27000, 4_700_532_100);
        rig.Pickup(4_700_532_101, 91634, 31357, 2, [69506]);
        rig.Pickup(4_700_532_266, 91636, 31574, 1, [69506]);
        rig.Pickup(4_700_532_389, 91638, 31351, 3, [69506]);
        rig.EngagementEnd(4_701_181_516, 7);
        rig.Until(4_703_500_000);

        Assert.Equal(3, rig.Sent.Count);
        Assert.All(rig.Sent, o => Assert.Equal((byte)LootSource.CriticalEngagement, o.LootSource));
        Assert.All(rig.Sent, o => Assert.Equal(7u, o.EncounterId));
        Assert.Equal(mettle ? 27000u : null, rig.Only(31357).MettleGain);
    }

    // Zadnor pays its own lockbox and coins. The mettle alone is enough too.
    [Theory]
    [InlineData(33797, false)]
    [InlineData(33886, false)]
    [InlineData(33796, false)]
    [InlineData(31574, true)]
    public void AnyOneProofOfTheBlockIsEnough(uint item, bool mettle)
    {
        var rig = new Rig(10_000_000);
        if (mettle) rig.Mettle(15000, 10_000_000);
        rig.Pickup(10_000_000, 100, item, 2);
        rig.EngagementEnd(10_044_000, 20);
        rig.Until(13_000_000);

        Assert.Equal(20u, rig.Only(item).EncounterId);
    }

    // An engagement elsewhere in the zone does not take an own kill's drop either. Clusters stay open.
    [Fact]
    public void AnEngagementEndElsewhereKeepsAnOwnKillsDropButNotItsCluster()
    {
        var rig = new Rig(10_000_000);
        var kill = rig.Death(10_000_000, 100, 0x40000001, Irregular);
        rig.Pickup(10_000_300, 101, Support);
        rig.Pickup(10_000_400, 102, Cluster);
        rig.EngagementEnd(10_100_000, 3);
        rig.Until(13_000_000);

        Assert.Equal(kill, rig.Only(Support).DefeatTrackId);
        AssertNoSource(rig.Only(Cluster));
    }

    private static void AssertNoSource(Observation loot)
    {
        Assert.Equal((byte)LootSource.NotKnown, loot.LootSource);
        Assert.Null(loot.EncounterId);
        Assert.Null(loot.DefeatTrackId);
    }
}
