using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Capture revisions 52 to 55: a raid coffer's items go to the fight that was won last when the coffer appeared, never to a kill by time.</summary>
public sealed class RaidLootTests
{
    private const uint Coin = 32179, Seeker = 3611, Dahu = 3613, Guard = 3614;
    private static readonly Guid Visit = Guid.NewGuid();
    private static readonly Guid Track = Guid.NewGuid();

    private sealed class Rig
    {
        public readonly PacketLedger Ledger = new();
        public readonly RaidFights Fights = new();
        private readonly uint zone;
        private long seq;
        private ulong coffer;
        public (ulong Id, uint BaseId)[] Near = [];
        public Rig(uint zone = ForayZones.DelubrumReginae) { this.zone = zone; Ledger.EnsureScope(Visit, zone, 1); }
        public void Death(long us, HitProof proof = HitProof.Killer) =>
            Ledger.Add(++seq, us, 0x40000000 + (uint)seq, 6, 16, 0, 0, 0, 0, 0, proof);
        public void Award(long us, uint item = Coin, uint row = 1232) => Ledger.Add(++seq, us, 16, 517, row, item, 1, 0, 0, 0);
        public void Fight(uint place, long sealedUs, long endUs, bool won = true)
        {
            Fights.Row(Visit, RaidFights.SealedRow, place, 1, sealedUs);
            if (won) Fights.Won(Visit, endUs - 9_000);
            Fights.Row(Visit, RaidFights.UnsealedRow, place, 1, endUs);
            if (won) Near = [Coffer(endUs + 500_000)];
        }
        public (ulong Id, uint BaseId) Coffer(long seenUs, uint map = 1)
        {
            Fights.Seen(Visit, ++coffer, 1300, map, seenUs);
            return (coffer, 1300);
        }
        public Observation Item(long us, uint? row = 1232, uint item = Coin)
        {
            var record = RaidLoot.Stamp(new Observation
            {
                VisitId = Visit, TerritoryId = zone, Kind = ObservationKind.Loot, GameId = item, NoticeRow = row, ObservedAtMs = us / 1000
            }, row, us, Ledger, Fights, Near, _ => Track);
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
        var seeker = rig.Near;
        rig.Fights.Row(Visit, RaidFights.SealedRow, Dahu, 1, 350_000_000);
        rig.Near = [rig.Coffer(351_000_000)];
        IsOpen(rig.Item(351_000_000));
        // The arena opens without the mark of a win: a wipe.
        rig.Fights.Row(Visit, RaidFights.UnsealedRow, Dahu, 1, 400_000_000);
        rig.Near = [rig.Coffer(400_500_000)];
        IsOpen(rig.Item(401_000_000));
        rig.Near = [];
        IsOpen(rig.Item(402_000_000));
        // The older coffer still names its own fight.
        rig.Near = seeker;
        IsFight(rig.Item(403_000_000), Seeker, 103_000);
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
    [InlineData(109u, 0x80040021u, 7u, 0u, true)] // The Dalriada, 16 and 23 Dec 2026, and Castrum Lacus Litore, 20 Dec.
    [InlineData(109u, 0x80040021u, 7u, 2u, false)] // Progress inside a step.
    [InlineData(109u, 0x80040021u, 0x80000014u, 0u, false)]
    public void OnlyTheFinishedStepIsAWin(uint category, uint a1, uint a2, uint a4, bool win) =>
        Assert.Equal(win, RaidFights.IsWin(category, a1, a2, a4));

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
        var record = PacketStamp.AtEnqueue(RaidLoot.Mettle(new Observation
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
        {
            Assert.Equal(zone is 936 or 937, ForayZones.IsDelubrum(zone));
            Assert.Equal(zone is 936 or 937, ForayZones.IsRaid(zone, 1));
            // Hydatos 520 to 527 is the Baldesion Arsenal, 968 and 1136 are towers.
            foreach (var map in new uint[] { 606, 616, 665, 672, 674, 675, 520, 968, 1136 })
                Assert.Equal(zone is 936 or 937 || zone == 920 && map == 616 || zone == 975 && map is >= 672 and <= 675,
                    ForayZones.IsRaid(zone, map));
        }
    }

    // 23 Dec 2026, the Dalriada: two arenas open together, their three coffers are first seen on the next map, 36 s later.
    [Fact]
    public void TheDalriadaNamesItsFights()
    {
        const uint flagship = 3675, dock = 3676, magitek = 3678;
        var rig = new Rig(ForayZones.Zadnor);
        rig.Fights.Row(Visit, RaidFights.SealedRow, dock, 672, 44_884_000);
        rig.Fights.Row(Visit, RaidFights.SealedRow, flagship, 672, 44_884_020);
        rig.Fights.Won(Visit, 261_797_000);
        rig.Fights.Row(Visit, RaidFights.UnsealedRow, dock, 672, 261_809_000);
        rig.Fights.Row(Visit, RaidFights.UnsealedRow, flagship, 672, 261_809_100);
        rig.Near = [rig.Coffer(297_422_000, 674), rig.Coffer(297_422_000, 674), rig.Coffer(297_422_000, 674)];
        var first = Field(rig, 345_795_000, 33778, 1233);
        IsFight(first, flagship, 83_986);
        Assert.Null(first.ObjectId);
        Assert.Equal(3, first.CofferCandidates!.Length);

        rig.Fights.Row(Visit, RaidFights.SealedRow, magitek, 674, 380_966_000);
        rig.Fights.Row(Visit, RaidFights.UnsealedRow, magitek, 674, 578_133_000);
        rig.Fights.Won(Visit, 578_169_000); // Up to 36 ms behind the row, as in Castrum.
        var old = rig.Near;
        rig.Near = [rig.Coffer(578_212_000, 674)];
        var second = Field(rig, 593_695_000, 33796, 1232);
        IsFight(second, magitek, 15_562);
        Assert.Equal(rig.Near[0].Id, second.ObjectId);
        // Coffers of two fights in reach say nothing.
        rig.Near = [.. old, .. rig.Near];
        Assert.Null(RaidLoot.Pay(Visit, 33796, 1232, 594_000_000, rig.Ledger, rig.Fights, rig.Near));
        // First seen long after the end on the same map: it can be an older one.
        rig.Near = [rig.Coffer(700_000_000, 674)];
        Assert.Null(RaidLoot.Pay(Visit, 33796, 1232, 701_000_000, rig.Ledger, rig.Fights, rig.Near));
    }

    [Fact]
    public void AnAwardPacketOrUnreadPacketsLeaveAFieldRaidItemToTheFieldRoute()
    {
        var rig = new Rig(ForayZones.BozjanSouthernFront);
        rig.Fight(3546, 1_000_000, 100_000_000);
        rig.Award(105_000_000, 31351, 1233);
        Assert.Null(RaidLoot.Pay(Visit, 31351, 1233, 105_001_000, rig.Ledger, rig.Fights, rig.Near));
        Assert.NotNull(RaidLoot.Pay(Visit, 30894, 1233, 105_001_000, rig.Ledger, rig.Fights, rig.Near));
        rig.Ledger.Disable("test");
        Assert.Null(RaidLoot.Pay(Visit, 30894, 1233, 105_001_000, rig.Ledger, rig.Fights, rig.Near));

        var sent = new Observation
        {
            TerritoryId = ForayZones.BozjanSouthernFront, Kind = ObservationKind.Loot, NoticeRow = 1233, GameId = 30894,
            LootSource = (byte)LootSource.Fight, FightPlaceId = 3546, FightEndAgeMs = 5_000, ObjectId = 1
        };
        Assert.Equal((uint?)3546, PacketStamp.AtEnqueue(sent, PacketPath.On, default).FightPlaceId);
        IsOpen(PacketStamp.AtEnqueue(sent, PacketPath.Off, PacketPathWhy.Gap));
        IsOpen(PacketStamp.AtEnqueue(sent with { PktSeq = 5 }, PacketPath.On, default));
    }

    // Through the field route: held for a second, decided, checked at the queue.
    private static Observation Field(Rig rig, long us, uint item, uint row)
    {
        Observation? sent = null;
        var route = new BozjaPickups(o => sent = o);
        route.Follow(Visit, 1, us - 5_000_000);
        route.TakeRow(new Observation
        {
            VisitId = Visit, TerritoryId = ForayZones.Zadnor, MapId = 674, Kind = ObservationKind.Loot, GameId = item,
            RaidPay = RaidLoot.Pay(Visit, item, row, us, rig.Ledger, rig.Fights, rig.Near)
        }, row, item, 1, us);
        for (var i = 1; i <= 5; i++) route.Drain(us + i * 500_000);
        var record = PacketStamp.AtEnqueue(sent!, PacketPath.On, default);
        PayloadPrivacyTests.AssertReviewed(record);
        return record;
    }
}
