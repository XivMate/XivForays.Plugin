using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

// Field coffers whose reward comes with award packets. Amounts, order and spans are those of the silver coffer in the North Horn
// of 23 Dec 2026, 15:43:58 (160 gold, 160 gold, 100 silver within 0.15 ms). The row delay is a fixture.
public sealed partial class OccultPayTests
{
    private const ulong FieldEntity = 1073742755;
    private const long FieldAt = 900_000_000;

    private static Rig Field(uint zone = ForayZones.NorthHorn, float distance = 1.4f, bool target = true) =>
        new(zone) { Coffer = target ? FieldEntity : null, CofferDistance = distance };

    private static (uint Silver, uint Gold) Money(uint zone) => zone == ForayZones.NorthHorn ? (51975u, 51976u) : (45043u, 45044u);

    private static void FieldPackets(Rig rig, uint zone = ForayZones.NorthHorn, long at = FieldAt)
    {
        var (silver, gold) = Money(zone);
        rig.Packet(at, 517, 4592, 160, gold);
        rig.Packet(at + 75, 517, 4592, 160, gold);
        rig.Packet(at + 150, 517, 4592, 100, silver);
    }

    private static void FieldRows(Rig rig, uint zone = ForayZones.NorthHorn, long at = FieldAt)
    {
        var (silver, gold) = Money(zone);
        rig.Row(at + 9_000, 4592, 160, (int)gold, 0, 0, 0);
        rig.Row(at + 9_001, 4592, 160, (int)gold, 0, 0, 0);
        rig.Row(at + 9_002, 4592, 100, (int)silver, 0, 0, 0);
    }

    private static Observation[] FieldLoot(Rig rig) => rig.Finish(FieldAt + 9_002);
    private static bool OfField(Observation o) => o.LootSource == (byte)LootSource.Coffer && o.ObjectId == FieldEntity;
    private static bool IsOpen(Observation o) => o is { LootSource: null or 0, ObjectId: null, DefeatTrackId: null, FateRewardId: null, EncounterId: null };

    [Theory]
    [InlineData(ForayZones.NorthHorn)]
    [InlineData(ForayZones.SouthHorn)]
    public void TheSilverFieldCofferNamesAllThreeAwards(uint zone)
    {
        var rig = Field(zone);
        FieldPackets(rig, zone);
        FieldRows(rig, zone);
        var loot = FieldLoot(rig);
        Assert.Equal([160u, 160u, 100u], loot.Select(o => o.Quantity!.Value));
        Assert.Equal(3, loot.Select(o => o.PktSeq).Distinct().Count());
        Assert.All(loot, o => Assert.True(OfField(o)));
        Assert.All(loot, o => Assert.Null(o.ExpLinkCandidates));
    }

    [Fact]
    public void AnItemInTheSameBlockNamesTheCofferToo()
    {
        // Combat log, North Horn, 31 Oct 2026: 10 silver, 160 gold and a materia in one second. Order and spans assumed.
        var rig = Field();
        rig.Packet(FieldAt, 517, 4592, 10, 51975);
        rig.Packet(FieldAt + 75, 517, 4592, 160, 51976);
        rig.Packet(FieldAt + 150, 517, 1232, 41776);
        rig.Row(FieldAt + 9_000, 4592, 10, 51975, 0, 0, 0);
        rig.Row(FieldAt + 9_001, 4592, 160, 51976, 0, 0, 0);
        rig.Row(FieldAt + 9_002, 1232, 41776, 0);
        var loot = FieldLoot(rig);
        Assert.Equal(3, loot.Length);
        Assert.All(loot, o => Assert.True(OfField(o)));
    }

    [Theory]
    [InlineData("far")]
    [InlineData("no target")]
    [InlineData("gap")]
    [InlineData("another coffer opens")]
    [InlineData("encounter end before")]
    [InlineData("encounter end after")]
    [InlineData("fate end")]
    [InlineData("fate pays")]
    [InlineData("death 60 ms before")]
    public void AnyDoubtLeavesTheFieldCofferOpenAndGivesItToNobody(string doubt)
    {
        var rig = Field(distance: doubt == "far" ? 10.1f : 1.4f, target: doubt != "no target");
        if (doubt == "death 60 ms before")
        {
            rig.Packet(FieldAt - 60_000, 6, Me, Me, entity: Enemy);
            rig.Defeat(FieldAt - 56_000);
        }
        if (doubt == "fate pays")
            rig.Packet(FieldAt - 60_000, 2353, 2072, 7);
        FieldPackets(rig);
        if (doubt == "another coffer opens")
            rig.Opening(FieldAt + 500, 1073750000);
        if (doubt == "gap")
            rig.Ledger.MarkGap("thread");
        if (doubt == "encounter end before")
            rig.Linker.NoteEncounterEnd(Visit, 38, FieldAt / 1000 - 1_000, true);
        FieldRows(rig);
        if (doubt == "encounter end after")
            rig.Linker.NoteEncounterEnd(Visit, 38, FieldAt / 1000 + 700, true);
        if (doubt == "fate end")
            rig.Linker.NoteFateEnd(Visit, 2072, FieldAt / 1000 + 100);
        var loot = FieldLoot(rig);
        Assert.Equal(3, loot.Length);
        Assert.All(loot, o => Assert.True(IsOpen(o), $"{doubt}: {o.LootSource} {o.ObjectId} {o.FateRewardId} {o.EncounterId}"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACofferRightAfterAnEngagementsPayoutIsNotTheEngagements(bool targeted)
    {
        foreach (var gapUs in new[] { 3_000L, 60_000L, 900_000L })
        {
            var rig = Field(target: targeted);
            var pay = FieldAt - gapUs - 11_400;
            Exp(rig, pay, 480);
            rig.Packet(pay + 3_623, 517, 2164, 20, 48);
            rig.Packet(pay + 3_745, 517, 4592, 200, 51975);
            rig.Packet(pay + 11_397, 517, 1233, Paste, 5);
            var together = gapUs < 10_000;
            if (together)
                FieldPackets(rig);
            var payRows = pay + 22_000;
            rig.Row(payRows, 2164, 20, 48, 0, 0, 0);
            rig.Row(payRows + 1, 4592, 200, 51975, 0, 0, 0);
            rig.Row(payRows + 2, 1233, 50059, 5, 0, 0, 0);
            if (!together)
                FieldPackets(rig);
            FieldRows(rig);
            rig.Linker.NoteEncounterEnd(Visit, 38, FieldAt / 1000 + 100, true);
            var loot = FieldLoot(rig);
            var silver = loot.Single(o => o.Quantity == 200);
            Assert.Equal(((byte?)LootSource.CriticalEngagement, (uint?)38), (silver.LootSource, silver.EncounterId));
            Assert.All(loot.Where(o => o.Quantity is 160 or 100), o => Assert.True(IsOpen(o), $"{gapUs} {o.Quantity} {o.LootSource}"));
            Assert.NotEqual((byte)LootSource.Coffer, loot.Single(o => o.Quantity == 5).LootSource);
        }
    }

    [Fact]
    public void AnEngagementsPayoutWithACofferTargetedStaysTheEngagements()
    {
        var rig = Field();
        Exp(rig, FieldAt, 480);
        rig.Packet(FieldAt + 3_745, 517, 4592, 200, 51975);
        rig.Packet(FieldAt + 3_812, 517, 1233, Paste, 5);
        rig.Row(FieldAt + 9_000, 4592, 200, 51975, 0, 0, 0);
        rig.Row(FieldAt + 9_001, 1233, 50059, 5, 0, 0, 0);
        rig.Linker.NoteEncounterEnd(Visit, 38, FieldAt / 1000 + 500, true);
        Assert.All(FieldLoot(rig), o => Assert.Equal(((byte?)LootSource.CriticalEngagement, (uint?)38), (o.LootSource, o.EncounterId)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // a mastered job: no EXP message, only the FATE's own broadcast in front
    public void AFatesPayoutWithACofferTargetedStaysTheFates(bool exp)
    {
        var rig = Field();
        rig.Packet(FieldAt - 340, 2353, 2072, 7);
        if (exp)
            Exp(rig, FieldAt - 128, 160);
        rig.Packet(FieldAt, 517, 4592, 70, 51975);
        FieldPackets(rig, at: FieldAt + 1_000);
        rig.Row(FieldAt + 9_000, 4592, 70, 51975, 0, 0, 0);
        FieldRows(rig, at: FieldAt + 1_000);
        var loot = rig.Finish(FieldAt + 11_000);
        var fate = loot.Single(o => o.Quantity == 70);
        Assert.Equal(((byte?)LootSource.Skirmish, (uint?)2072), (fate.LootSource, fate.FateRewardId));
        Assert.All(loot.Where(o => o.Quantity != 70), o => Assert.True(IsOpen(o)));
    }

    [Theory]
    [InlineData(-2_000)] // the kill just before the coffer
    [InlineData(1_000)]
    [InlineData(100_000)]
    public void AKillBesideTheCofferKeepsItsGold(long deathFromCoffer)
    {
        var rig = Field();
        void Kill()
        {
            rig.Packet(FieldAt + deathFromCoffer, 6, Me, Me, entity: Enemy);
            rig.Packet(FieldAt + deathFromCoffer + 385, 517, 4592, 9, 51976);
        }
        void KillRow(long at)
        {
            rig.Defeat(at);
            rig.Row(at + 200, 4592, 9, 51976, 0, 0, 0);
        }
        if (deathFromCoffer < 0)
        {
            Kill();
            FieldPackets(rig);
            KillRow(FieldAt + 2_000);
            FieldRows(rig);
        }
        else
        {
            FieldPackets(rig);
            if (deathFromCoffer < 9_000)
                Kill();
            FieldRows(rig);
            if (deathFromCoffer > 9_000)
                Kill();
            KillRow(FieldAt + Math.Max(deathFromCoffer, 9_000) + 4_000);
        }
        var loot = rig.Finish(FieldAt + 200_000);
        var kill = loot.Single(o => o.Quantity == 9);
        Assert.Equal(((byte?)LootSource.Enemy, (Guid?)Track), (kill.LootSource, kill.DefeatTrackId));
        Assert.All(loot.Where(o => o.Quantity != 9), o => Assert.True(deathFromCoffer < 0 ? IsOpen(o) : OfField(o), $"{o.Quantity} {o.LootSource}"));
    }

    // The amounts of 23 Dec 2026, North Horn: an encounter at 15:43:02 (tomestones at their cap) and a FATE at 15:46:54.
    // The order and spans are those of the captured payouts of 22 and 8 Dec.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheNorthsEncounterAndFatePayoutsKeepTheirSource(bool targeted)
    {
        var rig = Field(target: targeted);
        Exp(rig, FieldAt, 720, 50);
        rig.Packet(FieldAt + 3_623, 517, 2164, 20, 48);
        rig.Packet(FieldAt + 3_683, 517, 2175, 49);
        rig.Packet(FieldAt + 3_745, 517, 4592, 200, 51975);
        rig.Row(FieldAt + 27_400, 2164, 20, 48, 0, 0, 0);
        rig.Row(FieldAt + 27_431, 4592, 200, 51975, 0, 0, 0);
        rig.Linker.NoteEncounterEnd(Visit, 38, FieldAt / 1000 + 500, true);
        const long fate = FieldAt + 232_000_000;
        rig.Packet(fate - 340, 2353, 2072, 7);
        Exp(rig, fate - 128, 240, 50);
        rig.Packet(fate, 517, 4592, 70, 51975);
        Assert.All(rig.Finish(FieldAt + 27_431), o => Assert.Equal(38u, o.EncounterId));
        rig.Row(fate + 3_700, 4592, 70, 51975, 0, 0, 0);
        var loot = rig.Finish(fate + 3_700);
        Assert.Equal(3, loot.Length);
        Assert.Equal(((byte?)LootSource.Skirmish, (uint?)2072), (loot[^1].LootSource, loot[^1].FateRewardId));
    }

    [Fact]
    public void AKillSecondsBeforeDoesNotHideTheCoffer()
    {
        var rig = Field();
        rig.Packet(FieldAt - 2_000_000, 6, Me, Me, entity: Enemy);
        rig.Defeat(FieldAt - 1_996_000);
        FieldPackets(rig);
        FieldRows(rig);
        Assert.All(FieldLoot(rig), o => Assert.True(OfField(o)));
    }

    [Fact]
    public void AnAwardedItemAloneIsNotGivenToTheCoffer()
    {
        var rig = Field();
        rig.Packet(FieldAt, 517, 1232, 48157);
        rig.Row(FieldAt + 9_000, 1232, 48157, 0);
        Assert.True(IsOpen(Assert.Single(FieldLoot(rig))));
    }
}
