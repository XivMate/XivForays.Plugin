using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed partial class OccultPayTests
{
    private const uint SilverPot = 2014742, GoldPot = 2014741, PotEntity = 1073752581;

    // The silver pot coffer recorded in South Horn on 23 Dec 2026: items, amounts, packet and row ticks as recorded. That
    // record holds no opening packet. The combat log has it in the same server message as the 5,000 gil, so its tick is a
    // fixture right after the last award.
    private static void SilverPotPackets(Rig rig, long at = 0, uint entity = PotEntity, bool opening = true)
    {
        rig.Packet(810029659 + at, 517, 1232, 41773);
        rig.Packet(810030388 + at, 517, 1233, 41781, 2);
        rig.Packet(810030438 + at, 517, 1233, 41757, 2);
        rig.Packet(810030479 + at, 517, 4592, 300, Silver);
        rig.Packet(810030663 + at, 517, 4592, 480, Gold);
        if (opening)
            rig.Opening(810031000 + at, entity);
    }

    private static void SilverPotRows(Rig rig, long at = 0)
    {
        rig.Row(810038262 + at, 1232, 41773, 0);
        rig.Row(810038685 + at, 1233, 41781, 2);
        rig.Row(810038733 + at, 1233, 41757, 2);
        rig.Row(810038768 + at, 4592, 300, 45043, 0, 0, 0);
        rig.Row(810039365 + at, 4592, 480, 45044, 0, 0, 0);
    }

    private static readonly (uint?, uint?)[] SilverPotLoot = [(41773, 1), (41781, 2), (41757, 2), (Silver, 300), (Gold, 480)];

    private static void AllFromCoffer(Observation[] loot, ulong coffer) => Assert.All(loot, o =>
    {
        Assert.Equal((byte)LootSource.Coffer, o.LootSource);
        Assert.Equal(coffer, o.ObjectId);
        Assert.NotNull(o.PktSeq);
        Assert.Null(o.DefeatTrackId);
        Assert.Null(o.FateRewardId);
        Assert.Null(o.EncounterId);
        Assert.False(FateRewardTracker.IsRewardLoot(o));
    });

    private static void NoneFromCoffer(IEnumerable<Observation> loot) =>
        Assert.All(loot, o => Assert.Equal(((byte?)LootSource.NotKnown, (ulong?)null), (o.LootSource, o.ObjectId)));

    [Fact]
    public void EveryAwardOfTheRecordedSilverPotCofferNamesIt()
    {
        var rig = new Rig { Coffer = PotEntity, CofferBase = SilverPot };
        SilverPotPackets(rig);
        SilverPotRows(rig);
        var loot = rig.Finish(810039390);
        Assert.Equal(SilverPotLoot, loot.Select(o => (o.GameId, o.Quantity)));
        AllFromCoffer(loot, PotEntity);
    }

    // The gold pot coffer of the same day, opening, use message and ticks as captured. No target is given: the captures only
    // sample it once a frame, which does not show it at the lines.
    [Theory]
    [InlineData(ForayZones.SouthHorn, 45043u, 45044u, 2014741u)]
    [InlineData(ForayZones.NorthHorn, 51975u, 51976u, 2014741u)] // the North's silver ID is a fixture
    [InlineData(ForayZones.NorthHorn, 51975u, 51976u, 2014742u)]
    [InlineData(ForayZones.NorthHorn, 51975u, 51976u, 2014743u)]
    [InlineData(ForayZones.NorthHorn, 51975u, 51976u, 2012936u)]
    public void TheCapturedGoldPotCofferIsNamedInBothHorns(uint zone, uint silver, uint gold, uint coffer)
    {
        var rig = new Rig(zone);
        rig.Objects[1073751406] = coffer;
        rig.Packet(1031622646, 517, 1232, 41771);
        rig.Packet(1031628100, 517, 1233, 41772, 4);
        rig.Packet(1031628667, 517, 1233, 41761, 4);
        rig.Packet(1031628777, 517, 11395, silver, 1000);
        rig.Packet(1031628852, 517, 4592, 1000, silver);
        rig.Packet(1031628890, 517, 11395, gold, 1600);
        rig.Packet(1031628925, 517, 4592, 1600, gold);
        rig.Opening(1031629270, 1073751406);
        rig.Use(1031629789, 1073751406);
        rig.Row(1031637638, 1232, 41771, 0);
        rig.Row(1031655776, 1233, 41772, 4);
        rig.Row(1031656018, 1233, 41761, 4);
        rig.Row(1031656034, 4592, 1000, (int)silver, 0, 0, 0);
        rig.Row(1031656070, 4592, 1600, (int)gold, 0, 0, 0);
        var loot = rig.Finish(1031656070);
        Assert.Equal(5, loot.Length);
        AllFromCoffer(loot, 1073751406);
    }

    // North Horn, 23 Dec 2026 at 16:53:30, on the build before this rule: every pickup was recorded and none named the coffer.
    // Zone, coffer, items, amounts, award and line ticks are the stored records'. Neither the target nor the packets behind the
    // awards were stored: the opening is in the combat log, its tick and the use message are placed as captured at 14:42:23.
    private static Observation[] NorthPot(Action<Rig> use, ulong? target = null, uint? coffer = 2014743)
    {
        const uint entity = 1073756708;
        var rig = new Rig(ForayZones.NorthHorn) { Coffer = target, CofferBase = target == null ? 0 : 2014743u, CofferDistance = 0.9f };
        if (coffer is { } id)
            rig.Objects[entity] = id;
        rig.Packet(2773939062, 517, 1232, 41771);
        rig.Packet(2773939642, 517, 1232, 41772);
        rig.Packet(2773939681, 517, 1232, 41760);
        rig.Packet(2773939712, 517, 4592, 100, 51975);
        rig.Packet(2773939748, 517, 4592, 160, 51976);
        rig.Opening(2773940093, entity);
        use(rig);
        rig.Row(2773947589, 1232, 41771, 0);
        rig.Row(2773950464, 1232, 41772, 0);
        rig.Row(2773950579, 1232, 41760, 0);
        rig.Row(2773950640, 4592, 100, 51975, 0, 0, 0);
        rig.Row(2773950662, 4592, 160, 51976, 0, 0, 0);
        var loot = rig.Finish(2773950679);
        Assert.Equal(new (uint?, uint?)[] { (41771, 1), (41772, 1), (41760, 1), (51975, 100), (51976, 160) },
            loot.Select(o => (o.GameId, o.Quantity)));
        return loot;
    }

    [Fact]
    public void ThePotCofferOf165330IsNamedWithoutATarget()
    {
        var loot = NorthPot(rig => rig.Use(2773940612, 1073756708));
        AllFromCoffer(loot, 1073756708);
        Assert.All(loot, o => Assert.Equal((byte)CofferProof.Used, o.CofferProof));
    }

    [Fact]
    public void WithoutTheUseMessageTheTargetStillNamesIt()
    {
        var loot = NorthPot(_ => { }, 1073756708);
        AllFromCoffer(loot, 1073756708);
        Assert.All(loot, o => Assert.Equal((byte)CofferProof.Target, o.CofferProof));
    }

    [Theory]
    [InlineData("nothing", CofferProof.NotSeen)] // as the game of 16:53:30 looked to the build before
    [InlineData("stranger", CofferProof.Stranger)]
    [InlineData("stranger, targeted", CofferProof.Stranger)]
    [InlineData("another object", CofferProof.NotSeen)]
    [InlineData("long before", CofferProof.NotSeen)]
    [InlineData("gone", CofferProof.NotSeen)]
    [InlineData("ordinary coffer", CofferProof.NotSeen)]
    public void ADoubtAboutWhoOpenedThePotLeavesItOpenAndSaysWhy(string doubt, object why)
    {
        var loot = NorthPot(rig =>
        {
            if (doubt == "nothing") return;
            rig.Use(doubt == "long before" ? 2773740000 : 2773940612, doubt == "another object" ? 1073756709u : 1073756708u,
                !doubt.StartsWith("stranger"));
        }, doubt == "stranger, targeted" ? 1073756708ul : null, doubt == "gone" ? null : doubt == "ordinary coffer" ? 1830u : 2014743u);
        NoneFromCoffer(loot);
        Assert.All(loot, o => Assert.Equal((byte)(CofferProof)why, o.CofferProof));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1_000)]
    [InlineData(100_000)]
    public void AKillsGoldRightAfterTheCofferStaysWithTheKill(long afterUs)
    {
        var rig = new Rig { Coffer = PotEntity, CofferBase = SilverPot };
        SilverPotPackets(rig);
        var at = 810031000 + afterUs;
        var death = rig.Packet(at, 6, Me, Me, entity: Enemy);
        rig.Packet(at + 300, 517, 4592, 7, Gold);
        SilverPotRows(rig);
        rig.Defeat(Math.Max(at + 4_000, 810039400));
        rig.Row(Math.Max(at + 4_200, 810039600), 4592, 7, 45044, 0, 0, 0);
        var loot = rig.Finish(810200000);
        AllFromCoffer(loot.Where(o => o.LootSource == (byte)LootSource.Coffer).ToArray(), PotEntity);
        Assert.Equal(SilverPotLoot, loot.Where(o => o.LootSource == (byte)LootSource.Coffer).Select(o => (o.GameId, o.Quantity)));
        var kill = Assert.Single(loot, o => o.LootSource != (byte)LootSource.Coffer);
        Assert.Equal((7u, (byte)LootSource.Enemy, Track, death), (kill.Quantity!.Value, kill.LootSource!.Value, kill.DefeatTrackId!.Value, kill.PktOwnerSeq!.Value));
        Assert.Null(kill.ObjectId);
    }

    [Fact]
    public void AKillsGoldRightBeforeTheCofferStaysWithTheKillAndTheCoffersStaysOpen()
    {
        var rig = new Rig { Coffer = PotEntity, CofferBase = SilverPot };
        var death = rig.Packet(810028300, 6, Me, Me, entity: Enemy);
        rig.Packet(810028659, 517, 4592, 7, Gold); // 1 ms before the coffer's first award
        SilverPotPackets(rig);
        rig.Defeat(810037000);
        rig.Row(810037100, 4592, 7, 45044, 0, 0, 0);
        SilverPotRows(rig);
        var loot = rig.Finish(810039390);
        Assert.Equal((7u, (byte)LootSource.Enemy, death), (loot.Single(o => o.Quantity == 7).Quantity!.Value,
            loot.Single(o => o.Quantity == 7).LootSource!.Value, loot.Single(o => o.Quantity == 7).PktOwnerSeq!.Value));
        var rest = loot.Where(o => o.Quantity != 7).ToArray();
        Assert.Equal(5, rest.Length);
        NoneFromCoffer(rest);
        Assert.All(rest, o => Assert.Null(o.DefeatTrackId));
    }

    [Fact]
    public void AnOlderKillDoesNotHoldBackTheProof()
    {
        var rig = new Rig { Coffer = PotEntity, CofferBase = SilverPot };
        rig.Packet(809_000_000, 6, Me, Me, entity: Enemy);
        rig.Defeat(809_004_000);
        SilverPotPackets(rig);
        SilverPotRows(rig);
        AllFromCoffer(rig.Finish(810039390), PotEntity);
    }

    [Theory]
    [InlineData(1_000_000, true)]
    [InlineData(100_000, false)]
    public void TwoKillsJustBeforeTheCofferTakeNothingOfIt(long beforeUs, bool named)
    {
        var rig = new Rig { Coffer = PotEntity, CofferBase = SilverPot };
        rig.Packet(807_000_000, 6, Me, Me, entity: Enemy);
        rig.Defeat(807_004_000);
        rig.Packet(810029659 - beforeUs, 6, Me, Me, entity: Enemy + 1);
        rig.Defeat(810029659 - beforeUs + 4_000, new Guid(4, 0, 0, new byte[8]));
        SilverPotPackets(rig);
        SilverPotRows(rig);
        var loot = rig.Finish(810039390);
        Assert.Equal(5, loot.Length);
        Assert.All(loot, o => Assert.Null(o.DefeatTrackId));
        if (named)
            AllFromCoffer(loot, PotEntity);
        else
            NoneFromCoffer(loot);
    }

    [Theory]
    [InlineData(60_000)]
    [InlineData(5_000)]
    public void TwoCoffersInQuickSuccessionNeverMix(long gapUs)
    {
        // Only the targeted one can be named. When the two blocks overlap, neither is.
        const uint second = PotEntity + 1;
        var rig = new Rig { Coffer = second, CofferBase = SilverPot };
        SilverPotPackets(rig);
        SilverPotPackets(rig, gapUs, second);
        SilverPotRows(rig);
        SilverPotRows(rig, gapUs);
        var loot = rig.Finish(810039390 + gapUs).OrderBy(o => o.NoticeOrdinal).ToArray();
        Assert.Equal(10, loot.Length);
        NoneFromCoffer(loot.Take(5));
        if (gapUs > 20_000)
            AllFromCoffer(loot.Skip(5).ToArray(), second);
        else
            NoneFromCoffer(loot.Skip(5));
    }

    [Theory]
    [InlineData(PotEntity + 1, 2014742u, 2f, true)] // someone else's coffer opens, mine is only targeted
    [InlineData(PotEntity, 2014742u, 10.1f, true)]
    [InlineData(PotEntity, 1830u, 2f, true)] // an ordinary coffer never pays silver and gold
    [InlineData(PotEntity, 2014742u, 2f, false)] // no opening packet: time alone proves nothing
    public void WithoutTheCoffersOwnPacketTargetAndReachNothingIsNamed(uint opened, uint coffer, float distance, bool opening)
    {
        var rig = new Rig { Coffer = PotEntity, CofferBase = coffer, CofferDistance = distance };
        SilverPotPackets(rig, 0, opened, opening);
        SilverPotRows(rig);
        var loot = rig.Finish(810039390);
        Assert.Equal(5, loot.Length);
        NoneFromCoffer(loot);
    }

    // Strangers' openings reach every player nearby (recorded 23 Dec, a silver pot coffer that paid the player nothing).
    // The strangers' ticks are relative to the player's last award; his own opening is at 337.
    [Theory]
    [InlineData(false, new long[] { 100 }, false)] // a stranger's only
    [InlineData(false, new long[] { 5_000, 200_000 }, false)]
    [InlineData(true, new long[] { 100 }, false)] // a stranger's first, then his own
    [InlineData(true, new long[] { 338 }, false)] // his own, then a stranger's at once
    [InlineData(true, new long[] { -300_000, 60_000, 700_000 }, true)] // several within a second
    public void AStrangersOpeningIsNeverTakenForHis(bool own, long[] strangers, bool named)
    {
        foreach (var pot in new[] { SilverPot, GoldPot })
        {
            var rig = new Rig { Coffer = PotEntity, CofferBase = pot };
            const long last = 810030663;
            foreach (var at in strangers.Where(at => at < 0))
                rig.Opening(last + at, PotEntity + 1);
            SilverPotPackets(rig, opening: false);
            foreach (var at in strangers.Where(at => at is > 0 and < 337))
                rig.Opening(last + at, PotEntity + 1);
            if (own)
                rig.Opening(last + 337, PotEntity);
            foreach (var at in strangers.Where(at => at > 337))
                rig.Opening(last + at, PotEntity + 2);
            SilverPotRows(rig);
            var loot = rig.Finish(810039390);
            Assert.Equal(5, loot.Length);
            Assert.DoesNotContain(loot, o => o.ObjectId is { } id && id != PotEntity);
            if (named)
                AllFromCoffer(loot, PotEntity);
            else
                NoneFromCoffer(loot);
        }
    }

    [Fact]
    public void AStrangersCofferThatOpensInFrontOfMeGivesMeNothing()
    {
        // Targeted, in reach and opened by its owner, while a kill of mine pays. No award of a coffer is in front of it.
        var rig = new Rig { Coffer = PotEntity, CofferBase = SilverPot };
        var death = rig.Packet(810030000, 6, Me, Me, entity: Enemy);
        rig.Packet(810030300, 517, 4592, 7, Gold);
        rig.Opening(810030663, PotEntity);
        rig.Defeat(810034000);
        rig.Row(810034200, 4592, 7, 45044, 0, 0, 0);
        var gold = Assert.Single(rig.Finish(810034200));
        Assert.Equal(((byte?)LootSource.Enemy, (long?)death, (ulong?)null), (gold.LootSource, gold.PktOwnerSeq, gold.ObjectId));
    }

    [Fact]
    public void SomeoneElsesCofferOpeningInTheSameMomentLeavesMineOpen()
    {
        var rig = new Rig { Coffer = PotEntity, CofferBase = SilverPot };
        rig.Opening(810029000, PotEntity + 7);
        SilverPotPackets(rig);
        SilverPotRows(rig);
        NoneFromCoffer(rig.Finish(810039390));
    }

    [Fact]
    public void AnEngagementsPayBesideTheCofferStaysTheEngagements()
    {
        var rig = new Rig { Coffer = PotEntity, CofferBase = SilverPot };
        rig.Packet(810000000, 517, 2164, 20, Tomestone);
        rig.Packet(810000126, 517, 4592, 200, Silver);
        rig.Packet(810000193, 517, 1233, Paste, 5);
        SilverPotPackets(rig);
        rig.Row(810012728, 2164, 20, 48, 0, 0, 0);
        rig.Row(810012757, 4592, 200, 45043, 0, 0, 0);
        rig.Row(810012759, 1233, 50059, 5, 0, 0, 0);
        SilverPotRows(rig);
        rig.Linker.NoteEncounterEnd(Visit, 33, 810100, true);
        var loot = rig.Finish(810039390);
        var paid = loot.Where(o => o.LootSource == (byte)LootSource.CriticalEngagement).ToArray();
        Assert.Equal(new (uint?, uint?)[] { (Tomestone, 20), (Silver, 200), (Paste, 5) }, paid.Select(o => (o.GameId, o.Quantity)));
        AllFromCoffer(loot.Where(o => o.LootSource != (byte)LootSource.CriticalEngagement).ToArray(), PotEntity);
        Assert.Equal(8, loot.Length);
    }

    [Fact]
    public void AnEngagementsPayInsideTheCoffersMomentGivesTheCofferNothingAndTheEngagementNothingOfIts()
    {
        var rig = new Rig { Coffer = PotEntity, CofferBase = SilverPot };
        Exp(rig, 810024255, 480);
        rig.Packet(810028000, 517, 4592, 200, Silver);
        SilverPotPackets(rig);
        rig.Row(810037000, 4592, 200, 45043, 0, 0, 0);
        SilverPotRows(rig);
        rig.Linker.NoteEncounterEnd(Visit, 33, 810100, true);
        var loot = rig.Finish(810039390);
        Assert.Equal((byte)LootSource.CriticalEngagement, loot.Single(o => o.Quantity == 200).LootSource);
        Assert.Equal(5, loot.Count(o => o.Quantity != 200));
        NoneFromCoffer(loot.Where(o => o.Quantity != 200));
    }

    [Fact]
    public void AFatesPayInTheSameMomentStaysTheFates()
    {
        var rig = new Rig { Coffer = PotEntity, CofferBase = SilverPot };
        rig.Packet(810028000, 2353, 1977, 7);
        rig.Packet(810028300, 517, 4592, 70, Silver);
        SilverPotPackets(rig);
        rig.Row(810037000, 4592, 70, 45043, 0, 0, 0);
        SilverPotRows(rig);
        var loot = rig.Finish(810039390);
        var fate = loot.Single(o => o.Quantity == 70);
        Assert.Equal(((byte?)LootSource.Skirmish, (uint?)1977), (fate.LootSource, fate.FateRewardId));
        var rest = loot.Where(o => o.Quantity != 70).ToArray();
        NoneFromCoffer(rest);
        Assert.All(rest, o => Assert.Null(o.FateRewardId));
    }

    [Fact]
    public void AGapInThePacketsNamesNothing()
    {
        var rig = new Rig { Coffer = PotEntity, CofferBase = SilverPot };
        SilverPotPackets(rig);
        rig.Ledger.MarkGap("thread");
        SilverPotRows(rig);
        NoneFromCoffer(rig.Finish(810039390));
    }

    [Fact]
    public void TheCofferRecordListsEverythingThatNamesItOnceEvenBesideAKill()
    {
        var matcher = new BunnyCofferMatcher();
        var records = new List<Observation>();
        matcher.Found(new Observation { VisitId = Visit, TerritoryId = ForayZones.SouthHorn, ObservedAtMs = 1 }, 0, records.Add);
        matcher.Seen(new CofferSighting(PotEntity, SilverPot, 2, new(3, 0, 0), default, 734, 734));
        foreach (var (item, quantity) in SilverPotLoot)
            matcher.Loot(item!.Value, quantity!.Value, 4625, true, true, PotEntity);
        matcher.Loot(FieldworkRows.GilItemId, 5000, 4625, false, false);
        matcher.Loot(Gold, 7, 4626, true, false); // a kill's
        matcher.Tick(13_000, records.Add);
        matcher.EndVisit(40_000, records.Add);
        var record = Assert.Single(records);
        Assert.Equal(PotEntity, record.ObjectId);
        Assert.Equal([[41773, 1], [41781, 2], [41757, 2], [45043, 300], [45044, 480], [1, 5000]], record.ReceivedItems);
    }
}
