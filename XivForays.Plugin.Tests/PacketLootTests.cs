using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using static XivForays.Plugin.Tests.LootPacketReplayData;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Job 1508P: language-free loot capture. Drives the real core (LogNotices, LootIntake, LootPairing, PacketLedger,
/// PacketLootRecords, DropLinker, FateRewardTracker) over numbers-only replays and synthetic scenes. The plugin module only
/// supplies the game values to the same calls.
/// </summary>
public class PacketLootTests
{
    private static readonly Guid Visit = Guid.Parse("4463f91b-5bd4-4d59-8830-261375699a11");
    private const long Base = 1_793_940_205_000;
    private const string Own = "First Last";

    /// <summary>One play session fed in packet order, the way the plugin module feeds the core.</summary>
    private sealed class Rig
    {
        private readonly bool chat, rows;
        public Rig(bool chat = true, bool rows = true) { this.chat = chat; this.rows = rows; }
        public readonly PacketLedger Ledger = new();
        public readonly LootPairing Pairing = new();
        public readonly DropLinker Linker = new();
        public readonly List<Observation> Records = [];
        public readonly Dictionary<long, long> DeathSeqByOrdinal = [];
        public readonly List<long> AwardSeqs = [];
        public readonly List<(long Ms, long Seq, uint Row, uint Item)> Awards = [];
        public readonly List<(long Ms, long Seq, uint Ordinal)> Deaths = [];
        private LootIntake? intake;
        private readonly List<Observation> pending = [];
        private long seq = 100;
        private long settledAt;

        public LootIntake IntakeOf => intake ??= new LootIntake(Pairing);
        private static long Tick(long ms) => ms * 1000;

        private void Step(long ms)
        {
            Final(ms);
            if (ms - settledAt >= 1000)
            {
                settledAt = ms;
                Ledger.Settle(Tick(ms));
            }
        }

        public long Death(long ms, uint ordinal)
        {
            Step(ms);
            var s = ++seq;
            Ledger.Add(s, Tick(ms), ordinal, 6, 2, 0, 0, 0, 0, 0);
            Deaths.Add((ms, s, ordinal));
            return s;
        }

        public long Award(long ms, uint category, uint row, uint item, uint qty)
        {
            Step(ms);
            var s = ++seq;
            if (category == 517)
            {
                Ledger.Add(s, Tick(ms), 0, 517, row, item, qty, 0, 0, 0);
                Awards.Add((ms, s, row, item));
            }
            else
                Ledger.Add(s, Tick(ms), 0, 109, 0x80040001, 1, item, qty, 0, 0);
            return s;
        }

        public long FateEnd(long ms, uint fate)
        {
            Step(ms);
            var s = ++seq;
            Ledger.Add(s, Tick(ms), 0, 2357, fate, 0, 0, 0, 0, 0);
            return s;
        }

        public void Gap(long ms)
        {
            Step(ms);
            Ledger.Reset("gap");
        }

        /// <summary>A LogMessage row: the ledger first, then the loot decision, as OnLogMessage does.</summary>
        public Observation? Row(long ms, uint row, uint p0, uint p1, bool eureka = true)
        {
            Step(ms);
            int? Param(int i) => i == 0 ? (int)p0 : i == 1 ? (int)p1 : null;
            var s = ++seq;
            if (PacketLedger.AcceptsNotice(row))
                Ledger.AddNotice(s, row, Tick(ms), [(int)p0, (int)p1]);
            if (!rows || IntakeOf.Row(Visit, row, Param, eureka, ms) is not { } result || !result.Record)
                return null;
            return Record(ms, result.ItemId, result.Quantity, row, Tick(ms), (int)p0);
        }

        public Observation? Chat(long ms, uint item, uint qty, bool local = true, string? text = null, bool english = true)
        {
            Step(ms);
            if (!chat)
                return null;
            text ??= qty == 1 ? "You obtain a thing." : $"You obtain {qty} things.";
            var found = IntakeOf.Chat(Visit, local, [item], text, "thing", english, Own, ms);
            if (found.Outcome != LootIntake.ChatOutcome.Taken)
                return null;
            return Record(ms, found.ItemId, found.Quantity ?? 1, null, null, 0);
        }

        private Observation Record(long ms, uint item, uint qty, uint? row, long? rowTick, int itemParam)
        {
            var record = new Observation
            {
                Kind = ObservationKind.Loot, VisitId = Visit, TerritoryId = 763, ObservedAtMs = Base + ms,
                NoticeMonoMs = ms, GameId = item, Quantity = qty, NoticeRow = row
            };
            Ledger.NoteLoot((int)item, (int)qty, Tick(ms));
            if (row is { } r && rowTick is { } t && LogNotices.IsPacketLootRow(r))
                record = PacketLootRecords.StampRow(record, r, itemParam, t, Ledger);
            Observation? emitted = null;
            Linker.Loot(record, null, o => emitted = o);
            pending.Add(emitted!);
            return emitted!;
        }

        public Guid? Track(Observation r) =>
            r.PktOwnerSeq is { } s && Ledger.DeathOf(s) is { } d ? new Guid((int)d.Entity, 0, 0, new byte[8]) : null;

        private void Final(long ms)
        {
            foreach (var record in pending.Where(r => ms - r.NoticeMonoMs > BurstContext.WindowMs).ToArray())
            {
                pending.Remove(record);
                Records.Add(PacketLootRecords.AtEmit(record, Ledger, Track));
            }
        }

        public List<Observation> Finish()
        {
            Final(long.MaxValue / 4);
            return Records;
        }
    }

    private static Dictionary<uint, long> Units(IEnumerable<Observation> records) =>
        records.GroupBy(r => r.GameId!.Value).ToDictionary(g => g.Key, g => g.Sum(r => (long)(r.Quantity ?? 1)));

    // ---- replays ----

    private static (Rig Rig, Dictionary<uint, long> Expected) Replay(Ev[] events, bool chat)
    {
        var rig = new Rig();
        var expected = new List<Observation>();
        foreach (var e in events)
        {
            switch (e.Kind)
            {
                case K.Gap: rig.Gap(e.Ms); break;
                case K.Death: rig.Death(e.Ms, e.A); break;
                case K.Award: rig.Award(e.Ms, e.A, e.B, e.C, (uint)e.D); break;
                case K.FateEnd: rig.FateEnd(e.Ms, e.A); break;
                case K.Log: rig.Row(e.Ms, e.A, e.B, e.C); break;
                case K.Row: rig.Row(e.Ms, e.C, e.B, 0); break; // gil rows: quantity in the first parameter
                case K.Chat:
                    expected.Add(new Observation { GameId = e.A, Quantity = e.B });
                    if (chat) rig.Chat(e.Ms, e.A, e.B);
                    break;
            }
        }
        return (rig, Units(expected));
    }

    private static Dictionary<uint, long> Gil(Ev[] events) =>
        events.Where(e => e.Kind == K.Row).GroupBy(_ => 1u).ToDictionary(g => g.Key, g => g.Sum(e => (long)e.B));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void RowsAndChatGiveTheChatUnitsPerItemWithoutDoubleCounts(int session)
    {
        var events = session == 1 ? Session1 : Session2;
        var (rig, expected) = Replay(events, chat: true);
        var records = rig.Finish();
        Assert.True(records.Count > 100);
        var itemUnits = Units(records.Where(r => r.GameId != 1));
        Assert.Equal(expected.Where(p => p.Key != 1).OrderBy(p => p.Key), itemUnits.OrderBy(p => p.Key));
        // Every record is one pickup: as many records as chat lines (the data pairs each row with its line).
        Assert.Equal(events.Count(e => e.Kind == K.Chat), records.Count(r => r.GameId != 1));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void RowsAloneGiveTheSameUnitsWithoutAnyChatLine(int session)
    {
        var events = session == 1 ? Session1 : Session2;
        var (withChat, expected) = Replay(events, chat: true);
        var (rowsOnly, _) = Replay(events, chat: false);
        var units = Units(rowsOnly.Finish().Where(r => r.GameId != 1));
        Assert.Equal(expected.Where(p => p.Key != 1).OrderBy(p => p.Key), units.OrderBy(p => p.Key));
        Assert.Equal(Units(withChat.Finish().Where(r => r.GameId != 1)).OrderBy(p => p.Key), units.OrderBy(p => p.Key));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AoeAwardsWithSeveralDeathsAreGroupedWithEveryCandidateAndTheOrderOwner(int session)
    {
        var events = session == 1 ? Session1 : Session2;
        var rig = new Rig();
        var order = new List<(long Ms, bool Death, long Seq, uint Ordinal)>();
        var grouped = 0;
        foreach (var e in events)
        {
            switch (e.Kind)
            {
                case K.Gap: rig.Gap(e.Ms); order.Clear(); break;
                case K.Death: order.Add((e.Ms, true, rig.Death(e.Ms, e.A), e.A)); break;
                case K.Award when e.A == 517 && e.B is 1232 or 1233:
                    var s = rig.Award(e.Ms, e.A, e.B, e.C, (uint)e.D);
                    var span = order.Where(o => o.Death && o.Ms <= e.Ms && e.Ms - o.Ms <= 150).ToArray();
                    var link = rig.Ledger.LinkOf(s);
                    if (link == null) break; // trimmed
                    if (span.Length >= 2)
                    {
                        Assert.Equal(LinkVerdict.GroupedSeveralDeaths, link.Verdict);
                        Assert.Null(link.OwnerDeathSeq);
                        Assert.Equal(span.Select(d => d.Seq).Take(8).OrderBy(x => x), link.CandidateDeathSeqs.OrderBy(x => x));
                        Assert.Equal(order.Last(o => o.Death).Seq, link.OrderDeathSeq);
                        grouped++;
                    }
                    else if (span.Length == 1 && link.Verdict == LinkVerdict.Linked)
                        Assert.Equal(link.OwnerDeathSeq, link.OrderDeathSeq);
                    order.Add((e.Ms, false, s, 0));
                    break;
                case K.Award: rig.Award(e.Ms, e.A, e.B, e.C, (uint)e.D); break;
                case K.FateEnd: rig.FateEnd(e.Ms, e.A); break;
            }
        }
        Assert.True(grouped >= (session == 1 ? 20 : 6), $"checked {grouped} grouped awards");
    }

    [Fact]
    public void AoeSyntheticOrderOwners()
    {
        // D D S: the award follows death B directly.
        var a = new Rig();
        a.Death(1000, 1); var b = a.Death(1010, 2);
        var s = a.Award(1020, 517, 1232, 21801, 0);
        Assert.Equal(b, a.Ledger.LinkOf(s)!.OrderDeathSeq);
        Assert.Equal(LinkVerdict.GroupedSeveralDeaths, a.Ledger.LinkOf(s)!.Verdict);
        // D S D S: first award follows A, second follows B (both deaths are in the second award's span).
        var r = new Rig();
        var da = r.Death(1000, 1);
        var s1 = r.Award(1010, 517, 1232, 21801, 0);
        var db = r.Death(1020, 2);
        var s2 = r.Award(1030, 517, 1232, 21801, 0);
        Assert.Equal(da, r.Ledger.LinkOf(s1)!.OrderDeathSeq);
        Assert.Equal(LinkVerdict.Linked, r.Ledger.LinkOf(s1)!.Verdict);
        Assert.Equal(db, r.Ledger.LinkOf(s2)!.OrderDeathSeq);
        Assert.Equal(LinkVerdict.GroupedSeveralDeaths, r.Ledger.LinkOf(s2)!.Verdict);
        Assert.Equal([da, db], r.Ledger.LinkOf(s2)!.CandidateDeathSeqs);
    }

    // ---- no chat, other languages, abbreviated names ----

    [Fact]
    public void GermanChatLineIsRefusedAndTheRowStillGivesOneRecord()
    {
        var rig = new Rig();
        Assert.Null(rig.Chat(1000, 21801, 2, text: "Du erhältst 2 Protokristalle.", english: true));
        Assert.NotNull(rig.Row(1001, 1233, 21801, 2));
        Assert.Single(rig.Finish());
        Assert.Equal(2u, rig.Records[0].Quantity);
    }

    [Fact]
    public void NoChatAtAllGivesOneRecordFromTheRow()
    {
        var rig = new Rig();
        Assert.NotNull(rig.Row(1000, 1232, 21801, 0));
        var record = Assert.Single(rig.Finish());
        Assert.Equal(1u, record.Quantity);
        Assert.Equal(1232u, record.NoticeRow);
    }

    [Fact]
    public void AbbreviatedNameLineWithoutTheLocalTagIsRefusedAndTheRowGivesOne()
    {
        var rig = new Rig();
        Assert.Null(rig.Chat(1000, 21801, 1, local: false, text: "F. L. obtains a thing."));
        Assert.NotNull(rig.Row(1002, 1232, 21801, 0));
        Assert.Single(rig.Finish());
    }

    // ---- double counts ----

    [Fact]
    public void RowThenChatIsOneRecord()
    {
        var rig = new Rig();
        Assert.NotNull(rig.Row(1000, 1232, 21801, 0));
        Assert.Null(rig.Chat(1030, 21801, 1));
        Assert.Single(rig.Finish());
    }

    [Fact]
    public void ChatOutcomeIsExplicitEvenWhenAnExpiredTokenIsPruned()
    {
        var pairing = new LootPairing();
        var intake = new LootIntake(pairing);
        var visit = Guid.NewGuid();
        // A stale row token of another item, which the next call prunes (more than TokenMs old).
        Assert.True(pairing.Records(LootPairing.Route.Structured, visit, 99, 1, 0));
        Assert.Equal(1, pairing.Count);
        // A refused line (party member) after the token expired: the count drops, the outcome must still be Refused.
        var refused = intake.Chat(visit, false, [21801], "x obtains a thing.", "thing", true, "Own Name", LootPairing.TokenMs + 500);
        Assert.Equal(LootIntake.ChatOutcome.Refused, refused.Outcome);
        // Prune through a taken line, and a row-then-chat pair is Paired.
        Assert.True(intake.Row(visit, 1232, i => i == 0 ? 21801 : 0, true, 10_000) is { Record: true });
        var paired = intake.Chat(visit, true, [21801], "You obtain a thing.", "thing", true, "Own Name", 10_030);
        Assert.Equal(LootIntake.ChatOutcome.Paired, paired.Outcome);
        var taken = intake.Chat(visit, true, [21802], "You obtain a thing.", "thing", true, "Own Name", 20_000);
        Assert.Equal(LootIntake.ChatOutcome.Taken, taken.Outcome);
    }

    [Fact]
    public void ChatThenRowIsOneRecord()
    {
        var rig = new Rig();
        Assert.NotNull(rig.Chat(1000, 21801, 1));
        Assert.Null(rig.Row(1030, 1232, 21801, 0));
        Assert.Single(rig.Finish());
    }

    [Fact]
    public void TwoRealDropsOfTheSameItemAndQuantityTwoHundredMsApartAreTwo()
    {
        var rig = new Rig();
        Assert.NotNull(rig.Row(1000, 1233, 21801, 2));
        Assert.Null(rig.Chat(1020, 21801, 2));
        Assert.NotNull(rig.Row(1200, 1233, 21801, 2));
        Assert.Null(rig.Chat(1220, 21801, 2));
        Assert.Equal(2, rig.Finish().Count);
    }

    [Fact]
    public void RowSevenEightyNineIsNotLootAndAddsNoRecord()
    {
        var rig = new Rig();
        Assert.NotNull(rig.Row(1000, 1232, 21801, 0));
        Assert.Null(rig.Row(1005, 789, 21801, 0));
        Assert.Null(LogNotices.Loot(789, i => i == 0 ? 21801 : 0));
        Assert.Single(rig.Finish());
    }

    [Fact]
    public void AwardPacketTwinAndRowAreOneRecordWithTheLinkOnTheAwardOnly()
    {
        var rig = new Rig();
        var death = rig.Death(1000, 1);
        var award = rig.Award(1005, 517, 1232, 21801, 0);
        var twin = rig.Award(1005, 109, 1, 21801, 1);
        rig.Row(1011, 1232, 21801, 0);
        var record = Assert.Single(rig.Finish());
        Assert.Null(rig.Ledger.LinkOf(twin));
        Assert.Equal(award, record.PktSeq);
        Assert.Equal(death, record.PktOwnerSeq);
    }

    [Fact]
    public void NewRowsAreReadInEurekaOnly()
    {
        var rig = new Rig();
        Assert.Null(rig.Row(1000, 1233, 21801, 2, eureka: false));
        Assert.Empty(rig.Finish());
        Assert.Equal((21801u, 2u), LogNotices.Loot(1233, i => i == 0 ? 21801 : 2));
        Assert.Equal((21801u, 1u), LogNotices.Loot(1232, i => i == 0 ? 21801 : 0));
        Assert.Equal((21801u, 1u), LogNotices.Loot(2071, i => i == 0 ? 21801 : null));
        Assert.Equal((40u, 21802u), LogNotices.Loot(657, i => i == 0 ? 40 : 21802) is { } x ? (x.Quantity, x.ItemId) : default);
    }

    // ---- party member ----

    [Fact]
    public void PartyMemberLineGivesNothingWhileTheOwnRowGivesOne()
    {
        var rig = new Rig();
        Assert.Null(rig.Chat(1000, 21801, 1, local: false, text: "Other Player obtains a thing."));
        Assert.NotNull(rig.Row(1500, 1232, 21801, 0));
        Assert.Single(rig.Finish());
    }

    // ---- packet link ----

    [Fact]
    public void OneDeathThenAwardThenRowIsLinkedToThatDeath()
    {
        var rig = new Rig();
        var death = rig.Death(1000, 7);
        rig.Award(1100, 517, 1232, 21801, 0);
        rig.Row(1106, 1232, 21801, 0);
        var record = Assert.Single(rig.Finish());
        Assert.Equal((byte)LinkVerdict.Linked, record.PktVerdict);
        Assert.Equal(death, record.PktOwnerSeq);
        Assert.Equal(death, record.PktOrderDeathSeq);
        Assert.Equal(new Guid(7, 0, 0, new byte[8]), record.DefeatTrackId);
        Assert.Equal((byte)1, record.PacketPath);
    }

    [Fact]
    public void AwardDuringTwoDeathsIsGroupedWithBothAndNeverGivenToTheLaterKill()
    {
        var rig = new Rig();
        var a = rig.Death(1000, 1);
        var b = rig.Death(1040, 2);
        rig.Award(1045, 517, 1232, 21801, 0);
        rig.Row(1051, 1232, 21801, 0);
        var record = Assert.Single(rig.Finish());
        Assert.Equal((byte)LinkVerdict.GroupedSeveralDeaths, record.PktVerdict);
        Assert.Null(record.PktOwnerSeq);
        Assert.Equal([a, b], record.PktCandidates);
        Assert.Null(record.DefeatTrackId);
        Assert.Equal(b, record.PktOrderDeathSeq);
    }

    [Fact]
    public void TwoAwardLinesOfOneKillBothLinkToIt()
    {
        var rig = new Rig();
        var death = rig.Death(1000, 3);
        rig.Award(1002, 517, 1233, 21801, 2);
        rig.Row(1008, 1233, 21801, 2);
        rig.Award(1003, 517, 1232, 22976, 0);
        rig.Row(1009, 1232, 22976, 0);
        var records = rig.Finish();
        Assert.Equal(2, records.Count);
        Assert.All(records, r => Assert.Equal(death, r.PktOwnerSeq));
        Assert.All(records, r => Assert.Equal((byte)LinkVerdict.Linked, r.PktVerdict));
        Assert.All(records, r => Assert.NotNull(r.DefeatTrackId));
    }

    // ---- FATE id ----

    private static List<Observation> FateScene(Action<Rig> scene)
    {
        var rig = new Rig();
        scene(rig);
        return rig.Finish();
    }

    [Fact]
    public void FateEndBeforeTwoRewardRowsGivesBothTheFateId()
    {
        var records = FateScene(r =>
        {
            r.FateEnd(1000, 1367);
            r.Row(1030, 2072, 22508, 11);
            r.Row(1030, 2072, 21803, 21);
        });
        Assert.Equal(2, records.Count);
        Assert.All(records, x => Assert.Equal(1367u, x.FateRewardId));
    }

    [Fact]
    public void FateEndAfterTheRowsGivesTheSameId()
    {
        var records = FateScene(r =>
        {
            r.Row(1000, 2072, 22508, 11);
            r.Row(1000, 2071, 21803, 0);
            r.FateEnd(1040, 1367);
        });
        Assert.Equal(2, records.Count);
        Assert.All(records, x => Assert.Equal(1367u, x.FateRewardId));
    }

    [Fact]
    public void TwoDifferentFateIdsInTheSpanGiveNoHint()
    {
        var records = FateScene(r =>
        {
            r.FateEnd(950, 1367);
            r.FateEnd(1100, 1368);
            r.Row(1000, 2072, 22508, 11);
        });
        var record = Assert.Single(records);
        Assert.Null(record.FateRewardId);
    }

    [Fact]
    public void LateRewardWithNoFateEndInTheSpanIsStillRecordedWithoutAnId()
    {
        var records = FateScene(r =>
        {
            r.FateEnd(1000, 1367);
            r.Row(1400, 2072, 22508, 11);
        });
        var record = Assert.Single(records);
        Assert.Null(record.FateRewardId);
        Assert.Equal(22508u, record.GameId);
    }

    [Fact]
    public void SevenItemRewardWithAThreeSlotWindowGivesSevenRecordsAndSevenReceivedItems()
    {
        const uint card = 9772, scales = 24806, protean = 21801, pagos = 22976, lockA = 23142, lockB = 23379, pyros = 24124;
        var rig = new Rig();
        var tracker = new FateRewardTracker();
        rig.FateEnd(1000, 1367);
        var rows = new (uint Row, uint Item, uint Qty)[]
        {
            (2071, card, 0), (2072, scales, 3), (2072, protean, 5), (2072, pagos, 30), (2072, lockA, 4), (2071, lockB, 0),
            (2072, pyros, 20)
        };
        foreach (var (row, item, qty) in rows)
            rig.Row(1010, row, item, qty);
        var records = rig.Finish();
        Assert.Equal(7, records.Count);
        Assert.All(records, r => Assert.Equal(1367u, r.FateRewardId));
        // The module notes each record at Emit (before the burst hold) and again when it is final.
        foreach (var r in rig.Linker is null ? [] : records)
        {
            var open = r with { FateRewardId = null, PacketFallback = null };
            if (FateRewardTracker.IsRewardLoot(open))
                tracker.NoteLoot(open);
        }
        var end = new Observation
        {
            Kind = ObservationKind.FateEnded, GameId = 1367, VisitId = Visit, TerritoryId = 763, ObservedAtMs = Base + 1000,
            Outcome = FateOutcome.Success, X = 10, Z = 20, Radius = 40
        };
        tracker.NoteEnd(end, 40, true, 1, 80, 1);
        var window = RewardWindowRead.FromFields(1367, true, 1, 0, 31000, 456160, 0, 0,
            [new RewardItem(card, 1, 0), new RewardItem(scales, 3, 0), new RewardItem(protean, 5, 0), default, default],
            [default, default, default]);
        tracker.NoteWindow(end with { ObservedAtMs = Base + 1100 }, window, 40, 1, 80, 1);
        var before = new List<Observation>();
        var unrevised = new FateRewardTracker();
        foreach (var r in records)
            unrevised.NoteLoot(r with { FateRewardId = null });
        unrevised.NoteEnd(end, 40, true, 1, 80, 1);
        unrevised.NoteWindow(end with { ObservedAtMs = Base + 1100 }, window, 40, 1, 80, 1);
        unrevised.Tick(Base + 30_000, before.Add);
        Assert.True(Assert.Single(before).ReceivedItems!.Length < 7);
        foreach (var r in records)
            tracker.ReviseLoot(r);
        var finished = new List<Observation>();
        tracker.Tick(Base + 30_000, finished.Add);
        var reward = Assert.Single(finished);
        Assert.Equal(7, reward.ReceivedItems!.Length);
        Assert.Equal(new[] { card, scales, protean, pagos, lockA, lockB, pyros }.Select(i => (int)i).Order(),
            reward.ReceivedItems.Select(i => i[0]).Order());
    }

    [Fact]
    public void PacketLinkedKillDropIsNotFateRewardLoot()
    {
        var rig = new Rig();
        rig.Death(1000, 1);
        rig.Award(1002, 517, 1232, 21801, 0);
        rig.Row(1008, 1232, 21801, 0);
        var record = Assert.Single(rig.Finish());
        Assert.False(FateRewardTracker.IsRewardLoot(record));
    }

    // ---- kind 23 net, ledger balance ----

    [Fact]
    public void AwardPacketPairedWithItsRowIsNotAnUnmatchedPacketOrNotice()
    {
        var rig = new Rig();
        rig.Death(1000, 1);
        rig.Award(1002, 517, 1233, 21801, 2);
        rig.Row(1008, 1233, 21801, 2);
        rig.Finish();
        var report = rig.Ledger.Settle(10_000_000);
        Assert.Equal(0, report.UnmatchedPackets);
        Assert.Equal(0, report.UnmatchedNotices);
        Assert.Equal(0, rig.Ledger.Stats.UnmatchedPackets);
    }

    [Fact]
    public void LedgerAcceptsTheFourRowsSoTheyAreNeverKindTwentyThree()
    {
        Assert.All(new uint[] { 1232, 1233 }, r => Assert.True(PacketLedger.AcceptsNotice(r)));
        Assert.All(new uint[] { 1232, 1233, 2071, 2072 }, r => Assert.Contains(r, LogNotices.LootRows));
    }

    // ---- inventory diagnostic ----

    [Fact]
    public void InventoryCheckConfirmsASameItemGainWithinHalfASecond()
    {
        var check = new LootInventoryCheck();
        check.NoteRow(21801, 1000);
        check.NoteGain(21801, 1100);
        check.NoteRow(22976, 5000); // no gain
        check.NoteGain(24806, 5100); // another item
        check.NoteGain(22976, 5700); // too late
        Assert.Equal(2, check.Checked);
        Assert.Equal(1, check.Confirmed);
    }

    [Fact]
    public void InventoryCheckLeavesTheUploadedRecordUntouched()
    {
        var rig = new Rig();
        rig.Row(1000, 1232, 21801, 0);
        var before = Assert.Single(rig.Finish());
        var check = new LootInventoryCheck();
        check.NoteRow(21801, 1000);
        check.NoteGain(21801, 1100);
        Assert.Equal(before, rig.Records[0]);
        Assert.Equal(1, check.Confirmed);
    }

    // ---- capture revision ----

    [Fact]
    public void CaptureRevisionIsTwentyThree() => Assert.Equal(23, ContextRules.CaptureRevision);
}
