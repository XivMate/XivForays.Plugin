using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// A FATE's own item lines (rows 2071 and 2072). Ticks, amounts and ids of the first test are numbers recorded in the North
/// Horn on 23 Dec 2026 at 16:21:04. The variations around it are made up.
/// </summary>
public sealed partial class OccultPayTests
{
    private const uint PotFate = 2073, PotNotes = 47738;
    private const long LineAt = 827_316_694;

    private static Observation FateEnd(uint id, long ms, uint zone = ForayZones.NorthHorn) => new()
    {
        Kind = ObservationKind.FateEnded, VisitId = Visit, TerritoryId = zone, ObservedAtMs = ms, GameId = id,
        Outcome = FateOutcome.Success
    };

    private static void ListNotes(Rig rig, uint fate) => rig.Tracker.NoteWindow(FateEnd(fate, 826_990),
        new RewardWindowRead(fate, true, false, 0, 0, 0, 0, 0, [], [new(PotNotes, 1, 0)]), null, null, null, 1);

    private static Observation FateRecord(Rig rig, uint fate = PotFate)
    {
        var fates = new List<Observation>();
        rig.Tracker.Tick(900_000, fates.Add);
        return Assert.Single(fates, f => f.GameId == fate);
    }

    private static Observation Notes(Rig rig) =>
        Assert.Single(rig.Finish(LineAt + 300_000), o => o.NoticeRow is 2071 or 2072);

    private static void PotEnds(Rig rig)
    {
        rig.Tracker.NoteEnd(FateEnd(PotFate, 826_972), null, true, null, null, 1);
        rig.Linker.NoteFateEnd(Visit, PotFate, 826_972);
        ListNotes(rig, PotFate);
        rig.Packet(827_187_462, 2357, PotFate);
        rig.Packet(827_187_828, 2353, PotFate, 10);
        Exp(rig, 827_299_600, 160, 0); // every recorded payout has it, its numbers here are fixtures
        rig.Packet(827_299_868, 517, 4592, 70, Silver);
        rig.Row(827_315_065, 4592, 70, (int)Silver, 0, 0, 0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)] // as recorded: another player's kill 1.3 s before the line
    [InlineData(3)]
    public void AFateItemLineNamesItsFateWhateverDiedJustBefore(int kills)
    {
        var rig = new Rig(ForayZones.NorthHorn) { FateCandidate = PotFate };
        for (var i = 0; i < kills; i++)
        {
            rig.Packet(825_989_145 + i * 50_000, 6, 0x10000002, 0x10000002, entity: Enemy + (uint)i);
            rig.Defeat(826_000_429 + i * 50_000, new Guid(20 + i, 0, 0, new byte[8]), ObjectCategory.OtherPlayer);
        }
        PotEnds(rig);
        rig.Row(LineAt, 2071, (int)PotNotes);

        var notes = Notes(rig);
        Assert.Equal((PotNotes, 1u, (byte?)LootSource.Skirmish, (uint?)PotFate),
            (notes.GameId!.Value, notes.Quantity!.Value, notes.LootSource, notes.FateRewardId));
        Assert.Null(notes.FateRewardCandidateId);
        Assert.Null(notes.DefeatTrackId);
        var silver = Assert.Single(rig.Sent, o => o.NoticeRow == 4592);
        Assert.Equal(((byte?)LootSource.Skirmish, (uint?)PotFate), (silver.LootSource, silver.FateRewardId));
        var fate = FateRecord(rig);
        Assert.Equal([(int)PotNotes, 1, 1], Assert.Single(fate.ReceivedItems!));
        Assert.Empty(fate.NotReceived!);
    }

    [Fact]
    public void ADemiatmaOfAFateIsNamedAfterAStrangersKill()
    {
        // Made up from the 16:21:04 payout: the combat log puts a FATE's demiatma in the same channel as these notes.
        var rig = new Rig { FateCandidate = 1964 };
        rig.Packet(825_989_145, 6, 0x10000002, 0x10000002, entity: Enemy);
        rig.Defeat(826_000_429, by: ObjectCategory.OtherPlayer);
        rig.Packet(827_187_462, 2357, 1964);
        rig.Row(LineAt, 2071, 47744);
        var drop = Notes(rig);
        Assert.Equal((47744u, (byte?)LootSource.Skirmish, (uint?)1964), (drop.GameId!.Value, drop.LootSource, drop.FateRewardId));
    }

    [Fact]
    public void TheEndPacketMayFollowTheLineAlsoAfterSeveralKills()
    {
        var rig = new Rig(ForayZones.NorthHorn);
        rig.Defeat(826_000_429, new Guid(20, 0, 0, new byte[8]));
        rig.Defeat(826_100_429, new Guid(21, 0, 0, new byte[8]));
        rig.Row(LineAt, 2072, (int)PotNotes, 2);
        rig.Packet(LineAt + 69_000, 2357, PotFate);
        var notes = Notes(rig);
        Assert.Equal((2u, (uint?)PotFate), (notes.Quantity!.Value, notes.FateRewardId));
    }

    [Theory]
    [InlineData("two ends")]
    [InlineData("the table names another")]
    [InlineData("no end")]
    public void ADoubtLeavesTheFateItemOpenAndNoFateDeniesIt(string doubt)
    {
        var rig = new Rig(ForayZones.NorthHorn) { FateCandidate = doubt == "the table names another" ? 2072u : null };
        rig.Defeat(826_000_429);
        rig.Tracker.NoteEnd(FateEnd(PotFate, 826_972), null, true, null, null, 1);
        ListNotes(rig, PotFate);
        if (doubt != "no end")
            rig.Packet(827_187_462, 2357, PotFate);
        if (doubt == "two ends")
            rig.Packet(827_200_000, 2357, 2072);
        rig.Row(LineAt, 2071, (int)PotNotes);
        var notes = Notes(rig);
        Assert.Equal(((byte?)LootSource.NotKnown, null), (notes.LootSource, notes.FateRewardId));
        var fate = FateRecord(rig);
        Assert.Empty(fate.ReceivedItems!);
        Assert.Empty(fate.NotReceived!);
    }

    [Fact]
    public void AnItemThatNeverCameIsStillListedAsNotReceived()
    {
        var rig = new Rig(ForayZones.NorthHorn);
        PotEnds(rig);
        rig.Finish(LineAt);
        Assert.Equal([(int)PotNotes, 1, NotReceivedReason.Unknown], Assert.Single(FateRecord(rig).NotReceived!));
    }

    [Theory]
    [InlineData(316, 1365u, 1365u)] // Pagos, FATE 1365: the end packet came 316 ms before its lines
    [InlineData(519, 1365u, 1365u)]
    [InlineData(316, 1367u, null)] // the table names another FATE
    [InlineData(316, null, null)]
    [InlineData(800, 1365u, null)]
    public void AStalledEurekaLineNeedsThePacketAndTheTable(int lateMs, uint? table, uint? named)
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, ForayZones.EurekaPagos, 1);
        ledger.Add(1, LineAt - lateMs * 1000L, Me, 2357, 1365, 0, 0, 0, 0, 0);
        var line = PacketLootRecords.AtEmit(new Observation
        {
            Kind = ObservationKind.Loot, VisitId = Visit, TerritoryId = ForayZones.EurekaPagos, NoticeRow = 2072,
            GameId = 23142, Quantity = 7, FateRewardCandidateId = table, LootRowTickUs = LineAt
        }, ledger);
        Assert.Equal(named, line.FateRewardId);
        ledger.Add(2, LineAt - 600_000, Me, 2357, 1351, 0, 0, 0, 0, 0);
        Assert.Null(PacketLootRecords.AtEmit(line with { FateRewardId = null }, ledger).FateRewardId);
    }

    [Theory]
    [InlineData(47751u)] // Berserker's soul shard, as recorded
    [InlineData(47744u)] // azurite demiatma in its place, made up
    public void ASpecialItemOfAnEngagementIsRecordedAndNamed(uint shard)
    {
        // Recorded on 8 Dec 2026 in the South Horn: 20 tomestones, 200 silver, a Berserker's soul shard and 5 crystal paste.
        // The engagement's id and end time are fixtures.
        var rig = new Rig();
        rig.Packet(2477761075, 109, 0x8003BD6D, 3, 16, entity: Me);
        rig.Packet(2477761315, 517, 2164, 20, Tomestone);
        rig.Packet(2477761368, 517, 4592, 200, Silver);
        rig.Packet(2477762225, 517, 1232, shard);
        rig.Packet(2477762349, 517, 1233, Paste, 5);
        rig.Row(2477772006, 2164, 20, (int)Tomestone, 0, 0, 0);
        rig.Row(2477772009, 4592, 200, (int)Silver, 0, 0, 0);
        rig.Row(2477772028, 1232, (int)shard, 0, 0, 0, 0);
        rig.Row(2477772029, 1233, (int)Paste, 5, 0, 0, 0);
        rig.Linker.NoteEncounterEnd(Visit, 33, 2_478_000, true);
        var loot = rig.Finish(2477772029);
        Assert.Equal([(Tomestone, 20u), (Silver, 200u), (shard, 1u), (Paste, 5u)],
            loot.Select(o => (o.GameId!.Value, o.Quantity!.Value)));
        Assert.All(loot, o => Assert.Equal(((byte?)LootSource.CriticalEngagement, (uint?)33), (o.LootSource, o.EncounterId)));
    }

    [Theory]
    [InlineData(47744u)] // azurite demiatma
    [InlineData(4_000_000u)] // an id no list knows
    public void AnyItemOfAKillIsRecordedAndLinkedWhateverItsId(uint item)
    {
        // Made up from the recorded shape of a kill: the plugin has not captured a demiatma yet.
        var rig = new Rig(ForayZones.NorthHorn);
        var death = rig.Packet(1_000_000, 6, Me, Me, entity: Enemy);
        rig.Packet(1_000_500, 517, 1232, item);
        rig.Defeat(1_010_000);
        rig.Row(1_011_000, 1232, (int)item, 0, 0, 0, 0);
        var drop = Assert.Single(rig.Finish(1_011_000));
        Assert.Equal((item, (byte?)LootSource.Enemy, (long?)death, (Guid?)Track),
            (drop.GameId!.Value, drop.LootSource, drop.PktOwnerSeq, drop.DefeatTrackId));
    }

    [Theory]
    [InlineData(62u, "", true)] // the loot channel, such as 751 [32165, 50] and 11395 [45043, 1000], both recorded and read by no route
    [InlineData(57u, "You obtain .", true)] // 2010, recorded with key item 2003087
    [InlineData(57u, " is added to your inventory.", true)]
    [InlineData(57u, "You receive .", true)]
    [InlineData(57u, " has been added to the Occult Record.", true)]
    [InlineData(64u, "You gain 0 experience points.", true)] // 588
    [InlineData(64u, "You earn the achievement “”!", false)]
    [InlineData(60u, "An entry for this subject has already been added to the Occult Record.", false)]
    [InlineData(60u, "You cannot carry any more .", false)]
    [InlineData(66u, "You gain the effect of ", false)]
    [InlineData(46u, " gain the effect of .", false)]
    [InlineData(57u, "FATE discovered nearby!", false)]
    public void AnyLineThatSaysThePlayerGotSomethingIsKept(uint channel, string template, bool kept) =>
        Assert.Equal(kept, LogNotices.IsRewardNotice(channel, template));

    [Theory]
    [InlineData(ForayZones.SouthHorn)]
    [InlineData(ForayZones.NorthHorn)]
    public void APayoutSaidTwiceCarriesOneAwardNumber(uint zone)
    {
        // Recorded on 23 Dec 2026 at 14:42:23, South Horn, a gold pot. The North Horn copy is made up.
        var rig = new Rig(zone);
        var award = rig.Packet(1031628852, 517, 4592, 1000, Silver);
        Observation Line(int amount, long tick) => PacketLootRecords.StampRepeatedPay(new Observation
        {
            Kind = ObservationKind.Notice, VisitId = Visit, TerritoryId = zone, NoticeRow = 11395, NoticeParams = [(int)Silver, amount, 0, 0, 0]
        }, tick, rig.Ledger);
        var line = Line(1000, 1031656031);
        rig.Row(1031656034, 4592, 1000, (int)Silver, 0, 0, 0);
        var silver = Assert.Single(rig.Finish(1031656034));
        Assert.Equal((1000u, (long?)award, (long?)award), (silver.Quantity!.Value, silver.PktSeq, line.PktSeq));
        Assert.Null(Line(900, 1031656031).PktSeq);
        Assert.Null(Line(1000, 1099999999).PktSeq);
    }

    [Fact]
    public void TheNorthernEncounterStillNamesItsNotes()
    {
        // 23 Dec 2026, 15:54:20.
        var rig = new Rig(ForayZones.NorthHorn);
        Exp(rig, 1202897300, 720);
        rig.Packet(1202897348, 517, 2164, 20, Tomestone);
        rig.Packet(1202897461, 517, 4592, 200, 51975);
        rig.Packet(1202897567, 517, 1232, 51983);
        rig.Row(1202910730, 2164, 20, (int)Tomestone, 0, 0, 0);
        rig.Row(1202911242, 4592, 200, 51975, 0, 0, 0);
        rig.Row(1202911276, 1232, 51983, 0, 0, 0, 0);
        rig.Linker.NoteEncounterEnd(Visit, 59, 1_203_473, true);
        var loot = rig.Finish(1202911276);
        Assert.Equal([(Tomestone, 20u), (51975u, 200u), (51983u, 1u)], loot.Select(o => (o.GameId!.Value, o.Quantity!.Value)));
        Assert.All(loot, o => Assert.Equal(((byte?)LootSource.CriticalEngagement, (uint?)59), (o.LootSource, o.EncounterId)));
    }

    [Fact]
    public void TheNorthernSilverCofferStillTakesAllThree()
    {
        // 23 Dec 2026, 16:09:29: 160, 16 and 160 gold.
        var rig = new Rig(ForayZones.NorthHorn) { Coffer = 1073742751 };
        rig.Packet(132469874, 517, 4592, 160, 51976);
        rig.Packet(132476285, 517, 4592, 16, 51976);
        rig.Packet(132476330, 517, 4592, 160, 51976);
        rig.Row(132487734, 4592, 160, 51976, 0, 0, 0);
        rig.Row(132509396, 4592, 16, 51976, 0, 0, 0);
        rig.Row(132509536, 4592, 160, 51976, 0, 0, 0);
        var loot = rig.Finish(132509536);
        Assert.Equal([160u, 16u, 160u], loot.Select(o => o.Quantity!.Value));
        Assert.Equal(3, loot.Select(o => o.PktSeq).Distinct().Count());
        Assert.All(loot, o => Assert.Equal(((byte?)LootSource.Coffer, (ulong?)1073742751), (o.LootSource, o.ObjectId)));
    }

    [Fact]
    public void RawParametersKeepTheirPlaceBesideOneThatIsNoNumber()
    {
        Assert.Equal([0, 32165, 50], LogNotices.RawParameters(3, i => i switch { 1 => 32165, 2 => 50, _ => null }));
        Assert.Equal(6, LogNotices.RawParameters(9, _ => 1).Length);
    }
}
