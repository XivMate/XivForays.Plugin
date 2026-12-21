using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using static XivForays.Plugin.Tests.BozjaLootReplayData;

namespace XivForays.Plugin.Tests;

/// <summary>Own pickups in the Bozjan Southern Front and Zadnor: what is read, and what gave it.</summary>
public sealed class BozjaLootTests
{
    private const uint Cluster = 31135, Fragment = 30889, Lockbox = 33797;
    private const uint KeyItem = 2_003_094;
    private const uint Zadnor = ForayZones.Zadnor, Southern = ForayZones.BozjanSouthernFront;
    private const long Ms = 1000, Second = 1_000_000;
    private static readonly Guid Visit = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid NextVisit = Guid.Parse("11111111-2222-3333-4444-666666666666");

    /// <summary>
    /// The production route from the packet hook to the upload queue with the real parts: the pickup route, its finish step, the
    /// packet ledger beside it and the enqueue stamp. Only the game values (tick, enemy lookup, damage totals) are supplied.
    /// </summary>
    private sealed class Rig
    {
        private readonly uint territory;
        private readonly BozjaPickups pickups;
        private long seq = 100, ordinal;
        private Guid visit = Visit;
        private int version = 1;
        public readonly PacketLedger Ledger = new();
        public readonly FateRewardTracker Tracker = new();
        public readonly List<Observation> Queue = [];
        public readonly HashSet<uint> NoTrack = [], LookupFails = [];
        public readonly List<(uint Item, uint Quantity)> Counted = [];
        public QuestStep[]? Journal;
        public bool MayLeave = true;
        public int OptOuts;
        private long now;

        public Rig(uint territory = Zadnor)
        {
            this.territory = territory;
            pickups = new BozjaPickups(Send, n => LookupFails.Contains(n) ? throw new InvalidOperationException() :
                NoTrack.Contains(n) ? null : TrackOf(n & 0xFFFFFFF), _ => MayLeave, (item, quantity, _) => Counted.Add((item, quantity)), () => OptOuts);
            pickups.Follow(visit, version, -Second);
            Packet(0, 0, 2357, 1); // the first packet of the visit
        }

        public static Guid TrackOf(uint n) => new((int)n, 0, 0, new byte[8]);

        private void Send(Observation decided)
        {
            var record = BozjaPickups.Finish(decided, Ledger, Tracker, s => new DamageTotals { Own = (uint)s, FirstHit = true }, 0,
                decided.VisitId == visit);
            Queue.Add(PacketStamp.AtEnqueue(record, Ledger.PathState, Ledger.Why));
        }

        /// <summary>One tick of the module.</summary>
        public void Tick(long us)
        {
            now = Math.Max(now, us);
            pickups.Follow(visit, version, us);
            pickups.Drain(us);
        }

        /// <summary>The game runs up to a moment: a tick every 0.1 s while a pickup is held, else every second, as the module does.</summary>
        public void Run(long us)
        {
            while (now + (pickups.PendingCount > 0 ? 100 * Ms : Second) < us)
                Tick(now + (pickups.PendingCount > 0 ? 100 * Ms : Second));
        }

        /// <summary>The hook: both readers see the packet.</summary>
        public long Packet(long us, uint entity, uint category, uint a1, uint a2 = 0, uint a3 = 0)
        {
            var s = ++seq;
            if (PacketLedger.AcceptsPacket(category, a1, a2))
            {
                Ledger.EnsureScope(visit, territory, version);
                Ledger.Add(s, us, entity, category, a1, a2, a3, 0, 0, 0);
            }
            pickups.Packet(visit, territory, version, s, us, entity, category, a1, a2, a3);
            return s;
        }

        public long Death(long us, uint n) => Packet(us, 0x40000000 | n, 6, 2);
        public long PlayerDeath(long us, uint n) => Packet(us, 0x10000000 | n, 6, 2);
        public long Award(long us, uint row, uint item, uint quantity) => row == BozjaPickups.ClusterRow
            ? Packet(us, 0, 517, row, quantity, item) : Packet(us, 0, 517, row, item, row == 1232 ? 0 : quantity);
        public void Skirmish(long us, uint id) => Packet(us, 0, 2357, id);
        public void Engagement(long us, uint number) =>
            Packet(us, 0, 109, territory == Zadnor ? 0x80040021 : 0x8004001B, 0x80000014, number);
        public void EngagementId(uint id) => pickups.EngagementId(visit, version, id);
        public void Gap() => pickups.Gap();

        private Observation Bare(long us) => QuestCapture.WithBozjaJournal(new Observation
        {
            Kind = ObservationKind.Loot, VisitId = visit, TerritoryId = territory, ObservedAtMs = us / 1000, NoticeMonoMs = us / 1000,
            NoticeOrdinal = ++ordinal
        }, () => Journal);

        public void RawRow(long us, uint row, int p0, int p1)
        {
            now = Math.Max(now, us);
            pickups.Follow(visit, version, us);
            if (BozjaPickups.Loot(row, i => i == 0 ? p0 : i == 1 ? p1 : null) is { } loot)
                pickups.TakeRow(Bare(us), row, loot.ItemId, loot.Quantity, us);
        }

        public void Row(long us, uint row, uint item, uint quantity = 1)
        {
            if (row == BozjaPickups.ClusterRow)
                RawRow(us, row, (int)quantity, (int)item);
            else
                RawRow(us, row, (int)item, row is 1233 or 2072 ? (int)quantity : 0);
        }

        /// <summary>An own chat line; a null quantity is one the text does not give.</summary>
        public LootIntake.ChatOutcome Chat(long us, uint item, uint? quantity = 1)
        {
            now = Math.Max(now, us);
            pickups.Follow(visit, version, us);
            var text = quantity switch { 1 => "You obtain a thing.", null => "You obtain things.", _ => $"You obtain {quantity} things." };
            var read = pickups.Chat(visit, true, [item], text, "thing", true, null, us);
            if (read.Outcome == LootIntake.ChatOutcome.Taken)
                pickups.TakeChat(Bare(us), read.ItemId, quantity == null ? null : read.Quantity, us);
            return read.Outcome;
        }

        public void Toggle() => version++;
        public void Leave(Guid next) => visit = next;
        public void Stop(long us) => pickups.Flush(us);

        public List<Observation> Finish()
        {
            Run(now + 6 * Second);
            return Queue;
        }
    }

    private static LootSource Source(Observation o) => (LootSource)o.LootSource!.Value;
    private static Observation One(Rig rig) => Assert.Single(rig.Finish());

    private static void NotKnown(Observation o)
    {
        Assert.Equal(LootSource.NotKnown, Source(o));
        Assert.Null(o.DefeatTrackId);
        Assert.Null(o.PktOwnerSeq);
        Assert.Null(o.PktCandidates);
        Assert.Null(o.FateRewardId);
        Assert.Null(o.EncounterId);
        Assert.Null(o.EncounterNumber);
        Assert.Null(o.DmgOwn);
        Assert.Null(o.PktChainNumber);
    }

    // ---- the recordings ----

    // Without ticks the pickups wait for the next row, as after a game that stood still.
    private static Rig Replay(uint territory, Ev[] events, bool chat = true, bool ticks = true)
    {
        var rig = new Rig(territory);
        foreach (var e in events)
        {
            if (ticks)
                rig.Run(e.Us);
            switch (e.Kind)
            {
                case 'D': rig.Death(e.Us, e.A); break;
                case 'P': rig.PlayerDeath(e.Us, e.A); break;
                case 'A': rig.Packet(e.Us, 0, 517, e.A, e.B, e.C); break;
                case 'E': rig.Engagement(e.Us, e.A); break;
                case 'F': rig.Skirmish(e.Us, e.A); break;
                case 'L': rig.RawRow(e.Us, e.A, (int)e.B, (int)e.C); break;
                case 'C' when chat: Assert.Equal(LootIntake.ChatOutcome.Paired, rig.Chat(e.Us, e.A, e.B)); break;
            }
        }
        rig.Finish();
        return rig;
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

    private static (uint Zone, Ev[] Events) Recorded(int visit) =>
        visit switch { 0 => (Southern, SouthernFront), 1 => (Zadnor, Zadnor1), _ => (Zadnor, Zadnor2) };

    // Clusters, then the other items: one enemy, several enemies at once, skirmish, critical engagement, not known.
    private static readonly int[][][] Expected =
    [
        [[4, 0, 0, 0, 0], [21, 3, 2, 3, 0]],
        [[27, 2, 0, 0, 0], [3, 0, 9, 16, 0]],
        [[12, 4, 0, 0, 0], [23, 3, 12, 4, 0]]
    ];

    [Theory]
    [InlineData(0, true, true)]
    [InlineData(0, false, true)]
    [InlineData(0, true, false)]
    [InlineData(1, true, true)]
    [InlineData(1, false, true)]
    [InlineData(1, true, false)]
    [InlineData(2, true, true)]
    [InlineData(2, false, true)]
    [InlineData(2, true, false)]
    public void EveryRecordedPickupIsOneRecordWithItsSource(int visit, bool chat, bool ticks)
    {
        var (zone, events) = Recorded(visit);
        var records = Replay(zone, events, chat, ticks).Queue;
        Assert.Equal(events.Count(e => e.Kind == 'L'), records.Count);
        Assert.Equal(Expected[visit][0], Counts(records.Where(r => r.GameId == Cluster)));
        var items = Counts(records.Where(r => r.GameId != Cluster));
        if (!ticks)
        {
            // A skirmish whose span the game stood still in is not known, never another one.
            (items[2], items[4]) = (items[2] + items[4], 0);
        }
        Assert.Equal(Expected[visit][1], items);
        // The recording build's own records: no cluster, and every other item with the same total.
        var before = events.Where(e => e.Kind == 'C').ToList();
        Assert.DoesNotContain(before, e => e.A == Cluster);
        Assert.Equal(before.GroupBy(e => e.A).ToDictionary(g => g.Key, g => g.Sum(e => (long)e.B)).OrderBy(p => p.Key),
            records.Where(r => r.GameId != Cluster).GroupBy(r => r.GameId!.Value)
                .ToDictionary(g => g.Key, g => g.Sum(r => (long)r.Quantity!.Value)).OrderBy(p => p.Key));
    }

    /// <summary>Each recorded pickup on its own, against a plain reading of the recording around it.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void EveryRecordedSourceIsTheOneInTheRecording(int visit)
    {
        var (zone, events) = Recorded(visit);
        var left = Replay(zone, events).Queue.OrderBy(r => r.NoticeOrdinal).ToList();
        foreach (var row in events.Where(e => e.Kind == 'L'))
        {
            var item = row.A == 4576 ? row.C : row.B;
            var record = left[0];
            left.RemoveAt(0);
            Assert.Equal((row.Us / 1000, item, row.A), (record.ObservedAtMs, record.GameId!.Value, record.NoticeRow!.Value));
            if (Source(record) == LootSource.Skirmish)
            {
                Assert.Contains(events, e => e.Kind == 'F' && e.A == record.FateRewardId && Math.Abs(e.Us - row.Us) <= 250 * Ms);
                continue;
            }
            var award = events.First(e => e.Kind == 'A' && e.Us == record.PktTickUs && e.A == row.A && (row.A == 4576 ? e.C : e.B) == item);
            Assert.InRange(row.Us - award.Us, 0, 100 * Ms);
            var died = events.Where(e => e.Kind == 'D' && award.Us - e.Us is >= 0 and <= 150 * Ms).ToList();
            if (Source(record) == LootSource.CriticalEngagement)
            {
                Assert.Empty(died);
                var end = events.Last(e => e.Kind == 'E' && e.Us <= award.Us);
                Assert.Equal(0u, end.A);
                Assert.Equal(award.Us - end.Us, record.EncounterGapUs);
                Assert.Equal(events.Last(e => e.Kind == 'E' && e.A != 0 && e.Us < award.Us).A, record.EncounterNumber);
            }
            else
            {
                Assert.Equal(Math.Min(8, died.Count), record.PktCandidates!.Length);
                if (died.Count == 1)
                    Assert.Equal(Rig.TrackOf(died[0].A), record.DefeatTrackId);
            }
        }
        Assert.Empty(left);
    }

    // ---- rows and zones ----

    [Theory]
    [InlineData(Southern, true)]
    [InlineData(Zadnor, false)]
    public void PickupKeepsTheFirstNoticesJournalThroughPairingAndTheHold(uint zone, bool chatFirst)
    {
        var rig = new Rig(zone) { Journal = [new QuestStep(65537, 2)] };
        if (chatFirst) rig.Chat(Second, KeyItem, null);
        else rig.Row(Second, 1233, KeyItem, 3);
        rig.Journal[0] = new QuestStep(65537, 3);
        if (chatFirst) rig.Row(Second + Ms, 1233, KeyItem, 3);
        else Assert.Equal(LootIntake.ChatOutcome.Paired, rig.Chat(Second + Ms, KeyItem, 3));
        rig.Journal = [];
        var record = One(rig);
        Assert.Equal(new uint[] { 65537, 2 }, Assert.Single(record.JournalQuests!));
        Assert.Equal(KeyItem, record.GameId);
        Assert.Equal(3u, record.Quantity);
        Assert.Empty(rig.Counted);
    }

    [Theory]
    [InlineData("You obtain a loathsome memory of the dying.", 1)]
    [InlineData("You obtain 3 raw emotions.", 3)]
    public void LinkedKeyItemChatKeepsTheFullIdAndQuantity(string text, uint quantity)
    {
        var route = new BozjaPickups(_ => { }, _ => null);
        var result = route.Chat(Visit, true, [KeyItem], text, null, true, null, Second);
        Assert.Equal(new LootIntake.ChatResult(LootIntake.ChatOutcome.Taken, KeyItem, quantity), result);
        Assert.Equal(LootIntake.ChatOutcome.Refused, route.Chat(Visit, true, [], text, null, true, null, Second).Outcome);
    }

    [Theory]
    [InlineData(3094u)]
    [InlineData(1003094u)]
    public void KeyItemNeverPairsWithItsOrdinaryOrHqCounterpart(uint ordinary)
    {
        var rig = new Rig();
        rig.Death(Second, 7);
        var award = rig.Award(Second + Ms, 1232, KeyItem, 1);
        rig.Row(Second + 2 * Ms, 1232, KeyItem);
        Assert.Equal(LootIntake.ChatOutcome.Taken, rig.Chat(Second + 3 * Ms, 3094));
        Assert.Equal(LootIntake.ChatOutcome.Paired, rig.Chat(Second + 4 * Ms, KeyItem));
        rig.Row(Second + 5 * Ms, 1232, ordinary);

        var records = rig.Finish();
        Assert.Equal(2, records.Count);
        var key = records.Single(r => r.GameId == KeyItem);
        Assert.Equal(award, key.PktSeq);
        Assert.Equal(LootSource.Enemy, Source(key));
        NotKnown(records.Single(r => r.GameId == ordinary));
        Assert.Equal((3094u, 1u), Assert.Single(rig.Counted));
    }

    [Fact]
    public void CurrentEngagementRequiresOneKnownIdInAnUnbrokenRun()
    {
        var route = new BozjaPickups(_ => { }, _ => null);
        void Mark(long tick, uint number) => route.Packet(Visit, Zadnor, 1, tick, tick, 0, 109, 0x80040021, 0x80000014, number);
        Mark(1, 4);
        Assert.Null(route.CurrentEngagementId(Visit, 1));
        route.EngagementId(Visit, 1, 71);
        Assert.Equal(71u, route.CurrentEngagementId(Visit, 1));
        Assert.Null(route.CurrentEngagementId(NextVisit, 1));
        Assert.Null(route.CurrentEngagementId(Visit, 2));
        route.EngagementId(Visit, 1, 72);
        Assert.Null(route.CurrentEngagementId(Visit, 1));
        Mark(2, 5);
        route.EngagementId(Visit, 1, 73);
        Mark(3, 0);
        Assert.Null(route.CurrentEngagementId(Visit, 1));
        Mark(4, 6);
        route.EngagementId(Visit, 1, 74);
        route.Gap();
        Assert.Null(route.CurrentEngagementId(Visit, 1));
    }

    [Fact]
    public void TheClusterRowIsQuantityFirstAndKnownOnlyToThisRoute()
    {
        Assert.Equal((Cluster, 3u), BozjaPickups.Loot(4576, i => i == 0 ? 3 : (int)Cluster));
        Assert.Equal((Fragment, 2u), BozjaPickups.Loot(1233, i => i == 0 ? (int)Fragment : 2));
        Assert.Null(BozjaPickups.Loot(557, _ => 1));
        // Not a loot row anywhere else: no other zone reads it, and it does not start the development party snapshot.
        Assert.DoesNotContain(4576u, LogNotices.LootRows);
        Assert.False(PacketLedger.AcceptsNotice(4576));
    }

    [Fact]
    public void PacketsAreReadInTheirOwnZoneOnly()
    {
        foreach (var zone in ForayZones.All)
        {
            var field = zone is Zadnor or Southern;
            Assert.Equal(field, BozjaPickups.Reads(zone, 6, 0, 0));
            Assert.Equal(field, BozjaPickups.Reads(zone, 517, 4576, 1));
            Assert.Equal(zone == Zadnor, BozjaPickups.Reads(zone, 109, 0x80040021, 0x80000014));
            Assert.Equal(zone == Southern, BozjaPickups.Reads(zone, 109, 0x8004001B, 0x80000014));
            Assert.False(BozjaPickups.Reads(zone, 109, 0x80040021, 0x80000010));
        }
    }

    // ---- an enemy ----

    [Fact]
    public void OneEnemyGivesTheClusterWithItsDamage()
    {
        var rig = new Rig();
        var death = rig.Death(5 * Second, 7);
        var award = rig.Award(5 * Second + 100, 4576, Cluster, 3);
        rig.Row(5 * Second + 10 * Ms, 4576, Cluster, 3);
        var record = One(rig);
        Assert.Equal((Cluster, 3u, 4576u), (record.GameId!.Value, record.Quantity!.Value, record.NoticeRow!.Value));
        Assert.Equal((award, death, death), (record.PktSeq!.Value, record.PktOwnerSeq!.Value, record.PktOrderDeathSeq!.Value));
        Assert.Equal(LootSource.Enemy, Source(record));
        Assert.Equal(Rig.TrackOf(7), record.DefeatTrackId);
        Assert.Equal(death, (long)record.DmgOwn!.Value);
        Assert.Null(record.DefeatBy);
    }

    [Fact]
    public void AnEnemyThatCannotBeLookedUpIsNotKnown()
    {
        var rig = new Rig();
        rig.NoTrack.Add(0x40000007);
        rig.Death(5 * Second, 7);
        rig.Award(5 * Second + 100, 1232, Fragment, 1);
        rig.Row(5 * Second + 10 * Ms, 1232, Fragment);
        NotKnown(One(rig));
    }

    [Fact]
    public void AFailedEnemyLookupStillSavesThePickup()
    {
        var rig = new Rig();
        rig.LookupFails.Add(0x40000007);
        rig.Death(5 * Second, 7);
        rig.Award(5 * Second + 100, 4576, Cluster, 2);
        rig.Row(5 * Second + 10 * Ms, 4576, Cluster, 2);
        var record = One(rig);
        Assert.Equal((Cluster, 2u), (record.GameId!.Value, record.Quantity!.Value));
        NotKnown(record);
    }

    [Fact]
    public void ADeathDroppedForSpaceNeverLeavesOneEnemy()
    {
        var rig = new Rig();
        rig.Death(5 * Second, 1);
        rig.Death(5 * Second + Ms, 2);
        rig.Award(5 * Second + 2 * Ms, 1232, Fragment, 1);
        rig.Row(5 * Second + 10 * Ms, 1232, Fragment);
        // So many deaths while the pickup is held that the first of the two has to go.
        for (uint i = 0; i < BozjaPickups.EvidenceCapacity - 1; i++)
            rig.Death(5 * Second + 200 * Ms + i, 100 + i);
        NotKnown(One(rig));
    }

    [Fact]
    public void AGroupThatCannotBeMatchedInFullGivesNoSourceToAnyOfIt()
    {
        var rig = new Rig();
        foreach (var (at, enemy) in new[] { (0L, 1u), (1L, 2u), (2L, 3u), (400L, 4u) })
        {
            rig.Death(5 * Second + at * Ms, enemy);
            rig.Award(5 * Second + at * Ms + 100, 4576, Cluster, 1);
        }
        foreach (var at in new[] { 450L, 600L, 700L, 800L })
            rig.Row(5 * Second + at * Ms, 4576, Cluster);
        Assert.Equal(4, rig.Finish().Count);
        Assert.All(rig.Queue, NotKnown);
    }

    [Fact]
    public void SeveralEnemiesNameNoneAndCarryNoDamage()
    {
        var rig = new Rig(Southern);
        rig.Death(5 * Second, 1);
        var last = rig.Death(5 * Second + 50 * Ms, 2);
        rig.Award(5 * Second + 51 * Ms, 1232, Fragment, 1);
        rig.Row(5 * Second + 60 * Ms, 1232, Fragment);
        var record = One(rig);
        Assert.Equal(LootSource.Enemy, Source(record));
        Assert.Equal((byte)LinkVerdict.GroupedSeveralDeaths, record.PktVerdict);
        Assert.Null(record.DefeatTrackId);
        Assert.Null(record.DmgOwn);
        Assert.Equal((2, last), (record.PktCandidates!.Length, record.PktOrderDeathSeq!.Value));
    }

    [Fact]
    public void AnEarlierKillIsNotTakenByTimeAlone()
    {
        var rig = new Rig();
        rig.Death(5 * Second, 1);
        rig.Row(8 * Second, 1232, Fragment);
        NotKnown(One(rig));
    }

    [Fact]
    public void APlayersDeathIsNeverASource()
    {
        var rig = new Rig();
        rig.PlayerDeath(5 * Second, 9);
        rig.Award(5 * Second + 100, 1232, Fragment, 1);
        rig.Row(5 * Second + 10 * Ms, 1232, Fragment);
        rig.Death(7 * Second, 3);
        rig.PlayerDeath(7 * Second + 10, 9);
        rig.Award(7 * Second + 100, 1232, Fragment, 1);
        rig.Row(7 * Second + 10 * Ms, 1232, Fragment);
        var records = rig.Finish();
        NotKnown(records[0]);
        Assert.Equal(Rig.TrackOf(3), records[1].DefeatTrackId);
        Assert.Single(records[1].PktCandidates!);
    }

    // ---- competing awards ----

    [Fact]
    public void AwardsOfOneItemWithDifferentQuantitiesKeepTheirOwnEnemy()
    {
        var rig = new Rig();
        rig.Death(5 * Second, 1);
        rig.Award(5 * Second + 100, 1233, Fragment, 2);
        rig.Death(5 * Second + 200 * Ms, 2);
        rig.Award(5 * Second + 200 * Ms + 100, 1233, Fragment, 3);
        // The rows come in the other order.
        rig.Row(5 * Second + 210 * Ms, 1233, Fragment, 3);
        rig.Row(5 * Second + 211 * Ms, 1233, Fragment, 2);
        var records = rig.Finish();
        Assert.Equal(Rig.TrackOf(2), records.Single(r => r.Quantity == 3).DefeatTrackId);
        Assert.Equal(Rig.TrackOf(1), records.Single(r => r.Quantity == 2).DefeatTrackId);
    }

    [Fact]
    public void EqualPickupsCloseTogetherAreMatchedInOrder()
    {
        var rig = new Rig();
        rig.Death(5 * Second, 1);
        rig.Award(5 * Second + 100, 4576, Cluster, 1);
        rig.Death(5 * Second + 200 * Ms, 2);
        rig.Award(5 * Second + 200 * Ms + 100, 4576, Cluster, 1);
        rig.Row(5 * Second + 210 * Ms, 4576, Cluster);
        rig.Row(5 * Second + 210 * Ms, 4576, Cluster);
        Assert.Equal([Rig.TrackOf(1), Rig.TrackOf(2)], rig.Finish().Select(r => r.DefeatTrackId!.Value));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void EqualPickupsWithAMissingAwardOrRowAreNotKnown(int rows)
    {
        var rig = new Rig();
        rig.Death(5 * Second, 1);
        rig.Award(5 * Second + 100, 4576, Cluster, 1);
        rig.Death(5 * Second + 200 * Ms, 2);
        rig.Award(5 * Second + 200 * Ms + 100, 4576, Cluster, 1);
        for (var i = 0; i < rows; i++)
            rig.Row(5 * Second + (210 + i) * Ms, 4576, Cluster);
        Assert.Equal(rows, rig.Finish().Count);
        Assert.All(rig.Queue, NotKnown);
    }

    [Fact]
    public void AnEnemyAndAnEngagementAwardOfOneItemKeepApart()
    {
        var rig = new Rig();
        rig.Engagement(Second, 541);
        rig.Death(9 * Second - 400 * Ms, 1);
        rig.Award(9 * Second - 399 * Ms, 1233, Lockbox, 1);
        rig.Engagement(9 * Second, 0);
        rig.Award(9 * Second + Ms, 1233, Lockbox, 2);
        rig.Row(9 * Second + 10 * Ms, 1233, Lockbox, 1);
        rig.Row(9 * Second + 11 * Ms, 1233, Lockbox, 2);
        var records = rig.Finish();
        Assert.Equal(LootSource.Enemy, Source(records[0]));
        Assert.Equal(LootSource.CriticalEngagement, Source(records[1]));
        Assert.Null(records[1].DmgOwn);
    }

    // ---- a critical engagement ----

    private static Rig Engaged(long award, uint[]? ids = null, bool death = false, Action<Rig>? between = null)
    {
        var rig = new Rig();
        rig.Engagement(Second, 541);
        foreach (var id in ids ?? [])
            rig.EngagementId(id);
        between?.Invoke(rig);
        if (death)
            rig.Death(9 * Second - 10 * Ms, 3);
        rig.Engagement(9 * Second, 0);
        rig.Award(award, 1233, Fragment, 2);
        rig.Row(award + 5 * Ms, 1233, Fragment, 2);
        return rig;
    }

    [Fact]
    public void AnAwardAfterTheOwnEngagementEndsIsThatEngagement()
    {
        var record = One(Engaged(9 * Second + 50 * Ms, [26, 26]));
        Assert.Equal(LootSource.CriticalEngagement, Source(record));
        Assert.Equal((26u, 541u, 50 * Ms), (record.EncounterId!.Value, record.EncounterNumber!.Value, record.EncounterGapUs!.Value));
        Assert.Null(record.DefeatTrackId);
        Assert.Null(record.FateRewardId);
        Assert.Null(record.DmgOwn);
    }

    [Fact]
    public void TheEngagementHasNoIdWhenTheGameGaveNoneOrTwo()
    {
        foreach (var ids in new uint[][] { [], [26, 28], [26, 28, 26] })
        {
            var record = One(Engaged(9 * Second + 50 * Ms, ids));
            Assert.Equal((LootSource.CriticalEngagement, 541u), (Source(record), record.EncounterNumber!.Value));
            Assert.Null(record.EncounterId);
        }
    }

    [Fact]
    public void AnIdSeenAfterTheEndIsNotCarriedToTheNextEngagement()
    {
        var rig = Engaged(9 * Second + 50 * Ms, [26]);
        rig.EngagementId(26);
        rig.Engagement(20 * Second, 546);
        rig.Engagement(29 * Second, 0);
        rig.Award(29 * Second + Ms, 1233, Fragment, 2);
        rig.Row(29 * Second + 6 * Ms, 1233, Fragment, 2);
        var second = rig.Finish()[1];
        Assert.Equal(546u, second.EncounterNumber);
        Assert.Null(second.EncounterId);
    }

    [Fact]
    public void TheEngagementSpanIsAQuarterSecond()
    {
        Assert.Equal(LootSource.CriticalEngagement, Source(One(Engaged(9 * Second + 250 * Ms))));
        NotKnown(One(Engaged(9 * Second + 250 * Ms + 1)));
    }

    [Fact]
    public void ADeathAndAnEngagementEndTogetherAreNotKnown() => NotKnown(One(Engaged(9 * Second + 50 * Ms, [26], death: true)));

    [Fact]
    public void AGapForgetsWhichEngagementStarted()
    {
        var record = One(Engaged(9 * Second + 50 * Ms, [26], between: r =>
        {
            r.Gap();
            r.Skirmish(8 * Second, 5);
        }));
        Assert.Equal(LootSource.CriticalEngagement, Source(record));
        Assert.Null(record.EncounterId);
        Assert.Null(record.EncounterNumber);
    }

    // ---- a skirmish ----

    [Theory]
    [InlineData(5200, true)]
    [InlineData(4800, true)]
    [InlineData(5300, false)]
    [InlineData(4700, false)]
    public void ASkirmishRowTakesTheOneSkirmishThatEndedBesideIt(long endMs, bool named)
    {
        var rig = new Rig();
        if (endMs < 5000)
            rig.Skirmish(endMs * Ms, 1730);
        rig.Row(5 * Second, 2071, Lockbox);
        if (endMs > 5000)
            rig.Skirmish(endMs * Ms, 1730);
        var record = One(rig);
        if (!named)
        {
            NotKnown(record);
            return;
        }
        Assert.Equal((LootSource.Skirmish, 1730u), (Source(record), record.FateRewardId!.Value));
        Assert.Null(record.DmgOwn);
    }

    [Fact]
    public void ASecondSkirmishEndLateInTheSpanLeavesItNotKnownAlsoWhenTheChatLineCameFirst()
    {
        var rig = new Rig();
        rig.Chat(5 * Second, Lockbox);
        rig.Run(5 * Second + 850 * Ms);
        rig.Skirmish(5 * Second + 850 * Ms, 1730);
        rig.Row(5 * Second + 900 * Ms, 2071, Lockbox);
        rig.Run(6 * Second + 100 * Ms);
        Assert.Empty(rig.Queue);
        rig.Skirmish(6 * Second + 100 * Ms, 1731);
        NotKnown(One(rig));
    }

    [Fact]
    public void ASkirmishWhoseSpanTheGameStoodStillInIsNotKnown()
    {
        // The end before the row is another skirmish; the real one comes after the freeze, outside the span.
        var rig = new Rig();
        rig.Skirmish(5 * Second - 100 * Ms, 1730);
        rig.Row(5 * Second, 2071, Lockbox);
        rig.Skirmish(5 * Second + 800 * Ms, 1731);
        NotKnown(One(rig));
    }

    [Fact]
    public void ASkirmishRewardReachesTheRewardTrackerAndAClusterDoesNot()
    {
        var rig = new Rig();
        rig.Tracker.NoteEnd(new Observation
        {
            Kind = ObservationKind.Loot, VisitId = Visit, TerritoryId = Zadnor, GameId = 1730, ObservedAtMs = 4990
        }, 80, true, 1, 80, 1);
        rig.Skirmish(5 * Second - 20 * Ms, 1730);
        rig.Row(5 * Second, 2071, Lockbox);
        rig.Run(5 * Second + 300 * Ms);
        rig.Award(5 * Second + 300 * Ms, 4576, Cluster, 1);
        rig.Row(5 * Second + 310 * Ms, 4576, Cluster);
        rig.Finish();
        var done = new List<Observation>();
        rig.Tracker.Tick(120_000, done.Add);
        var json = JsonSerializer.Serialize(Assert.Single(done).ReceivedItems, ObservationJson.Options);
        Assert.Contains("33797", json);
        Assert.DoesNotContain("31135", json);
    }

    // ---- the chat line first ----

    [Theory]
    [InlineData(2)]
    [InlineData(900)]
    [InlineData(2900)]
    public void ARowAfterItsChatLineIsOneRecordWithTheRowsQuantityAndSource(long laterMs)
    {
        var rig = new Rig();
        Assert.Equal(LootIntake.ChatOutcome.Taken, rig.Chat(5 * Second, Fragment, null));
        rig.Death(5 * Second + laterMs * Ms - 200, 7);
        rig.Award(5 * Second + laterMs * Ms - 100, 1233, Fragment, 3);
        rig.Row(5 * Second + laterMs * Ms, 1233, Fragment, 3);
        var record = One(rig);
        Assert.Equal((3u, 1233u, LootSource.Enemy), (record.Quantity!.Value, record.NoticeRow!.Value, Source(record)));
        Assert.Equal(Rig.TrackOf(7), record.DefeatTrackId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFreezeBetweenTheRowAndItsChatLineDoesNotSaveThePickupTwice(bool tickFirst)
    {
        foreach (var chatFirst in new[] { false, true })
        {
            var rig = new Rig();
            rig.Run(5 * Second);
            if (chatFirst) rig.Chat(5 * Second, Fragment); else rig.Row(5 * Second, 1232, Fragment);
            if (tickFirst) rig.Tick(15 * Second);
            if (chatFirst) rig.Row(15 * Second + Ms, 1232, Fragment);
            else Assert.Equal(LootIntake.ChatOutcome.Paired, rig.Chat(15 * Second + Ms, Fragment));
            Assert.Equal(1232u, One(rig).NoticeRow);
        }
    }

    [Fact]
    public void EveryPickupIsCountedOnceForTheInventoryCheck()
    {
        var rig = new Rig();
        rig.Row(5 * Second, 1233, Fragment, 2);
        rig.Chat(5 * Second + 5 * Ms, Fragment, 2);
        rig.Chat(7 * Second, Lockbox, null);
        rig.Row(7 * Second + 5 * Ms, 1233, Lockbox, 3);
        rig.Chat(8 * Second, 33771);
        Assert.Equal(3, rig.Finish().Count);
        Assert.Equal([(Fragment, 2L), (Lockbox, 3L), (33771u, 1L)],
            rig.Counted.GroupBy(c => c.Item).Select(g => (g.Key, g.Sum(c => (long)c.Quantity))));
    }

    [Fact]
    public void AChatLineAloneIsOnePickupOfNoKnownSource()
    {
        var rig = new Rig();
        rig.Death(5 * Second, 7);
        rig.Chat(5 * Second + 10 * Ms, Fragment);
        NotKnown(One(rig));
    }

    [Fact]
    public void ManyRowsAtOnceAreNeitherLostNorDoubled()
    {
        var rig = new Rig();
        for (uint i = 0; i < 600; i++)
            rig.Row(5 * Second + i, i % 2 == 0 ? 1232u : 2071u, 40_000 + i);
        Assert.Equal(600, rig.Finish().Select(r => r.GameId).Distinct().Count());
        Assert.Equal(600, rig.Queue.Count);
        Assert.All(rig.Queue, NotKnown);
    }

    // ---- gaps, recording off and on, visits ----

    [Fact]
    public void WithoutPacketsThePickupIsSavedAndNotKnown()
    {
        var rig = new Rig();
        rig.Row(5 * Second, 4576, Cluster);
        NotKnown(One(rig));
    }

    [Fact]
    public void AGapBetweenTheAwardAndTheRowIsNotKnown()
    {
        var rig = new Rig();
        rig.Death(5 * Second, 7);
        rig.Award(5 * Second + 100, 1232, Fragment, 1);
        rig.Gap();
        rig.Row(5 * Second + 10 * Ms, 1232, Fragment);
        NotKnown(One(rig));
    }

    [Fact]
    public void AGapInTheSkirmishSpanIsNotKnown()
    {
        var rig = new Rig();
        rig.Skirmish(5 * Second - Ms, 1730);
        rig.Row(5 * Second, 2071, Lockbox);
        rig.Gap();
        NotKnown(One(rig));
    }

    [Fact]
    public void AToggleSendsWhatIsHeldAndStartsAfresh()
    {
        var rig = new Rig();
        rig.Death(5 * Second, 7);
        rig.Award(5 * Second + 100, 1232, Fragment, 1);
        rig.Row(5 * Second + 10 * Ms, 1232, Fragment);
        rig.Chat(5 * Second + 20 * Ms, Lockbox);
        rig.Toggle();
        rig.Tick(5 * Second + 30 * Ms);
        Assert.Equal(Rig.TrackOf(7), Assert.Single(rig.Queue).DefeatTrackId);
        // The late chat line pairs with the pickup that is sent, the late row with the chat line that still waits.
        Assert.Equal(LootIntake.ChatOutcome.Paired, rig.Chat(5 * Second + 40 * Ms, Fragment));
        rig.Row(5 * Second + 60 * Ms, 2071, Lockbox);
        // The same item again is a new pickup, and evidence from before the toggle is gone.
        rig.Row(5 * Second + 70 * Ms, 1232, Fragment);
        var records = rig.Finish();
        Assert.Equal(3, records.Count);
        Assert.All(records.Skip(1), NotKnown);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(750)]
    public void AChatOnlyPickupAfterARecordingChangeIsSaved(long laterMs)
    {
        var rig = new Rig();
        rig.Run(5 * Second);
        rig.Toggle();
        Assert.Equal(LootIntake.ChatOutcome.Taken, rig.Chat(5 * Second + laterMs * Ms, Fragment));
        NotKnown(One(rig));
    }

    [Fact]
    public void AnUntickReversedBeforeTheNextLookStillDropsWhatWasHeld()
    {
        var rig = new Rig();
        rig.Row(5 * Second, 4576, Cluster);
        rig.Chat(5 * Second + Ms, Fragment);
        rig.OptOuts++;
        rig.Toggle(); // unticked
        rig.Toggle(); // and ticked again before the module looked
        Assert.Empty(rig.Finish());
    }

    [Fact]
    public void AnotherAreaUntickedAndTickedAgainAtOnceLosesNothing()
    {
        var rig = new Rig();
        rig.Row(5 * Second, 4576, Cluster);
        rig.Toggle();
        rig.Toggle();
        Assert.Single(rig.Finish());
    }

    [Fact]
    public void OnlyUntickingBozjaCountsAsOptingOutOfIt()
    {
        var config = new XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration { RecordEureka = false, RecordOccultCrescent = false };
        config.RecordBozja = true;
        Assert.Equal(0, config.BozjaOptOuts);
        config.RecordBozja = false;
        config.RecordBozja = true;
        Assert.Equal(1, config.BozjaOptOuts);
    }

    [Fact]
    public void ARowLaterThanThePairingTimeIsAPickupOfItsOwnAlsoBeforeTheNextTick()
    {
        var rig = new Rig();
        rig.Chat(5 * Second, Fragment);
        rig.Run(8 * Second);
        rig.Tick(8 * Second - 10 * Ms);
        Assert.Empty(rig.Queue);
        rig.Row(8 * Second + 40 * Ms, 1232, Fragment);
        Assert.Equal(2, rig.Finish().Count);
        Assert.Single(rig.Queue, r => r.NoticeRow == 1232);
    }

    /// <summary>Opting out: sharing turned off (the module stops) or the area unticked (the recording version changes).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AfterOptingOutNothingThatWasHeldIsSentAlsoNotLater(bool sharingOff)
    {
        var rig = new Rig();
        rig.Row(5 * Second, 2071, Lockbox);
        rig.Chat(5 * Second + Ms, Fragment);
        rig.MayLeave = false;
        rig.Toggle();
        if (sharingOff) rig.Stop(5 * Second + 20 * Ms); else rig.Tick(5 * Second + 20 * Ms);
        rig.MayLeave = true;
        rig.Toggle();
        Assert.Empty(rig.Finish());
        var told = new List<Observation>();
        rig.Tracker.Tick(120_000, told.Add);
        Assert.Empty(told);
    }

    [Fact]
    public void EndsFromBeforeAToggleAreNotUsedAfterIt()
    {
        var rig = new Rig();
        rig.Engagement(Second, 541);
        rig.Engagement(5 * Second, 0);
        rig.Skirmish(5 * Second, 1730);
        rig.Toggle();
        rig.Award(5 * Second + 50 * Ms, 1233, Fragment, 2);
        rig.Row(5 * Second + 60 * Ms, 1233, Fragment, 2);
        rig.Row(5 * Second + 60 * Ms, 2071, Lockbox);
        Assert.Equal(2, rig.Finish().Count);
        Assert.All(rig.Queue, NotKnown);
    }

    [Fact]
    public void LeavingTheZoneSendsTheOldVisitsPickupWithItsEnemy()
    {
        var rig = new Rig();
        rig.Death(5 * Second, 7);
        rig.Award(5 * Second + 100, 1232, Fragment, 1);
        rig.Row(5 * Second + 10 * Ms, 1232, Fragment);
        rig.Skirmish(5 * Second + 15 * Ms, 1730);
        rig.Row(5 * Second + 20 * Ms, 2071, Lockbox);
        rig.Leave(NextVisit);
        rig.Death(5 * Second + 100 * Ms, 8); // the hook sees the new visit before the module does
        rig.Tick(5 * Second + 110 * Ms);
        Assert.Equal((Visit, Rig.TrackOf(7)), (rig.Queue[0].VisitId, rig.Queue[0].DefeatTrackId!.Value));
        Assert.Null(rig.Queue[0].DmgOwn); // damage totals are of the current visit only
        NotKnown(rig.Queue[1]); // its span was not over
        // The new visit keeps the evidence that came before its first tick.
        rig.Death(6 * Second, 9);
        rig.Award(6 * Second + 100, 1232, Fragment, 1);
        rig.Row(6 * Second + 10 * Ms, 1232, Fragment);
        Assert.Equal(3, rig.Finish().Count);
        Assert.Equal((NextVisit, Rig.TrackOf(9)), (rig.Queue[2].VisitId, rig.Queue[2].DefeatTrackId!.Value));
    }

    [Fact]
    public void StoppingSendsWhatIsHeldOnce()
    {
        var rig = new Rig();
        rig.Row(5 * Second, 4576, Cluster);
        rig.Stop(5 * Second + Ms);
        Assert.Single(rig.Queue);
        Assert.Single(rig.Finish());
    }

    [Fact]
    public void ALedgerGapLaterKeepsTheSourceAndDropsOnlyPacketNumbers()
    {
        var rig = new Rig();
        rig.Death(5 * Second, 7);
        rig.Award(5 * Second + 100, 1232, Fragment, 1);
        rig.Row(5 * Second + 10 * Ms, 1232, Fragment);
        rig.Ledger.MarkGap("test");
        var record = One(rig);
        Assert.Equal((LootSource.Enemy, Rig.TrackOf(7)), (Source(record), record.DefeatTrackId!.Value));
        Assert.Null(record.PktSeq);
        Assert.Equal((byte)0, record.PacketPath);
    }

    // ---- wire ----

    [Fact]
    public void TheNewFieldsAreNumbersAndAbsentElsewhere()
    {
        var json = JsonSerializer.Serialize(One(Engaged(9 * Second + 50 * Ms, [26])), ObservationJson.Options);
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

    [Theory]
    [InlineData(Southern)]
    [InlineData(Zadnor)]
    public void FieldHeartbeatCarriesTheRevisionEvenWhenNotListening(uint zone)
    {
        var context = new Observation { TerritoryId = zone, ObservedAtMs = 123 };
        foreach (var listening in new bool?[] { true, false, null })
        {
            var heartbeat = Heartbeat.Create(context, default, lootListening: listening);
            var row = JsonSerializer.SerializeToElement(heartbeat, ObservationJson.Options);
            Assert.Equal(14, row.GetProperty("kind").GetInt32());
            Assert.Equal(123, row.GetProperty("observedAtMs").GetInt64());
            Assert.Equal(ContextRules.CaptureRevision, row.GetProperty("captureRevision").GetInt32());
            Assert.Equal(listening == true, row.TryGetProperty("bozjaLootRows", out _));
            Assert.Equal(listening.HasValue, row.TryGetProperty("lootListening", out var flag));
            if (listening.HasValue) Assert.Equal(listening.Value, flag.GetBoolean());
        }
    }

    [Theory]
    [InlineData(ForayZones.EurekaPagos)]
    [InlineData(ForayZones.DelubrumReginae)]
    public void OtherHeartbeatsOmitBothBozjaFields(uint zone)
    {
        var heartbeat = Heartbeat.Create(new Observation { TerritoryId = zone }, default, lootListening: true);
        var row = JsonSerializer.SerializeToElement(heartbeat, ObservationJson.Options);
        Assert.False(row.TryGetProperty("captureRevision", out _));
        Assert.False(row.TryGetProperty("bozjaLootRows", out _));
        Assert.True(row.GetProperty("lootListening").GetBoolean());
    }
}
