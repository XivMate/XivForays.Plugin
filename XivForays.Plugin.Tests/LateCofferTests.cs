using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>A pot coffer's use message after its items, and a full purse in its block (24 Dec 2026).</summary>
public sealed partial class OccultPayTests
{
    private const long OpeningUs = 810031000, LateUseUs = OpeningUs + 77_500;

    private static Rig LatePot()
    {
        var rig = new Rig { Coffer = PotEntity, CofferBase = SilverPot };
        SilverPotPackets(rig, opening: false);
        rig.Opening(OpeningUs, PotEntity, message: false);
        SilverPotRows(rig);
        Assert.Equal(5, rig.Waits.Count);
        Assert.Empty(rig.Sent);
        return rig;
    }

    private static Observation[] Loot(Rig rig)
    {
        rig.Linker.Tick(900_000, (d, _, _, _) => d, rig.Send);
        return rig.Sent.Where(o => o.Kind == ObservationKind.Loot).ToArray();
    }

    private static void All(Observation[] loot, CofferProof proof) =>
        Assert.All(loot, o => Assert.Equal((byte)proof, o.CofferProof));

    [Fact]
    public void AUseMessageAfterTheItemsStillNamesTheCoffer()
    {
        var rig = LatePot();
        rig.Waits.Tick(OpeningUs + 60_000, Visit, rig.Ledger);
        Assert.Equal(5, rig.Waits.Count);
        rig.Use(LateUseUs, PotEntity);
        rig.Waits.Tick(LateUseUs + 1, Visit, rig.Ledger);
        Assert.Equal(0, rig.Waits.Count);
        var loot = Loot(rig);
        Assert.Equal(SilverPotLoot, loot.Select(o => (o.GameId, o.Quantity)));
        AllFromCoffer(loot, PotEntity);
        All(loot, CofferProof.Used);
    }

    [Fact]
    public void WithoutAMessageTheItemsLeaveRightAfterTheWaitAndNameNothing()
    {
        var rig = LatePot();
        rig.Waits.Tick(OpeningUs + PacketLedger.UseUs, Visit, rig.Ledger);
        Assert.Equal(5, rig.Waits.Count);
        rig.Waits.Tick(OpeningUs + PacketLedger.UseUs + 1, Visit, rig.Ledger);
        Assert.Equal(0, rig.Waits.Count);
        var loot = Loot(rig);
        Assert.Equal(5, loot.Length);
        NoneFromCoffer(loot);
        All(loot, CofferProof.NotSeen);
        Assert.All(loot, o => Assert.True(o.CofferUnclear));
    }

    [Fact]
    public void ALateMessageFromSomebodyElseNamesNothing()
    {
        var rig = LatePot();
        rig.Use(LateUseUs, PotEntity, own: false);
        rig.Waits.Tick(LateUseUs + 1, Visit, rig.Ledger);
        var loot = Loot(rig);
        NoneFromCoffer(loot);
        All(loot, CofferProof.Stranger);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LeavingTheVisitAnswersAtOnce(bool message)
    {
        var rig = LatePot();
        if (message) rig.Use(OpeningUs + 20_000, PotEntity);
        rig.Waits.Tick(OpeningUs + 20_001, Guid.NewGuid(), rig.Ledger);
        Assert.Equal(0, rig.Waits.Count);
        var loot = Loot(rig);
        Assert.Equal(5, loot.Length);
        All(loot, message ? CofferProof.Used : CofferProof.NotSeen);
    }

    [Fact]
    public void PacketsForgottenDuringTheWaitLeaveTheItemsAsTheyWereAtTheRow()
    {
        var rig = LatePot();
        var next = Guid.NewGuid();
        rig.Ledger.EnsureScope(next, ForayZones.NorthHorn, 1);
        rig.Waits.Tick(OpeningUs + 30_000, next, rig.Ledger);
        var loot = Loot(rig);
        Assert.Equal(5, loot.Length);
        NoneFromCoffer(loot);
        All(loot, CofferProof.NotSeen);
        Assert.All(loot, o => Assert.True(o.CofferUnclear));
    }

    [Fact]
    public void ClosingThePluginLosesNothingAndSharingOffDropsTheWait()
    {
        var closing = LatePot();
        closing.Waits.Flush(closing.Ledger);
        closing.Linker.FlushLoot(closing.Send);
        Assert.Equal(5, closing.Sent.Count);
        All([.. closing.Sent], CofferProof.NotSeen);

        var off = LatePot();
        off.Waits.Clear();
        off.Waits.Tick(long.MaxValue, Visit, off.Ledger);
        Assert.Empty(Loot(off));
    }

    [Fact]
    public void ASecondCofferDuringTheWaitKeepsEachItsOwnItems()
    {
        const uint second = PotEntity + 1;
        var rig = LatePot();
        rig.Objects[second] = GoldPot;
        rig.Packet(OpeningUs + 40_000, 517, 1232, 41760);
        rig.Packet(OpeningUs + 40_100, 517, 4592, 100, Silver);
        rig.Packet(OpeningUs + 40_200, 517, 4592, 160, Gold);
        rig.Opening(OpeningUs + 40_500, second, by: true);
        rig.Row(OpeningUs + 48_000, 1232, 41760, 0);
        Assert.Equal(5, rig.Waits.Count);
        rig.Use(LateUseUs, PotEntity);
        rig.Waits.Tick(LateUseUs + 1, Visit, rig.Ledger);
        var loot = Loot(rig);
        Assert.Equal((ulong?)second, loot.Single(o => o.GameId == 41760).ObjectId);
        AllFromCoffer(loot.Where(o => o.GameId != 41760).ToArray(), PotEntity);
    }

    [Fact]
    public void ASecondOpeningInTheSameMomentLeavesTheWaitingItemsOpen()
    {
        var rig = LatePot();
        rig.Opening(OpeningUs + 5_000, PotEntity + 1, message: false);
        rig.Use(LateUseUs, PotEntity);
        rig.Waits.Tick(LateUseUs + 1, Visit, rig.Ledger);
        var loot = Loot(rig);
        NoneFromCoffer(loot);
        All(loot, CofferProof.Mixed);
    }

    private const uint Full = 4577;

    // South Horn, 24 Dec 2026, gold pot: silver full, so the game's "you can't take any more" stands where the silver would.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AFullPurseStillLetsTheCofferBeNamed(bool silverFull, bool goldFull)
    {
        var rig = new Rig { Coffer = PotEntity, CofferBase = GoldPot };
        rig.Packet(810029659, 517, 1232, 41773);
        rig.Packet(810030388, 517, 1233, 41781, 2);
        if (silverFull) rig.Packet(810030479, 517, Full, Silver);
        else rig.Packet(810030479, 517, 4592, 300, Silver);
        if (goldFull) rig.Packet(810030663, 517, Full, Gold);
        else rig.Packet(810030663, 517, 4592, 480, Gold);
        rig.Opening(OpeningUs, PotEntity);
        rig.Row(810038262, 1232, 41773, 0);
        rig.Row(810038685, 1233, 41781, 2);
        if (!silverFull) rig.Row(810038768, 4592, 300, 45043, 0, 0, 0);
        if (!goldFull) rig.Row(810039365, 4592, 480, 45044, 0, 0, 0);
        var loot = rig.Finish(810039390);
        List<(uint?, uint?)> expected = [(41773, 1), (41781, 2)];
        if (!silverFull) expected.Add((Silver, 300));
        if (!goldFull) expected.Add((Gold, 480));
        Assert.Equal(expected, loot.Select(o => (o.GameId, o.Quantity)));
        AllFromCoffer(loot, PotEntity);
    }

    [Theory]
    [InlineData(false)] // No coffer opens.
    [InlineData(true)] // One opens too late to belong.
    public void AFullPurseOutsideACoffersBlockChangesNothing(bool opening)
    {
        Observation[] Run(bool full)
        {
            var rig = new Rig { Coffer = PotEntity, CofferBase = GoldPot };
            rig.Packet(810029659, 517, 1232, 41773);
            if (full) rig.Packet(810030479, 517, Full, Silver);
            rig.Packet(810030663, 517, 4592, 480, Gold);
            if (opening) rig.Opening(810030663 + PacketLedger.CofferBlockUs + 1_000, PotEntity);
            rig.Row(810060000, 1232, 41773, 0);
            rig.Row(810060100, 4592, 480, 45044, 0, 0, 0);
            return rig.Finish(810060100);
        }

        static object Source(Observation o) =>
            (o.GameId, o.Quantity, o.LootSource, o.ObjectId, o.CofferProof, o.CofferUnclear);
        Assert.Equal(Run(false).Select(Source), Run(true).Select(Source));
    }
}
