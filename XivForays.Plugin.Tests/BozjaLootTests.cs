using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using static XivForays.Plugin.Tests.BozjaLootReplayData;

namespace XivForays.Plugin.Tests;

/// <summary>Item and cluster pickups in the Bozjan Southern Front and Zadnor: what is read, and what gave it.</summary>
public sealed class BozjaLootTests
{
    private const uint Cluster = 31135, Fragment = 30889, Zadnor = ForayZones.Zadnor, Southern = ForayZones.BozjanSouthernFront;
    private static readonly Guid Visit = Guid.Parse("11111111-2222-3333-4444-555555555555");

    /// <summary>The module's loot path with real parts: ledger, intake, linker, burst hold, finalize.</summary>
    private sealed class Rig
    {
        private readonly uint territory;
        private readonly LootIntake intake = new(new LootPairing());
        private readonly DropLinker linker = new();
        private readonly BurstContext burst = new();
        private readonly FateRewardTracker tracker = new();
        private long seq = 100, ordinal, settled;
        public readonly PacketLedger Ledger = new();
        public readonly List<Observation> Records = [];

        public Rig(uint territory) { this.territory = territory; Ledger.EnsureScope(Visit, territory, 1); }

        private void Step(long us)
        {
            Ledger.EnsureScope(Visit, territory, 1);
            burst.Drain(us / 1000, null, o => Records.Add(PacketLootRecords.Finalize(o, Ledger, tracker)), us);
            if (us - settled < 1_000_000) return;
            settled = us;
            Ledger.Settle(us);
        }

        public long Packet(long us, uint entity, uint category, uint a1, uint a2 = 0, uint a3 = 0)
        {
            Step(us);
            var s = ++seq;
            // The hook's order: the engagement marker has its own list, everything else is a ledger entry.
            if (OwnEncounters.IsPacket(category, a1, a2)) Ledger.NoteEncounterPacket(us, a3);
            else if (PacketLedger.AcceptsPacket(category, a1, a2)) Ledger.Add(s, us, entity, category, a1, a2, a3, 0, 0, 0);
            return s;
        }

        public long Death(long us, uint n) => Packet(us, n, 6, 2);
        public long Award(long us, uint row, uint a2, uint a3) => Packet(us, 0, 517, row, a2, a3);
        public void Skirmish(long us, uint id) => Packet(us, 0, 2357, id);
        public void Engagement(long us, uint key) =>
            Packet(us, 0, 109, territory == Zadnor ? 0x80040021 : 0x8004001B, 0x80000014, key);

        public void Row(long us, uint row, uint p0, uint p1)
        {
            Step(us);
            var reads = LogNotices.ReadsRow(row, territory);
            if (PacketLedger.AcceptsNotice(row, reads)) Ledger.AddNotice(++seq, row, us, [(int)p0, (int)p1]);
            if (intake.Row(Visit, row, i => i == 0 ? (int)p0 : i == 1 ? (int)p1 : null, reads, us / 1000) is not { } loot)
                return;
            if (loot.Record)
                Record(us, loot.ItemId, loot.Quantity, row);
            else if (loot.ChatOrdinal is { } chat)
                burst.Revise(Visit, chat, held => PacketLootRecords.EnrichFromRow(held, row, (int)loot.ItemId, us, Ledger, Track));
        }

        public void Chat(long us, uint item, uint quantity)
        {
            Step(us);
            var text = quantity == 1 ? "You obtain a thing." : $"You obtain {quantity} things.";
            var found = intake.Chat(Visit, true, [item], text, "thing", true, default, us / 1000);
            if (found.Outcome != LootIntake.ChatOutcome.Taken) return;
            var made = Record(us, found.ItemId, found.Quantity ?? 1, null);
            intake.NoteChatRecord(Visit, found.ItemId, found.Quantity, made);
        }

        private long Record(long us, uint item, uint quantity, uint? row)
        {
            var record = new Observation
            {
                Kind = ObservationKind.Loot, VisitId = Visit, TerritoryId = territory, ObservedAtMs = 1_000_000 + us / 1000,
                NoticeMonoMs = us / 1000, NoticeOrdinal = ++ordinal, GameId = item, Quantity = quantity, NoticeRow = row
            };
            if (row is { } r && LogNotices.IsPacketLootRow(r))
                record = PacketLootRecords.StampRow(record, r, (int)item, us, Ledger, Track);
            linker.Loot(record, null, o =>
            {
                if (burst.Hold(o, us / 1000, us) is { } evicted) Records.Add(PacketLootRecords.Finalize(evicted, Ledger, tracker));
            });
            return ordinal;
        }

        private Guid? Track(Observation r) =>
            r.PktOwnerSeq is { } s && Ledger.DeathOf(s) is { } d ? new Guid((int)d.Entity, 0, 0, new byte[8]) : null;

        public List<Observation> Finish() { Step(long.MaxValue / 4000); return Records; }
    }

    private static Observation One(Rig rig) => Assert.Single(rig.Finish());
    private static LootSource Source(Observation o) => (LootSource)o.LootSource!.Value;

    // ---- the recordings ----

    private static List<Observation> Replay(uint territory, Ev[] events)
    {
        var rig = new Rig(territory);
        foreach (var e in events)
            switch (e.Kind)
            {
                case 'D': rig.Death(e.Us, e.A); break;
                case 'A': rig.Award(e.Us, e.A, e.B, e.C); break;
                case 'E': rig.Engagement(e.Us, e.A); break;
                case 'F': rig.Skirmish(e.Us, e.A); break;
                case 'L': rig.Row(e.Us, e.A, e.B, e.C); break;
                case 'C': rig.Chat(e.Us, e.A, e.B); break;
            }
        return rig.Finish();
    }

    private static int[] Counts(IEnumerable<Observation> records)
    {
        var list = records.ToList();
        return
        [
            list.Count(r => Source(r) == LootSource.Enemy && r.PktVerdict == (byte)LinkVerdict.Linked && r.DefeatTrackId != null),
            list.Count(r => Source(r) == LootSource.Enemy && r.PktVerdict == (byte)LinkVerdict.GroupedSeveralDeaths && r.DefeatTrackId == null),
            list.Count(r => Source(r) == LootSource.Skirmish && r.FateRewardId != null),
            list.Count(r => Source(r) == LootSource.CriticalEngagement && r.EncounterNumber != null),
            list.Count(r => Source(r) == LootSource.NotKnown)
        ];
    }

    // one enemy, several enemies at once, skirmish, critical engagement, not known
    [Theory]
    [InlineData(0, 4, new[] { 4, 0, 0, 0, 0 }, new[] { 21, 3, 2, 3, 0 })]
    [InlineData(1, 29, new[] { 27, 2, 0, 0, 0 }, new[] { 3, 0, 9, 16, 0 })]
    [InlineData(2, 16, new[] { 12, 4, 0, 0, 0 }, new[] { 23, 3, 12, 4, 0 })]
    public void EveryRecordedPickupIsOneRecordWithItsSource(int visit, int clusters, int[] clusterSources, int[] itemSources)
    {
        var events = visit switch { 0 => SouthernFront, 1 => Zadnor1, _ => Zadnor2 };
        var records = Replay(visit == 0 ? Southern : Zadnor, events);
        Assert.Equal(events.Count(e => e.Kind == 'L'), records.Count);
        var mine = records.Where(r => r.GameId == Cluster).ToList();
        Assert.Equal(clusters, mine.Count);
        Assert.Equal(clusterSources, Counts(mine));
        Assert.Equal(itemSources, Counts(records.Where(r => r.GameId != Cluster)));
        // The recording build's own records: every item it had is still one record, and it had no cluster at all.
        var before = events.Where(e => e.Kind == 'C').ToList();
        Assert.DoesNotContain(before, e => e.A == Cluster);
        Assert.Equal(before.GroupBy(e => e.A).ToDictionary(g => g.Key, g => g.Sum(e => (long)e.B)).OrderBy(p => p.Key),
            records.Where(r => r.GameId != Cluster).GroupBy(r => r.GameId!.Value)
                .ToDictionary(g => g.Key, g => g.Sum(r => (long)r.Quantity!.Value)).OrderBy(p => p.Key));
    }

    // ---- rows and zones ----

    [Fact]
    public void ClusterRowIsQuantityFirstAndReadInTheTwoFieldZonesOnly()
    {
        Assert.Equal((Cluster, 3u), LogNotices.Loot(4576, i => i == 0 ? 3 : (int)Cluster));
        foreach (var zone in ForayZones.All)
        {
            Assert.Equal(zone is Zadnor or Southern, LogNotices.ReadsRow(4576, zone));
            Assert.Equal(zone is Zadnor or Southern || ForayZones.IsEureka(zone), LogNotices.ReadsRow(1232, zone));
        }
        Assert.False(PacketLedger.AcceptsNotice(4576, false));
        Assert.True(LogNotices.ReadsRow(557, ForayZones.DelubrumReginae));
    }

    [Theory]
    [InlineData(ForayZones.EurekaPagos)]
    [InlineData(ForayZones.DelubrumReginae)]
    [InlineData(ForayZones.SouthHorn)]
    public void OtherZonesHaveNoClusterRecordAndNoSource(uint zone)
    {
        var rig = new Rig(zone);
        rig.Row(1_000_000, 4576, 1, Cluster);
        rig.Chat(2_000_000, 5000, 1);
        var record = One(rig);
        Assert.Equal(5000u, record.GameId);
        Assert.Null(record.LootSource);
    }

    // ---- sources ----

    [Fact]
    public void ClusterQuantityAndEnemyComeFromTheRowAndTheAward()
    {
        var rig = new Rig(Zadnor);
        var death = rig.Death(1_000_000, 7);
        var award = rig.Award(1_000_100, 4576, 3, Cluster);
        rig.Row(1_010_000, 4576, 3, Cluster);
        var record = One(rig);
        Assert.Equal((Cluster, 3u, 4576u), (record.GameId!.Value, record.Quantity!.Value, record.NoticeRow!.Value));
        Assert.Equal((award, death, death), (record.PktSeq!.Value, record.PktOwnerSeq!.Value, record.PktOrderDeathSeq!.Value));
        Assert.Equal(LootSource.Enemy, Source(record));
        Assert.NotNull(record.DefeatTrackId);
    }

    [Fact]
    public void SeveralDeathsNameNoEnemyButKeepTheOneBeforeTheAward()
    {
        var rig = new Rig(Southern);
        rig.Death(1_000_000, 1);
        var last = rig.Death(1_050_000, 2);
        rig.Award(1_050_100, 1232, Fragment, 0);
        rig.Row(1_060_000, 1232, Fragment, 0);
        var record = One(rig);
        Assert.Equal(LootSource.Enemy, Source(record));
        Assert.Equal((byte)LinkVerdict.GroupedSeveralDeaths, record.PktVerdict);
        Assert.Null(record.DefeatTrackId);
        Assert.Equal(last, record.PktOrderDeathSeq);
    }

    private static Rig Engaged(long award, long start = 1_000_000, long end = 9_000_000, uint[]? ids = null, bool death = false,
        Action<Rig>? between = null)
    {
        var rig = new Rig(Zadnor);
        rig.Engagement(start, 541);
        foreach (var id in ids ?? []) rig.Ledger.NoteEncounterId(Visit, id);
        between?.Invoke(rig);
        if (death) rig.Death(end - 10_000, 3);
        rig.Engagement(end, 0);
        rig.Award(award, 1233, Fragment, 2);
        rig.Row(award + 5_000, 1233, Fragment, 2);
        return rig;
    }

    [Fact]
    public void AnAwardAfterTheOwnEngagementEndsIsThatEngagement()
    {
        var record = One(Engaged(9_050_000, ids: [26, 26]));
        Assert.Equal(LootSource.CriticalEngagement, Source(record));
        Assert.Equal((26u, 541u, 50_000L), (record.EncounterId!.Value, record.EncounterNumber!.Value, record.EncounterGapUs!.Value));
        Assert.Null(record.DefeatTrackId);
        Assert.Null(record.FateRewardId);
    }

    [Fact]
    public void TheEngagementIsNotNamedWhenTheGameGaveNoneOrTwo()
    {
        foreach (var ids in new uint[][] { [], [26, 28] })
        {
            var record = One(Engaged(9_050_000, ids: ids));
            Assert.Equal(LootSource.CriticalEngagement, Source(record));
            Assert.Null(record.EncounterId);
            Assert.Equal(541u, record.EncounterNumber);
        }
    }

    [Theory]
    [InlineData(9_250_000, LootSource.CriticalEngagement)]
    [InlineData(9_250_001, LootSource.NotKnown)]
    public void TheEngagementSpanIsAQuarterSecond(long award, object expected) =>
        Assert.Equal((LootSource)expected, Source(One(Engaged(award))));

    [Fact]
    public void ADeathAndAnEngagementEndTogetherAreNotKnown()
    {
        var record = One(Engaged(9_050_000, death: true));
        Assert.Equal(LootSource.NotKnown, Source(record));
        Assert.Null(record.DefeatTrackId);
        Assert.Null(record.EncounterId);
        Assert.Single(record.PktCandidates!);
    }

    [Fact]
    public void AGapForgetsWhichEngagementStarted()
    {
        var record = One(Engaged(9_050_000, ids: [26], between: r => r.Ledger.Reset("gap")));
        Assert.Equal(LootSource.CriticalEngagement, Source(record));
        Assert.Null(record.EncounterId);
        Assert.Null(record.EncounterNumber);
    }

    [Theory]
    [InlineData(1_200_000, true)]
    [InlineData(800_000, true)]
    [InlineData(1_300_000, false)]
    public void ASkirmishRowTakesTheOneSkirmishThatEndedBesideIt(long end, bool named)
    {
        var rig = new Rig(Zadnor);
        if (end < 1_000_000) rig.Skirmish(end, 1730);
        rig.Row(1_000_000, 2071, 33797, 0);
        if (end > 1_000_000) rig.Skirmish(end, 1730);
        var record = One(rig);
        Assert.Equal(named ? LootSource.Skirmish : LootSource.NotKnown, Source(record));
        Assert.Equal(named ? 1730u : null, record.FateRewardId);
    }

    [Fact]
    public void TwoSkirmishesEndingTogetherNameNone()
    {
        var rig = new Rig(Zadnor);
        rig.Skirmish(900_000, 1730);
        rig.Skirmish(950_000, 1731);
        rig.Row(1_000_000, 2071, 33797, 0);
        var record = One(rig);
        Assert.Equal(LootSource.NotKnown, Source(record));
        Assert.Null(record.FateRewardId);
    }

    [Fact]
    public void AChatLineFirstIsOneRecordAndTakesTheRowsSource()
    {
        var rig = new Rig(Zadnor);
        rig.Death(1_000_000, 7);
        rig.Award(1_000_100, 1232, Fragment, 0);
        rig.Chat(1_008_000, Fragment, 1);
        rig.Row(1_010_000, 1232, Fragment, 0);
        var record = One(rig);
        Assert.Equal(1232u, record.NoticeRow);
        Assert.Equal(LootSource.Enemy, Source(record));
    }

    [Fact]
    public void ALinkByTimeFromTheChatLineGivesWayToThePackets()
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, Zadnor, 1);
        var byTime = new Observation
        {
            Kind = ObservationKind.Loot, VisitId = Visit, TerritoryId = Zadnor, GameId = Fragment, Quantity = 1, NoticeRow = 1232,
            DefeatTrackId = Guid.NewGuid(), DefeatBy = 1, DefeatAgeMs = 900, ExpLinkMethod = (byte)ExpLinkMethod.SoleCandidate
        };
        var withRow = PacketLootRecords.AtEmit(byTime, ledger);
        Assert.Null(withRow.DefeatTrackId);
        Assert.Null(withRow.DefeatBy);
        Assert.Equal((byte)ExpLinkMethod.Open, withRow.ExpLinkMethod);
        // Without the row the older link stays as it was.
        Assert.NotNull(PacketLootRecords.AtEmit(byTime with { NoticeRow = null }, ledger).DefeatTrackId);
    }

    [Fact]
    public void WithoutPacketsTheSourceIsNotKnown()
    {
        var rig = new Rig(Zadnor);
        rig.Row(1_000_000, 4576, 1, Cluster);
        Assert.Equal(LootSource.NotKnown, Source(One(rig)));
    }

    // ---- wire ----

    [Fact]
    public void TheNewFieldsAreNumbersAndAbsentElsewhere()
    {
        var json = JsonSerializer.Serialize(One(Engaged(9_050_000, ids: [26])), ObservationJson.Options);
        Assert.Contains("\"lootSource\":3", json);
        Assert.Contains("\"encounterId\":26", json);
        Assert.Contains("\"encounterNumber\":541", json);
        Assert.Contains("\"encounterGapUs\":50000", json);
        Assert.DoesNotContain("encounter", JsonSerializer.Serialize(new Observation { Kind = ObservationKind.Loot }, ObservationJson.Options));
    }

    [Fact]
    public void TheHeartbeatSaysTheBozjaRowsAreRead()
    {
        bool? Flag(uint zone, bool? listening) =>
            Heartbeat.Create(new Observation { TerritoryId = zone }, default, lootListening: listening).BozjaLootRows;
        Assert.True(Flag(Zadnor, true));
        Assert.Null(Flag(Zadnor, false));
        Assert.Null(Flag(ForayZones.EurekaPagos, true));
    }
}
