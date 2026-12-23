using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

// Damage-over-time kills: the death packet's first killer field is empty (0xE0000000). Packet numbers, ticks and items are
// from observer-20261222.13, zone 920, party of three, Bozjan Matamata, 21:14:30 and 21:16:02 (job 2017K, rule D74).
public sealed class TickKillLinkTests
{
    private const uint Front = 920, Zadnor = 975, Local = 16, Partner = 17, Third = 18, Outsider = 0x10000099, Nobody = 0xE0000000;
    private const uint Matamata = 11803, Skill = 30886, Care = 30888, Memory = 31573, Cluster = 31135;
    private const byte Own = (byte)ObjectCategory.Self, Party = (byte)ObjectCategory.Party, Other = (byte)ObjectCategory.OtherPlayer;
    private const long DeathSeq = 33426, DeathUs = 721_924_690, AwardSeq = 33428, AwardUs = 721_931_798,
        NoticeSeq = 33432, NoticeUs = 721_937_601;
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);

    private sealed class Rig
    {
        private readonly uint zone;
        private readonly BozjaPickups route;
        private readonly BozjaParty party = new(Local, 3, [Local, Partner, Third]);
        private readonly SeenEnemyCache cache = new();
        private long now;
        public byte? Total = 3, Near = 2;
        public readonly List<Observation> Sent = [];

        public Rig(long start, uint zone = Front)
        {
            this.zone = zone;
            cache.Reset(Visit);
            route = new BozjaPickups(o => Sent.Add(PacketStamp.AtEnqueue(o, PacketPath.On, PacketPathWhy.None)),
                fieldParty: () => party, seenActor: cache.SeenActor, olderRuleZone: 975);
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

        public Guid Death(long seq, long us, uint killer = Nobody, ObjectCategory? second = null, uint enemy = Matamata)
        {
            Until(us);
            var entity = 0x40000000 + (uint)seq;
            var track = new Guid((int)seq, 0, 0, new byte[8]);
            cache.Remember(entity, enemy, 1, track);
            var packet = DeathPackets.Create(Visit, zone, 1, us / 1000, seq, us, enemy,
                killer == Partner ? ObjectCategory.Party : ObjectCategory.None, null, null, second);
            route.Packet(Visit, zone, 1, seq, us, entity, 6, killer, killer, 0, packet);
            return track;
        }

        public void Award(long seq, long us, uint item)
        {
            Until(us);
            if (item == Cluster) route.Packet(Visit, zone, 1, seq, us, Local, 517, 4576, 1, item);
            else route.Packet(Visit, zone, 1, seq, us, Local, 517, 1232, item, 0);
        }

        public void Notice(long seq, long us, byte by = Party, uint enemy = Matamata) =>
            route.NoteNotice(new Observation
            {
                Kind = ObservationKind.SelfDefeat, VisitId = Visit, TerritoryId = zone, CaptureSeq = seq, CaptureTickUs = us,
                NoticeRow = LogNotices.DefeatRow, NoticeDefeatBy = by, DefeatBy = by, GameId = enemy
            }, us);

        public void Row(long us, uint item) => route.TakeRow(new Observation
        {
            Kind = ObservationKind.Loot, VisitId = Visit, TerritoryId = zone, ActiveRelicQuests = [69506],
            PartyTotal = Total, PartyWithin30 = Near
        }, item == Cluster ? 4576u : 1232u, item, 1, us);

        public void Engagement(long us)
        {
            var end = new Observation
            {
                VisitId = Visit, TerritoryId = zone, Kind = ObservationKind.CriticalEncounter, State = 0, GameId = 3
            };
            route.NoteEncounterEnd(end, end with { State = 3 }, 1, us);
        }

        public Observation Only(uint item)
        {
            Until(now + 3_000_000);
            return Assert.Single(Sent, o => o.GameId == item);
        }
    }

    // The whole real sequence of 21:14:30, with one thing changed at a time.
    private static Observation Run(byte by = Party, ObjectCategory? second = ObjectCategory.Party, uint enemy = Matamata,
        uint item = Skill, long noticeUs = NoticeUs, byte? total = 3, byte? near = 2, bool notice = true,
        Action<Rig>? before = null, Action<Rig>? after = null, uint zone = Front)
    {
        var rig = new Rig(DeathUs, zone) { Total = total, Near = near };
        before?.Invoke(rig);
        rig.Death(DeathSeq, DeathUs, second: second);
        rig.Award(AwardSeq, AwardUs, item);
        if (notice) rig.Notice(NoticeSeq, noticeUs, by, enemy);
        rig.Row(NoticeUs + 100, item);
        after?.Invoke(rig);
        return rig.Only(item);
    }

    private static void AssertOpen(Observation loot)
    {
        Assert.Equal((byte)LootSource.NotKnown, loot.LootSource);
        Assert.Null(loot.PktOwnerSeq);
        Assert.Null(loot.DefeatTrackId);
        Assert.Null(loot.KillerFromNotice);
        Assert.Null(loot.LinkKind);
    }

    [Theory]
    [InlineData(33426, 721_924_690, 33428, 721_931_798, 33432, 721_937_601)]
    [InlineData(35840, 813_576_561, 35842, 813_576_896, 35844, 813_580_505)]
    public void TheTwoRealTickKillsKeepTheirDrop(long death, long deathUs, long award, long awardUs, long notice, long noticeUs)
    {
        var rig = new Rig(deathUs);
        var track = rig.Death(death, deathUs, second: ObjectCategory.Party);
        rig.Award(award, awardUs, Skill);
        rig.Notice(notice, noticeUs);
        rig.Row(noticeUs + 100, Skill);

        var loot = rig.Only(Skill);
        Assert.Equal(death, loot.PktOwnerSeq);
        Assert.Equal(track, loot.DefeatTrackId);
        Assert.Equal((byte)LinkRule.Kind.Party, loot.LinkKind);
        Assert.Equal((byte)1, loot.KillerFromNotice);
        Assert.Equal((byte)1, loot.KillerInParty);
    }

    [Fact]
    public void AnOwnTickKillIsOwn() =>
        Assert.Equal((byte)LinkRule.Kind.Own, Run(by: Own, second: ObjectCategory.Self).LinkKind);

    // The second field never decides. Without it the notice is enough, against it the drop stays open.
    [Fact]
    public void TheSecondFieldOnlyVetoes()
    {
        Assert.Equal(DeathSeq, Run(zone: Zadnor, second: null).PktOwnerSeq);
        Assert.Equal(DeathSeq, Run(zone: Zadnor, second: ObjectCategory.None).PktOwnerSeq);
        AssertOpen(Run(zone: Zadnor, second: ObjectCategory.OtherPlayer));
        AssertOpen(Run(zone: Zadnor, second: ObjectCategory.Self));
        AssertOpen(Run(zone: Zadnor, notice: false));
    }

    [Fact]
    public void AnOutsidersKillIsNeverClaimed()
    {
        AssertOpen(Run(zone: Zadnor, by: Other, second: ObjectCategory.OtherPlayer));
        AssertOpen(Run(zone: Zadnor, by: Other));
        AssertOpen(Run(zone: Zadnor, by: 0));
        // A second notice in the window leaves open which of them this death was.
        AssertOpen(Run(zone: Zadnor, after: rig => rig.Notice(NoticeSeq + 5, NoticeUs + 200, Other)));
    }

    [Fact]
    public void AnotherPossibleDeathLeavesItOpen()
    {
        AssertOpen(Run(zone: Zadnor, before: rig => rig.Death(DeathSeq - 1, DeathUs - 700)));
        AssertOpen(Run(zone: Zadnor, before: rig => rig.Death(DeathSeq - 1, DeathUs - 700, Partner)));
        AssertOpen(Run(zone: Zadnor, before: rig => rig.Death(DeathSeq - 1, DeathUs - 700, Outsider)));
    }

    [Fact]
    public void EveryConditionIsNeeded()
    {
        AssertOpen(Run(zone: Zadnor, enemy: 11849));
        AssertOpen(Run(zone: Zadnor, item: Care));
        AssertOpen(Run(zone: Zadnor, noticeUs: DeathUs + 60_001));
        AssertOpen(Run(zone: Zadnor, noticeUs: AwardUs - 1));
        AssertOpen(Run(zone: Zadnor, near: 1));
        AssertOpen(Run(zone: Zadnor, near: null));
        AssertOpen(Run(zone: Zadnor, total: null));
        AssertOpen(Run(zone: Zadnor, after: rig => rig.Engagement(NoticeUs + 500_000)));
    }

    [Theory]
    [InlineData(Memory)]
    [InlineData(Cluster)]
    public void AMemoryOrClusterNeedsTheKillsOwnFragmentBeforeIt(uint item)
    {
        AssertOpen(Run(zone: Zadnor, item: item));

        var rig = new Rig(DeathUs, Zadnor);
        rig.Death(DeathSeq, DeathUs, second: ObjectCategory.Party);
        rig.Award(AwardSeq, AwardUs, Skill);
        rig.Award(AwardSeq + 2, AwardUs + 100, item);
        rig.Notice(NoticeSeq, NoticeUs);
        rig.Row(NoticeUs + 100, Skill);
        rig.Row(NoticeUs + 200, item);
        Assert.Equal(DeathSeq, rig.Only(Skill).PktOwnerSeq);
        Assert.Equal(DeathSeq, rig.Only(item).PktOwnerSeq);
    }

    // In the Southern Front the drop rule places the drop, and the same notice check only names whose kill it was.
    [Fact]
    public void InTheSouthernFrontTheNoticeOnlyNamesTheOwner()
    {
        static void NotNamed(Observation loot)
        {
            Assert.Equal(DeathSeq, loot.PktOwnerSeq);
            Assert.Equal((byte)LinkRule.Kind.NotNamed, loot.LinkKind);
            Assert.Null(loot.KillerFromNotice);
        }
        Assert.Equal((byte)1, Run().KillerFromNotice);
        NotNamed(Run(notice: false));
        NotNamed(Run(by: Other));
        NotNamed(Run(enemy: 11849));
        NotNamed(Run(second: ObjectCategory.OtherPlayer));
        NotNamed(Run(noticeUs: DeathUs + 60_001));
        NotNamed(Run(near: 1));
        AssertOpen(Run(before: rig => rig.Death(DeathSeq - 1, DeathUs - 700)));
        AssertOpen(Run(item: Care));
    }

    [Fact]
    public void KindThirtySixRecordsTheSecondFieldOnlyWhenTheFirstIsEmpty()
    {
        Assert.Equal(0x10000011u, DeathPackets.SecondKiller(Nobody, 0x10000011));
        Assert.Equal(0x10000011u, DeathPackets.SecondKiller(0, 0x10000011));
        Assert.Null(DeathPackets.SecondKiller(0x10000012, 0x10000011));
        Assert.Null(DeathPackets.SecondKiller(Nobody, 0x40000011));
        Assert.Null(DeathPackets.SecondKiller(Nobody, Nobody));
        Observation Row(ObjectCategory? second) =>
            DeathPackets.Create(Visit, Front, 1, 1, 2, 3, 4, ObjectCategory.None, null, null, second);
        Assert.Null(Row(null).DeathPacketSecondBy);
        Assert.Equal(Party, Row(ObjectCategory.Party).DeathPacketSecondBy);
        Assert.Equal((byte)0, Row(ObjectCategory.Unknown).DeathPacketSecondBy);
        Assert.Equal((byte)0, Row(ObjectCategory.Party).DeathPacketDefeatBy);
    }
}
