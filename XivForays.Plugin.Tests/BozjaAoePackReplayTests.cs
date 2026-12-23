using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class BozjaAoePackReplayTests
{
    private const uint Zone = 920, Local = 16, Other = 17, Awakening = 30889, Cluster = 31135;
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);

    private sealed record Kill(int Ordinal, long NoticeUs, uint GameId, byte? Visible,
        long? PacketUs = null, ObjectCategory By = ObjectCategory.Self)
    {
        public long DeathUs => PacketUs ?? NoticeUs - 5_000;
        public uint NameId => 9521 + (GameId - 11830);
    }

    private sealed record Drop(int Ordinal, long RowUs, uint Item, int KillOrdinal, long? AwardUs = null);

    private static readonly Kill[] Kills =
    [
        new(64, 526172782, 11830, 1),
        new(65, 530155375, 11835, 1),
        new(66, 531094437, 11833, 5, 531089089),
        new(69, 531278995, 11834, 4, 531272229),
        new(70, 531279146, 11833, 6, 531272351),
        new(71, 531349496, 11834, 5, 531343573),
        new(74, 531447005, 11833, 6),
        new(75, 532306911, 11834, 6),
        new(76, 532455272, 11834, 6),
        new(77, 532929767, 11833, 3),
        new(78, 532996993, 11833, 4),
        new(79, 533259962, 11833, 4, 533254416),
        new(82, 533424073, 11834, 4),
        new(83, 534035666, 11834, 2, 534029123),
        new(86, 535040035, 11833, null, By: ObjectCategory.OtherPlayer),
        new(87, 537275349, 11833, null, By: ObjectCategory.OtherPlayer),
        new(88, 537547590, 11834, null, By: ObjectCategory.OtherPlayer),
        new(89, 539150069, 11833, 1),
        new(90, 539432595, 11834, 2),
        new(91, 541235385, 11834, 1, 541230021),
        new(94, 541381942, 11839, 1),
        new(103, 678845938, 12217, 1),
        new(104, 679051814, 12216, 2),
        new(105, 680526468, 11830, 3),
        new(106, 680526572, 12216, 1),
        new(107, 680827063, 11830, 3),
        new(108, 681150044, 11830, 3, 681145027),
        new(110, 681207408, 11831, 3, 681203003),
        new(111, 681328666, 11831, 3, 681321951)
    ];

    private static readonly Drop[] Drops =
    [
        new(67, 531094592, Awakening, 66),
        new(72, 531349628, Awakening, 71),
        new(80, 533260094, Awakening, 79, 533254923),
        new(84, 534035925, Awakening, 83, 534029534),
        new(92, 541235507, Awakening, 91, 541230736),
        new(109, 681150173, Cluster, 108, 681145216),
        new(112, 681328807, Awakening, 111, 681322197)
    ];

    private sealed class Replay
    {
        private readonly PacketLedger ledger = new();
        private readonly BozjaPickups route;
        private readonly Dictionary<uint, BozjaDefeats.Candidate> enemies = [];
        private readonly HashSet<Guid> claimed = [];
        private readonly HashSet<long> bound = [];
        private long seq;
        public readonly Dictionary<int, (long Seq, Guid Track)> Deaths = [];
        public readonly Dictionary<int, long> Awards = [];
        public readonly List<Observation> Notices = [];
        public readonly List<Observation> Sent = [];

        public Replay()
        {
            ledger.EnsureScope(Visit, Zone, 1);
            route = new BozjaPickups(o => Sent.Add(PacketStamp.AtEnqueue(o, ledger.PathState, ledger.Why)));
            var start = Kills[0].DeathUs - 2_000_000;
            route.Follow(Visit, 1, start);

            // Both deaths in each close pair arrive before either notice.
            var events = new List<(long Us, Action Feed)>();
            foreach (var kill in Kills)
            {
                events.Add((kill.DeathUs, () => Death(kill)));
                events.Add((kill.NoticeUs, () => Notice(kill)));
            }
            foreach (var drop in Drops)
            {
                var awardUs = drop.AwardUs ?? Kills.Single(k => k.Ordinal == drop.KillOrdinal).DeathUs + 500;
                events.Add((awardUs, () => Awards.Add(drop.Ordinal, Packet(awardUs, Local, 517, 1232, drop.Item, 1))));
                events.Add((drop.RowUs, () => Row(drop)));
            }

            var nextDrain = start + 100_000;
            void Advance(long until)
            {
                for (; nextDrain <= until; nextDrain += 100_000)
                    route.Drain(nextDrain);
            }
            foreach (var (us, feed) in events.OrderBy(e => e.Us))
            {
                Advance(us);
                feed();
            }
            Advance(Drops[^1].RowUs + BozjaPickups.RowHoldUs + 100_000);
        }

        private long Packet(long us, uint entity, uint category, uint a1, uint a2 = 0, uint a3 = 0)
        {
            ledger.Add(++seq, us, entity, category, a1, a2, a3, 0, 0, 0);
            route.Packet(Visit, Zone, 1, seq, us, entity, category, a1, a2, a3);
            return seq;
        }

        private void Death(Kill kill)
        {
            var entity = 0x40000000u + (uint)kill.Ordinal;
            var track = new Guid(kill.Ordinal, 0, 0, new byte[8]);
            enemies.Add(entity, new(track, entity, kill.GameId, kill.NameId, (byte)kill.By, 1));
            var killer = kill.By == ObjectCategory.Self ? Local : Other;
            Deaths.Add(kill.Ordinal, (Packet(kill.DeathUs, entity, 6, killer), track));
        }

        private Observation Context(int ordinal, long us) => new()
        {
            VisitId = Visit, TerritoryId = Zone, NoticeOrdinal = ordinal, CaptureSeq = ++seq, CaptureTickUs = us,
            // Offset the millisecond clock so both pairs share a millisecond without changing packet timing.
            ObservedAtMs = (us + 100) / 1_000
        };

        private void Notice(Kill kill)
        {
            var notice = BozjaDefeats.Notice(Context(kill.Ordinal, kill.NoticeUs), (byte)kill.By, kill.Visible, () => []);
            if (kill.Visible == 1 && ledger.SoleFieldDeath(Visit, Zone, 1, kill.NoticeUs) is { } sole &&
                !bound.Contains(sole.Seq))
                notice = BozjaDefeats.Link(notice, enemies[sole.Entity], kill.NameId, 1, false, Local, sole, null, claimed.Add);

            var deaths = ledger.FieldDeathsNear(Visit, Zone, 1, kill.NoticeUs);
            Assert.NotNull(deaths);
            notice = BozjaDefeats.LinkByDeath(notice, deaths, Local, kill.NameId, 1, false,
                entity => enemies[entity], s => !bound.Contains(s), claimed.Add, _ => null);
            if (notice.PktSeq is { } packet) Assert.True(bound.Add(packet));
            notice = PacketStamp.AtEnqueue(notice, ledger.PathState, ledger.Why);
            Notices.Add(notice);
            route.NoteDefeat(notice);
        }

        private void Row(Drop drop)
        {
            route.Follow(Visit, 1, drop.RowUs);
            var row = Context(drop.Ordinal, drop.RowUs) with { Kind = ObservationKind.Loot, PartyTotal = 1, PartyWithin30 = 0 };
            route.TakeRow(row, 1232, drop.Item, 1, drop.RowUs, 1);
        }
    }

    [Fact]
    public void AllSevenDropsLinkToTheirPrecedingOwnDeaths()
    {
        var replay = new Replay();
        Assert.Equal(7, replay.Sent.Count);
        foreach (var drop in Drops)
        {
            var loot = Assert.Single(replay.Sent, o => o.NoticeOrdinal == drop.Ordinal);
            var kill = Assert.Single(replay.Notices, o => o.NoticeOrdinal == drop.KillOrdinal);
            var death = replay.Deaths[drop.KillOrdinal];
            Assert.Equal(drop.Item, loot.GameId);
            Assert.Equal(1u, loot.Quantity);
            Assert.Equal(replay.Awards[drop.Ordinal], loot.PktSeq);
            Assert.Equal(death.Seq, loot.PktOrderDeathSeq);
            Assert.Equal(death.Seq, loot.PktOwnerSeq);
            Assert.Equal(death.Track, kill.EnemyTrackId);
            Assert.Equal(kill.EnemyTrackId, loot.DefeatTrackId);
            Assert.Equal((byte)LootSource.Enemy, loot.LootSource);
            Assert.Equal((byte)LinkVerdict.Linked, loot.PktVerdict);
            Assert.False(loot.PktAmbiguous);
            Assert.Equal(LinkRule.V4, loot.LinkRule);
        }
    }

    [Fact]
    public void EveryOwnNoticeBindsItsDeathExactlyOnce()
    {
        var replay = new Replay();
        Assert.Equal(Kills.Length, replay.Notices.Count);
        var own = replay.Notices.Where(o => o.DefeatBy == (byte)ObjectCategory.Self).ToArray();
        Assert.Equal(14, own.Count(o => o.NoticeOrdinal <= 84));
        Assert.Equal(18, own.Count(o => o.NoticeOrdinal <= 94));
        // Of the nine records from 103 to 111, 109 is a pickup. Defeats 114 to 116 are outside this replay.
        Assert.Equal(9, replay.Notices.Concat(replay.Sent).Count(o => o.NoticeOrdinal is >= 103 and <= 111));
        Assert.Equal(8, own.Count(o => o.NoticeOrdinal >= 103));
        Assert.Distinct(own.Select(o => o.PktSeq));
        foreach (var kill in Kills.Where(k => k.By == ObjectCategory.Self))
        {
            var notice = Assert.Single(own, o => o.NoticeOrdinal == kill.Ordinal);
            var death = replay.Deaths[kill.Ordinal];
            Assert.Equal(death.Track, notice.EnemyTrackId);
            Assert.Equal(death.Seq, notice.PktSeq);
            Assert.Equal(kill.DeathUs, notice.PktTickUs);
            Assert.Equal(kill.GameId, notice.GameId);
        }
    }

    [Fact]
    public void OtherPlayerDefeatsStayUnboundAndCannotOwnDrops()
    {
        var replay = new Replay();
        foreach (var ordinal in new[] { 86, 87, 88 })
        {
            var notice = Assert.Single(replay.Notices, o => o.NoticeOrdinal == ordinal);
            Assert.Equal((byte)ObjectCategory.OtherPlayer, notice.DefeatBy);
            Assert.Null(notice.EnemyTrackId);
            Assert.Null(notice.PktSeq);
            var death = replay.Deaths[ordinal];
            Assert.DoesNotContain(replay.Sent, o => o.DefeatTrackId == death.Track || o.PktOrderDeathSeq == death.Seq);
        }
    }

    [Theory]
    [InlineData(69, 70)]
    [InlineData(105, 106)]
    public void SameMillisecondKeepsBothNoticesInOrder(int first, int second)
    {
        var replay = new Replay();
        var pair = replay.Notices.Where(o => o.NoticeOrdinal == first || o.NoticeOrdinal == second).ToArray();
        Assert.Equal(2, pair.Length);
        Assert.Equal(pair[0].ObservedAtMs, pair[1].ObservedAtMs);
        Assert.True(pair[0].CaptureTickUs < pair[1].CaptureTickUs);
        Assert.True(pair[1].PktSeq < pair[0].CaptureSeq);
        Assert.Equal(replay.Deaths[first].Seq, pair[0].PktSeq);
        Assert.Equal(replay.Deaths[second].Seq, pair[1].PktSeq);
    }
}
