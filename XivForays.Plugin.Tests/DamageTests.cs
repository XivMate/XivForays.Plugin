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
        Assert.Equal(new DamageTotals(20, 30, 30, 20, 100, true), damage.Find(100));
        Assert.Equal(1, damage.Find(100)!.Value.Coverage);
    }

    [Fact]
    public void EvictsOldestAndDropsOnDespawnOrScopeReset()
    {
        var damage = new DamageAccumulator(2);
        damage.Hit(100, DamageSide.Own, 10, 100, true);
        damage.Hit(101, DamageSide.Party, 20, 200, false);
        damage.Hit(100, DamageSide.Own, 10, 999, false);
        Assert.Equal(100u, damage.Find(100)!.Value.MaxHp);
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
    [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public void LargeDamageAndClamp(int type)
    {
        Assert.Equal(0x12FFFFu, DamageAccumulator.Decode((byte)type, 0xFFFF, 0x12, 0x40));
        Assert.Equal(0xFFFFu, DamageAccumulator.Decode((byte)type, 0xFFFF, 0x12, 0));
        Assert.Equal(0u, DamageAccumulator.Decode(6, 0xFFFF, 0x12, 0x40));
        var d = new DamageAccumulator();
        d.Hit(100, DamageSide.Own, uint.MaxValue, uint.MaxValue, true);
        d.Hit(100, DamageSide.Own, uint.MaxValue, 1, false);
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
                damage.Hit(i % 300 + 100, side, DamageAccumulator.Decode(3, 10), 100, true);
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
            Assert.Null(off.OutsiderTouched);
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

    [Fact]
    public void ReplaySplitsUndecidedPlayersAndNpcSourcesWithoutChangingLinks()
    {
        string[] lines = [
            "seq=1 tick=100 hook=obj present=1 id=1073741924 nameId=50 level=10 hp=100",
            "seq=2 tick=101 hook=fx src=268435457 t0=1073741924 e0=3:10,4:5,5:5,6:99",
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
