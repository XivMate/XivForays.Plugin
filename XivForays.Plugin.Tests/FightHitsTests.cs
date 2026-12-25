using System.Diagnostics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using Xunit.Abstractions;

namespace XivForays.Plugin.Tests;

/// <summary>Capture revision 85: every single hit of a fight on the death record, so that any rule about damage can be worked out again.</summary>
public sealed class FightHitsTests(ITestOutputHelper output)
{
    private const uint Me = 0x10000001, Friend = 0x10000002, Stranger = 0x10000004, MyPet = 0x40000011, Beast = 0x40000050,
        Lost = 0x40000099, Enemy = 0x40000001;

    private readonly struct World : IFightWorld
    {
        public bool TryOwner(uint entity, out uint owner)
        {
            owner = entity == MyPet ? Me : 0xE0000000;
            return entity != Lost;
        }
        public bool InAlliance(uint player) => false;
    }

    private static readonly Observation Death = new() { Kind = ObservationKind.DeathPacket, TerritoryId = ForayZones.Zadnor };

    private static void Blow(FightBook book, uint by, uint amount, long ms, uint hp, FightBlow blow = FightBlow.Hit, uint sequence = 0, uint enemy = Enemy)
    {
        var side = FightBook.Side(by, Me, [Friend], true, new World(), out var root);
        book.Add(enemy, 7, 5, hp, 1000, side, root, blow, amount, 1, true, sequence, 0, 5_000_000 + ms * 1000, root != by && root >> 28 == 1);
    }

    [Fact]
    public void EveryHitIsListedWithItsTimeAttackerSideAndKind()
    {
        var book = new FightBook();
        Blow(book, Me, 100, 0, 1000);
        Blow(book, Stranger, 200, 0, 900);
        Blow(book, MyPet, 10, 1_500, 700);
        Blow(book, Stranger, 50, 1_501, 690, FightBlow.Back);
        Blow(book, Friend, 5, 3_000, 640, FightBlow.Tick);
        Blow(book, Beast, 40, 3_100, 635);
        Blow(book, Lost, 30, 3_200, 595);
        Blow(book, 0xE0000000, 20, 3_300, 565, FightBlow.Tick);
        Blow(book, Me, 545, 4_000, 545, sequence: 9);
        Blow(book, Me, 545, 4_001, 0, sequence: 9); // The same message again.
        var death = DamageRecords.Fight(Death, book.Close(Enemy, 7, 5, 1, true, 9_002_000), 0);
        Assert.Equal([0, 100, 100, 0, 230, 200, 1_500, 103, 10, 1_501, 231, 50, 3_000, 312, 5, 3_100, 440, 40, 3_200, 550, 30,
            3_300, 52, 20, 4_000, 100, 545], death.FightHits!);
        Assert.Equal((4_002, null, null, null), (death.FightEndMs, death.FightHitsCut, death.FightHeals, death.FightHealsCut));

        // Worked out again from the hits alone: the sums, and the shares without what came back.
        var again = new int[FightBook.Sides];
        for (var i = 0; i < death.FightHits!.Length; i += 3) again[death.FightHits[i + 1] / 10 % 10] += death.FightHits[i + 2];
        Assert.Equal(death.FightDamage!, again);
    }

    [Fact]
    public void AttackerNumbersStartAgainWithEveryEnemyAndNoIdLeaves()
    {
        var book = new FightBook();
        Blow(book, Stranger, 10, 0, 1000);
        Blow(book, Friend, 10, 0, 1000, enemy: Enemy + 1);
        Blow(book, Stranger, 10, 5, 1000, enemy: Enemy + 1);
        var first = DamageRecords.Fight(Death, book.Close(Enemy, 7, 5, 1, true, 6_000_000), 0);
        var second = DamageRecords.Fight(Death, book.Close(Enemy + 1, 7, 5, 1, true, 6_000_000), 0);
        Assert.Equal([0, 130, 10], first.FightHits!);
        Assert.Equal([0, 110, 10, 5, 230, 10], second.FightHits!);
        PayloadPrivacyTests.AssertReviewed(second);
        var json = JsonSerializer.Serialize(second, ObservationJson.Options);
        foreach (var id in new[] { Me, Friend, Stranger, Enemy }) Assert.DoesNotContain(id.ToString(), json);
    }

    [Fact]
    public void HealingStandsApartReportedAndSeen()
    {
        var book = new FightBook();
        book.Heal(Enemy, 7, 5, 1000, FightSide.Npc, Beast, 50, 1, 5_000_000); // Before any damage: no fight yet.
        Assert.Equal(0, book.Count);
        Blow(book, Me, 400, 0, 1000, sequence: 2);
        book.Observe(Enemy, 7, 5, 600, 5_016_000);
        book.Heal(Enemy, 7, 5, 600, FightSide.Npc, Beast, 300, 3, 5_500_000);
        book.Heal(Enemy, 7, 5, 600, FightSide.Npc, Beast, 300, 3, 5_500_000);
        book.Observe(Enemy, 7, 5, 900, 5_900_000);
        Blow(book, Me, 900, 1_000, 900, sequence: 4);
        var death = DamageRecords.Fight(Death, book.Close(Enemy, 7, 5, 1, true, 6_000_000), 0);
        Assert.Equal([0, 100, 400, 1_000, 100, 900], death.FightHits!);
        Assert.Equal([500, 246, 300, 900, 57, 300], death.FightHeals!);
        Assert.Equal((1300, 300), (death.FightDamage![0], death.FightHealed));
        Assert.Equal((300u, 0u, 0u), (FightBook.Healing(4, 300, 0, 0), FightBook.Healing(3, 300, 0, 0), DamageAccumulator.Decode(4, 300)));
    }

    [Fact]
    public void AStarIsCutOffAndKeepsItsTrueSum()
    {
        var book = new FightBook(4);
        for (uint i = 0; i < 2_500; i++) Blow(book, 0x10000010 + i % 120, 7, i * 100, 1000);
        for (uint i = 0; i < 70; i++) { book.Observe(Enemy, 7, 5, 500); book.Observe(Enemy, 7, 5, 600); }
        var death = DamageRecords.Fight(Death, book.Close(Enemy, 7, 5, 1, true, 300_000_000), 0);
        Assert.Equal((FightBook.MaxHits * 3, 1_900), (death.FightHits!.Length, death.FightHitsCut));
        Assert.Equal((FightBook.MaxHeals * 3, 10), (death.FightHeals!.Length, death.FightHealsCut));
        Assert.Equal((17_500, 7_000), (death.FightDamage![3], death.FightHealed));
        Assert.Equal([10_000, 30, 7], death.FightHits[300..303]); // The 101st attacker has no number of their own.
        Blow(book, Me, 1, 0, 1000); // The place is used again and starts empty.
        Assert.Equal([0, 100, 1], book.Close(Enemy, 7, 5, 1, true, 5_000_000)!.Hits);
    }

    [Fact]
    public void ARaidsWorthOfHitsIsCheap()
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        var book = new FightBook();
        var memory = GC.GetAllocatedBytesForCurrentThread() - before;
        // 48 players on 24 enemies.
        void Raid(uint hits, uint seed)
        {
            for (uint i = 0; i < hits; i++) Blow(book, 0x10000010 + i % 48, 1000, i, 1000, sequence: seed + i, enemy: Enemy + i % 24);
        }
        Raid(60_000, 1); // Warm.
        var clock = new Stopwatch();
        before = GC.GetAllocatedBytesForCurrentThread();
        clock.Start();
        Raid(200_000, 100_000);
        var perHit = clock.Elapsed.TotalNanoseconds / 200_000;
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        clock.Restart();
        for (var frame = 0; frame < 1_000; frame++)
            for (uint i = 0; i < 24; i++) book.Observe(Enemy + i, 7, 5, 1000, frame);
        var perFrame = clock.Elapsed.TotalNanoseconds / 1_000;
        clock.Restart();
        var totals = book.Close(Enemy, 7, 5, 1, true, 5_000_000)!;
        var close = clock.Elapsed.TotalMicroseconds;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(DamageRecords.Fight(Death, totals, 0), ObservationJson.Options).Length;
        output.WriteLine($"memory {memory / 1024} KB, {perHit:F0} ns a hit, {perFrame:F0} ns a frame for 24 enemies, {close:F0} us a death, longest record {bytes} bytes");
        Assert.InRange(memory, 0, 4 * 1024 * 1024);
        Assert.InRange(perHit, 0, 20_000);
        Assert.InRange(bytes, 0, 16 * 1024);
    }

    [Fact]
    public void ThePartyNumberThePlaceAndTheLostRecordsAreThere()
    {
        var beat = Heartbeat.Create(new Observation { TerritoryId = ForayZones.Zadnor }, default, partyKey: 77, partyTotal: 3,
            serverOffsetMs: -40, recordsLost: [1, 2, 3, 4, 5, 6]);
        PayloadPrivacyTests.AssertReviewed(beat);
        Assert.Contains("\"recordsLost\":[1,2,3,4,5,6]", JsonSerializer.Serialize(beat, ObservationJson.Options));
        Assert.Equal((77L, (byte?)3, -40), (beat.PartyKey, beat.PartyTotal, beat.ServerOffsetMs));
        var death = DeathPackets.Create(Guid.NewGuid(), ForayZones.Zadnor, 1, 2, 3, 4, 5, ObjectCategory.Party, new(1, 2, 3), null);
        PayloadPrivacyTests.AssertReviewed(death);
        Assert.Equal((1f, 2f, 3f, (float?)null), (death.PlayerX, death.PlayerY, death.PlayerZ, death.DeathDistance));
        Assert.Null(DeathPackets.Create(Guid.NewGuid(), ForayZones.Zadnor, 1, 2, 3, 4, 5, ObjectCategory.Party, null, null).PlayerX);
    }
}
