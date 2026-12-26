using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Occult Crescent payouts and award order. Ticks, rows, items, amounts and FATE ids are numbers recorded in South Horn on
/// 21 and 22 Dec 2026. Actor ids, tracks and visits are fixtures.
/// </summary>
public sealed partial class OccultPayTests
{
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);
    private static readonly Guid Track = new(2, 0, 0, new byte[8]);
    private const uint Me = 0x10000001, Enemy = 0x40000001, Silver = 45043, Gold = 45044, Tomestone = 48, Paste = 50059;

    private sealed class Rig
    {
        public readonly PacketLedger Ledger = new();
        public readonly LootIntake Intake = new(new LootPairing());
        public readonly DropLinker Linker = new();
        public readonly FateRewardTracker Tracker = new();
        public readonly List<Observation> Sent = [];
        public readonly CofferWait Waits = new();
        private readonly uint zone;
        private long seq, ordinal;
        public ulong? Coffer { get; init; }
        public float CofferDistance { get; init; } = 2f;
        public uint CofferBase { get; init; }
        public uint? FateCandidate { get; init; }
        /// <summary>More field coffers around, by their distance from the player along x.</summary>
        public Dictionary<ulong, float> MoreCoffers { get; } = [];
        /// <summary>Where strangers stand, along the same line.</summary>
        public List<float> Strangers { get; } = [];
        private CoffersInReach InReach => CoffersInReach.At(default,
            MoreCoffers.Concat(Coffer is { } id && CofferBase == 0 ? new[] { KeyValuePair.Create(id, CofferDistance) } : [])
                .Select(c => (c.Key, new System.Numerics.Vector3(c.Value, 0, 0))),
            Strangers.Select(x => new System.Numerics.Vector3(x, 0, 0)));
        /// <summary>The base id of the objects around, by entity id.</summary>
        public Dictionary<uint, uint> Objects { get; } = [];

        public Rig(uint zone = ForayZones.SouthHorn)
        {
            this.zone = zone;
            Ledger.EnsureScope(Visit, zone, 1);
        }

        public long Packet(long us, uint category, uint a1, uint a2 = 0, uint a3 = 0, uint entity = Me,
            HitProof proof = HitProof.NotAsked)
        {
            Ledger.Add(++seq, us, entity, category, a1, a2, a3, 0, 0, 0, proof);
            return seq;
        }

        private Observation Basis(long us, uint? row) => new()
        {
            VisitId = Visit, TerritoryId = zone, ObservedAtMs = us / 1000, NoticeMonoMs = us / 1000,
            NoticeOrdinal = ++ordinal, NoticeRow = row
        };

        public long NextSeq() => ++seq;

        /// <param name="by">Whose use message comes with it: his own for his coffer unless said otherwise.</param>
        public void Opening(long us, uint entity, bool? by = null, bool message = true)
        {
            Assert.True(PacketLedger.IsOpening(413, 16, 32));
            Ledger.NoteOpening(++seq, us, entity);
            if (message) Use(us + 250, entity, by ?? entity == Coffer);
        }

        public void Use(long us, uint entity, bool own = true)
        {
            Assert.True(PacketLedger.IsUse(3, 0, 21));
            Ledger.NoteUse(us, entity, own);
        }

        public void Defeat(long us, Guid? track = null, ObjectCategory by = ObjectCategory.Self)
        {
            Ledger.AddNotice(++seq, 557, us, []);
            var record = Basis(us, 557) with { Kind = ObservationKind.SelfDefeat, DefeatBy = (byte)by };
            Linker.Defeat(PacketStamp.ForNotice(record, Ledger.PairDefeat(us), Ledger.PathState, Ledger.Why, Ledger), 21,
                (d, _, _, _) => d with { EnemyTrackId = track ?? Track, EnemyMatch = (byte)EnemyMatch.ActorDeath }, Send);
        }

        public LootIntake.RowResult? Row(long us, uint row, params int[] p)
        {
            if (PacketLedger.AcceptsNotice(row, ForayZones.IsEureka(zone), ForayZones.IsOccultCrescent(zone)))
                Ledger.AddNotice(++seq, row, us, p);
            var read = Intake.Row(Visit, row, i => i < p.Length ? p[i] : null, zone, us / 1000);
            if (read is { Record: true } loot)
            {
                var record = PacketLootRecords.StampOccultRow(Basis(us, row) with
                {
                    Kind = ObservationKind.Loot, GameId = loot.ItemId, Quantity = loot.Quantity
                }, row, (int)loot.ItemId, us, Ledger);
                record = PacketLootRecords.StampOccultCoffer(record, InReach, Linker.HasOwnDefeatCandidate(record));
                uint? BaseOf(uint entity) => Objects.TryGetValue(entity, out var id) ? id
                    : entity == Coffer && CofferBase != 0 ? CofferBase : null;
                var reach = InReach;
                void Answer(Observation pot) =>
                    Linker.Loot(PacketLootRecords.StampFieldCoffer(pot, reach, Ledger), FateCandidate, Send);
                var atRow = PacketLootRecords.StampPotCoffer(record, Ledger, BaseOf);
                if (!Waits.Hold(record, atRow, Ledger, BaseOf, us, Answer))
                    Answer(atRow);
            }
            else if (read is { ChatOrdinal: { } chat } late)
                Assert.True(Linker.RevisePickup(Visit, chat, row, late.ItemId, late.Quantity,
                    held => PacketLootRecords.StampOccultRow(held, row, (int)late.ItemId, us, Ledger)));
            return read;
        }

        public void Chat(long us, uint item, uint quantity)
        {
            var read = Intake.Chat(Visit, true, [item], $"You obtain {quantity} things.", "thing", null, us / 1000);
            if (read.Outcome != LootIntake.ChatOutcome.Taken)
                return;
            var record = Basis(us, null) with { Kind = ObservationKind.Loot, GameId = item, Quantity = quantity };
            Linker.Loot(record, null, Send);
            Intake.NoteChatRecord(Visit, item, quantity, record.NoticeOrdinal!.Value);
        }

        public void Send(Observation record)
        {
            if (record.Kind == ObservationKind.Loot)
                record = PacketLootRecords.Finalize(record, Ledger, Tracker);
            record = PacketLootRecords.LevelExp(record, Ledger);
            Sent.Add(PacketStamp.AtEnqueue(record, Ledger.PathState, Ledger.Why));
        }

        public Observation[] Finish(long us)
        {
            Waits.Tick(us + PacketLedger.UseUs, Visit, Ledger);
            Linker.Tick(us / 1000 + OccultRewards.EncounterSpanMs + 1, (d, _, _, _) => d, Send);
            return Sent.Where(o => o.Kind == ObservationKind.Loot).ToArray();
        }
    }

    [Fact]
    public void KillGoldTakesTheAwardNumberAndTheKill()
    {
        var rig = new Rig();
        var death = rig.Packet(137991247993, 6, Me, Me, entity: Enemy);
        rig.Packet(137991248098, 12, 3, 8000);
        var award = rig.Packet(137991248378, 517, 4592, 7, Gold);
        rig.Defeat(137991252097);
        rig.Row(137991252285, 4592, 7, 45044, 0, 0, 0);
        var gold = Assert.Single(rig.Finish(137991252285));
        Assert.Equal((Gold, 7u, 4592u), (gold.GameId!.Value, gold.Quantity!.Value, gold.NoticeRow!.Value));
        Assert.Equal((award, 137991248378), (gold.PktSeq!.Value, gold.PktTickUs!.Value));
        Assert.Equal(death, gold.PktOwnerSeq);
        Assert.Equal(death, gold.PktOrderDeathSeq);
        Assert.Equal((byte)LootSource.Enemy, gold.LootSource);
        Assert.Equal(Track, gold.DefeatTrackId);
    }

    [Fact]
    public void FateSilverIsOnePickupAndNeverPartOfTheFateRecord()
    {
        var rig = new Rig();
        // FATE 1964: its last enemy fell 1.3 s earlier, so a kill inside the 5 s window must not take the payout.
        rig.Packet(778452752, 6, 0x10000002, 0x10000002, entity: Enemy);
        rig.Defeat(778457985);
        rig.Tracker.NoteEnd(new Observation
        {
            Kind = ObservationKind.FateEnded, VisitId = Visit, TerritoryId = ForayZones.SouthHorn,
            ObservedAtMs = 778983, GameId = 1964, Outcome = FateOutcome.Success
        }, null, true, null, null, 3);
        rig.Packet(779640442, 2353, 1964, 7);
        rig.Packet(779717856, 2357, 1964);
        var award = rig.Packet(779718207, 517, 4592, 70, Silver);
        rig.Packet(779718297, 2353, 1964, 10);
        rig.Row(779726827, 4592, 70, 45043, 0, 0, 0);
        var silver = Assert.Single(rig.Finish(779726827));
        Assert.Equal((Silver, 70u), (silver.GameId!.Value, silver.Quantity!.Value));
        Assert.Equal(award, silver.PktSeq);
        Assert.Equal((byte)LootSource.Skirmish, silver.LootSource);
        Assert.Equal(1964u, silver.FateRewardId);
        Assert.Null(silver.DefeatTrackId);

        var fates = new List<Observation>();
        rig.Tracker.Tick(900_000, fates.Add);
        Assert.Empty(Assert.Single(fates).ReceivedItems!);
    }

    [Fact]
    public void FateSilverIsKnownBeforeTheFateEndPacket()
    {
        var rig = new Rig();
        // FATE 1971: the end packet came 69 ms after the row.
        rig.Packet(1713577494, 2353, 1971, 7);
        rig.Packet(1713577834, 517, 4592, 70, Silver);
        rig.Row(1713581532, 4592, 70, 45043, 0, 0, 0);
        rig.Packet(1713650513, 2357, 1971);
        var silver = Assert.Single(rig.Finish(1713650513));
        Assert.Equal((byte)LootSource.Skirmish, silver.LootSource);
        Assert.Equal(1971u, silver.FateRewardId);
    }

    [Fact]
    public void AKillJustBeforeAFatePayoutDoesNotOwnIt()
    {
        var rig = new Rig();
        rig.Packet(1713500000, 6, Me, Me, entity: Enemy);
        rig.Defeat(1713504000);
        rig.Packet(1713577494, 2353, 1971, 7);
        rig.Packet(1713577834, 517, 4592, 70, Silver);
        rig.Row(1713581532, 4592, 70, 45043, 0, 0, 0);
        var silver = Assert.Single(rig.Finish(1713581532));
        Assert.Equal((byte)LinkVerdict.GroupedDeathAndFate, silver.PktVerdict);
        Assert.Equal((byte)LootSource.NotKnown, silver.LootSource);
        Assert.Null(silver.DefeatTrackId);
    }

    [Fact]
    public void EngagementPayoutKeepsEveryLineOnce()
    {
        var rig = new Rig();
        var tomestones = rig.Packet(1269945912, 517, 2164, 20, Tomestone);
        rig.Packet(1269945954, 517, 2175, 49);
        var silver = rig.Packet(1269946038, 517, 4592, 200, Silver);
        var paste = rig.Packet(1269946105, 517, 1233, Paste, 5);
        rig.Row(1269958728, 2164, 20, 48, 0, 0, 0);
        Assert.Null(rig.Row(1269958730, 2175, 49, 0, 0, 0, 0));
        rig.Row(1269958757, 4592, 200, 45043, 0, 0, 0);
        rig.Row(1269958759, 1233, 50059, 5, 0, 0, 0);
        rig.Chat(1269983338, Paste, 5);
        rig.Linker.NoteEncounterEnd(Visit, 33, 1270100, true);
        var loot = rig.Finish(1269958759);
        Assert.Equal(new (uint?, uint?, long?)[] { (Tomestone, 20, tomestones), (Silver, 200, silver), (Paste, 5, paste) },
            loot.Select(o => (o.GameId, o.Quantity, o.PktSeq)));
        Assert.All(loot, o => Assert.Equal((byte)LootSource.CriticalEngagement, o.LootSource));
        Assert.All(loot, o => Assert.Equal(33u, o.EncounterId));
    }

    [Fact]
    public void AnEngagementPayoutNeverTakesANearbyKill()
    {
        var rig = new Rig();
        rig.Packet(1266945912, 6, Me, Me, entity: Enemy);
        rig.Defeat(1266950000);
        rig.Packet(1269946038, 517, 4592, 200, Silver);
        rig.Row(1269958757, 4592, 200, 45043, 0, 0, 0);
        var silver = Assert.Single(rig.Finish(1269958757));
        Assert.Equal((byte)LootSource.NotKnown, silver.LootSource);
        Assert.Null(silver.DefeatTrackId);
        Assert.Equal(1, silver.ExpLinkCandidates);
    }

    // Recorded 8, 21 and 22 Dec: engagement, its silver award packet and the ms until its end was seen.
    public static TheoryData<uint, long, int> RecordedEngagementPayouts => new()
    {
        { 35, 2477761368, 390 }, { 34, 1269946038, 986 }, { 36, 2548066609, 32 }, { 38, 1314132127, 112 }, { 37, 2031154959, 61 }
    };

    [Theory]
    [MemberData(nameof(RecordedEngagementPayouts))]
    public void EveryRecordedEngagementPayoutFindsItsEngagement(uint id, long us, int endAfterMs)
    {
        // A kill 2 s earlier is a fixture. The silver of the same payout proves that it gave neither.
        var rig = new Rig();
        rig.Packet(us - 2_000_000, 6, Me, Me, entity: Enemy);
        rig.Defeat(us - 1_996_000);
        Exp(rig, us - 3_745, 480); // recorded with every event payout
        rig.Packet(us, 517, 4592, 200, Silver);
        rig.Packet(us + 67, 517, 1233, Paste, 5);
        rig.Row(us + 12_719, 4592, 200, 45043, 0, 0, 0);
        rig.Row(us + 12_721, 1233, 50059, 5, 0, 0, 0);
        rig.Linker.Tick(us / 1000 + 300, (d, _, _, _) => d, rig.Send);
        Assert.DoesNotContain(rig.Sent, o => o.Kind == ObservationKind.Loot);
        rig.Linker.NoteEncounterEnd(Visit, id, us / 1000 + endAfterMs, true);
        var loot = rig.Finish(us + 12_721);
        Assert.Equal(2, loot.Length);
        Assert.All(loot, o => Assert.Equal((byte)LootSource.CriticalEngagement, o.LootSource));
        Assert.All(loot, o => Assert.Equal(id, o.EncounterId));
        Assert.All(loot, o => Assert.Null(o.DefeatTrackId));
    }

    [Theory]
    [InlineData(0, 33u, true)]
    [InlineData(2, 33u, true)]
    [InlineData(2, 0u, false)]
    public void SeveralKillsDoNotHideAnEngagementPayout(int kills, uint other, bool known)
    {
        var rig = new Rig();
        for (var i = 0; i < kills; i++)
        {
            rig.Packet(1267000000 + i * 200_000, 6, Me, Me, entity: Enemy + (uint)i);
            rig.Defeat(1267004000 + i * 200_000);
        }
        Exp(rig, 1269942293, 480); // recorded with every event payout
        rig.Packet(1269946038, 517, 4592, 200, Silver);
        rig.Row(1269958757, 4592, 200, 45043, 0, 0, 0);
        rig.Linker.NoteEncounterEnd(Visit, 33, 1270932, true);
        if (other == 0)
            rig.Linker.NoteEncounterEnd(Visit, 34, 1269000, true);
        var silver = Assert.Single(rig.Finish(1269958757));
        Assert.Equal((byte)(known ? LootSource.CriticalEngagement : LootSource.NotKnown), silver.LootSource);
        Assert.Equal(known ? 33u : null, silver.EncounterId);
    }

    [Fact]
    public void AnAwardedItemNextToAKillStaysOpenWithoutAPayout()
    {
        var rig = new Rig();
        rig.Packet(1267000000, 6, Me, Me, entity: Enemy);
        rig.Defeat(1267004000);
        rig.Packet(1269946105, 517, 1233, Paste, 5);
        rig.Row(1269958759, 1233, 50059, 5);
        rig.Linker.NoteEncounterEnd(Visit, 34, 1270932, true);
        var paste = Assert.Single(rig.Finish(1269958759));
        Assert.Equal((byte)LootSource.NotKnown, paste.LootSource);
        Assert.Null(paste.DefeatTrackId);
    }

    [Fact]
    public void AFateEndInTheWiderSpanLeavesTheAwardOpen()
    {
        // The FATE's own packet is missing here, so only its table end 1.1 s before the award tells of it.
        var rig = new Rig();
        rig.Linker.NoteFateEnd(Visit, 1964, 1268858);
        rig.Packet(1269946038, 517, 4592, 70, Silver);
        rig.Row(1269958757, 4592, 70, 45043, 0, 0, 0);
        rig.Linker.NoteEncounterEnd(Visit, 34, 1270932, true);
        var silver = Assert.Single(rig.Finish(1269958757));
        Assert.Equal((byte)LootSource.NotKnown, silver.LootSource);
        Assert.Null(silver.EncounterId);
    }

    [Fact]
    public void KillGoldNeverGoesToAnEngagement()
    {
        var rig = new Rig();
        rig.Packet(137991248378, 517, 4592, 7, Gold);
        rig.Row(137991252285, 4592, 7, 45044, 0, 0, 0);
        rig.Linker.NoteEncounterEnd(Visit, 33, 137991352, true);
        var gold = Assert.Single(rig.Finish(137991252285));
        Assert.Equal((byte)LootSource.NotKnown, gold.LootSource);
        Assert.Null(gold.EncounterId);
    }

    [Fact]
    public void AnItemAwardedByAFateBelongsToTheFateAndItsRecord()
    {
        // The FATE packets are FATE 1964's. The item award beside them is assumed: none is recorded.
        var rig = new Rig();
        rig.Tracker.NoteEnd(new Observation
        {
            Kind = ObservationKind.FateEnded, VisitId = Visit, TerritoryId = ForayZones.SouthHorn,
            ObservedAtMs = 778983, GameId = 1964, Outcome = FateOutcome.Success
        }, null, true, null, null, 3);
        rig.Packet(779640442, 2353, 1964, 7);
        Exp(rig, 779718112, 160); // recorded with every event payout
        rig.Packet(779718250, 517, 1232, 47738);
        rig.Row(779726830, 1232, 47738, 0);
        var item = Assert.Single(rig.Finish(779726830));
        Assert.Equal((byte)LootSource.Skirmish, item.LootSource);
        Assert.Equal(1964u, item.FateRewardId);
        var fates = new List<Observation>();
        rig.Tracker.Tick(900_000, fates.Add);
        Assert.Equal([47738, 1, 1], Assert.Single(Assert.Single(fates).ReceivedItems!));
    }

    // Recorded 21 and 22 Dec: item, row tick and the object ID of the coffer that was the current target.
    [Theory]
    [InlineData(8143, 819796003, 1073765485)]
    [InlineData(13716, 868690989, 1073765546)]
    [InlineData(41772, 868691051, 1073765546)]
    [InlineData(44111, 868691053, 1073765546)]
    [InlineData(26787, 2180249057, 1073765512)]
    [InlineData(8143, 2589485258, 1073765509)]
    [InlineData(8143, 2653602448, 1073765504)]
    public void ARecordedCofferItemNamesItsCoffer(int item, long us, ulong coffer)
    {
        var rig = new Rig { Coffer = coffer };
        // The last recorded kill was 35 s or more before each of these.
        rig.Packet(us - 35_004_000, 6, Me, Me, entity: Enemy);
        rig.Defeat(us - 35_000_000);
        rig.Row(us, 1232, item, 0);
        var loot = Assert.Single(rig.Finish(us));
        Assert.Equal((byte)LootSource.Coffer, loot.LootSource);
        Assert.Equal(coffer, loot.ObjectId);
        Assert.Null(loot.DefeatTrackId);
        Assert.False(FateRewardTracker.IsRewardLoot(loot));
    }

    [Theory]
    [InlineData(4592u, 7, (int)Gold, true)]
    [InlineData(1232u, 8143, 0, true)]
    [InlineData(1232u, 8143, 0, false)] // opened, but no longer targeted
    public void APickupWithoutAnAwardRightAfterAKillStaysOpen(uint row, int first, int second, bool targeted)
    {
        // Either a coffer's pickup or a kill's whose award packet was missed without a gap being noticed.
        var rig = new Rig { Coffer = targeted ? 1073765485 : null };
        rig.Packet(818_000_000, 6, Me, Me, entity: Enemy);
        rig.Defeat(818_004_000);
        rig.Row(819_796_003, row, first, second);
        var loot = Assert.Single(rig.Finish(819_796_003));
        Assert.Equal((byte)LootSource.NotKnown, loot.LootSource);
        Assert.Null(loot.ObjectId);
    }

    [Theory]
    [InlineData(10.1f, false, false)]
    [InlineData(2f, true, false)]
    [InlineData(2f, false, true)]
    public void ACofferNeedsReachNoAwardAndAnUnbrokenPacketPath(float distance, bool award, bool gap)
    {
        var rig = new Rig { Coffer = 1073765485, CofferDistance = distance };
        if (award)
            rig.Packet(819790000, 517, 1232, 8143);
        if (gap)
            rig.Ledger.MarkGap("thread");
        rig.Row(819796003, 1232, 8143, 0);
        var loot = Assert.Single(rig.Finish(819796003));
        Assert.Equal((byte)LootSource.NotKnown, loot.LootSource);
        Assert.Null(loot.ObjectId);
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn)]
    [InlineData(ForayZones.EurekaPagos)]
    public void GilIsNeverNamedAsACoffers(uint zone)
    {
        var gil = PacketLootRecords.StampOccultCoffer(new Observation
        {
            Kind = ObservationKind.Loot, TerritoryId = zone, GameId = FieldworkRows.GilItemId, Quantity = 30_000, NoticeRow = 1258
        }, CoffersInReach.At(default, [(1073765485, default)], []), false);
        Assert.Null(gil.LootSource);
    }

    [Fact]
    public void ACofferPickupNoLongerTargetedIsNotAnEngagementsOrAFates()
    {
        foreach (var fate in new[] { false, true })
        {
            var rig = new Rig();
            rig.Row(819_796_003, 1232, 8143, 0);
            if (fate)
                rig.Linker.NoteFateEnd(Visit, 1964, 819_850);
            else
                rig.Linker.NoteEncounterEnd(Visit, 33, 819_850, true);
            Assert.Equal((byte)LootSource.NotKnown, Assert.Single(rig.Finish(819_796_003)).LootSource);
        }
    }

    [Fact]
    public void APartyKillWithoutItsNoticeKeepsTheItemFromAnEngagement()
    {
        var rig = new Rig();
        rig.Packet(1_000_000, 6, 0x10000002, 0x10000002, entity: Enemy);
        rig.Packet(1_005_000, 517, 1232, 47738);
        rig.Row(1_010_000, 1232, 47738, 0);
        rig.Linker.NoteEncounterEnd(Visit, 33, 1_100, true);
        var item = Assert.Single(rig.Finish(1_010_000));
        Assert.Equal((byte)LootSource.NotKnown, item.LootSource);
        Assert.Null(item.EncounterId);
    }

    // The North's gold obol. Its row number is taken from the South: no North payout row is recorded.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NorthGoldGoesToItsKillAndNeverToAnEngagement(bool kill)
    {
        var rig = new Rig(ForayZones.NorthHorn);
        if (kill)
        {
            rig.Packet(1_000_000, 6, Me, Me, entity: Enemy);
            rig.Defeat(1_004_000);
        }
        rig.Packet(1_050_000, 517, 4592, 12, 51976);
        rig.Row(1_055_000, 4592, 12, 51976, 0, 0, 0);
        rig.Linker.NoteEncounterEnd(Visit, 57, 1_100, true);
        var gold = Assert.Single(rig.Finish(1_055_000));
        Assert.Equal((byte)(kill ? LootSource.Enemy : LootSource.NotKnown), gold.LootSource);
        Assert.Null(gold.EncounterId);
    }

    [Fact]
    public void AKillOwnsNoSilverEvenWhenItsDeathIsTheOnlyOneInFront()
    {
        var rig = new Rig();
        rig.Packet(1_000_000, 6, Me, Me, entity: Enemy);
        rig.Defeat(1_004_000);
        rig.Packet(1_050_000, 517, 4592, 200, Silver);
        rig.Row(1_055_000, 4592, 200, (int)Silver, 0, 0, 0);
        rig.Linker.NoteEncounterEnd(Visit, 33, 1_100, true);
        var silver = Assert.Single(rig.Finish(1_055_000));
        Assert.Equal((byte)LootSource.NotKnown, silver.LootSource);
        Assert.Null(silver.DefeatTrackId);
    }

    [Theory]
    [InlineData(false, 1_100)]
    [InlineData(false, 1_900)]
    [InlineData(true, 0)]
    public void AFateAndAnotherEventEndingTogetherLeaveThePayoutOpen(bool secondFate, long engagementEndMs)
    {
        var rig = new Rig();
        rig.Packet(1_000_000, 2353, 1964, 7);
        if (secondFate)
        {
            rig.Packet(1_020_000, 2353, 1968, 7);
            rig.Linker.NoteFateEnd(Visit, 1964, 1_040); // only one of the two ends has reached the table
        }
        rig.Packet(1_050_000, 517, 1233, Paste, 5);
        rig.Row(1_060_000, 1233, (int)Paste, 5);
        rig.Packet(1_050_100, 517, 4592, 200, Silver);
        rig.Row(1_060_100, 4592, 200, (int)Silver, 0, 0, 0);
        if (!secondFate)
            rig.Linker.NoteEncounterEnd(Visit, 33, engagementEndMs, true);
        var loot = rig.Finish(1_060_100);
        Assert.Equal(2, loot.Length);
        Assert.All(loot, o => Assert.Equal((byte)LootSource.NotKnown, o.LootSource));
        Assert.All(loot, o => Assert.Null(o.FateRewardId));
    }

    [Fact]
    public void AnotherFateSeenEndingAfterTheAwardLeavesItOpen()
    {
        var rig = new Rig();
        rig.Packet(950_000, 2357, 1964);
        rig.Packet(1_000_000, 517, 4592, 70, Silver);
        rig.Row(1_005_000, 4592, 70, (int)Silver, 0, 0, 0);
        rig.Linker.NoteFateEnd(Visit, 1964, 950);
        rig.Linker.NoteFateEnd(Visit, 1968, 1_020);
        Assert.Equal((byte)LootSource.NotKnown, Assert.Single(rig.Finish(1_005_000)).LootSource);
    }

    [Fact]
    public void SeveralKillsDoNotHideAFatePayout()
    {
        // The packets are FATE 1964's. The two kills are a fixture.
        var rig = new Rig();
        foreach (var at in new[] { 776_000_000L, 776_200_000L })
        {
            rig.Packet(at, 6, Me, Me, entity: Enemy + (uint)(at / 200_000 % 7));
            rig.Defeat(at + 4_000);
        }
        rig.Packet(779640442, 2353, 1964, 7);
        Exp(rig, 779718112, 160); // recorded with every event payout
        rig.Packet(779718207, 517, 4592, 70, Silver);
        rig.Row(779726827, 4592, 70, 45043, 0, 0, 0);
        var silver = Assert.Single(rig.Finish(779726827));
        Assert.Equal(((byte)LootSource.Skirmish, 1964u), (silver.LootSource!.Value, silver.FateRewardId!.Value));
    }

    [Fact]
    public void ADifferentDeathThanTheKnownKillsLeavesTheItemOpen()
    {
        var rig = new Rig();
        rig.Packet(1_000_000, 6, Me, Me, entity: Enemy);
        rig.Defeat(1_004_000);
        rig.Packet(3_000_000, 6, 0x10000002, 0x10000002, entity: Enemy + 1); // a party kill without its notice
        rig.Packet(3_005_000, 517, 1232, 47738);
        rig.Row(3_010_000, 1232, 47738, 0);
        var item = Assert.Single(rig.Finish(3_010_000));
        Assert.Equal((byte)LootSource.NotKnown, item.LootSource);
        Assert.Null(item.DefeatTrackId);
    }

    [Fact]
    public void GoldOfTheSecondOfTwoQuickKillsGoesToThatKill()
    {
        // Recorded 19 Dec 2026: two own kills 2.4 s apart, 8 and 7 gold.
        var first = new Guid(3, 0, 0, new byte[8]);
        var second = new Guid(4, 0, 0, new byte[8]);
        var rig = new Rig();
        rig.Packet(138180581646, 6, Me, Me, entity: Enemy);
        rig.Packet(138180582361, 517, 4592, 8, Gold); // fixture tick, the row's is recorded
        rig.Defeat(138180585381, first);
        rig.Row(138180585543, 4592, 8, (int)Gold, 0, 0, 0);
        var death = rig.Packet(138183025555, 6, Me, Me, entity: Enemy + 1);
        rig.Packet(138183026270, 517, 4592, 7, Gold);
        rig.Defeat(138183029758, second);
        rig.Row(138183029935, 4592, 7, (int)Gold, 0, 0, 0);
        var gold = rig.Finish(138183029935);
        Assert.Equal(2, gold.Length);
        Assert.All(gold, o => Assert.Equal((byte)LootSource.Enemy, o.LootSource));
        Assert.Equal(first, gold.Single(o => o.Quantity == 8).DefeatTrackId);
        var last = gold.Single(o => o.Quantity == 7);
        Assert.Equal((second, death), (last.DefeatTrackId!.Value, last.PktOwnerSeq!.Value));
    }

    // Recorded 23 Dec 2026: a field coffer opened 1.4 s and 70 ms after two strangers' kills some 50 yalms away.
    [Theory]
    [InlineData((byte)ObjectCategory.OtherPlayer, true)]
    [InlineData((byte)ObjectCategory.Party, false)]
    [InlineData((byte)ObjectCategory.Self, false)]
    public void OnlyAnOwnOrPartyKillStandsAgainstACoffer(byte by, bool coffer)
    {
        var rig = new Rig { Coffer = 1073742972, CofferDistance = 1.2f };
        rig.Packet(1002043648, 6, 0x10000002, 0x10000002, entity: Enemy);
        rig.Defeat(1002048957, by: ObjectCategory.OtherPlayer);
        rig.Packet(1003416578, 6, 0x10000003, 0x10000003, entity: Enemy + 1);
        rig.Defeat(1003424863, by: (ObjectCategory)by);
        rig.Row(1003494000, 1232, 48157, 0);
        var item = Assert.Single(rig.Finish(1003494000));
        Assert.Equal((byte)(coffer ? LootSource.Coffer : LootSource.NotKnown), item.LootSource);
        Assert.Equal(coffer ? 1073742972UL : null, item.ObjectId);
        Assert.Null(item.DefeatTrackId);
    }

    [Fact]
    public void AStrangersKillWithAnAwardIsNeverACoffers()
    {
        var rig = new Rig { Coffer = 1073742972 };
        rig.Packet(1_000_000, 6, 0x10000002, 0x10000002, entity: Enemy);
        rig.Defeat(1_004_000, by: ObjectCategory.OtherPlayer);
        rig.Packet(1_000_500, 517, 4592, 7, Gold);
        rig.Row(1_005_000, 4592, 7, (int)Gold, 0, 0, 0);
        Assert.Equal((byte)LootSource.Enemy, Assert.Single(rig.Finish(1_005_000)).LootSource);
    }

    // Recorded 22 Dec 2026: an engagement's paste came 778 ms after a kill. Every recorded kill gold came within 1 ms of its
    // death. Here the engagement's own payout lines and end are left out.
    [Fact]
    public void AnAwardWithNoDeathInFrontIsNotTheLastKills()
    {
        var rig = new Rig();
        rig.Packet(1313361676, 6, Me, Me, entity: Enemy);
        rig.Defeat(1313365676);
        rig.Packet(1314139676, 517, 1233, Paste, 5);
        rig.Row(1314155813, 1233, (int)Paste, 5);
        var paste = Assert.Single(rig.Finish(1314155813));
        Assert.Equal((byte)LootSource.NotKnown, paste.LootSource);
        Assert.Null(paste.DefeatTrackId);
    }

    [Fact]
    public void AnItemAfterTwoDeathsAtOnceIsNotGivenToTheOnlyKillWithANotice()
    {
        var rig = new Rig();
        rig.Packet(1_000_000, 6, Me, Me, entity: Enemy);
        rig.Packet(1_000_200, 6, 0x10000002, 0x10000002, entity: Enemy + 1);
        rig.Defeat(1_004_000);
        rig.Packet(1_005_000, 517, 1232, 47738);
        rig.Row(1_009_000, 1232, 47738, 0);
        var item = Assert.Single(rig.Finish(1_009_000));
        Assert.Equal((byte)LootSource.NotKnown, item.LootSource);
        Assert.Null(item.DefeatTrackId);
    }

    [Fact]
    public void GoldAfterTwoDeathsAtOnceStaysOpen()
    {
        var rig = new Rig();
        rig.Packet(1_000_000, 6, Me, Me, entity: Enemy);
        rig.Packet(1_000_200, 6, Me, Me, entity: Enemy + 1);
        rig.Defeat(1_004_000);
        rig.Defeat(1_004_100, new Guid(4, 0, 0, new byte[8]));
        rig.Packet(1_005_000, 517, 4592, 7, Gold);
        rig.Row(1_009_000, 4592, 7, (int)Gold, 0, 0, 0);
        var gold = Assert.Single(rig.Finish(1_009_000));
        Assert.Equal((byte)LootSource.NotKnown, gold.LootSource);
        Assert.Null(gold.DefeatTrackId);
        Assert.Equal(2, gold.ExpLinkCandidates);
    }

    [Fact]
    public void AnUnawardedRowAfterItsChatLineIsNotTheKills()
    {
        var rig = new Rig { Coffer = 1073765485 };
        rig.Packet(817_000_000, 6, Me, Me, entity: Enemy);
        rig.Defeat(817_004_000);
        rig.Chat(818_990_000, 8143, 1);
        rig.Row(819_000_000, 1232, 8143, 0);
        Assert.Equal((byte)LootSource.NotKnown, Assert.Single(rig.Finish(819_000_000)).LootSource);
    }

    [Fact]
    public void ClosingThePluginKeepsAWaitingPayoutWithoutASource()
    {
        var rig = new Rig();
        rig.Packet(1269946038, 517, 4592, 200, Silver);
        rig.Row(1269958757, 4592, 200, 45043, 0, 0, 0);
        rig.Linker.FlushLoot(rig.Send);
        var silver = Assert.Single(rig.Sent);
        Assert.Equal((200u, (byte)LootSource.NotKnown), (silver.Quantity!.Value, silver.LootSource!.Value));
        Assert.Single(rig.Finish(1269958757)); // sent once
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn, true, false, false, false)] // an awarded item came from a kill or an event
    [InlineData(ForayZones.SouthHorn, false, false, false, true)]
    [InlineData(ForayZones.SouthHorn, false, true, false, false)]
    [InlineData(ForayZones.SouthHorn, false, true, true, true)]
    [InlineData(ForayZones.EurekaPagos, true, false, false, true)]
    public void OnlyWhatACofferCanGiveIsListedAsItsContents(uint zone, bool award, bool payout, bool named, bool listed) =>
        Assert.Equal(listed, PacketLootRecords.CanBeCofferContents(new Observation
        {
            TerritoryId = zone, PktSeq = award ? 5 : null, LootSource = named ? (byte)LootSource.Coffer : null
        }, payout));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ARowAfterItsChatLineAddsTheNumber(int kills)
    {
        var rig = new Rig();
        for (var i = 0; i < kills; i++)
        {
            rig.Packet(1_299_000 - (kills - 1 - i) * 200_000, 6, Me, Me, entity: Enemy + (uint)i);
            rig.Defeat(1_299_400 - (kills - 1 - i) * 200_000);
        }
        var award = rig.Packet(1_300_000, 517, 1233, Paste, 5);
        rig.Chat(1_305_000, Paste, 5);
        rig.Row(1_310_000, 1233, 50059, 5);
        var paste = Assert.Single(rig.Finish(1_310_000));
        Assert.Equal(1233u, paste.NoticeRow);
        Assert.Equal(award, paste.PktSeq);
        Assert.Equal(kills, paste.ExpLinkCandidates);
        Assert.Equal((byte)(kills == 1 ? LootSource.Enemy : LootSource.NotKnown), paste.LootSource);
    }

    [Fact]
    public void ACofferItemHasNoAwardNumber()
    {
        var rig = new Rig();
        rig.Row(819796003, 1232, 8143, 0);
        var item = Assert.Single(rig.Finish(819796003));
        Assert.Null(item.PktSeq);
        Assert.Equal((byte)PacketPath.Degraded, item.PacketPath);
        Assert.Equal((byte)PacketPathWhy.Unpaired, item.PacketPathWhy);
    }

    [Fact]
    public void ALostPacketPathClearsTheNumberButKeepsThePayout()
    {
        var rig = new Rig();
        rig.Packet(1269946038, 517, 4592, 200, Silver);
        rig.Row(1269958757, 4592, 200, 45043, 0, 0, 0);
        rig.Ledger.MarkGap("thread");
        var silver = Assert.Single(rig.Finish(1269958757));
        Assert.Equal((Silver, 200u), (silver.GameId!.Value, silver.Quantity!.Value));
        Assert.Null(silver.PktSeq);
    }

    [Theory]
    [InlineData(ForayZones.EurekaPagos)]
    [InlineData(ForayZones.BozjanSouthernFront)]
    [InlineData(ForayZones.Zadnor)]
    [InlineData(ForayZones.DelubrumReginae)]
    public void OtherZonesStillIgnoreThePayoutRows(uint zone)
    {
        var rig = new Rig(zone);
        foreach (var row in new uint[] { 4592, 4593, 2164, 2165 })
        {
            Assert.False(PacketLedger.AcceptsNotice(row, true));
            Assert.False(PacketLedger.AcceptsNotice(row, false));
            var packet = rig.Packet(1_000_000 + row, 517, row, 70, 28);
            Assert.Null(rig.Ledger.LinkOf(packet));
            Assert.Null(rig.Row(1_010_000 + row, row, 70, 28));
            Assert.Null(LogNotices.Loot(row, i => i == 0 ? 70 : 28));
            Assert.Null(BozjaPickups.Loot(row, i => i == 0 ? 70 : 28));
        }
        Assert.DoesNotContain(rig.Ledger.Entries, e => e.NoticeRow != null || e.OccultPay);
        Assert.Empty(rig.Finish(2_000_000));
    }

    [Fact]
    public void EngagementExpAndCapLinesAreNotItems()
    {
        Assert.All(new uint[] { 10952, 10953, 2175 }, row =>
        {
            Assert.True(LogNotices.IsOccultNoticeRow(row));
            Assert.False(LogNotices.IsOccultPayRow(row));
            Assert.Null(new LootIntake(new LootPairing()).Row(Visit, row, _ => 480, ForayZones.SouthHorn, 1));
        });
    }
}
