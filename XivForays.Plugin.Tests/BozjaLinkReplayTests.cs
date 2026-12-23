using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class BozjaLinkReplayTests
{
    // Preserve the reported observation and ledger sequences. Tracks, actors, name rows,
    // subsecond intervals and unreported inputs (including the second award and row)
    // are fixtures. Only the live callback can check the actual killer and target.
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);
    private static readonly Guid Track = new(2, 0, 0, new byte[8]);
    private const uint Local = 16, Other = 17, Entity = 0x40000001;

    private sealed record Replay(uint Base, uint Name, int Model, byte Claim, byte ClaimType, int Group,
        long VisibleSeq, long VisibleUs, long DeathSeq, long DeathUs, long AwardSeq, long AwardUs,
        long NoticeSeq, long NoticeUs, long Ordinal, long RowSeq, long RowUs, uint Row, uint Item, uint Killer);

    private static readonly Replay Nimrod = new(11801, 9519, 2876, 1, 1, 1,
        495, 66001035, 508, 67769430, 510, 67776022, 512, 67781287, 1, 513, 67812049, 4576, 31135, Local);
    private static readonly Replay Nepenthes = new(11802, 9520, 2675, 7, 2, 3,
        2776, 305157359, 2791, 306943714, 2793, 306944146, 2794, 306965367, 5, 2795, 306977517, 1232, 30886, Other);

    // These tests describe link-v3, which other items keep, so Zadnor is set back to it here. The drop rule: DropRuleTests.
    private static (Observation Kill, Observation Loot) Run(Replay r, uint zone = 975, long[]? earlierDeathsUs = null,
        bool duplicateAward = false, bool alliance = false, bool claimed = false, DamageTotals? hits = null,
        bool gap = false, bool joinedParty = false, bool competingEnd = false, uint recipient = Local,
        Action<Observation>? beforeEnqueue = null, Action<Observation>? onDeath = null)
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, zone, 1);
        var sent = new List<Observation>();
        var route = new BozjaPickups(o =>
        {
            beforeEnqueue?.Invoke(o);
            sent.Add(PacketStamp.AtEnqueue(o, ledger.PathState, ledger.Why));
        }, olderRuleZone: 975);
        var died = new Observation
        {
            Kind = ObservationKind.EnemyDied, VisitId = Visit, TerritoryId = zone, GameId = r.Base,
            EnemyTrackId = Track, ModelCharaId = r.Model, Claim = r.Claim, ClaimType = r.ClaimType,
            LastTargetCategory = 1, CaptureSeq = r.VisibleSeq, CaptureTickUs = r.VisibleUs
        };
        route.Follow(Visit, 1, r.VisibleUs);
        void Packet(long seq, long us, uint target, uint category, uint a1, uint a2 = 0, uint a3 = 0)
        {
            ledger.Add(seq, us, target, category, a1, a2, a3, 0, 0, 0);
            if (category == 6 && DeathPackets.IsBattleNpc(target))
                onDeath?.Invoke(DeathPackets.Create(Visit, zone, 1, us / 1000, seq, us, r.Base,
                    a1 == Local ? ObjectCategory.Self : ObjectCategory.OtherPlayer, new(0, 0, 0), new(3, 0, 4)));
            route.Packet(Visit, zone, 1, seq, us, target, category, a1, a2, a3);
        }
        if (earlierDeathsUs != null)
            for (var i = 0; i < earlierDeathsUs.Length; i++)
                Packet(r.DeathSeq - earlierDeathsUs.Length + i, earlierDeathsUs[i], Entity + 1 + (uint)i, 6, Local);
        Packet(r.DeathSeq, r.DeathUs, Entity, 6, r.Killer);
        // A delayed award can arrive after row 557. Keep the ledger in capture order.
        void Award()
        {
            var cluster = r.Row == 4576;
            Packet(r.AwardSeq, r.AwardUs, recipient, 517, r.Row, cluster ? 1u : r.Item, cluster ? r.Item : 0u);
            if (duplicateAward) Packet(r.AwardSeq + 1, r.AwardUs + 1, 0, 517, r.Row, 1, r.Item);
        }
        if (r.AwardSeq < r.NoticeSeq) Award();

        var candidate = new BozjaDefeats.Candidate(died.EnemyTrackId!.Value, Entity, died.GameId!.Value, r.Name, died.Claim, died.ClaimType);
        using var scan = new DefeatScan<BozjaDefeats.Candidate>(() =>
            [new(candidate, Track, r.Name, false, r.VisibleUs / 1000, 2)], _ => false);
        var name = LogNotices.EnemyNameId(r.Name);
        var chosen = scan.Choose(name, r.NoticeUs / 1000)!.Value;
        Assert.Equal(EnemyMatch.WeakNameOnly, chosen.Match);
        var context = new Observation { VisitId = Visit, TerritoryId = zone, CaptureSeq = r.NoticeSeq,
            CaptureTickUs = r.NoticeUs, NoticeOrdinal = r.Ordinal };
        var notice = BozjaDefeats.Notice(context, 1, chosen.Candidates, () => []);
        var kill = BozjaDefeats.Link(notice, chosen.Target, name, r.Group, alliance, Local,
            ledger.SoleFieldDeath(Visit, zone, 1, r.NoticeUs), hits, _ => !claimed);
        if (gap) ledger.MarkGap("thread");
        kill = PacketStamp.AtEnqueue(kill, ledger.PathState, ledger.Why);
        route.NoteDefeat(kill);
        if (r.AwardSeq > r.NoticeSeq) Award();
        route.Follow(Visit, 1, r.RowUs);
        route.TakeRow(context with { Kind = ObservationKind.Loot, CaptureSeq = r.RowSeq,
            CaptureTickUs = r.RowUs, NoticeOrdinal = r.Ordinal + 1, PartyTotal = 1, PartyWithin30 = 0 }, r.Row, r.Item, 1, r.RowUs,
            groupSize: alliance ? 0 : joinedParty ? 2 : r.Group);
        if (competingEnd)
            route.NoteEncounterEnd(End, Battle, 1, r.RowUs + 1);
        for (var us = r.RowUs + 100000; us <= r.RowUs + 1100000; us += 100000)
            route.Drain(us);
        return (kill, Assert.Single(sent));
    }

    [Theory]
    [InlineData(920u)]
    [InlineData(975u)]
    public void EveryAwardDeathReferenceResolvesEvenWithoutAClaimedNotice(uint zone)
    {
        var queue = new ObservationBatcher();
        // Run already passes the notices through the final packet guard.
        void EnqueueDeath(Observation record) =>
            queue.Enqueue(CaptureKey.Stamp(PacketStamp.AtEnqueue(record, PacketPath.On, PacketPathWhy.None)));

        var own = Run(Nimrod, zone, onDeath: EnqueueDeath);
        queue.Enqueue(CaptureKey.Stamp(own.Kill));
        queue.Enqueue(CaptureKey.Stamp(own.Loot));
        var burst = Run(Nepenthes, zone, earlierDeathsUs: [Nepenthes.DeathUs - 2, Nepenthes.DeathUs - 1],
            onDeath: EnqueueDeath);
        queue.Enqueue(CaptureKey.Stamp(burst.Loot));

        var wire = JsonSerializer.SerializeToElement(queue.Next()!, ObservationJson.Options);
        var rows = wire.GetProperty("observations").Deserialize<Observation[]>(ObservationJson.Options)!;
        var deaths = rows.Where(o => o.Kind == ObservationKind.DeathPacket).ToDictionary(o => o.PktSeq!.Value);
        Assert.Equal(4, deaths.Count);
        Assert.Equal(Nimrod.DeathSeq, Assert.Single(rows, o => o.Kind == ObservationKind.SelfDefeat).PktSeq);
        var awards = rows.Where(o => o.Kind == ObservationKind.Loot).ToArray();
        Assert.Equal(2, awards.Length);
        Assert.Equal(Nimrod.DeathSeq, awards[0].PktOwnerSeq);
        Assert.Equal(Nepenthes.DeathSeq, awards[1].PktOrderDeathSeq);
        Assert.Equal(3, awards[1].PktCandidates!.Length);
        AssertOpen(awards[1]);
        Assert.Equal((byte)ObjectCategory.OtherPlayer, deaths[Nepenthes.DeathSeq].DeathPacketDefeatBy);
        Assert.All(deaths.Values, death =>
        {
            Assert.Equal(death.PktSeq, death.CaptureSeq);
            Assert.Equal(death.PktTickUs, death.CaptureTickUs);
            Assert.Null(death.DefeatTrackId);
            Assert.Null(death.PktOwnerSeq);
            Assert.Null(death.LinkRule);
        });
        foreach (var loot in awards)
        {
            var references = new[] { loot.PktOrderDeathSeq, loot.PktOwnerSeq }.OfType<long>()
                .Concat(loot.PktCandidates!);
            foreach (var seq in references)
            {
                Assert.Equal(loot.VisitId, deaths[seq].VisitId);
                Assert.Equal(loot.CaptureSession, deaths[seq].CaptureSession);
            }
        }
    }

    [Theory]
    [InlineData(920u)]
    [InlineData(975u)]
    public void SoloNimrodLinksOneClusterToTheSameTrack(uint zone)
    {
        var (kill, loot) = Run(Nimrod, zone);
        Assert.Equal(Track, kill.EnemyTrackId);
        Assert.Equal(11801u, kill.GameId);
        Assert.Equal((byte)EnemyMatch.ActorDeath, kill.EnemyMatch);
        Assert.Equal(508L, kill.PktSeq);
        Assert.Equal(31135u, loot.GameId);
        Assert.Equal(1u, loot.Quantity);
        Assert.Equal(510L, loot.PktSeq);
        Assert.Equal(508L, Assert.Single(loot.PktCandidates!));
        Assert.Equal(508L, loot.PktOrderDeathSeq);
        Assert.Equal(508L, loot.PktOwnerSeq);
        Assert.Equal(Track, loot.DefeatTrackId);
        Assert.Equal((byte)LinkVerdict.Linked, loot.PktVerdict);
        Assert.Equal((byte)LootSource.Enemy, loot.LootSource);
        Assert.Equal((byte)ExpLinkMethod.SoleCandidate, loot.ExpLinkMethod);
        var debug = new DebugAttribution();
        debug.StartVisit(Visit);
        debug.RememberEnemy(Visit, Track, "4th Legion Nimrod");
        debug.Note(kill);
        debug.Note(loot, "Bozjan Cluster");
        Assert.Contains("4th Legion Nimrod, by you", debug.Snapshot().Kill);
        Assert.Contains("1 Bozjan Cluster from 4th Legion Nimrod", debug.Snapshot().Pickup);
    }

    [Fact]
    public void PartyNepenthesWithOutsiderLastHitKeepsFragmentOpen()
    {
        var (kill, loot) = Run(Nepenthes);
        Assert.Equal((byte)1, kill.NoticeDefeatBy);
        Assert.Equal((byte)EnemyMatch.ActorDeathOpen, kill.EnemyMatch);
        Assert.Null(kill.EnemyTrackId);
        Assert.Null(kill.OutsiderTouched);
        Assert.Equal(30886u, loot.GameId);
        Assert.Equal(2791L, Assert.Single(loot.PktCandidates!));
        Assert.Equal(2791L, loot.PktOrderDeathSeq);
        AssertOpen(loot);
        var debug = new DebugAttribution();
        debug.StartVisit(Visit);
        debug.Note(kill);
        Assert.Contains("enemy not matched", debug.Snapshot().Kill);
    }

    [Fact]
    public void BirdAwardsViolenceOnceAndFiveDistantCareGainsRemainSeparateAndOpen()
    {
        const uint violence = 30891, care = 30888;
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, 920, 1);
        var sent = new List<Observation>();
        var route = new BozjaPickups(o => sent.Add(PacketStamp.AtEnqueue(o, ledger.PathState, ledger.Why)), olderRuleZone: 975);
        var context = new Observation { VisitId = Visit, TerritoryId = 920, Kind = ObservationKind.Loot };
        route.Follow(Visit, 1, 195841828);
        void Packet(long seq, long us, uint entity, uint category, uint a1, uint a2 = 0, uint a3 = 0)
        {
            ledger.Add(seq, us, entity, category, a1, a2, a3, 0, 0, 0);
            route.Packet(Visit, 920, 1, seq, us, entity, category, a1, a2, a3);
        }

        // The observer supplies raw tag type 2 but no tagger category. Exercise an
        // unresolved tagger and the two own non-damage actions with synthetic actors.
        var damage = new DamageAccumulator();
        damage.Hit(Entity, DamageSide.Own, 0, 2448099, true, 1);
        damage.Hit(Entity, DamageSide.Own, 0, 2448099, true, 2);
        var hits = damage.Find(Entity)!.Value.AtDeath(DamageSide.Own, DamageSide.Unknown);
        Packet(3678, 197752086, Entity, 6, Local);
        Packet(3680, 197754326, Local, 517, 1233, violence, 11);
        var bird = new BozjaDefeats.Candidate(Track, Entity, 11877, 9578, 7, 2);
        var notice = BozjaDefeats.Notice(context with { CaptureSeq = 3682, NoticeOrdinal = 19 }, 1, 1, () => []);
        var kill = BozjaDefeats.Link(notice, bird, 9578, 3, false, Local,
            ledger.SoleFieldDeath(Visit, 920, 1, 197760733), hits, _ => true);
        kill = PacketStamp.AtEnqueue(kill, ledger.PathState, ledger.Why);
        Assert.Equal(Track, kill.EnemyTrackId);
        Assert.Equal(11877u, kill.GameId);
        Assert.Equal(3678L, kill.PktSeq);
        route.NoteDefeat(kill);

        // Preserve observer ordering and callback spacing. No further death packets.
        long next = 197800000;
        void Advance(long until)
        {
            for (; next < until; next += 100000)
                route.Drain(next);
        }
        void Gain(long award, long awardUs, long rowSeq, long rowUs, long chatSeq, long chatUs, uint item, uint qty)
        {
            Advance(awardUs);
            if (item == care) Packet(award, awardUs, Local, 517, 1233, item, qty);
            route.Follow(Visit, 1, rowUs);
            route.TakeRow(context with { CaptureSeq = rowSeq }, 1233, item, qty, rowUs, 3);
            route.Follow(Visit, 1, chatUs);
            route.TakeChat(context with { CaptureSeq = chatSeq }, item, qty, chatUs);
        }
        Gain(3680, 197754326, 3692, 197781793, 3697, 197782253, violence, 11);
        Gain(3773, 204263354, 3778, 204269441, 3782, 204269767, care, 2);
        Gain(3795, 204787820, 3800, 204792097, 3804, 204792368, care, 2);
        Gain(3834, 206970386, 3839, 206976059, 3843, 206976342, care, 3);
        Gain(3850, 207329459, 3855, 207333789, 3859, 207334138, care, 3);
        Gain(3863, 207648306, 3868, 207652701, 3872, 207653069, care, 2);
        Advance(212000000);
        Assert.Equal(0, route.PendingCount);
        Assert.Equal(new long?[] { 3692, 3778, 3800, 3839, 3855, 3868 }, sent.Select(o => o.CaptureSeq));
        Assert.All(sent, o => Assert.Equal(1233u, o.NoticeRow));
        Assert.Equal(new uint?[] { 11, 2, 2, 3, 3, 2 }, sent.Select(o => o.Quantity));
        Assert.Equal(violence, sent[0].GameId);
        Assert.Equal(3680L, sent[0].PktSeq);
        Assert.Equal(3678L, sent[0].PktOwnerSeq);
        Assert.Equal(Track, sent[0].DefeatTrackId);
        Assert.Equal((byte)LinkVerdict.Linked, sent[0].PktVerdict);
        Assert.Equal((byte)LootSource.Enemy, sent[0].LootSource);
        Assert.All(sent.Skip(1), o =>
        {
            Assert.Equal(care, o.GameId);
            Assert.Null(o.PktCandidates);
            AssertOpen(o);
        });
    }

    [Fact]
    public void PartyRequiresOwnActionAndKillerAndMatchingRecipient()
    {
        var grouped = Nepenthes with { Killer = Local };
        var clean = new DamageTotals(0, 0, 0, 0, 100, true, DamageSide.Own, FirstTouch: 1, Touches: 1);
        foreach (var (kill, loot) in new[] { Run(Nepenthes, hits: clean), Run(grouped),
                     Run(grouped with { Claim = 3 }, hits: clean), Run(grouped, hits: clean with { OutsiderActions = 1 }),
                     Run(grouped, hits: clean with { UnresolvedTouch = true }), Run(grouped, hits: clean with { FirstTouch = 2 }),
                     Run(grouped, hits: clean with { Killer = DamageSide.Other }), Run(grouped, hits: clean with { Party = 10 }) })
        {
            Assert.Null(kill.EnemyTrackId);
            AssertOpen(loot);
        }
        var mismatch = Run(grouped, hits: clean, recipient: Other);
        Assert.Equal(Track, mismatch.Kill.EnemyTrackId);
        AssertOpen(mismatch.Loot);
    }

    [Fact]
    public void NoticeNeedsOneMatchingNameTrackAndPacketInScope()
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, 920, 1);
        ledger.Add(508, 1_000_000, Entity, 6, Local, 0, 0, 0, 0, 0);
        var death = ledger.SoleFieldDeath(Visit, 920, 1, 1_060_000);
        Assert.NotNull(death);
        Assert.Null(ledger.SoleFieldDeath(Visit, 920, 1, 1_060_001));
        Assert.Null(ledger.SoleFieldDeath(Visit, 920, 2, 1_050_000));
        Assert.Null(ledger.SoleFieldDeath(Visit, 975, 1, 1_050_000));
        Assert.Null(ledger.SoleFieldDeath(Guid.Empty, 920, 1, 1_050_000));

        var enemy = new BozjaDefeats.Candidate(Track, Entity, Nimrod.Base, Nimrod.Name, 1, 1);
        var notice = BozjaDefeats.Notice(new Observation { VisitId = Visit, TerritoryId = 920 }, 1, 1, () => []);
        void Reject(BozjaDefeats.Candidate candidate, Observation row, LedgerDeath? packet)
        {
            var result = BozjaDefeats.Link(row, candidate, Nimrod.Name, 1, false, Local, packet, null,
                _ => throw new InvalidOperationException("An open notice must not claim the track."));
            Assert.Null(result.EnemyTrackId);
        }
        Reject(enemy with { NameId = Nimrod.Name + 1 }, notice, death);
        Reject(enemy with { Entity = Entity + 1 }, notice, death);
        Reject(enemy with { Claim = null }, notice, death);
        Reject(enemy with { ClaimType = null }, notice, death);
        Reject(enemy, notice with { EnemyCandidates = 2 }, death);
        Reject(enemy, notice with { NoticeDefeatBy = 3 }, death);
        Reject(enemy, notice, null);
    }

    [Fact]
    public void TwoDeathsKeepBothLinksOpen()
    {
        var (kill, loot) = Run(Nimrod, earlierDeathsUs: [Nimrod.DeathUs - 10000]);
        Assert.Null(kill.EnemyTrackId);
        Assert.Equal(new long[] { 507, 508 }, loot.PktCandidates);
        Assert.True(loot.PktAmbiguous);
        AssertOpen(loot);
    }

    [Fact]
    public void NimrodLinkVersionAndTableReachTheWire()
    {
        var linked = Run(Nimrod).Loot;
        Assert.Equal("link-v3", linked.LinkRule);
        Assert.Equal((byte)1, linked.LinkTable);
        Assert.Equal((byte)1, linked.LinkKind);
        var wire = JsonSerializer.SerializeToElement(linked, ObservationJson.Options);
        Assert.Equal(1, wire.GetProperty("linkKind").GetInt32());
        Assert.Equal("link-v3", wire.GetProperty("linkRule").GetString());
        Assert.Equal(1, wire.GetProperty("linkTable").GetInt32());
        Assert.False(wire.TryGetProperty("fieldLootDeath", out _));
    }

    private static Replay DelayedAward(Replay replay, long gap) => replay with
    {
        NoticeSeq = replay.AwardSeq, NoticeUs = replay.DeathUs + 60_000,
        AwardSeq = replay.NoticeSeq, AwardUs = replay.DeathUs + gap, RowUs = replay.DeathUs + gap + 1_000
    };

    [Theory]
    [InlineData(60_000)]
    [InlineData(69_000)]
    [InlineData(150_000)]
    [InlineData(1_900_000)]
    [InlineData(2_000_000)]
    public void DelayedOwnAwardKeepsPacketOrderLinkThroughEnqueue(long gap)
    {
        var (kill, loot) = Run(DelayedAward(Nimrod, gap), beforeEnqueue: pending =>
        {
            Assert.Equal("link-v3", pending.LinkRule);
            AssertOpen(BozjaPickups.AtEnqueue(pending with { PktTickUs = Nimrod.DeathUs + 2_000_001 }));
        });
        Assert.Equal(Track, kill.EnemyTrackId);
        if (gap <= PacketLedger.OwnershipUs)
            Assert.Equal(Nimrod.DeathSeq, Assert.Single(loot.PktCandidates!));
        else
        {
            Assert.Null(loot.PktCandidates);
            Assert.Null(loot.PktCandidateTicksUs);
        }
        Assert.Equal(Nimrod.DeathSeq, loot.PktOrderDeathSeq);
        Assert.Equal(Nimrod.DeathSeq, loot.PktOwnerSeq);
        Assert.Equal(Track, loot.DefeatTrackId);
        Assert.Equal((byte)LootSource.Enemy, loot.LootSource);
        Assert.Equal((byte)LinkVerdict.Linked, loot.PktVerdict);
        Assert.Equal("link-v3", loot.LinkRule);
        var wire = JsonSerializer.SerializeToElement(loot, ObservationJson.Options);
        Assert.Equal("link-v3", wire.GetProperty("linkRule").GetString());
        Assert.Equal(1, wire.GetProperty("linkTable").GetInt32());
        Assert.False(wire.TryGetProperty("fieldLootDeath", out _));
    }

    [Fact]
    public void AwardPastTheCeilingStaysOpenDespiteAnAcceptedDefeat()
    {
        var (kill, loot) = Run(DelayedAward(Nimrod, 2_000_001));
        Assert.Equal(Track, kill.EnemyTrackId);
        Assert.Equal(Nimrod.NoticeSeq, loot.PktSeq);
        AssertOpen(loot);
    }

    [Fact]
    public void InterveningPartyDeathOutsideDiagnosticsBlocksAnAcceptedKill()
    {
        var sent = new List<Observation>();
        var route = new BozjaPickups(o => sent.Add(BozjaPickups.AtEnqueue(o)), olderRuleZone: 975);
        route.Follow(Visit, 1, 0);
        route.Packet(Visit, 975, 1, 1, 1_000_000, Entity, 6, Local, 0, 0);
        route.NoteDefeat(new Observation
        {
            Kind = ObservationKind.SelfDefeat, VisitId = Visit, TerritoryId = 975, GameId = Nimrod.Base,
            EnemyMatch = (byte)EnemyMatch.ActorDeath, DefeatBy = (byte)ObjectCategory.Self, EnemyTrackId = Track,
            PacketPath = (byte)PacketPath.On, PktSeq = 1, PktTickUs = 1_000_000
        });
        route.Packet(Visit, 975, 1, 2, 1_500_000, Entity + 1, 6, Other, 0, 0);
        route.Packet(Visit, 975, 1, 3, 2_000_000, Local, 517, 4576, 1, Nimrod.Item);
        route.TakeRow(new Observation { Kind = ObservationKind.Loot, VisitId = Visit, TerritoryId = 975 },
            4576, Nimrod.Item, 1, 2_001_000, groupSize: 2);
        for (var us = 2_100_000; us <= 3_100_000; us += 100_000)
            route.Drain(us);

        var loot = Assert.Single(sent);
        Assert.Equal(3L, loot.PktSeq);
        Assert.Null(loot.PktCandidates);
        AssertOpen(loot);
    }

    [Fact]
    public void DelayedPartyAwardWithOutsiderLastHitStaysOpen()
    {
        var (kill, loot) = Run(DelayedAward(Nepenthes, 69_000));
        Assert.Null(kill.EnemyTrackId);
        Assert.Equal(Nepenthes.DeathSeq, Assert.Single(loot.PktCandidates!));
        Assert.Equal((byte)LinkVerdict.Open, loot.PktVerdict);
        AssertOpen(loot);
        var open = JsonSerializer.SerializeToElement(loot, ObservationJson.Options);
        Assert.False(open.TryGetProperty("linkRule", out _));
        Assert.False(open.TryGetProperty("linkTable", out _));
        Assert.False(open.TryGetProperty("linkKind", out _));
    }

    [Fact]
    public void EnqueueClearsTheLinkWhenEvidenceChanges()
    {
        var linked = Run(Nimrod, beforeEnqueue: pending =>
        {
            Assert.Equal("link-v3", pending.LinkRule);
            AssertOpen(BozjaPickups.AtEnqueue(pending with { LinkRule = null }));
            AssertOpen(BozjaPickups.AtEnqueue(pending with { LinkRule = "link-v1" }));
            AssertOpen(BozjaPickups.AtEnqueue(pending with { LinkRule = LinkRule.V2 }));
            AssertOpen(BozjaPickups.AtEnqueue(pending with { LinkKind = null }));
            AssertOpen(BozjaPickups.AtEnqueue(pending with { LinkKind = 2 }));
            Assert.Null(PacketStamp.Clear(pending).LinkKind);
            AssertOpen(BozjaPickups.AtEnqueue(pending with { PktCandidates = null }));
            AssertOpen(BozjaPickups.AtEnqueue(pending with { LinkTable = 2 }));
            AssertOpen(BozjaPickups.AtEnqueue(pending with { GameId = 30888 }));
            AssertOpen(BozjaPickups.AtEnqueue(pending with { PktTickUs = Nimrod.DeathUs - 1 }));
            AssertOpen(BozjaPickups.AtEnqueue(pending with { PktSeq = Nimrod.DeathSeq }));
            AssertOpen(BozjaPickups.AtEnqueue(pending with { PktOrderDeathSeq = null }));
            AssertOpen(PacketStamp.AtEnqueue(pending, PacketPath.Off, PacketPathWhy.Gap));
        }).Loot;
        Assert.Equal(Track, linked.DefeatTrackId);
        Assert.Null(linked.FieldLootDeath);
    }

    [Fact]
    public void OlderCandidateAndRosterChangeDoNotVetoTheOwner()
    {
        var earlier = Run(Nimrod, earlierDeathsUs: [Nimrod.DeathUs - 100_000]).Loot;
        Assert.Equal(new long[] { 507, 508 }, earlier.PktCandidates);
        var burst = Enumerable.Range(0, 8).Select(i => Nimrod.DeathUs - 100_000 + i).ToArray();
        var capped = Run(Nimrod, earlierDeathsUs: burst).Loot;
        Assert.Equal(new long[] { 500, 501, 502, 503, 504, 505, 506, 507 }, capped.PktCandidates);
        foreach (var loot in new[] { earlier, capped, Run(Nimrod, joinedParty: true).Loot })
        {
            Assert.Equal(Nimrod.DeathSeq, loot.PktOwnerSeq);
            Assert.Equal(Track, loot.DefeatTrackId);
            Assert.Equal("link-v3", loot.LinkRule);
        }
    }

    [Fact]
    public void UnlistedBaseLinksWithUnknownTableFlag()
    {
        var loot = Run(Nimrod with { Base = uint.MaxValue }).Loot;
        Assert.Equal(Track, loot.DefeatTrackId);
        Assert.Equal("link-v3", loot.LinkRule);
        Assert.Equal((byte)2, loot.LinkTable);
    }

    [Fact]
    public void UniqueDefeatCannotOverrideCompetitorsOrRecipientOrItemMismatch()
    {
        foreach (var (kill, loot) in new[] { Run(Nimrod, competingEnd: true), Run(Nimrod, duplicateAward: true),
                     Run(Nimrod, recipient: Other), Run(Nimrod with { Item = 30888 }) })
        {
            Assert.Equal(Track, kill.EnemyTrackId);
            AssertOpen(loot);
        }
    }

    [Fact]
    public void ConflictingOrMissingEvidenceCannotGiveSoloCredit()
    {
        foreach (var (kill, loot) in new[] { Run(Nimrod with { Killer = Other }), Run(Nimrod with { Killer = 0 }),
                     Run(Nimrod with { Group = 3 }), Run(Nimrod with { Claim = 7 }), Run(Nimrod with { ClaimType = 2 }), Run(Nimrod, alliance: true),
                     Run(Nimrod, claimed: true), Run(Nimrod, gap: true),
                     Run(Nimrod, hits: new DamageTotals(100, 0, 0, 0, 100, true, OutsiderActions: 1)) })
        {
            Assert.Null(kill.EnemyTrackId);
            Assert.Null(kill.GameId);
            Assert.Equal((byte)EnemyMatch.ActorDeathOpen, kill.EnemyMatch);
            AssertOpen(loot);
        }
    }

    private static readonly Observation End = new()
    {
        VisitId = Visit, TerritoryId = 920, Kind = ObservationKind.CriticalEncounter, State = 0, GameId = 15
    };
    private static readonly Observation Battle = End with { State = 3, Progress = 99, SecondsLeft = 1074 };

    // The CE goes from battle to inactive. The three 1233 receipts can straddle
    // the poll. The later outsider defeat is outside the receipt hold.
    private static List<Observation> Rewards(long? endOffset, bool second = false, bool battle = true,
        bool death = false, bool gap = false, int version = 1, bool skirmish = false)
    {
        const long at = 2_000_000;
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, 920, 1);
        var sent = new List<Observation>();
        var route = new BozjaPickups(o => sent.Add(PacketStamp.AtEnqueue(o, ledger.PathState, ledger.Why)), olderRuleZone: 975);
        route.Follow(Visit, 1, 0);
        var previous = battle ? Battle : Battle with { State = 2 };
        if (endOffset is < 0) route.NoteEncounterEnd(End, previous, version, at + endOffset.Value);
        if (death) route.Packet(Visit, 920, 1, 9958, at - 20_000, Entity, 6, Other, 0, 0);
        if (skirmish) route.Packet(Visit, 920, 1, 9959, at - 15_000, 0, 2357, 2, 0, 0);
        foreach (var (seq, item, quantity) in new[] { (9960, 31357u, 2u), (9962, 31351u, 3u), (9964, 30892u, 10u) })
        {
            var tick = at + (seq - 9960) * 1000;
            ledger.Add(seq, tick, 0, 517, 1233, item, quantity, 0, 0, 0);
            route.Packet(Visit, 920, 1, seq, tick, 0, 517, 1233, item, quantity);
            route.Follow(Visit, 1, tick + 500);
            route.TakeRow(new Observation { VisitId = Visit, TerritoryId = 920, Kind = ObservationKind.Loot },
                1233, item, quantity, tick + 500);
        }
        if (endOffset is >= 0) route.NoteEncounterEnd(End, previous, version, at + endOffset.Value);
        if (gap) ledger.MarkGap("thread");
        for (var us = at + 100_000; us <= at + 1_100_000; us += 100_000)
        {
            if (second && us == at + 900_000)
                route.NoteEncounterEnd(End with { GameId = 16 }, Battle with { GameId = 16 }, 1, us);
            route.Drain(us);
        }
        Assert.Equal(3, sent.Count);
        return sent;
    }

    [Theory]
    [InlineData(-50000)]
    [InlineData(50000)]
    public void BehemothEndLinksAllThreeAwardsInEitherOrder(long offset)
    {
        var items = Rewards(offset);
        Assert.Equal(new long?[] { 9960, 9962, 9964 }, items.Select(i => i.PktSeq));
        Assert.Equal(new uint?[] { 31357, 31351, 30892 }, items.Select(i => i.GameId));
        Assert.Equal(new uint?[] { 2, 3, 10 }, items.Select(i => i.Quantity));
        Assert.All(items, item =>
        {
            Assert.Equal((byte)3, item.LootSource);
            Assert.Equal(15u, item.EncounterId);
            Assert.Null(item.DefeatTrackId);
            Assert.Null(item.PktOwnerSeq);
            Assert.Equal((byte)LinkVerdict.Open, item.PktVerdict);
        });
    }

    [Fact]
    public void AbsentDistantCompetingOrUnsupportedEndsStayOpen()
    {
        foreach (var items in new[] { Rewards(null), Rewards(-1_000_001), Rewards(50_000, second: true),
                     Rewards(50_000, battle: false), Rewards(50_000, death: true), Rewards(50_000, gap: true),
                     Rewards(50_000, version: 2), Rewards(50_000, skirmish: true) })
            Assert.All(items, AssertOpen);
    }

    private static void AssertOpen(Observation loot)
    {
        Assert.Null(loot.LinkRule);
        Assert.Null(loot.LinkTable);
        Assert.Null(loot.LinkKind);
        Assert.Null(loot.EncounterId);
        Assert.Null(loot.DefeatTrackId);
        Assert.Null(loot.PktOwnerSeq);
        Assert.Equal((byte)LootSource.NotKnown, loot.LootSource);
        Assert.Equal((byte)ExpLinkMethod.Open, loot.ExpLinkMethod);
        Assert.NotEqual((byte)LinkVerdict.Linked, loot.PktVerdict);
    }
}
