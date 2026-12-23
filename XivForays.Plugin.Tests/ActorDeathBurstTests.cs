using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class ActorDeathBurstTests
{
    private readonly ActorDeathEvidence evidence = new();

    private static Guid Track(uint entity) => new((int)entity, 0, 0, new byte[8]);

    private void Packet(long at, uint entity, uint killer = 1) =>
        evidence.Add(Guid.Empty, 1, at, new ActorDeath(entity, killer), deathTickUs: at * 1000);

    private void Notice(long ordinal, long at, byte by = 1, uint? name = 7) =>
        evidence.Note(Guid.Empty, 1, ordinal, name, at, at, by);

    private ActorDeathEvidence.Match Resolve(long ordinal, long at, byte by = 1, long now = 400) =>
        evidence.Resolve(Guid.Empty, 1, ordinal, 7, at, now, by,
            death => (true, death.Entity < 100 ? 7u : 8u, (ObjectCategory)death.Killer));

    private static Observation Record(ActorDeathEvidence.Match match, byte by, byte visible, bool claimed = false) =>
        Assert.IsType<Observation>(DefeatMatch.FromActorDeath(
            new Observation { Kind = ObservationKind.SelfDefeat, DefeatBy = by, NoticeDefeatBy = by },
            match, match.Death is { } death ? Track(death.Entity) : null, claimed,
            visible == 0 ? null : Track(99), visible));

    [Theory]
    [InlineData(920u, 1, 1)]
    [InlineData(975u, 2, 1)]
    [InlineData(975u, 2, 2)]
    [InlineData(920u, 2, 3)]
    [InlineData(975u, 1, 0)]
    public void FieldNoticesRejectEvenBalancedOrderedMatchesAndVisibleRepair(uint zone, byte count, byte killer)
    {
        // Same-side packets, reversed notices, an extra outsider or a balanced loss.
        Packet(100, 21, killer);
        if (count == 2) Packet(104, 22);
        Notice(1, 108);
        Notice(2, 110);
        foreach (var ordinal in new long[] { 2, 1 })
        {
            var match = Resolve(ordinal, ordinal == 2 ? 110 : 108);
            var context = new Observation { TerritoryId = zone, NoticeOrdinal = ordinal };
            var notice = BozjaDefeats.Notice(context, 1, count, () => []);
            var result = Assert.IsType<Observation>(DefeatMatch.FromActorDeath(notice, match,
                Track((uint)ordinal), false, Track(1), count));
            Assert.Equal(ordinal, result.NoticeOrdinal);
            Assert.Equal((byte)1, result.DefeatBy);
            Assert.Equal((byte)EnemyMatch.ActorDeathOpen, result.EnemyMatch);
            Assert.Equal(count, result.EnemyCandidates);
            Assert.Null(result.EnemyTrackId);
            Assert.Null(result.DeathPacketDefeatBy);
            Assert.Null(result.GameId);
            Assert.Null(result.PktSeq);
            Assert.Null(result.EncounterId);
            Assert.Null(result.StateConfidence);
            foreach (var weak in new[] { EnemyMatch.NameUnique, EnemyMatch.WeakNameOnly, EnemyMatch.FreshUnique })
            {
                var visible = DefeatMatch.Fill(notice, weak, 1, () => throw new InvalidOperationException());
                Assert.Null(visible.EnemyTrackId);
                Assert.Equal((byte)7, visible.EnemyMatch);
            }
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public void FieldSingletonAndMissingHookStayOpenEvenWhenTheOtherZoneCanMatch(byte packets, byte visible)
    {
        for (uint i = 0; i < packets; i++) Packet(100, 21 + i);
        Notice(1, 108);
        var match = Resolve(1, 108);
        var notice = BozjaDefeats.Notice(new Observation { TerritoryId = 920 }, 1, visible, () => []);
        var result = Assert.IsType<Observation>(DefeatMatch.FromActorDeath(notice, match, Track(21), false, Track(21), visible));
        Assert.Null(result.EnemyTrackId);
        Assert.Equal((byte)7, result.EnemyMatch);
        if (packets == 1)
        {
            var other = notice with { TerritoryId = ForayZones.EurekaPagos };
            Assert.Equal(Track(21), DefeatMatch.FromActorDeath(other, match, Track(21), false, Track(21), visible)!.EnemyTrackId);
        }
    }

    [Fact]
    public void IncompleteRosterAndUnresolvedSourceDoNotCreateOutsiderOrQuestCredit()
    {
        Assert.Equal((byte)1, BozjaDefeats.Category(true, true, false, false));
        Assert.Equal((byte)2, BozjaDefeats.Category(false, true, true, false));
        Assert.Equal((byte)3, BozjaDefeats.Category(false, true, false, true));
        foreach (var by in new[] { BozjaDefeats.Category(false, false, true, false),
                     BozjaDefeats.Category(false, false, false, true), BozjaDefeats.Category(false, true, false, false) })
        {
            var notice = BozjaDefeats.Notice(new Observation { TerritoryId = 975 }, by, null,
                () => throw new InvalidOperationException());
            Assert.Equal((byte)0, notice.DefeatBy);
            Assert.Null(notice.ActiveRelicQuests);
            Assert.Null(notice.OutsiderTouched);
        }
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(3, 1)]
    public void DifferentDeathsWithinSixtyMillisecondsNeverSupplyFieldDamage(byte first, byte second)
    {
        var ledger = new PacketLedger();
        ledger.Add(1, 100000, 21, 6, first, 0, 0, 0, 0, 0);
        ledger.Add(2, 104000, 22, 6, second, 0, 0, 0, 0, 0);
        foreach (var by in new[] { second, first })
        {
            var notice = BozjaDefeats.Notice(new Observation { TerritoryId = 920 }, by, 1, () => []);
            var timed = notice with { PacketPath = 1, PktSeq = 1 };
            Assert.Null(DamageRecords.DeathSequence(timed, ledger, new Dictionary<long, long>()));
            var dirty = DamageRecords.Apply(timed, new DamageTotals(20, 0, 80, 0, 100, true, DamageSide.Other), 0);
            Assert.Null(dirty.DmgOwn);
            Assert.Null(dirty.DmgOther);
            Assert.Null(dirty.DmgPath);
            Assert.Null(dirty.OutsiderTouched);
            Assert.Null(dirty.FirstTouch);
            if (by == second) ledger.Add(3, 99000, 23, 6, first, 0, 0, 0, 0, 0);
            Assert.Null(DamageRecords.DeathSequence(timed, ledger, new Dictionary<long, long>()));
        }
    }

    private static void AssertOpen(ActorDeathEvidence.Match match)
    {
        Assert.True(match.Open);
        Assert.Null(match.Death);
        Assert.Null(match.DeathTickUs);
        Assert.Null(match.Snapshot);
    }

    [Theory]
    [InlineData(100, 150, 200, 201)] // Deaths 100 ms apart, with overlapping notice windows.
    [InlineData(100, 105, 110, 115)] // Both packets fit both windows.
    [InlineData(100, 100, 100, 100)] // Arrival order breaks timestamp ties.
    public void MatchesInArrivalOrderEvenWhenRetriedInReverse(long first, long a, long second, long b)
    {
        Packet(first, 22);
        Notice(1, a);
        Packet(second, 21, 2);
        Notice(2, b, 2);

        var later = Resolve(2, b, 2);
        var earlier = Resolve(1, a);
        Assert.Equal(first * 1000, earlier.DeathTickUs);
        Assert.Equal(second * 1000, later.DeathTickUs);
        var own = Record(earlier, 1, 3);
        var party = Record(later, 2, 3);
        Assert.Equal(Track(22), own.EnemyTrackId);
        Assert.Equal(Track(21), party.EnemyTrackId);
        Assert.Equal((byte)1, own.DeathPacketDefeatBy);
        Assert.Equal((byte)2, party.DeathPacketDefeatBy);
        Assert.Equal(own.NoticeDefeatBy, own.DefeatBy);
        Assert.Equal(party.NoticeDefeatBy, party.DefeatBy);
        Assert.Equal((byte)6, own.EnemyMatch);
        Assert.Equal((byte)6, party.EnemyMatch);
    }

    [Fact]
    public void BurstGivesHeldPickupItsTrackButDoesNotChooseBetweenTwoDefeats()
    {
        var linker = new DropLinker();
        var emitted = new List<Observation>();
        var first = new Observation { Kind = ObservationKind.SelfDefeat, DefeatBy = 1, ObservedAtMs = 100, NoticeOrdinal = 1 };
        var pickup = new Observation { Kind = ObservationKind.Loot, ObservedAtMs = 105 };
        Packet(100, 21);
        Notice(1, 100);
        linker.Defeat(first, 7, (_, _, _, _) => null, emitted.Add);
        linker.Loot(pickup, null, emitted.Add);
        Assert.Empty(emitted);
        Packet(110, 22);
        Notice(2, 110);
        linker.Defeat(first with { ObservedAtMs = 110, NoticeOrdinal = 2 }, 7, (_, _, _, _) => null, emitted.Add);
        linker.Loot(pickup with { ObservedAtMs = 115 }, null, emitted.Add);
        linker.Tick(400, (d, _, _, _) =>
        {
            var match = Resolve(d.NoticeOrdinal!.Value, d.ObservedAtMs);
            return DefeatMatch.FromActorDeath(d, match, Track(match.Death!.Value.Entity), false, Track(99), 2);
        }, emitted.Add);
        var held = Assert.Single(emitted, r => r.ObservedAtMs == 105);
        Assert.Equal(Track(21), held.DefeatTrackId);
        var ambiguous = Assert.Single(emitted, r => r.ObservedAtMs == 115);
        Assert.Null(ambiguous.DefeatTrackId);
        Assert.Equal((byte)ExpLinkMethod.Open, ambiguous.ExpLinkMethod);
    }

    [Fact]
    public void WaitsForLastWindowAndKeepsThreeNoticesWithTwoPacketsOpen()
    {
        Packet(100, 21);
        Notice(1, 100);
        Packet(150, 22);
        Notice(2, 150);
        var waiting = Resolve(1, 100, now: 180);
        Assert.False(waiting.Open);
        Assert.Null(waiting.Death);
        Notice(3, 200);
        AssertOpen(Resolve(1, 100));
        AssertOpen(Resolve(2, 150));
        AssertOpen(Resolve(3, 200));
    }

    [Fact]
    public void LaterKillerMismatchRejectsTheWholeBurst()
    {
        Packet(100, 21);
        Notice(1, 100);
        Packet(110, 22, 3);
        Notice(2, 110, 2);
        AssertOpen(Resolve(1, 100));
        AssertOpen(Resolve(2, 110, 2));
    }

    [Fact]
    public void EqualCountsCannotMoveAPacketOutsideItsWindow()
    {
        Notice(1, 100);
        Packet(113, 21);
        Packet(115, 22);
        Notice(2, 120);
        AssertOpen(Resolve(1, 100));
        AssertOpen(Resolve(2, 120));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CapacityLossCannotMakeTheRemainingBurstLookBalanced(bool losePacket)
    {
        if (losePacket)
            Packet(100, 20);
        else
            Notice(1, 100);
        for (uint i = 0; i < 62; i++)
            if (losePacket)
                Packet(100, 100 + i);
            else
                Notice(2 + i, 100, name: 8);
        Packet(100, 21);
        Notice(64, 100);
        Packet(100, 22);
        Notice(65, 100);
        AssertOpen(Resolve(64, 100));
        AssertOpen(Resolve(65, 100));
    }

    [Fact]
    public void EvictingAnOlderPacketOutsideTheBurstDoesNotBlockIt()
    {
        Packet(10, 20);
        for (uint i = 0; i < 62; i++)
            Packet(100, 100 + i);
        Packet(100, 21);
        Notice(1, 100);
        Packet(110, 22, 0);
        Notice(2, 110, 2);
        Assert.Equal(Track(21), Record(Resolve(1, 100), 1, 3).EnemyTrackId);
        var party = Record(Resolve(2, 110, 2), 2, 3);
        Assert.Equal(Track(22), party.EnemyTrackId);
        Assert.Equal((byte)2, party.DefeatBy);
        Assert.Null(party.DeathPacketDefeatBy);
    }

    [Fact]
    public void UnknownKillerKeepsNoticeCategoryAndClaimedPacketCannotBeReused()
    {
        Packet(100, 21, 0);
        // Without a retained notice, only the packet's own claim prevents reuse.
        var record = Record(Resolve(1, 100, 2), 2, 0);
        Assert.Equal(Track(21), record.EnemyTrackId);
        Assert.Equal((byte)2, record.DefeatBy);
        Assert.Null(record.DeathPacketDefeatBy);
        Assert.Equal((byte)0, record.EnemyCandidates);
        AssertOpen(Resolve(2, 105));
    }

    [Fact]
    public void UnnamedCompetitorCannotJoinAnOrderedBurst()
    {
        Packet(100, 21);
        Notice(1, 100);
        Packet(110, 22);
        Notice(2, 110);
        Notice(3, 111, name: null);
        AssertOpen(Resolve(1, 100));
        AssertOpen(Resolve(2, 110));
    }

    [Theory]
    [InlineData(3, false, true)]
    [InlineData(1, false, false)]
    [InlineData(3, true, false)]
    public void ExactPacketRespectsUniqueVisibleConflictAndExistingClaims(byte visible, bool claimed, bool linked)
    {
        Packet(100, 21);
        Notice(1, 100);
        var record = Record(Resolve(1, 100), 1, visible, claimed);
        Assert.Equal(visible, record.EnemyCandidates);
        Assert.Equal((byte)(linked ? 6 : 7), record.EnemyMatch);
        Assert.Equal(linked ? Track(21) : (Guid?)null, record.EnemyTrackId);

        var linker = new DropLinker();
        var emitted = new List<Observation>();
        linker.Defeat(new Observation { Kind = ObservationKind.SelfDefeat, DefeatBy = 1, ObservedAtMs = 100 },
            7, (_, _, _, _) => null, emitted.Add);
        linker.Loot(new Observation { Kind = ObservationKind.Loot, ObservedAtMs = 110 }, null, emitted.Add);
        linker.Tick(400, (_, _, _, _) => record with { ObservedAtMs = 100 }, emitted.Add);
        var pickup = Assert.Single(emitted, r => r.Kind == ObservationKind.Loot);
        Assert.Equal(record.EnemyTrackId, pickup.DefeatTrackId);
        if (!linked)
            Assert.Equal((byte)ExpLinkMethod.Open, pickup.ExpLinkMethod);
    }
}
