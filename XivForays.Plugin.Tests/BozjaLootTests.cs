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
    /// The production route from the packet hook to the upload queue with the real parts: the pickup route, the
    /// packet ledger beside it and the enqueue stamp. Only the game values (tick and callbacks) are supplied.
    /// </summary>
    private sealed class Rig
    {
        private readonly uint territory;
        private readonly BozjaPickups pickups;
        private long seq = 100, ordinal;
        private Guid visit = Visit;
        private int version = 1;
        public readonly PacketLedger Ledger = new();
        public readonly List<Observation> Queue = [];
        public readonly List<(uint Item, uint Quantity)> Counted = [];
        public QuestStep[]? Journal;
        public bool MayLeave = true;
        public int OptOuts;
        private long now;

        public Rig(uint territory = Zadnor)
        {
            this.territory = territory;
            pickups = new BozjaPickups(Send, _ => MayLeave,
                (item, quantity, _) => Counted.Add((item, quantity)), () => OptOuts);
            pickups.Follow(visit, version, -Second);
            Packet(0, 0, 2357, 1); // the first packet of the visit
        }

        private void Send(Observation record) => Queue.Add(PacketStamp.AtEnqueue(record, Ledger.PathState, Ledger.Why));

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
            now = Math.Max(now, us);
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
            var read = LootIntake.ReadChat(true, [item], text, "thing", null);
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
        Assert.NotEqual((byte)LinkVerdict.Linked, o.PktVerdict);
        Assert.Null(o.DefeatBy);
        Assert.Null(o.DmgOther);
        Assert.Null(o.FirstTouch);
        Assert.Null(o.OutsiderTouched);
        Assert.Null(o.LootKillChainNumber);
        Assert.Null(o.ChainNumber);
        Assert.Null(o.EncounterGapUs);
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
                case 'C' when chat: rig.Chat(e.Us, e.A, e.B); break;
            }
        }
        rig.Finish();
        return rig;
    }

    private static (uint Zone, Ev[] Events) Recorded(int visit) =>
        visit switch { 0 => (Southern, SouthernFront), 1 => (Zadnor, Zadnor1), _ => (Zadnor, Zadnor2) };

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
    public void EveryRecordedRowSurvivesOnceWithOrWithoutChatAndTicks(int visit, bool chat, bool ticks)
    {
        var (zone, events) = Recorded(visit);
        var queue = Replay(zone, events, chat, ticks).Queue;
        // A skirmish reward row beside exactly one skirmish end is credited to it; everything else stays unknown.
        Assert.All(queue, o =>
        {
            if (o.LootSource == (byte)LootSource.Skirmish)
            {
                Assert.NotNull(o.FateRewardId);
                Assert.Null(o.DefeatTrackId);
                Assert.Null(o.PktOwnerSeq);
            }
            else
                NotKnown(o);
        });
        var records = queue.Where(r => r.NoticeRow.HasValue).OrderBy(r => r.NoticeOrdinal).ToList();
        var rows = events.Where(e => e.Kind == 'L').ToArray();
        Assert.Equal(rows.Length, records.Count);
        if (!chat) Assert.Equal(records.Count, queue.Count);
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var item = row.A == 4576 ? row.C : row.B;
            Assert.Equal((row.Us / 1000, item, row.A),
                (records[i].ObservedAtMs, records[i].GameId!.Value, records[i].NoticeRow!.Value));
        }
        // The recording build's own records: no cluster, and every other item with the same total.
        var before = events.Where(e => e.Kind == 'C').ToList();
        Assert.DoesNotContain(before, e => e.A == Cluster);
        Assert.Equal(before.GroupBy(e => e.A).ToDictionary(g => g.Key, g => g.Sum(e => (long)e.B)).OrderBy(p => p.Key),
            records.Where(r => r.GameId != Cluster).GroupBy(r => r.GameId!.Value)
                .ToDictionary(g => g.Key, g => g.Sum(r => (long)r.Quantity!.Value)).OrderBy(p => p.Key));
    }

    // ---- rows and zones ----

    [Theory]
    [InlineData(Southern, true)]
    [InlineData(Zadnor, false)]
    public void DifferentRelicIdsKeepRowAndLineSeparateInEitherOrder(uint zone, bool chatFirst)
    {
        var rig = new Rig(zone) { Journal = [new QuestStep(69506, 2)] };
        if (chatFirst) rig.Chat(Second, KeyItem, 3);
        else rig.Row(Second, 1233, KeyItem, 3);
        rig.Journal[0] = new QuestStep(69507, 2);
        if (chatFirst) rig.Row(Second + Ms, 1233, KeyItem, 3);
        else Assert.Equal(LootIntake.ChatOutcome.Taken, rig.Chat(Second + Ms, KeyItem, 3));
        rig.Journal = [];
        var records = rig.Finish();
        var record = Assert.Single(records, r => r.NoticeRow.HasValue);
        var line = Assert.Single(records, r => !r.NoticeRow.HasValue);
        Assert.Equal(chatFirst ? 69506u : 69507u, Assert.Single(line.ActiveRelicQuests!));
        Assert.Equal(chatFirst ? 69507u : 69506u, Assert.Single(record.ActiveRelicQuests!));
        Assert.Equal(chatFirst ? 1001L : 1000L, record.ObservedAtMs);
        Assert.Equal(KeyItem, record.GameId);
        Assert.Equal(3u, record.Quantity);
        Assert.Empty(rig.Counted);
    }

    [Fact]
    public void MatchingRelicIdsSuppressTheLineRegardlessOfOrderStepsOrDuplicates()
    {
        var rig = new Rig { Journal = [new(69507, 2), new(69506, 4)] };
        rig.Row(Second, 1232, Fragment);
        rig.Journal = [new(69506, 5), new(69507, 3), new(69506, 5)];
        Assert.Equal(LootIntake.ChatOutcome.Taken, rig.Chat(Second + Ms, Fragment));
        var row = One(rig);
        Assert.Equal(1232u, row.NoticeRow);
        Assert.Equal(new uint[] { 69507, 69506 }, row.ActiveRelicQuests);
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, true, 1)]
    [InlineData(false, true, 2)]
    [InlineData(true, false, 2)]
    public void UnknownRelicIdsOnlyMatchAnotherUnknown(bool rowKnown, bool lineKnown, int expectedCount)
    {
        var rig = new Rig { Journal = rowKnown ? [] : null };
        rig.Row(Second, 1232, Fragment);
        rig.Journal = lineKnown ? [] : null;
        Assert.Equal(LootIntake.ChatOutcome.Taken, rig.Chat(Second + Ms, Fragment));
        Assert.Equal(expectedCount, rig.Finish().Count);
    }

    [Theory]
    [InlineData("You obtain a loathsome memory of the dying.", 1)]
    [InlineData("You obtain 3 raw emotions.", 3)]
    public void LinkedKeyItemChatKeepsTheFullIdAndQuantity(string text, uint quantity)
    {
        var result = LootIntake.ReadChat(true, [KeyItem], text, null, null);
        Assert.Equal(new LootIntake.ChatResult(LootIntake.ChatOutcome.Taken, KeyItem, quantity), result);
        Assert.Equal(LootIntake.ChatOutcome.Refused, LootIntake.ReadChat(true, [], text, null, null).Outcome);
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
        Assert.Equal(LootIntake.ChatOutcome.Taken, rig.Chat(Second + 4 * Ms, KeyItem));
        rig.Row(Second + 5 * Ms, 1232, ordinary);

        var records = rig.Finish();
        Assert.Equal(2, records.Count(r => r.NoticeRow.HasValue));
        var key = records.Single(r => r.GameId == KeyItem);
        Assert.Equal(award, key.PktSeq);
        NotKnown(key);
        NotKnown(records.Single(r => r.GameId == ordinary));
        Assert.Equal((ordinary, 1u), Assert.Single(rig.Counted));
    }

    [Fact]
    public void TheClusterRowIsQuantityFirstAndKnownOnlyToThisRoute()
    {
        Assert.Equal((Cluster, (uint?)3), BozjaPickups.Loot(4576, i => i == 0 ? 3 : (int)Cluster)!.Value);
        Assert.Equal((Fragment, (uint?)2), BozjaPickups.Loot(1233, i => i == 0 ? (int)Fragment : 2)!.Value);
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
            Assert.Equal(field, BozjaPickups.Reads(zone, 6));
            Assert.Equal(field, BozjaPickups.Reads(zone, 517));
            Assert.Equal(field, BozjaPickups.Reads(zone, 2357));
            Assert.False(BozjaPickups.Reads(zone, 109));
        }
    }

    // ---- an enemy ----

    [Theory]
    [InlineData(Southern, 1u)]
    [InlineData(Zadnor, 2u)]
    [InlineData(Southern, 3u)]
    [InlineData(Zadnor, 0u)]
    public void LoneDeathOfAnySideCannotExcludeRemoteAward(uint zone, uint killer)
    {
        var rig = new Rig(zone);
        var death = rig.Packet(5 * Second, 0x40000007, 6, killer);
        var award = rig.Award(5 * Second + 100, 4576, Cluster, 3);
        rig.Row(5 * Second + 10 * Ms, 4576, Cluster, 3);
        var record = One(rig);
        Assert.Equal((Cluster, 3u, 4576u), (record.GameId!.Value, record.Quantity!.Value, record.NoticeRow!.Value));
        Assert.Equal(award, record.PktSeq);
        Assert.Equal(death, Assert.Single(record.PktCandidates!));
        NotKnown(record);
    }

    [Fact]
    public void ReusedEntityAndSameTickReverseOrderStayAnonymousAndBounded()
    {
        var rig = new Rig();
        rig.Award(Second, 1232, Fragment, 1);
        for (var i = 0; i < 10; i++) rig.Death(Second, 7);
        rig.Row(Second, 1232, Fragment);
        var record = One(rig);
        NotKnown(record);
        Assert.Null(record.PktSeq);
        Assert.Null(record.PktOrderDeathSeq);
        Assert.Equal(8, record.PktCandidates!.Length);
        Assert.Equal(8, record.PktCandidateTicksUs!.Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void GapReversalFreezeOrForcedSendDropsThePacketDecision(int interruption)
    {
        var rig = new Rig();
        rig.Death(Second, 7);
        rig.Award(Second + Ms, 1232, Fragment, 1);
        rig.Row(Second + 2 * Ms, 1232, Fragment);
        switch (interruption)
        {
            case 0: rig.Gap(); break;
            case 1: rig.Death(Second, 8); break;
            case 2: rig.Tick(2 * Second); break;
            case 3: rig.Stop(Second + 3 * Ms); break;
        }
        var record = One(rig);
        NotKnown(record);
        Assert.Null(record.PktSeq);
        Assert.Null(record.PktCandidates);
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
        var record = One(rig);
        NotKnown(record);
        Assert.Null(record.PktCandidates);
        Assert.Null(record.PktSeq);
    }

    [Fact]
    public void StallBetweenAwardAndRowDoesNotStampTheAward()
    {
        var rig = new Rig();
        rig.Award(Second, 1232, Fragment, 1);
        rig.Row(Second + 300 * Ms, 1232, Fragment);
        var record = One(rig);
        NotKnown(record);
        Assert.Null(record.PktSeq);
    }

    [Fact]
    public void PacketAndBagMoveAloneCannotCreateAReceipt()
    {
        var rig = new Rig();
        rig.Award(Second, 1232, Fragment, 1);
        rig.Ledger.NoteInventoryDelta((int)Fragment, -1, Second + Ms);
        rig.Ledger.NoteInventoryDelta((int)Fragment, 1, Second + 2 * Ms);
        Assert.Empty(rig.Finish());
        Assert.Empty(rig.Counted);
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
        NotKnown(record);
        Assert.True(record.PktAmbiguous);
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
        NotKnown(records[1]);
        Assert.Single(records[1].PktCandidates!);
    }

    // ---- competing awards ----

    [Fact]
    public void ReversedRowsWithDifferentAmountsKeepOnlyTheirOwnCandidates()
    {
        var rig = new Rig();
        var first = rig.Death(5 * Second, 1);
        rig.Award(5 * Second + 100, 1233, Fragment, 2);
        var second = rig.Death(5 * Second + 200 * Ms, 2);
        rig.Award(5 * Second + 200 * Ms + 100, 1233, Fragment, 3);
        // The rows come in the other order.
        rig.Row(5 * Second + 210 * Ms, 1233, Fragment, 3);
        rig.Row(5 * Second + 211 * Ms, 1233, Fragment, 2);
        var records = rig.Finish();
        Assert.All(records, NotKnown);
        Assert.Equal(second, Assert.Single(records.Single(r => r.Quantity == 3).PktCandidates!));
        Assert.Equal(first, Assert.Single(records.Single(r => r.Quantity == 2).PktCandidates!));
    }

    [Fact]
    public void EqualPickupsKeepPacketOrderEvenWhenRowsShareATick()
    {
        var rig = new Rig();
        var first = rig.Death(5 * Second, 1);
        var firstAward = rig.Award(5 * Second + 100, 4576, Cluster, 1);
        var second = rig.Death(5 * Second + 200 * Ms, 2);
        var secondAward = rig.Award(5 * Second + 200 * Ms + 100, 4576, Cluster, 1);
        rig.Row(5 * Second + 210 * Ms, 4576, Cluster);
        rig.Row(5 * Second + 210 * Ms, 4576, Cluster);
        Assert.Equal(2, rig.Finish().Count);
        Assert.Equal(new long?[] { firstAward, secondAward }, rig.Queue.Select(r => r.PktSeq));
        Assert.Equal(new long?[] { first, second }, rig.Queue.Select(r => r.PktOrderDeathSeq));
        Assert.All(rig.Queue, r =>
        {
            NotKnown(r);
            Assert.False(r.PktAmbiguous);
            Assert.Equal(r.PktOrderDeathSeq, Assert.Single(r.PktCandidates!));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASharedAwardRequiresTheWholeGroupToPair(bool extraRow)
    {
        var rig = new Rig();
        var first = rig.Award(Second, 1233, Fragment, 2);
        rig.Row(Second + 10 * Ms, 1233, Fragment, 2);
        var second = rig.Award(Second + 200 * Ms, 1233, Fragment, 2);
        rig.Row(Second + 210 * Ms, 1233, Fragment, 2);
        // Only the second award can reach this extra row. The middle row connects both awards.
        rig.Tick(Second + 400 * Ms);
        if (extraRow) rig.Row(Second + 550 * Ms, 1233, Fragment, 2);
        var records = rig.Finish();
        if (extraRow)
        {
            Assert.Equal(3, records.Count);
            Assert.All(records, r =>
            {
                Assert.Null(r.PktSeq);
                Assert.Equal((byte)PacketPathWhy.PairedAmbiguous, r.PacketPathWhy);
            });
        }
        else
            Assert.Equal(new long?[] { first, second }, records.Select(r => r.PktSeq));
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
        Assert.All(rig.Queue, r =>
        {
            NotKnown(r);
            Assert.Null(r.PktSeq);
            Assert.Null(r.PktOrderDeathSeq);
            Assert.True(r.PktAmbiguous);
            Assert.Equal((byte)PacketPath.Degraded, r.PacketPath);
            Assert.Equal((byte)PacketPathWhy.PairedAmbiguous, r.PacketPathWhy);
        });
    }

    [Theory]
    [InlineData(0u, 1, 0u)]
    [InlineData(1u, 0, 0u)]
    [InlineData(1u, 1, 1000000u)]
    public void MissingAmountsAndNormalizedVariantsCannotSelectAnAward(uint packetAmount, int rowAmount, uint offset)
    {
        var rig = new Rig();
        rig.Award(Second, 1233, Fragment + offset, packetAmount);
        rig.RawRow(Second + Ms, 1233, (int)Fragment, rowAmount);
        var record = One(rig);
        NotKnown(record);
        Assert.Null(record.PktSeq);
        Assert.True(record.PktAmbiguous);
        if (rowAmount == 0)
        {
            Assert.Null(record.Quantity);
            Assert.Empty(rig.Counted);
        }
    }

    [Theory]
    [InlineData(false, false, 50)]
    [InlineData(true, false, 50)]
    [InlineData(true, true, 50)]
    [InlineData(true, false, 250)]
    [InlineData(true, false, 251)]
    public void EngagementEndCannotIdentifyAwardEvenWithStart(bool start, bool death, int delay)
    {
        var rig = new Rig();
        if (start) rig.Engagement(Second, 541);
        if (death) rig.Death(9 * Second - 10 * Ms, 3);
        rig.Engagement(9 * Second, 0);
        rig.Award(9 * Second + delay * Ms, 1233, Fragment, 2);
        rig.Row(9 * Second + (delay + 5) * Ms, 1233, Fragment, 2);
        NotKnown(One(rig));
    }

    [Fact]
    public void InterruptedOrConflictingEngagementNeverSurvivesAsLootContext()
    {
        var rig = new Rig();
        rig.Engagement(Second, 541);
        rig.Gap();
        rig.Engagement(2 * Second, 542);
        rig.Engagement(3 * Second, 0);
        rig.Award(3 * Second + Ms, 1232, Fragment, 1);
        rig.Row(3 * Second + 2 * Ms, 1232, Fragment);
        NotKnown(One(rig));
    }

    [Theory]
    [InlineData(5200, true)]
    [InlineData(4800, true)]
    [InlineData(5300, false)]
    [InlineData(4700, false)]
    public void NearbySkirmishMayBeDifferentAndIsOnlyADiagnostic(long endMs, bool inSpan)
    {
        var rig = new Rig();
        if (endMs < 5000) rig.Skirmish(endMs * Ms, 1730);
        rig.Row(5 * Second, 2071, Lockbox);
        if (endMs > 5000) rig.Skirmish(endMs * Ms, 1730);
        var record = One(rig);
        Assert.Equal(inSpan, record.PktFateIds != null);
        if (inSpan)
        {
            // One distinct skirmish end beside the row credits the reward to that skirmish, never to an enemy.
            Assert.Equal(1730u, Assert.Single(record.PktFateIds!));
            Assert.Equal(LootSource.Skirmish, Source(record));
            Assert.Equal(1730u, record.FateRewardId);
            Assert.Null(record.DefeatTrackId);
        }
        else
            NotKnown(record);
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
    public void AZeroEndAndRepeatedEndCannotIdentifyASkirmish()
    {
        var rig = new Rig();
        rig.Skirmish(Second, 0);
        rig.Skirmish(Second + Ms, 71);
        rig.Skirmish(Second + 2 * Ms, 71);
        rig.Row(Second + 3 * Ms, 2071, Lockbox);
        var record = One(rig);
        NotKnown(record);
        Assert.Equal(new uint[] { 0, 71, 71 }, record.PktFateIds);
        Assert.False(FateRewardTracker.IsRewardLoot(record));
    }

    // ---- the chat line first ----

    [Theory]
    [InlineData(2)]
    [InlineData(900)]
    [InlineData(2900)]
    public void UnknownLineQuantityCannotReplaceOrCountANumericRow(long laterMs)
    {
        var rig = new Rig();
        Assert.Equal(LootIntake.ChatOutcome.Taken, rig.Chat(5 * Second, Fragment, null));
        rig.Death(5 * Second + laterMs * Ms - 200, 7);
        rig.Award(5 * Second + laterMs * Ms - 100, 1233, Fragment, 3);
        rig.Row(5 * Second + laterMs * Ms, 1233, Fragment, 3);
        var records = rig.Finish();
        Assert.Null(Assert.Single(records, r => r.NoticeRow == null).Quantity);
        var row = Assert.Single(records, r => r.NoticeRow == 1233);
        Assert.Equal(3u, row.Quantity);
        Assert.Equal((Fragment, 3u), Assert.Single(rig.Counted));
        Assert.All(records, NotKnown);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IdenticalRowsKeepBothJournalsAndAmbiguousLineStaysSeparate(bool chatFirst)
    {
        var rig = new Rig { Journal = [] };
        if (chatFirst) rig.Chat(Second, Fragment);
        rig.Row(Second + Ms, 1232, Fragment);
        rig.Journal = null;
        rig.Row(Second + 2 * Ms, 1232, Fragment);
        if (!chatFirst) rig.Chat(Second + 3 * Ms, Fragment);
        var records = rig.Finish();
        Assert.Single(records, r => !r.NoticeRow.HasValue);
        var rows = records.Where(r => r.NoticeRow.HasValue).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Empty(rows[0].ActiveRelicQuests!);
        Assert.Null(rows[1].ActiveRelicQuests);
        Assert.Equal(2, rig.Counted.Count);
    }

    [Fact]
    public void LocalSourceGateAppliesToInitialsAndTranslatedLines()
    {
        foreach (var english in new[] { true, false })
        {
            var text = english ? "1. 2. obtains 3 things." : "3 objets";
            foreach (var own in new[] { true, false })
            {
                var line = LootIntake.ReadChat(own, [Fragment], text, null, "11 22");
                Assert.Equal(own ? LootIntake.ChatOutcome.Taken : LootIntake.ChatOutcome.Refused, line.Outcome);
            }
        }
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
            else Assert.Equal(LootIntake.ChatOutcome.Taken, rig.Chat(15 * Second + Ms, Fragment));
            Assert.Equal(1232u, One(rig).NoticeRow);
        }
    }

    [Fact]
    public void OnlyNumericReceiptsCountForTheInventoryCheck()
    {
        var rig = new Rig();
        rig.Row(5 * Second, 1233, Fragment, 2);
        rig.Chat(5 * Second + 5 * Ms, Fragment, 2);
        rig.Chat(7 * Second, Lockbox, null);
        rig.Row(7 * Second + 5 * Ms, 1233, Lockbox, 3);
        rig.Chat(8 * Second, 33771);
        Assert.Equal(2, rig.Finish().Count(r => r.NoticeRow.HasValue));
        Assert.Equal([(Fragment, 2L), (Lockbox, 3L)],
            rig.Counted.GroupBy(c => c.Item).Select(g => (g.Key, g.Sum(c => (long)c.Quantity))));
    }

    [Fact]
    public void ChatOnlyEvidenceHasNoRowAndDoesNotCountAsANumericPickup()
    {
        var rig = new Rig();
        rig.Death(5 * Second, 7);
        rig.Chat(5 * Second + 10 * Ms, Fragment);
        var line = One(rig);
        NotKnown(line);
        Assert.Empty(rig.Counted);
        Assert.False(FateRewardTracker.IsRewardLoot(line));
        var wire = JsonSerializer.SerializeToElement(line, ObservationJson.Options);
        Assert.False(wire.TryGetProperty("noticeRow", out _));
        Assert.Equal(Fragment, wire.GetProperty("gameId").GetUInt32());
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
        NotKnown(Assert.Single(rig.Queue));
        // A late line cannot supply metadata to a new row or suppress it.
        Assert.Equal(LootIntake.ChatOutcome.Taken, rig.Chat(5 * Second + 40 * Ms, Fragment));
        rig.Row(5 * Second + 60 * Ms, 2071, Lockbox);
        // The same item again is a new pickup, and evidence from before the toggle is gone.
        rig.Row(5 * Second + 70 * Ms, 1232, Fragment);
        var records = rig.Finish();
        Assert.Equal(3, records.Count(r => r.NoticeRow.HasValue));
        Assert.All(records, NotKnown);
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
    public void LeavingTheZoneSendsOnlyTheOldReceiptAndSeparatesEvidence()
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
        Assert.Equal(Visit, rig.Queue[0].VisitId);
        Assert.Null(rig.Queue[0].PktSeq);
        Assert.Null(rig.Queue[0].DmgOwn);
        NotKnown(rig.Queue[1]); // its span was not over
        // The new visit keeps the evidence that came before its first tick.
        rig.Death(6 * Second, 9);
        rig.Award(6 * Second + 100, 1232, Fragment, 1);
        rig.Row(6 * Second + 10 * Ms, 1232, Fragment);
        Assert.Equal(3, rig.Finish().Count);
        Assert.Equal(NextVisit, rig.Queue[2].VisitId);
        Assert.All(rig.Queue, NotKnown);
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
    public void ALedgerGapAtEnqueueLeavesOnlyTheReceipt()
    {
        var rig = new Rig();
        rig.Death(5 * Second, 7);
        rig.Award(5 * Second + 100, 1232, Fragment, 1);
        rig.Row(5 * Second + 10 * Ms, 1232, Fragment);
        rig.Ledger.MarkGap("test");
        var record = One(rig);
        NotKnown(record);
        Assert.Null(record.PktCandidates);
        Assert.Null(record.PktSeq);
        Assert.Equal((byte)0, record.PacketPath);
    }

    // ---- wire ----

    [Fact]
    public void EnqueueRemovesUnsupportedOwnershipAndDependentFieldsTogether()
    {
        var dirty = new Observation
        {
            Kind = ObservationKind.Loot, TerritoryId = Zadnor, GameId = Fragment,
            DefeatTrackId = Visit, DefeatBy = 1, LootSource = 1, PktOwnerSeq = 42, PktVerdict = 1,
            EncounterId = 26, FateRewardId = 71, DmgOwn = 100, ChainNumber = 4, LootKillChainNumber = 4,
            OutsiderTouched = false, FirstTouch = 1
        };
        foreach (var path in new[] { PacketPath.On, PacketPath.Off })
        {
            var record = PacketStamp.AtEnqueue(dirty, path, PacketPathWhy.Gap);
            NotKnown(record);
            var json = JsonSerializer.SerializeToElement(record, ObservationJson.Options);
            Assert.Equal(0, json.GetProperty("lootSource").GetInt32());
            Assert.False(json.TryGetProperty("encounterId", out _));
        }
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

    // 24 Dec 2026, 00:53:34 to 00:53:47: the same item five times by a party member's kills far away. The third came while a
    // teleport inside the zone showed its loading screen.
    private static readonly long[] TeleportAwards = [0, 3_630 * Ms, 4_052 * Ms, 8_921 * Ms, 12_881 * Ms];

    private static List<Observation> Teleport(bool heardWhileLoading)
    {
        var rig = new Rig();
        for (var i = 0; i < TeleportAwards.Length; i++)
        {
            var us = 20 * Second + TeleportAwards[i];
            rig.Run(us);
            if (i == 2 && !heardWhileLoading)
            {
                rig.Gap();
                continue;
            }
            rig.Award(us, 1232, 30890, 1);
            rig.Row(us + 5 * Ms, 1232, 30890);
        }
        return rig.Finish();
    }

    [Fact]
    public void ARewardWhileTheScreenLoadsIsKeptAndTakesNothingFromItsNeighbours()
    {
        var kept = Teleport(heardWhileLoading: true);
        Assert.Equal(5, kept.Count);
        Assert.All(kept, o =>
        {
            Assert.NotNull(o.PktSeq);
            NotKnown(o);
        });
        Assert.Equal(5, kept.Select(o => o.PktSeq).Distinct().Count());
    }

    // What was stored that night, up to capture revision 60: one missing, the one before and the one after without their packet.
    [Fact]
    public void ARewardThatIsNotHeardCostsBothNeighboursTheirPacket() =>
        Assert.Equal([true, false, false, true], Teleport(heardWhileLoading: false).Select(o => o.PktSeq != null));
}
