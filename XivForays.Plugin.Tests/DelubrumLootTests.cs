using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Capture revision 52: items of Delubrum Reginae go to the fight won last, never to a kill by time.</summary>
public sealed class DelubrumLootTests
{
    private const uint Coin = 32179, Seeker = 3611, Dahu = 3613, Guard = 3614;
    private static readonly Guid Visit = Guid.NewGuid();
    private static readonly Guid Track = Guid.NewGuid();

    private sealed class Rig
    {
        public readonly PacketLedger Ledger = new();
        public readonly DelubrumFights Fights = new();
        private readonly uint zone;
        private long seq;
        public Rig(uint zone = ForayZones.DelubrumReginae) { this.zone = zone; Ledger.EnsureScope(Visit, zone, 1); }
        public void Death(long us, HitProof proof = HitProof.Killer) =>
            Ledger.Add(++seq, us, 0x40000000 + (uint)seq, 6, 16, 0, 0, 0, 0, 0, proof);
        public void Award(long us, uint item = Coin, uint row = 1232) => Ledger.Add(++seq, us, 16, 517, row, item, 1, 0, 0, 0);
        public void Fight(uint place, long sealedUs, long endUs, bool won = true)
        {
            Fights.Row(Visit, DelubrumFights.SealedRow, place, sealedUs);
            if (won) Fights.Won(Visit, endUs - 9_000);
            Fights.Row(Visit, DelubrumFights.UnsealedRow, place, endUs);
        }
        public Observation Item(long us, uint? row = 1232, uint item = Coin)
        {
            var record = DelubrumLoot.Stamp(new Observation
            {
                VisitId = Visit, TerritoryId = zone, Kind = ObservationKind.Loot, GameId = item, NoticeRow = row, ObservedAtMs = us / 1000
            }, row, us, Ledger, Fights, _ => Track);
            Observation? sent = null;
            new DropLinker().Loot(record, null, o => sent = o);
            return PacketLootRecords.AtEmit(sent!, Ledger);
        }
    }

    private static void IsFight(Observation item, uint place, long ageMs)
    {
        Assert.Equal(((byte?)LootSource.Fight, (uint?)place, (long?)ageMs), (item.LootSource, item.FightPlaceId, item.FightEndAgeMs));
        NoKill(item);
    }

    private static void IsOpen(Observation item)
    {
        Assert.Equal((byte?)LootSource.NotKnown, item.LootSource);
        Assert.Null(item.FightPlaceId);
        NoKill(item);
    }

    private static void NoKill(Observation item)
    {
        Assert.Null(item.DefeatTrackId);
        Assert.Null(item.PktOwnerSeq);
        Assert.Null(item.DefeatBy);
    }

    // 23 Dec 2026: deaths from the plugin's records, ends from the ACT log (the clocks differ by about a tenth of a second).
    [Theory]
    [InlineData(ForayZones.DelubrumReginae)]
    [InlineData(ForayZones.DelubrumReginaeSavage)]
    public void TheRecordedEveningNamesItsThreeFights(uint zone)
    {
        var rig = new Rig(zone);
        rig.Fight(Seeker, 1_728_000_000, 2_047_930_000);
        rig.Death(2_049_712_163);
        IsFight(rig.Item(2_050_837_703, 1233), Seeker, 2_907);
        IsFight(rig.Item(2_050_867_576, item: 32165), Seeker, 2_937);
        rig.Fight(Dahu, 2_105_850_000, 2_214_090_000);
        rig.Death(2_215_870_054);
        IsFight(rig.Item(2_221_451_194), Dahu, 7_361);
        rig.Fight(Guard, 2_282_750_000, 2_620_940_000);
        rig.Death(2_621_300_000); // The Aetherial Ward that got the items before.
        IsFight(rig.Item(2_624_800_000, 1233), Guard, 3_860);
        IsFight(rig.Item(2_624_830_000, item: 32167), Guard, 3_890);
    }

    [Fact]
    public void NoFightWonOrTheNextOneSealedLeavesTheItemOpen()
    {
        var rig = new Rig();
        rig.Death(900_000);
        IsOpen(rig.Item(1_000_000));
        rig.Fight(Seeker, 2_000_000, 300_000_000);
        rig.Fights.Row(Visit, DelubrumFights.SealedRow, Dahu, 350_000_000);
        IsOpen(rig.Item(351_000_000));
        // The arena opens without the mark of a win: a wipe.
        rig.Fights.Row(Visit, DelubrumFights.UnsealedRow, Dahu, 400_000_000);
        IsOpen(rig.Item(401_000_000));
        Assert.Null(rig.Fights.Last(Guid.NewGuid()));
    }

    [Fact]
    public void AnAwardPacketNamesAnEnemyOnlyStraightBehindItsDeath()
    {
        var rig = new Rig();
        rig.Fight(Seeker, 1_000_000, 100_000_000);
        rig.Death(110_000_000);
        rig.Award(110_000_400);
        var linked = rig.Item(110_005_000);
        Assert.Equal(((byte?)LootSource.Enemy, (Guid?)Track), (linked.LootSource, linked.DefeatTrackId));
        Assert.Null(linked.FightPlaceId);

        rig.Death(120_000_000);
        rig.Award(120_050_000); // Late: not certain here.
        IsOpen(rig.Item(120_055_000));
        rig.Death(130_000_000, HitProof.NotOurs);
        rig.Award(130_000_400);
        IsOpen(rig.Item(130_005_000));
        rig.Award(140_000_000); // An award without a death, such as an opened lockbox.
        IsOpen(rig.Item(140_005_000));
        rig.Award(150_000_000);
        IsOpen(rig.Item(151_000_000)); // Its line came too late to pair. It is still no coffer.
    }

    [Fact]
    public void WithoutPacketsOrARowNothingIsNamed()
    {
        var rig = new Rig();
        rig.Fight(Seeker, 1_000_000, 100_000_000);
        IsOpen(rig.Item(101_000_000, null));
        IsOpen(rig.Item(101_000_000, 2071));
        rig.Ledger.Disable("test");
        IsOpen(rig.Item(102_000_000));
    }

    [Theory]
    [InlineData(109u, 0x8004001Eu, 0x80000016u, 1u, true)] // 19 Dec 2026.
    [InlineData(109u, 0x8004001Eu, 0x80000015u, 1u, false)]
    [InlineData(109u, 0x8004001Eu, 0x80000016u, 0u, false)]
    [InlineData(6u, 0x8004001Eu, 0x80000016u, 1u, false)]
    public void OnlyTheFinishedStepIsAWin(uint category, uint a1, uint a2, uint a4, bool win) =>
        Assert.Equal(win, DelubrumFights.IsWin(category, a1, a2, a4));

    // 19 Dec 2026: the Queen's arena opened at 15329919743, the mark came 8 ms before, the mettle 56 us behind.
    [Theory]
    [InlineData(56, 0)]
    [InlineData(1_000_000, 1000)]
    public void MettleIsStoredWithTheFightThatJustEnded(long behindUs, long ageMs)
    {
        const uint queen = 3619;
        const long end = 15_329_919_743;
        var rig = new Rig();
        rig.Fight(queen, end - 600_000_000, end);
        var record = Mettle(rig, end + behindUs, 630_000);
        Assert.Equal((ObservationKind.Notice, (uint?)9635, (uint?)630_000, (byte?)LootSource.Fight, (uint?)queen, (long?)ageMs),
            (record.Kind, record.NoticeRow, record.MettleGain, record.LootSource, record.FightPlaceId, record.FightEndAgeMs));
        Assert.Equal([0, 630_000, 0], record.NoticeParams!);
        Assert.Equal([[2345, 1, 60]], record.MettleBuffs!);
        // The coffer opened afterwards still belongs to the same fight.
        IsFight(rig.Item(end + 12_000_000), queen, 12_000);
    }

    [Fact]
    public void MettleWithoutAWonFightStraightBeforeItIsKeptWithoutASource()
    {
        var rig = new Rig();
        NoSource(Mettle(rig, 1_000_000));
        rig.Fight(Seeker, 2_000_000, 300_000_000);
        NoSource(Mettle(rig, 299_999_999));
        NoSource(Mettle(rig, 301_000_001));
        rig.Fight(Dahu, 400_000_000, 500_000_000, won: false);
        NoSource(Mettle(rig, 500_000_056));

        static void NoSource(Observation record)
        {
            Assert.Equal((ObservationKind.Notice, (uint?)9635), (record.Kind, record.NoticeRow));
            Assert.Equal([0, 5_000, 0], record.NoticeParams!);
            Assert.Null(record.MettleGain);
            Assert.Null(record.LootSource);
            Assert.Null(record.FightPlaceId);
        }
    }

    private static Observation Mettle(Rig rig, long us, uint amount = 5_000)
    {
        var record = PacketStamp.AtEnqueue(DelubrumLoot.Mettle(new Observation
        {
            VisitId = Visit, TerritoryId = ForayZones.DelubrumReginae, ObservedAtMs = us / 1000
        }, amount, [[2345, 1, 60]], us, rig.Fights), PacketPath.On, default);
        PayloadPrivacyTests.AssertReviewed(record);
        return record;
    }

    [Fact]
    public void OtherZonesKeepTheirRoute()
    {
        foreach (var zone in ForayZones.All)
            Assert.Equal(zone is 936 or 937, ForayZones.IsDelubrum(zone));
    }
}
