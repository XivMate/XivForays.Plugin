using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class DamageTests
{
    [Fact]
    public void CategoriesAndPartyChangesPreserveEarlierTotals()
    {
        var damage = new DamageAccumulator();
        uint[] party = [2];
        void Hit(uint source, uint owner, bool resolved) => damage.Hit(100,
            DamageAccumulator.Classify(source, owner, resolved, 1, party), 10, 100, true);
        Hit(1, 0, true); Hit(11, 1, true);
        Hit(2, 0, true); Hit(12, 2, true);
        Hit(3, 0, true); Hit(13, 3, true);
        Hit(99, 0, false); Hit(0, 0, false);
        party[0] = 3;
        Hit(2, 0, true); Hit(3, 0, true);
        Assert.Equal(new DamageTotals(20, 30, 30, 20, 100, true, OutsiderActions: 3, FirstTouch: 1, Touches: 10,
            UnresolvedTouch: true, OurTouch: true), damage.Find(100));
        Assert.Equal(1, damage.Find(100)!.Value.Coverage);
    }

    [Fact]
    public void EvictsOldestAndDropsOnDespawnOrScopeReset()
    {
        var damage = new DamageAccumulator(2);
        damage.Hit(100, DamageSide.Own, 10, 100, true);
        damage.Hit(101, DamageSide.Party, 20, 200, false);
        damage.Hit(100, DamageSide.Own, 10, 999, false);
        Assert.Equal(999u, damage.Find(100)!.Value.MaxHp);
        Assert.False(damage.Find(100)!.Value.FirstHit);
        damage.Hit(102, DamageSide.Other, 30, 300, true);
        Assert.Null(damage.Find(100));
        Assert.NotNull(damage.Find(101));
        damage.Drop(101);
        Assert.Null(damage.Find(101));
        damage.Reset();
        Assert.Null(damage.Find(102));
        damage.Hit(102, DamageSide.Own, 10, 0, false);
        Assert.Null(damage.Find(102)!.Value.Coverage);
    }

    [Theory]
    [InlineData(3)] [InlineData(5)]
    public void LargeDamageAndClamp(int type)
    {
        Assert.Equal(0u, DamageAccumulator.Decode(4, 0xFFFF, 0x12, 0x40)); // A heal on the enemy is no hit.
        Assert.Equal(0x12FFFFu, DamageAccumulator.Decode((byte)type, 0xFFFF, 0x12, 0x40));
        Assert.Equal(0xFFFFu, DamageAccumulator.Decode((byte)type, 0xFFFF, 0x12, 0));
        Assert.Equal(0u, DamageAccumulator.Decode(6, 0xFFFF, 0x12, 0x40));
        var d = new DamageAccumulator();
        d.Hit(100, DamageSide.Own, uint.MaxValue, uint.MaxValue, true);
        d.Hit(100, DamageSide.Own, uint.MaxValue, uint.MaxValue, false);
        var record = DamageRecords.Apply(new Observation { Kind = ObservationKind.SelfDefeat }, d.Find(100), 0);
        Assert.Equal(int.MaxValue, record.DmgOwn);
        Assert.Equal(int.MaxValue, record.DmgMaxHp);
        Assert.Equal(2d, record.DmgCoverage);
    }

    [Fact]
    public void HotLoopAllocatesNothingAfterWarmup()
    {
        var damage = new DamageAccumulator();
        uint[] party = [2, 3];
        void Loop()
        {
            for (uint i = 0; i < 10_000; i++)
            {
                var side = DamageAccumulator.Classify(i % 4 + 1, 0, true, 1, party);
                damage.Hit(i % 300 + 100, side, DamageAccumulator.Decode(3, 10), 100, true, i + 1);
                _ = damage.Find(i % 300 + 100);
                if (i % 50 == 0) damage.Drop(i % 300 + 100);
            }
        }
        Loop(); Loop();
        var before = GC.GetAllocatedBytesForCurrentThread();
        Loop();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Theory]
    [InlineData(13)] [InlineData(10)] [InlineData(25)] [InlineData(20)] [InlineData(22)] [InlineData(9)]
    public void NumbersOnlyJsonAndHookOffAbsence(int kind)
    {
        var record = new Observation { Kind = (ObservationKind)kind, NoticeDefeatBy = 3 };
        var stamped = DamageRecords.Apply(record, new DamageTotals(73, 10, 5, 12, 100, true), 0);
        Assert.Equal(73, stamped.DmgOwn);
        Assert.True(stamped.OutsiderTouched);
        var json = JsonSerializer.Serialize(stamped, ObservationJson.Options);
        Assert.Contains("\"dmgCoverage\":1", json);
        Assert.Contains("\"dmgOwn\":73", json);
        Assert.Contains("\"dmgPath\":1", json);
        foreach (byte why in new byte[] { 1, 2, 3, 4 })
        {
            var off = DamageRecords.Apply(stamped, null, why);
            Assert.Equal(why, off.DmgPathWhy);
            Assert.Equal((byte)0, off.DmgPath);
            Assert.DoesNotContain("dmgOwn", JsonSerializer.Serialize(off, ObservationJson.Options));
            Assert.True(off.OutsiderTouched);
        }
        Assert.DoesNotContain("dmg", JsonSerializer.Serialize(record, ObservationJson.Options));
    }

    [Theory]
    [InlineData(13)] [InlineData(10)] [InlineData(25)] [InlineData(20)] [InlineData(22)] [InlineData(9)]
    public void SameDeathLedgerWiring(int kind)
    {
        var ledger = new PacketLedger();
        ledger.Add(1, 100, 100, 6, 1, 0, 0, 0, 0, 0);
        ledger.Add(2, 101, 0, 12, 7, 3000, 0, 0, 0, 0);
        ledger.Add(3, 102, 0, 109, 0x80040001, 0x80000010, 50, 100, 17, 20);
        ledger.Add(4, 103, 0, 109, 0x80040001, 6, 0, 50, 3, 0);
        var record = new Observation { Kind = (ObservationKind)kind, PacketPath = 1, PktOwnerSeq = 1,
            PktSeq = kind == 13 ? 1 : kind == 10 ? 2 : kind == 25 ? 3 : 4,
            ExpLinkCandidateOrdinals = kind == 9 ? [9] : null };
        Assert.Equal(1, DamageRecords.DeathSequence(record, ledger, new Dictionary<long, long> { [9] = 1 }));
        if (kind is not (9 or 13))
            Assert.Null(DamageRecords.DeathSequence(record with { PktOwnerSeq = null }, ledger, new Dictionary<long, long>()));
        if (kind == 9)
            Assert.Null(DamageRecords.DeathSequence(record with { ExpLinkCandidateOrdinals = [9, 10] }, ledger,
                new Dictionary<long, long> { [9] = 1 }));
    }

    [Fact]
    public void LateJoinHasTotalsButDoesNotClaimCompletePath()
    {
        var record = DamageRecords.Apply(new Observation { Kind = ObservationKind.SelfDefeat },
            new DamageTotals(1, 0, 0, 0, 3, false), 0);
        Assert.Equal((byte)0, record.DmgPath);
        Assert.Equal((byte)3, record.DmgPathWhy);
        Assert.Equal(0.333, record.DmgCoverage);
        Assert.False(record.OutsiderTouched);
    }

    [Theory]
    [InlineData(1, 0)] [InlineData(2, 0)] [InlineData(11, 1)] [InlineData(12, 2)]
    public void UnresolvedSourcesNeverUseCachedMembership(int source, int owner) =>
        Assert.Equal(DamageSide.Unknown, DamageAccumulator.Classify((uint)source, (uint)owner, false, 1, new uint[] { 2 }));

    [Fact]
    public void AllianceOutsidePartyIsOtherAndMissingPetOwnerIsUnknown()
    {
        Assert.Equal(DamageSide.Other, DamageAccumulator.Classify(3, 0, true, 1, new uint[] { 2 }));
        Assert.Equal(DamageSide.Unknown, DamageAccumulator.Classify(13, 3, false, 1, new uint[] { 2 }));
        Assert.Equal(DamageSide.Own, DamageAccumulator.Classify(11, 1, true, 1, new uint[] { 2 }));
        Assert.Equal(DamageSide.Party, DamageAccumulator.Classify(12, 2, true, 1, new uint[] { 2 }));
    }

    private readonly struct TestOwners(Dictionary<uint, uint> owners) : IDamageOwners
    {
        public bool TryOwner(uint entity, out uint owner) => owners.TryGetValue(entity, out owner);
    }

    [Fact]
    public void NestedPetsResolveKnownOwnersWhileMissingSourcesAndCyclesStayUnknown()
    {
        var owners = new TestOwners(new Dictionary<uint, uint>
        {
            [11] = 1, [12] = 2, [13] = 3, [21] = 11, [22] = 12, [23] = 13,
            [31] = 32, [32] = 31, [3] = 0, [41] = 99
        });
        uint[] party = [2];
        Assert.Equal(DamageSide.Own, DamageAccumulator.ResolveSide(21, 1, party, owners));
        Assert.Equal(DamageSide.Party, DamageAccumulator.ResolveSide(22, 1, party, owners));
        Assert.Equal(DamageSide.Other, DamageAccumulator.ResolveSide(23, 1, party, owners));
        Assert.Equal(DamageSide.Unknown, DamageAccumulator.ResolveSide(1, 1, party, owners));
        Assert.Equal(DamageSide.Unknown, DamageAccumulator.ResolveSide(2, 1, party, owners));
        Assert.Equal(DamageSide.Unknown, DamageAccumulator.ResolveSide(41, 1, party, owners));
        Assert.Equal(DamageSide.Unknown, DamageAccumulator.ResolveSide(31, 1, party, owners));
        for (uint i = 100; i < 10_000; i++)
        {
            // Also exercise the ownership path in the allocation check below.
            _ = DamageAccumulator.ResolveSide(i % 3 + 21, 1, party, owners);
        }
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10_000; i++) _ = DamageAccumulator.ResolveSide(21, 1, party, owners);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void SequencesDeduplicatePerTargetAcrossInterleavedActionsAndReset()
    {
        var damage = new DamageAccumulator();
        damage.Hit(100, DamageSide.Own, 10, 100, true, 7);
        damage.Hit(101, DamageSide.Party, 20, 100, true, 7);
        damage.Hit(100, DamageSide.Other, 30, 100, false, 8);
        damage.Hit(100, DamageSide.Own, 10, 100, true, 7);
        Assert.Equal(new DamageTotals(10, 0, 30, 0, 100, true, OutsiderActions: 1, FirstTouch: 1, Touches: 2, OurTouch: true), damage.Find(100));
        Assert.Equal(20, damage.Find(101)!.Value.Party);
        damage.Drop(100);
        damage.Hit(100, DamageSide.Own, 10, 100, true, 7);
        Assert.Null(damage.Find(100));
        damage.Reset();
        damage.Hit(100, DamageSide.Own, 10, 100, true, 7);
        Assert.Equal(10, damage.Find(100)!.Value.Own);
    }

    [Fact]
    public void ReusedEntityAndDeadToAliveTransitionCannotInheritTotals()
    {
        var damage = new DamageAccumulator();
        damage.Hit(100, DamageSide.Own, 10, 100, true, address: 1000, baseId: 50);
        damage.Hit(100, DamageSide.Other, 20, 200, true, address: 1001, baseId: 50);
        Assert.Equal(new DamageTotals(0, 0, 20, 0, 200, true, OutsiderActions: 1, FirstTouch: 3, Touches: 1), damage.Find(100));
        damage.Observe(100, 1001, 51, 200);
        Assert.Null(damage.Find(100));
        damage.Hit(100, DamageSide.Own, 10, 100, true, address: 1001, baseId: 51);
        damage.Observe(100, 1001, 51, 0);
        Assert.NotNull(damage.Find(100));
        damage.Observe(100, 1001, 51, 100);
        Assert.Null(damage.Find(100));
    }

    [Fact]
    public void MaxHpCanBecomeKnownWithoutClaimingFirstHit()
    {
        var damage = new DamageAccumulator();
        damage.Hit(100, DamageSide.Unknown, 10, 0, false);
        damage.Hit(100, DamageSide.Own, 10, 100, true);
        Assert.Equal(0.2, damage.Find(100)!.Value.Coverage);
        Assert.False(damage.Find(100)!.Value.FirstHit);
        damage.Hit(100, DamageSide.Own, 10, 0, false);
        Assert.Equal(100u, damage.Find(100)!.Value.MaxHp);
    }

    [Theory]
    [InlineData(3, 0)] [InlineData(0, 3)] [InlineData(3, 3)]
    public void KnownOutsiderDefeatSurvivesMissingDamage(int defeat, int notice)
    {
        var record = new Observation { Kind = ObservationKind.SelfDefeat, DefeatBy = (byte)defeat, NoticeDefeatBy = (byte)notice };
        Assert.True(DamageRecords.Apply(record, null, 0).OutsiderTouched);
        Assert.Null(DamageRecords.Apply(record with { DefeatBy = null, NoticeDefeatBy = null }, null, 0).OutsiderTouched);
    }

    [Fact]
    public void LootCannotUseAnExpiredLedgerDeath()
    {
        var record = new Observation { Kind = ObservationKind.Loot, ExpLinkCandidateOrdinals = [9] };
        Assert.Null(DamageRecords.DeathSequence(record, new PacketLedger(), new Dictionary<long, long> { [9] = 1 }));
    }

    [Fact]
    public void ChainEndsAndFateLightCannotInheritKillDamage()
    {
        var ledger = new PacketLedger();
        ledger.Add(1, 100, 100, 6, 1, 0, 0, 0, 0, 0);
        ledger.Add(2, 101, 0, 12, 7, 3000, 0, 0, 0, 0);
        var context = new Observation { Kind = ObservationKind.Chain, PacketPath = 1, PktOwnerSeq = 1, PktSeq = 2,
            ChainEvent = ChainEvents.Notice, ChainNumber = 7, ObservedAtMs = 1000, VisitId = Guid.NewGuid() };
        var detector = new ChainEndDetector();
        detector.Notice(context, 7, null);
        var ended = Assert.IsType<Observation>(detector.Follow(Guid.NewGuid(), 2000));
        Assert.Equal(context.PktSeq, ended.PktSeq); // The chain-end copy retains packet evidence from its notice.
        foreach (var record in new[] { ended, context with { Kind = ObservationKind.LightGain, GainSource = GainSources.Fate } })
        {
            Assert.Null(DamageRecords.DeathSequence(record, ledger, new Dictionary<long, long>()));
            Assert.Same(record, DamageRecords.Apply(record, new DamageTotals(73, 0, 0, 0, 100, true), 0));
            Assert.DoesNotContain("dmg", JsonSerializer.Serialize(record, ObservationJson.Options));
        }
    }

    [Fact]
    public void ReplaySplitsUndecidedPlayersAndNpcSourcesWithoutChangingLinks()
    {
        string[] lines = [
            "seq=1 tick=100 hook=obj present=1 id=1073741924 nameId=50 level=10 hp=100",
            "seq=2 tick=101 hook=fx src=268435457 t0=1073741924 e0=3:15,4:5,5:5,6:99,131:7",
            "seq=3 tick=102 hook=fx src=268435458 t0=1073741924 e0=3:30",
            "seq=4 tick=103 hook=fx src=1073741825 t0=1073741924 e0=3:50",
            "seq=5 tick=104 hook=ac ent=1073741924 cat=6 a1=268435457",
            "seq=6 tick=105 hook=ac cat=12 a1=2 a2=3000",
            "seq=7 tick=106 hook=ac cat=109 a1=2147745793 a2=2147483664 a3=50 a4=100 a5=17 a6=20",
            "seq=8 tick=110 hook=lm row=557 p=0",
            "seq=9 tick=111 hook=rec kind=13 src=hp object=1073741924 nameId=50",
            "seq=10 tick=112 hook=lm row=549 p=2",
            "seq=11 tick=113 hook=lm row=9051 p=99,17"
        ];
        var result = LedgerReplay.ReplaySession("session-01", lines, 268435457);
        var row = Assert.Single(result.Damage);
        Assert.Equal(20, row.Totals!.Value.Own);
        Assert.Equal(30, row.Totals.Value.Party);
        Assert.Equal(50, row.Totals.Value.Other);
        Assert.Equal(1, row.Totals.Value.Coverage);
        Assert.Equal(17, row.ExpAmount);
        Assert.Equal(2, row.Chain);
        Assert.Equal(12, row.Tsv().Split('\t').Length);
        Assert.Equal(3, result.Links.Count(l => l.Kind.StartsWith("n_") && l.PacketSeq != null));
    }
}
