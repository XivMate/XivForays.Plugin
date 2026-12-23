using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using static XivForays.Plugin.Tests.LootPacketReplayData;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Language-free loot capture. Drives the real core (LogNotices, LootIntake, LootPairing, PacketLedger,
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
        public Rig(bool chat = true, bool rows = true) { this.chat = chat; this.rows = rows; Ledger.EnsureScope(Visit, 763, 1); }
        private Guid scope = Visit;
        public readonly List<Observation> Completed = [];
        public readonly PacketLedger Ledger = new();
        public readonly FateRewardTracker Tracker = new();
        private long ordinal;
        public readonly LootPairing Pairing = new();
        public readonly DropLinker Linker = new();
        public readonly List<Observation> Records = [];
        public readonly Dictionary<long, long> DeathSeqByOrdinal = [];
        public readonly List<long> AwardSeqs = [];
        public readonly List<(long Ms, long Seq, uint Row, uint Item)> Awards = [];
        public readonly List<(long Ms, long Seq, uint Ordinal)> Deaths = [];
        public readonly BurstContext Burst = new();
        private int version, followedVersion;
        public int RowAfterChatGone, Enriched;
        private LootIntake? intake;
        private long seq = 100;
        private long settledAt;

        public LootIntake IntakeOf => intake ??= new LootIntake(Pairing);
        private static long TickUs(long ms) => ms >= long.MaxValue / 2000 ? long.MaxValue / 2 : ms * 1000;

        private void Step(long ms)
        {
            Ledger.EnsureScope(scope, 763, 1);
            Final(ms);
            if (ms - settledAt >= 1000)
            {
                settledAt = ms;
                Ledger.Settle(TickUs(ms));
            }
        }

        public long Death(long ms, uint ordinal)
        {
            Step(ms);
            var s = ++seq;
            Ledger.Add(s, TickUs(ms), ordinal, 6, 2, 0, 0, 0, 0, 0);
            Deaths.Add((ms, s, ordinal));
            return s;
        }

        public long Award(long ms, uint category, uint row, uint item, uint qty)
        {
            Step(ms);
            var s = ++seq;
            if (category == 517)
            {
                Ledger.Add(s, TickUs(ms), 0, 517, row, item, qty, 0, 0, 0);
                Awards.Add((ms, s, row, item));
            }
            else
                Ledger.Add(s, TickUs(ms), 0, 109, 0x80040001, 1, item, qty, 0, 0);
            return s;
        }

        public long FateEnd(long ms, uint fate)
        {
            Step(ms);
            var s = ++seq;
            Ledger.Add(s, TickUs(ms), 0, 2357, fate, 0, 0, 0, 0, 0);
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
            if (PacketLedger.AcceptsNotice(row, eureka))
                Ledger.AddNotice(s, row, TickUs(ms), [(int)p0, (int)p1]);
            if (!rows || IntakeOf.Row(Visit, row, Param, eureka ? ForayZones.EurekaPagos : 0u, ms) is not { } result)
                return null;
            if (!result.Record)
            {
                // The chat line was first: the row enriches the record it made while it is still held.
                if (LogNotices.IsPacketLootRow(row))
                {
                    if (result.ChatOrdinal is { } chat && Burst.Revise(Visit, chat, held =>
                            PacketLootRecords.EnrichFromRow(held, row, (int)p0, result.Quantity, TickUs(ms), Ledger, Track)))
                        Enriched++;
                    else
                        RowAfterChatGone++;
                }
                return null;
            }
            return Record(ms, result.ItemId, result.Quantity, row, TickUs(ms), (int)p0);
        }

        public Observation? Chat(long ms, uint item, uint qty, bool local = true, string? text = null)
        {
            Step(ms);
            if (!chat)
                return null;
            text ??= qty == 1 ? "You obtain a thing." : $"You obtain {qty} things.";
            var found = IntakeOf.Chat(Visit, local, [item], text, "thing", Own, ms);
            if (found.Outcome != LootIntake.ChatOutcome.Taken)
                return null;
            var record = Record(ms, found.ItemId, found.Quantity ?? 1, null, null, 0);
            IntakeOf.NoteChatRecord(Visit, found.ItemId, found.Quantity, record.NoticeOrdinal!.Value);
            return record;
        }

        private Observation Record(long ms, uint item, uint qty, uint? row, long? rowTick, int itemParam)
        {
            var record = new Observation
            {
                Kind = ObservationKind.Loot, VisitId = Visit, TerritoryId = 763, ObservedAtMs = Base + ms,
                NoticeMonoMs = ms, NoticeOrdinal = ++ordinal, GameId = item, Quantity = qty, NoticeRow = row
            };
            Ledger.NoteLoot((int)item, (int)qty, TickUs(ms));
            if (row is { } r && rowTick is { } t && LogNotices.IsPacketLootRow(r))
                record = PacketLootRecords.StampRow(record, r, itemParam, t, Ledger, Track);
            Observation? emitted = null;
            Linker.Loot(record, null, o => emitted = o);
            // A record the hold gives up at capacity goes through the same finalize as every other (the module's HoldBurstRecord).
            if (Burst.Hold(emitted!, ms, TickUs(ms)) is { } evicted)
                Send(evicted);
            return emitted!;
        }

        public Guid? Track(Observation r) =>
            r.PktOwnerSeq is { } s && Ledger.DeathOf(s) is { } d ? new Guid((int)d.Entity, 0, 0, new byte[8]) : null;

        private void Send(Observation record) =>
            Records.Add(PacketLootRecords.Finalize(record, Ledger, Tracker));

        private void Final(long ms) => Burst.Drain(ms, null, Send, TickUs(ms));

        /// <summary>
        /// The hook path of a visit change: the next accepted packet resets the ledger first, the burst hold sends the old
        /// visit's records after (the module's SendBurstRecords with the new visit current).
        /// </summary>
        public void HookVisitChange(long ms, Guid newVisit)
        {
            scope = newVisit;
            Ledger.EnsureScope(newVisit, 763, 1);
            Burst.Drain(ms, newVisit, Send, TickUs(ms));
        }

        /// <summary>The module's burst hold sends what is older than its window.</summary>
        public void Drain(long ms) => Step(ms);

        /// <summary>The tracker alone (one tick), without the module's drain before it.</summary>
        public void Tick(long ms) => Tracker.Tick(Base + ms, Completed.Add);

        /// <summary>The module's SignalTick: overdue held loot is finalized first, then the tracker ticks and finishes.</summary>
        public void SignalTick(long ms)
        {
            // Mirrors ForaySignalModule.SignalTick: the drain runs only while the followed recording version is current;
            // a Record-in toggle is left to the scope step (PrepareExpScope), which discards the hold.
            if (followedVersion == version)
                Final(ms);
            Tick(ms);
            Scope();
        }

        /// <summary>A Record-in toggle: the recording version changes.</summary>
        public void Toggle() => version++;

        /// <summary>The module's PrepareExpScope: following a new recording version clears the burst hold.</summary>
        private void Scope()
        {
            if (followedVersion == version)
                return;
            followedVersion = version;
            Burst.Clear();
        }

        /// <summary>The module's ResolveTick: the scope step first, then the burst hold drain.</summary>
        public void ResolveTick(long ms)
        {
            Scope();
            Final(ms);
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
    public void AoeAwardsWithSeveralDeathsNameTheDeathStraightBeforeThem(int session)
    {
        var events = session == 1 ? Session1 : Session2;
        var rig = new Rig();
        var order = new List<(long Ms, bool Death, long Seq, uint Ordinal)>();
        var grouped = 0;
        var linked = 0;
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
                        // The order rule links it or leaves it with all of them. It never names another death.
                        if (link.Verdict == LinkVerdict.Linked) { Assert.Equal(link.OrderDeathSeq, link.OwnerDeathSeq); linked++; }
                        else { Assert.Equal(LinkVerdict.GroupedSeveralDeaths, link.Verdict); Assert.Null(link.OwnerDeathSeq); }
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
        Assert.True(grouped >= (session == 1 ? 20 : 6) && linked > grouped / 2, $"checked {grouped} awards, {linked} linked");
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
    public void TranslatedChatFirstStillGivesOneNumericReceipt()
    {
        var rig = new Rig();
        Assert.NotNull(rig.Chat(1000, 21801, 2, text: "Du erhältst 2 Protokristalle."));
        Assert.Null(rig.Row(1001, 1233, 21801, 2));
        var record = Assert.Single(rig.Finish());
        Assert.Equal(1233u, record.NoticeRow);
        Assert.Equal(2u, record.Quantity);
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
        var refused = intake.Chat(visit, false, [21801], "x obtains a thing.", "thing", "Own Name", LootPairing.TokenMs + 500);
        Assert.Equal(LootIntake.ChatOutcome.Refused, refused.Outcome);
        // Prune through a taken line, and a row-then-chat pair is Paired.
        Assert.True(intake.Row(visit, 1232, i => i == 0 ? 21801 : 0, ForayZones.EurekaPagos, 10_000) is { Record: true });
        var paired = intake.Chat(visit, true, [21801], "You obtain a thing.", "thing", "Own Name", 10_030);
        Assert.Equal(LootIntake.ChatOutcome.Paired, paired.Outcome);
        var taken = intake.Chat(visit, true, [21802], "You obtain a thing.", "thing", "Own Name", 20_000);
        Assert.Equal(LootIntake.ChatOutcome.Taken, taken.Outcome);
    }

    [Fact]
    public void NumericRowReplacesMissingStackSizeAndNormalizedItemInTheHold()
    {
        var held = new Observation { Kind = ObservationKind.Loot, GameId = 42 };
        var enriched = PacketLootRecords.EnrichFromRow(held, 2072, 1000042, 7, 1000, new PacketLedger(), _ => null);
        Assert.Equal(1000042u, enriched.GameId);
        Assert.Equal(7u, enriched.Quantity);
        Assert.Equal(2072u, enriched.NoticeRow);
        Assert.Equal(1000L, enriched.LootRowTickUs);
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
    public void RowsOutsideForaysAreIgnored()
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
        var end = FateEndObservation(1367, 1000);
        var window = RewardWindowRead.FromFields(1367, true, 1, 0, 31000, 456160, 0, 0,
            [new RewardItem(card, 1, 0), new RewardItem(scales, 3, 0), new RewardItem(protean, 5, 0), default, default],
            [default, default, default]);
        // Without the final records (as before the packet FATE id) the three window slots hold only three of the seven.
        var unrevised = new FateRewardTracker();
        foreach (var r in records)
            unrevised.NoteLoot(r with { FateRewardId = null });
        unrevised.NoteEnd(end, 40, true, 1, 80, 1);
        unrevised.NoteWindow(end with { ObservedAtMs = Base + 1100 }, window, 40, 1, 80, 1);
        var before = new List<Observation>();
        unrevised.Tick(Base + 30_000, before.Add);
        Assert.True(Assert.Single(before).ReceivedItems!.Length < 7);
        // The rig ran the module's finalize sequence for each record, so the rig's tracker has all seven.
        rig.Tracker.NoteEnd(end, 40, true, 1, 80, 1);
        rig.Tracker.NoteWindow(end with { ObservedAtMs = Base + 1100 }, window, 40, 1, 80, 1);
        var finished = new List<Observation>();
        rig.Tracker.Tick(Base + 30_000, finished.Add);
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

    // ---- one assignment policy for packet item rows ----

    private static Observation FateEndObservation(uint fate, long ms) => new()
    {
        Kind = ObservationKind.FateEnded, GameId = fate, VisitId = Visit, TerritoryId = 763, ObservedAtMs = Base + ms,
        Outcome = FateOutcome.Success, X = 10, Z = 20, Radius = 40
    };

    private static void EndFate(Rig rig, uint fate, long ms, bool inside = true) =>
        rig.Tracker.NoteEnd(FateEndObservation(fate, ms), 40, inside, 1, 80, 1);

    private static void Window(Rig rig, uint fate, long ms, params uint[] items) =>
        rig.Tracker.NoteWindow(FateEndObservation(fate, ms), RewardWindowRead.FromFields(fate, true, 1, 0, 31000, 456160, 0, 0,
            items.Select(i => new RewardItem(i, 1, 0)).Concat(Enumerable.Repeat(default(RewardItem), 5 - items.Length)),
            [default, default, default]), 40, 1, 80, 1);

    private static List<Observation> Rewards(Rig rig)
    {
        rig.Finish();
        var list = new List<Observation>();
        rig.Tracker.Tick(Base + 120_000, list.Add);
        return list;
    }

    [Fact]
    public void TwoIdenticalRewardRowsWithNoWindowSlotBothReachReceivedItems()
    {
        var rig = new Rig();
        rig.FateEnd(1000, 1367);
        EndFate(rig, 1367, 1000);
        rig.Row(1010, 2072, 22508, 3);
        rig.Row(1010, 2072, 22508, 3);
        var reward = Assert.Single(Rewards(rig));
        Assert.Equal([22508, 6, 2], Assert.Single(reward.ReceivedItems!));
    }

    [Fact]
    public void RowWithAFateIdIsGivenOnlyToThatFateNeverToAnotherInTheSameTime()
    {
        var rig = new Rig();
        rig.FateEnd(1000, 1367);
        EndFate(rig, 1400, 1000); // another FATE ended at the same time; the row's FATE is not pending
        rig.Row(1010, 2072, 22508, 3);
        var reward = Assert.Single(Rewards(rig));
        Assert.Equal(1400u, reward.GameId);
        Assert.Empty(reward.ReceivedItems!);
    }

    [Fact]
    public void RowWithAFateIdNeverGivesAnItemToAnOutsideRadiusCompletion()
    {
        var rig = new Rig();
        rig.FateEnd(1000, 1367);
        EndFate(rig, 1400, 1000, inside: false);
        rig.Row(1010, 2072, 22508, 3);
        Assert.Empty(Rewards(rig));
    }

    [Theory]
    [InlineData(1232)]
    [InlineData(1233)]
    public void KillDropRowsAreNeverFateRewardItemsEvenWhenAWindowListsTheItem(uint row)
    {
        var rig = new Rig();
        EndFate(rig, 1367, 1000);
        Window(rig, 1367, 1100, 21801);
        rig.Row(1010, row, 21801, 1);
        var reward = Assert.Single(Rewards(rig));
        Assert.Empty(reward.ReceivedItems!);
    }

    [Fact]
    public void RewardRowWithoutAFateIdAmongTwoFittingCompletionsIsUnassignedEvenIfAWindowListsIt()
    {
        var rig = new Rig();
        EndFate(rig, 1367, 1000);
        EndFate(rig, 1400, 1500);
        Window(rig, 1367, 1100, 22508);
        rig.Row(1010, 2072, 22508, 1);
        var rewards = Rewards(rig);
        Assert.Equal(2, rewards.Count);
        Assert.All(rewards, r => Assert.Empty(r.ReceivedItems!));
    }

    [Fact]
    public void ChatOnlyLootKeepsTheWindowEvidenceRules()
    {
        var rig = new Rig(rows: false);
        EndFate(rig, 1367, 1000);
        Window(rig, 1367, 1100, 22508);
        rig.Chat(1010, 22508, 1);
        var reward = Assert.Single(Rewards(rig));
        Assert.Equal([22508, 1, 1], Assert.Single(reward.ReceivedItems!));
    }

    // ---- the chat line before the row ----

    private static Observation OnePickup(Action<Rig> scene, Action<Rig>? after = null)
    {
        var rig = new Rig();
        scene(rig);
        after?.Invoke(rig);
        return Assert.Single(rig.Finish());
    }

    [Fact]
    public void ChatBeforeAKillRowGivesTheSameRecordAsRowBeforeChat()
    {
        var rowFirst = OnePickup(r =>
        {
            r.Death(1000, 7);
            r.Award(1100, 517, 1233, 21801, 2);
            Assert.NotNull(r.Row(1106, 1233, 21801, 2));
            Assert.Null(r.Chat(1108, 21801, 2));
        });
        var chatFirstRig = new Rig();
        chatFirstRig.Death(1000, 7);
        chatFirstRig.Award(1100, 517, 1233, 21801, 2);
        Assert.NotNull(chatFirstRig.Chat(1106, 21801, 2));
        Assert.Null(chatFirstRig.Row(1108, 1233, 21801, 2));
        Assert.Equal(1, chatFirstRig.Enriched);
        var chatFirst = Assert.Single(chatFirstRig.Finish());
        Assert.Equal(1233u, chatFirst.NoticeRow);
        Assert.Equal((byte)LinkVerdict.Linked, chatFirst.PktVerdict);
        Assert.Equal(rowFirst.PktSeq, chatFirst.PktSeq);
        Assert.Equal(rowFirst.PktOwnerSeq, chatFirst.PktOwnerSeq);
        Assert.Equal(rowFirst.DefeatTrackId, chatFirst.DefeatTrackId);
        Assert.NotNull(chatFirst.DefeatTrackId);
        Assert.Equal(rowFirst.Quantity, chatFirst.Quantity);
        Assert.Equal((byte)1, chatFirst.PacketPath);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChatBeforeOrAfterAFateRewardRowGivesTheFateIdAndTheReceivedItemToThatFateOnly(bool chatFirst)
    {
        var rig = new Rig();
        rig.FateEnd(1000, 1367);
        EndFate(rig, 1367, 1000);
        EndFate(rig, 1400, 1000);
        if (chatFirst)
        {
            Assert.NotNull(rig.Chat(1010, 22508, 3));
            Assert.Null(rig.Row(1012, 2072, 22508, 3));
        }
        else
        {
            Assert.NotNull(rig.Row(1010, 2072, 22508, 3));
            Assert.Null(rig.Chat(1012, 22508, 3));
        }
        var rewards = Rewards(rig);
        var record = Assert.Single(rig.Records);
        Assert.Equal(1367u, record.FateRewardId);
        Assert.Equal(3u, record.Quantity);
        Assert.Equal(2072u, record.NoticeRow);
        Assert.Equal([22508, 3, 1], Assert.Single(rewards.Single(r => r.GameId == 1367).ReceivedItems!));
        Assert.Empty(rewards.Single(r => r.GameId == 1400).ReceivedItems!);
    }

    [Fact]
    public void ARowAfterItsChatRecordLeftTheHoldIsCountedAndTheRecordStaysChatOnly()
    {
        var rig = new Rig();
        rig.Death(1000, 7);
        rig.Award(1100, 517, 1232, 21801, 0);
        Assert.NotNull(rig.Chat(1100, 21801, 1));
        Assert.Null(rig.Row(2600, 1232, 21801, 0)); // inside the pairing window, after the 1 s hold
        Assert.Equal(1, rig.RowAfterChatGone);
        Assert.Equal(0, rig.Enriched);
        var record = Assert.Single(rig.Finish());
        Assert.Null(record.NoticeRow);
        Assert.Null(record.PktVerdict);
    }

    // ---- scope change and a lost packet path ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AVisitChangeThroughTheHookKeepsTheFateIdOfAHeldRewardRow(bool endPacketAfterTheRow)
    {
        var rig = new Rig();
        if (!endPacketAfterTheRow)
            rig.FateEnd(1000, 1367);
        EndFate(rig, 1367, 1000);
        EndFate(rig, 1400, 1000);
        rig.Row(1010, 2072, 22508, 3);
        if (endPacketAfterTheRow)
            rig.FateEnd(1100, 1367);
        var next = Guid.NewGuid();
        rig.HookVisitChange(1300, next); // the ledger resets first; the row is still inside the 1 s hold
        var record = Assert.Single(rig.Records);
        Assert.Equal(1367u, record.FateRewardId);
        Assert.Equal(Visit, record.VisitId);
        Assert.Equal(PacketPath.On, rig.Ledger.PathState);
        var flushed = new List<Observation>();
        rig.Tracker.FlushOtherVisits(next, flushed.Add);
        Assert.Equal([22508, 3, 1], Assert.Single(flushed.Single(r => r.GameId == 1367).ReceivedItems!));
        Assert.Empty(flushed.Single(r => r.GameId == 1400).ReceivedItems!);
    }

    [Fact]
    public void AVisitChangeThroughTheHookKeepsTheKillIdentityOfAHeldKillDropRow()
    {
        var rig = new Rig();
        rig.Death(1000, 7);
        rig.Award(1100, 517, 1232, 21801, 0);
        rig.Row(1106, 1232, 21801, 0);
        rig.HookVisitChange(1300, Guid.NewGuid());
        var record = Assert.Single(rig.Records);
        Assert.Equal((byte)LinkVerdict.Linked, record.PktVerdict);
        Assert.NotNull(record.DefeatTrackId);
        Assert.Equal(new Guid(7, 0, 0, new byte[8]), record.DefeatTrackId);
    }

    // ---- the reward period boundary and the burst hold ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARewardRowInsideThePeriodButStillHeldReachesItsCompletion(bool tickBeforeTheHoldEnds)
    {
        var rig = new Rig();
        EndFate(rig, 1367, 1000);
        rig.FateEnd(1000 + 9850, 1367); // the end packet is within 250 ms of the row
        rig.Row(1000 + 9900, 2072, 22508, 3); // anchor +9.9 s, final at +10.9 s
        if (tickBeforeTheHoldEnds)
            rig.Tick(1000 + 10_500);
        rig.Drain(1000 + 10_950);
        rig.Tick(1000 + 11_000);
        rig.Tick(1000 + 12_000);
        rig.Tick(1000 + 13_000);
        var reward = Assert.Single(rig.Completed);
        Assert.Equal([22508, 3, 1], Assert.Single(reward.ReceivedItems!));
    }

    [Fact]
    public void AKillReceiptThatArrivesAsChatFirstNearTheEdgeIsNeverTakenByAWindowThatListsTheItem()
    {
        var rig = new Rig();
        rig.Death(1000, 7);
        EndFate(rig, 1367, 1000);
        Window(rig, 1367, 1100, 21801);
        rig.Death(1000 + 9800, 7);
        rig.Award(1000 + 9850, 517, 1232, 21801, 0);
        Assert.NotNull(rig.Chat(1000 + 9900, 21801, 1));
        rig.Tick(1000 + 10_100);
        Assert.Null(rig.Row(1000 + 9920, 1232, 21801, 0)); // the row enriches the held chat record 20 ms later
        rig.Tick(1000 + 10_500);
        rig.Drain(1000 + 10_950);
        rig.Tick(1000 + 11_000);
        rig.Tick(1000 + 12_000);
        rig.Tick(1000 + 13_000);
        var reward = Assert.Single(rig.Completed);
        Assert.Empty(reward.ReceivedItems!);
        var record = Assert.Single(rig.Records);
        Assert.Equal(1232u, record.NoticeRow);
        Assert.Equal((byte)LinkVerdict.Linked, record.PktVerdict);
    }

    // ---- rows are assigned by a packet FATE id only ----

    [Fact]
    public void AnIdlessRewardRowIsNeverAssignedWhileCompletionsExpireOneAfterTheOther()
    {
        var rig = new Rig();
        EndFate(rig, 1367, 1000); // completion A
        EndFate(rig, 1400, 1500); // completion B, 500 ms later
        rig.Row(1010, 2072, 22508, 3); // no FATE end packet near it
        for (var t = 1100L; t <= 16_000; t += 100)
        {
            rig.Tick(t);
            rig.Drain(t);
        }
        Assert.Equal(2, rig.Completed.Count);
        Assert.All(rig.Completed, r => Assert.Empty(r.ReceivedItems!));
        Assert.Null(Assert.Single(rig.Records).FateRewardId);
    }

    [Fact]
    public void AnIdlessRewardRowIsNotGivenToTheOnlyCompletionEither()
    {
        var rig = new Rig();
        EndFate(rig, 1367, 1000);
        rig.Row(1010, 2072, 22508, 3);
        rig.Row(1010, 2071, 21803, 0);
        for (var t = 1100L; t <= 16_000; t += 100)
        {
            rig.Tick(t);
            rig.Drain(t);
        }
        var reward = Assert.Single(rig.Completed);
        Assert.Empty(reward.ReceivedItems!);
        Assert.Equal(2, rig.Records.Count);
    }

    [Fact]
    public void ARestoredFallbackTakesTheKillIdentityAndTheFateIdBackWhenThePathGoesOffAfterFinalize()
    {
        var rig = new Rig();
        rig.Death(1000, 7);
        rig.Award(1100, 517, 1232, 21801, 0);
        rig.Row(1106, 1232, 21801, 0);
        rig.FateEnd(1200, 1367);
        EndFate(rig, 1367, 1200);
        rig.Row(1210, 2072, 22508, 3);
        rig.Drain(3000);
        var records = rig.Records;
        var kill = records.Single(r => r.NoticeRow == 1232);
        var fate = records.Single(r => r.NoticeRow == 2072);
        Assert.NotNull(kill.DefeatTrackId);
        Assert.Equal(1367u, fate.FateRewardId);
        var offKill = PacketStamp.AtEnqueue(kill, PacketPath.Off, PacketPathWhy.Gap);
        var offFate = PacketStamp.AtEnqueue(fate, PacketPath.Off, PacketPathWhy.Gap);
        Assert.Null(offKill.DefeatTrackId);
        Assert.Null(offFate.FateRewardId);
        Assert.Equal((byte)PacketPath.Off, offFate.PacketPath);
        Assert.Null(offFate.PacketFallback);
        Assert.Equal(kill.Quantity, offKill.Quantity);
        Assert.Equal(fate.NoticeRow, offFate.NoticeRow);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APacketPathThatIsOffAtFinalizeKeepsTheFallbackValues(bool disable)
    {
        var rig = new Rig();
        rig.Death(1000, 7);
        rig.Award(1100, 517, 1232, 21801, 0);
        rig.Row(1106, 1232, 21801, 0);
        rig.FateEnd(1200, 1367);
        rig.Row(1210, 2072, 22508, 3);
        EndFate(rig, 1367, 1000);
        EndFate(rig, 1400, 1000);
        if (disable)
            rig.Ledger.Disable("guard");
        else
            rig.Ledger.MarkGap("gap");
        var records = rig.Finish();
        Assert.Equal(PacketPath.Off, rig.Ledger.PathState);
        Assert.Equal(2, records.Count);
        Assert.All(records, r => Assert.Null(r.DefeatTrackId));
        Assert.All(records, r => Assert.Null(r.FateRewardId));
        Assert.Null(records.Single(r => r.NoticeRow == 2072).PacketFallback);
        // No packet FATE id and two completions in the period: the reward row stays unassigned.
        var list = new List<Observation>();
        rig.Tracker.Tick(Base + 120_000, list.Add);
        Assert.All(list, r => Assert.Empty(r.ReceivedItems!));
    }

    [Fact]
    public void KillDropRowsReachTheLedgerInEurekaAndTheOccultCrescent()
    {
        Assert.True(PacketLedger.AcceptsNotice(1232, true));
        Assert.True(PacketLedger.AcceptsNotice(1233, true));
        Assert.False(PacketLedger.AcceptsNotice(1232, false));
        Assert.False(PacketLedger.AcceptsNotice(1233, false));
        Assert.True(PacketLedger.AcceptsNotice(1232, false, true));
        Assert.True(PacketLedger.AcceptsNotice(1233, false, true));
        Assert.True(PacketLedger.AcceptsNotice(557, false));
        Assert.False(PacketLedger.AcceptsNotice(2071, true));
        var rig = new Rig();
        rig.Row(1000, 1233, 21801, 2, eureka: false);
        Assert.DoesNotContain(rig.Ledger.Entries, e => e.NoticeRow == 1233);
        rig.Row(1100, 1233, 21801, 2);
        Assert.Contains(rig.Ledger.Entries, e => e.NoticeRow == 1233);
    }

    // ---- ownership of an item award packet ----

    [Fact]
    public void OneDeathInTheSpanLinksAKillAwardEvenWithAnUnrelatedFateBroadcast()
    {
        var rig = new Rig();
        var death = rig.Death(1000, 4);
        rig.FateEnd(1050, 1367);
        var award = rig.Award(1100, 517, 1232, 21801, 0);
        rig.Row(1106, 1232, 21801, 0);
        var link = rig.Ledger.LinkOf(award)!;
        Assert.Equal(LinkVerdict.Linked, link.Verdict);
        Assert.Equal(death, link.OwnerDeathSeq);
        Assert.Single(link.FateSeqs);
        var record = Assert.Single(rig.Finish());
        Assert.Equal((byte)LinkVerdict.Linked, record.PktVerdict);
        Assert.NotNull(record.DefeatTrackId);
        Assert.Single(record.PktFateSeqs!);
    }

    [Fact]
    public void ChainExpAndKettleAwardsKeepTheGroupedDeathAndFateVerdictWhileAKillDropLinks()
    {
        var ledger = new PacketLedger();
        ledger.Add(1, 1_000_000, 4, 6, 2, 0, 0, 0, 0, 0);
        ledger.Add(2, 1_050_000, 0, 2357, 1367, 0, 0, 0, 0, 0);
        ledger.Add(3, 1_100_000, 0, 12, 5, 4000, 0, 0, 0, 0); // chain award
        ledger.Add(4, 1_100_000, 0, 109, 0x80040001, 0x80000010, 120, 0, 9051, 0); // EXP award
        ledger.Add(5, 1_100_000, 0, 109, 0x80040001, 6, 0, 0, 1, 0); // kettle award
        ledger.Add(6, 1_100_000, 0, 517, 1232, 21801, 0, 0, 0, 0); // kill drop award
        Assert.Equal(LinkVerdict.GroupedDeathAndFate, ledger.LinkOf(3)!.Verdict);
        Assert.Equal(LinkVerdict.GroupedDeathAndFate, ledger.LinkOf(4)!.Verdict);
        Assert.Equal(LinkVerdict.GroupedDeathAndFate, ledger.LinkOf(5)!.Verdict);
        Assert.Equal(LinkVerdict.Linked, ledger.LinkOf(6)!.Verdict);
        Assert.Equal(1, ledger.LinkOf(6)!.OwnerDeathSeq);
        Assert.Null(ledger.RewardsOf(1).KettlePacketSeq); // a grouped kettle award is owned by no death
    }

    // ---- scheduler order and hold capacity ----

    /// <summary>The first tick after a frame pause: the receipt is due, the completion is past its end.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReceiptDueAfterAFramePauseReachesItsCompletionInBothModuleOrders(bool resolveFirst)
    {
        var rig = new Rig();
        EndFate(rig, 1367, 0);
        rig.FateEnd(9850, 1367);
        rig.Row(9900, 2072, 22508, 3); // eligible, held until 10.9 s
        rig.SignalTick(10_800); // no ticks from here until 11.6 s
        Assert.Empty(rig.Completed);
        if (resolveFirst)
        {
            rig.ResolveTick(11_600);
            rig.SignalTick(11_600);
        }
        else
        {
            rig.SignalTick(11_600);
            rig.ResolveTick(11_600);
        }
        rig.SignalTick(12_000);
        var reward = Assert.Single(rig.Completed);
        Assert.Equal([22508, 3, 1], Assert.Single(reward.ReceivedItems!));
    }

    /// <summary>A Record-in toggle discards the held receipt before any overdue drain can finish and credit it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHeldReceiptIsDiscardedByARecordInToggleInBothModuleOrders(bool resolveFirst)
    {
        var rig = new Rig();
        EndFate(rig, 1367, 0);
        rig.FateEnd(9850, 1367);
        rig.Row(9900, 2072, 22508, 3); // held until 10.9 s
        rig.Toggle();
        if (resolveFirst)
        {
            rig.ResolveTick(11_600);
            rig.SignalTick(11_600);
        }
        else
        {
            rig.SignalTick(11_600);
            rig.ResolveTick(11_600);
        }
        rig.SignalTick(12_000);
        Assert.Empty(rig.Records);
        Assert.DoesNotContain(rig.Completed, o => o.ReceivedItems is { Length: > 0 });
    }

    private static void FillHold(Rig rig, long fromMs, int count)
    {
        for (var i = 0; i < count; i++)
            rig.Row(fromMs + i / 20, 2071, (uint)(30000 + i), 0);
    }

    [Fact]
    public void ARecordEvictedAtCapacityBeforeItsForwardPacketWindowClosesWaitsAndTakesNoFateIdWhenTwoAreInRange()
    {
        var rig = new Rig();
        EndFate(rig, 1367, 0);
        rig.FateEnd(950, 1367); // A, 50 ms before the row
        var held = rig.Row(1000, 2072, 22508, 3)!;
        FillHold(rig, 1005, BurstContext.RecordCapacity); // evicts the row at about +10 ms
        rig.FateEnd(1050, 1400); // B, 50 ms after the row
        Assert.DoesNotContain(rig.Records, r => r.NoticeRow == 2072); // still waiting for its window
        rig.Finish();
        var record = Assert.Single(rig.Records, r => r.NoticeRow == 2072);
        Assert.Null(record.FateRewardId);
        Assert.Equal(3u, record.Quantity);
        Assert.Equal(held.GameId, record.GameId);
    }

    [Fact]
    public void ARecordEvictedAtCapacityBeforeItsForwardPacketWindowClosesTakesTheFateIdThatComesAfterIt()
    {
        var rig = new Rig();
        EndFate(rig, 1400, 0);
        rig.Row(1000, 2072, 22508, 3);
        FillHold(rig, 1005, BurstContext.RecordCapacity);
        rig.FateEnd(1050, 1400); // B only
        Assert.DoesNotContain(rig.Records, r => r.NoticeRow == 2072);
        rig.ResolveTick(1300);
        var record = Assert.Single(rig.Records, r => r.NoticeRow == 2072);
        Assert.Equal(1400u, record.FateRewardId);
        rig.SignalTick(1400);
        rig.SignalTick(12_000);
        var reward = Assert.Single(rig.Completed);
        Assert.Contains(reward.ReceivedItems!, i => i[0] == 22508);
    }

    [Fact]
    public void TheOverflowListIsBoundedAndTheOldestWaitingRecordLeavesWithNoFateId()
    {
        var rig = new Rig();
        rig.FateEnd(1000, 1367);
        var total = BurstContext.RecordCapacity + BurstContext.OverflowCapacity + 5;
        for (var i = 0; i < total; i++)
            rig.Row(1001, 2071, (uint)(30000 + i), 0); // all inside one forward window, so each waits when evicted
        Assert.Equal(BurstContext.RecordCapacity + BurstContext.OverflowCapacity, rig.Burst.PendingCount);
        var forced = rig.Records.Where(r => r.NoticeRow == 2071).ToArray();
        Assert.Equal(5, forced.Length);
        Assert.All(forced, r => Assert.Null(r.FateRewardId));
        rig.Finish();
        Assert.Equal(total, rig.Records.Count(r => r.NoticeRow == 2071));
    }

    // ---- FATE ids of the rows, over the recorded sessions ----

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void EveryRewardRowTakesTheUniqueFateEndWithin250MsEitherSideOrNone(int session)
    {
        var events = session == 1 ? Session1 : Session2;
        var expected = new List<(long Ms, uint Item, uint? Fate)>();
        var after = 0;
        for (var i = 0; i < events.Length; i++)
        {
            var e = events[i];
            if (e.Kind != K.Log || e.A is not (2071 or 2072))
                continue;
            var near = events.Select((x, at) => (x, at)).Where(p => p.x.Kind == K.FateEnd && Math.Abs(p.x.Ms - e.Ms) <= 250 &&
                !events.Skip(Math.Min(i, p.at)).Take(Math.Abs(i - p.at)).Any(g => g.Kind == K.Gap)).ToArray();
            var ids = near.Select(p => p.x.A).Distinct().ToArray();
            if (ids.Length == 1 && near.Any(p => p.at > i))
                after++;
            expected.Add((e.Ms, e.B, ids.Length == 1 ? ids[0] : null));
        }
        var (rig, _) = Replay(events, chat: false);
        var rows = rig.Finish().Where(r => r.NoticeRow is 2071 or 2072).ToList();
        Assert.Equal(expected.Count, rows.Count);
        for (var i = 0; i < rows.Count; i++)
            Assert.True(expected[i].Fate == rows[i].FateRewardId, $"row {i} at {expected[i].Ms} ms: expected {expected[i].Fate}, got {rows[i].FateRewardId}");
        Assert.True(after >= 5, $"{after} rows had their FATE end packet after them");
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

    [Fact]
    public void RedeliveredFateEndPacketsDoNotEvictAnotherFatesId()
    {
        var rig = new Rig();
        rig.FateEnd(1000, 1367);
        rig.Row(1010, 2071, 22508, 0);
        for (var i = 0; i < 64; i++) rig.FateEnd(1020 + i, 1400);
        Assert.Null(Assert.Single(rig.Finish()).FateRewardId);
    }

    [Fact]
    public void ResentFateEndPacketKeepsTheNewestTickForTheRowWindow()
    {
        var rig = new Rig();
        rig.FateEnd(1000, 1367);
        rig.FateEnd(1200, 1367);
        rig.Row(1400, 2071, 22508, 0);
        Assert.Equal(1367u, Assert.Single(rig.Finish()).FateRewardId);
    }

    [Fact]
    public void ResentFateEndStaysAmbiguousWithAnotherFateInTheRowWindow()
    {
        var rig = new Rig();
        rig.FateEnd(1000, 1367);
        rig.FateEnd(1200, 1367);
        rig.FateEnd(1400, 1400);
        rig.Row(1400, 2071, 22508, 0);
        Assert.Null(Assert.Single(rig.Finish()).FateRewardId);
    }

    [Fact]
    public void ResentFateEndWithAnEarlierTickKeepsBothTicks()
    {
        // The resend arrives after the first packet but carries an earlier tick: both ticks stay in the list, so a loot row
        // near either one still finds the id (the round 1 fix had kept only the newest arrival).
        var rig = new Rig();
        rig.FateEnd(1400, 1367);
        rig.FateEnd(1000, 1367);
        Assert.Equal([1367u], rig.Ledger.FateEndIdsNear(Visit, 1_450_000, PacketLootRecords.FateSpanUs));
        Assert.Equal([1367u], rig.Ledger.FateEndIdsNear(Visit, 1_000_000, PacketLootRecords.FateSpanUs));
        Assert.Empty(rig.Ledger.FateEndIdsNear(Visit, 1_700_000, PacketLootRecords.FateSpanUs));
    }

    [Fact]
    public void ResentFateEndWithAnEarlierTickStillTagsARowNearTheLaterTick()
    {
        var rig = new Rig();
        rig.FateEnd(1400, 1367);
        rig.FateEnd(1000, 1367);
        rig.Row(1500, 2071, 22508, 0);
        Assert.Equal(1367u, Assert.Single(rig.Finish()).FateRewardId);
    }

    [Fact]
    public void AtTheCapTheOldestResendGoesBeforeAnyOtherFatesId()
    {
        var rig = new Rig();
        rig.FateEnd(1000, 1111); // an older unique id: a plain oldest-first drop would lose it
        rig.FateEnd(1001, 1367);
        rig.FateEnd(1002, 1367); // the resend, a different tick
        for (var i = 0; i < PacketLedger.FateEndCapacity - 3; i++) rig.FateEnd(1003 + i, (uint)(2000 + i));
        rig.FateEnd(1100, 3000); // one over the cap: the oldest entry of the resent id goes
        const long Tight = 500; // microseconds, so one entry's tick is told apart from the next
        Assert.Contains(1111u, rig.Ledger.FateEndIdsNear(Visit, 1_000_000, Tight));
        Assert.DoesNotContain(1367u, rig.Ledger.FateEndIdsNear(Visit, 1_001_000, Tight)); // the older resend is gone
        Assert.Contains(1367u, rig.Ledger.FateEndIdsNear(Visit, 1_002_000, Tight)); // the newer one stays
        Assert.Contains(3000u, rig.Ledger.FateEndIdsNear(Visit, 1_100_000, Tight));
        Assert.Equal(PacketLedger.FateEndCapacity, rig.Ledger.FateEndIdsNear(Visit, 1_050_000, 1_000_000).Length);
    }

    // ---- capture revision ----

    [Fact]
    public void CaptureRevisionIsFiftyOne() => Assert.Equal(51, ContextRules.CaptureRevision);
}
