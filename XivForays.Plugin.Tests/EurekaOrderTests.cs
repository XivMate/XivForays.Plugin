using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Capture revision 50: a Eureka item goes to the death straight before it. Times are recorded microseconds.</summary>
public sealed class EurekaOrderTests
{
    private static readonly Guid Visit = Guid.NewGuid();
    private const uint Logogram = 24007;

    private sealed class Rig
    {
        public readonly PacketLedger Ledger = new();
        private readonly uint zone;
        private long seq;
        public Rig(uint zone = ForayZones.EurekaHydatos) { this.zone = zone; Ledger.EnsureScope(Visit, zone, 1); }
        public long Death(long us, HitProof proof = HitProof.Hit)
        {
            Ledger.Add(++seq, us, 0x40000000 + (uint)seq, 6, 16, 0, 0, 0, 0, 0, proof);
            return seq;
        }
        public PacketLink Item(long us, uint item = Logogram)
        {
            Ledger.Add(++seq, us, 16, 517, 1233, item, 5, 0, 0, 0);
            return Ledger.LinkOf(seq)!;
        }
        public void Challenge(long us, uint entry, uint gil) => Ledger.NoteChallenge(++seq, us, entry, gil);
        public void Gil(long us, uint amount) => Ledger.Add(++seq, us, 16, 517, 1258, amount, 0, 0, 0, 0);
        public void FateEnd(long us) => Ledger.Add(++seq, us, 0, 2357, 1404, 0, 0, 0, 0, 0);
        public Observation GilRow(long us, uint amount) => PacketLootRecords.StampChallenge(new Observation
        {
            VisitId = Visit, TerritoryId = zone, Kind = ObservationKind.Loot, GameId = 1, Quantity = amount, NoticeRow = 1258
        }, us, Ledger);
    }

    [Theory]
    [InlineData(1_040, 54_208, 54_592)] // 23 Dec 2026, 17:50:31.
    [InlineData(200, 500, 660)]         // 17:59:35.
    public void TwoEnemiesDyingTogetherEachKeepTheirItem(long first, long death, long second)
    {
        var rig = new Rig();
        var a = rig.Death(0);
        Assert.Equal(a, rig.Item(first).OwnerDeathSeq);
        var b = rig.Death(death);
        var link = rig.Item(second);
        Assert.Equal((LinkVerdict.Linked, (long?)b, (long?)b, HitProof.Hit), (link.Verdict, link.OwnerDeathSeq, link.OrderDeathSeq, link.Proof));
        Assert.Equal([a, b], link.CandidateDeathSeqs);
    }

    [Theory]
    [InlineData(12_001, true)]
    [InlineData(300, false)] // Both deaths, then the item: whose is it?
    public void ADeathWithoutAnItemOnlyCompetesWhenItStandsTogether(long gap, bool linked)
    {
        var rig = new Rig();
        rig.Death(0);
        rig.Death(gap);
        Assert.Equal(linked ? LinkVerdict.Linked : LinkVerdict.GroupedSeveralDeaths, rig.Item(gap + 300).Verdict);
        // A second item could be the first enemy's late one.
        Assert.Equal(LinkVerdict.GroupedSeveralDeaths, rig.Item(gap + 600).Verdict);
    }

    [Fact]
    public void SeveralDeathsNeedAHitAndNothingBetweenAndNoDelay()
    {
        LinkVerdict Try(HitProof proof, long gap, bool fate)
        {
            var rig = new Rig();
            rig.Death(0);
            rig.Item(300);
            rig.Death(50_000, proof);
            if (fate) rig.FateEnd(50_100);
            return rig.Item(50_000 + gap).Verdict;
        }
        Assert.Equal(LinkVerdict.Linked, Try(HitProof.Reflected, 2_000, false));
        Assert.Equal(LinkVerdict.GroupedSeveralDeaths, Try(HitProof.Reflected, 2_001, false));
        Assert.Equal(LinkVerdict.GroupedSeveralDeaths, Try(HitProof.NotOurs, 300, false));
        Assert.Equal(LinkVerdict.GroupedSeveralDeaths, Try(HitProof.Hit, 300, true));
    }

    [Fact]
    public void ALateFirstItemKeepsItsKillButALateFurtherOneStaysOpen()
    {
        // 23 Dec 2026, 17:50:36: the challenge gil inside the block, the item 63.5 ms after the death.
        var rig = new Rig();
        var death = rig.Death(0);
        rig.Challenge(216, 64, 1000);
        rig.Gil(512, 1000);
        Assert.Equal(death, rig.Item(63_448).OwnerDeathSeq);
        // Two items of one kill follow each other at once. One 59 ms behind a finished kill is another enemy's, out of sight.
        Assert.Equal(death, rig.Item(63_748).OwnerDeathSeq);
        var late = rig.Item(122_748);
        Assert.Equal((LinkVerdict.Open, (long?)null), (late.Verdict, late.OwnerDeathSeq));
        Assert.Equal([death], late.CandidateDeathSeqs);
    }

    [Fact]
    public void OtherZonesKeepTheirOwnRule()
    {
        foreach (var zone in new[] { ForayZones.SouthHorn, ForayZones.NorthHorn, 920u })
        {
            var rig = new Rig(zone);
            rig.Death(0);
            rig.Item(300);
            Assert.Equal(LinkVerdict.Linked, rig.Item(60_000).Verdict);
            rig.Death(70_000);
            Assert.Equal(LinkVerdict.GroupedSeveralDeaths, rig.Item(70_300).Verdict);
        }
    }

    [Theory]
    [InlineData(ForayZones.EurekaHydatos)]
    [InlineData(920u)]
    [InlineData(975u)]
    public void ChallengeGilNamesItsEntry(uint zone)
    {
        // 23 Dec 2026, 17:55:11: two entries paid in one moment.
        var rig = new Rig(zone);
        rig.Challenge(0, 60, 1000);
        rig.Gil(48, 1000);
        rig.Challenge(64, 21, 10_000);
        rig.Gil(80, 10_000);
        var first = rig.GilRow(8_000, 1000);
        Assert.Equal(((byte?)LootSource.ChallengeLog, (uint?)60), (first.LootSource, first.ChallengeLogEntry));
        var sent = PacketStamp.AtEnqueue(rig.GilRow(8_001, 10_000), PacketPath.On, PacketPathWhy.None);
        Assert.Equal(((byte?)5, (uint?)21), (sent.LootSource, sent.ChallengeLogEntry));
        Assert.Null(rig.GilRow(8_002, 1000).ChallengeLogEntry);
    }

    [Fact]
    public void OtherGilStaysWithoutASource()
    {
        var coffer = new Rig();
        coffer.Challenge(0, 60, 1000);
        coffer.Gil(48, 1000);
        Assert.Null(coffer.GilRow(8_000, 10_000).LootSource); // A bunny coffer's gil.
        // The same amount from the log and from something else at once: open.
        var same = new Rig();
        same.Challenge(0, 21, 10_000);
        same.Gil(48, 10_000);
        same.Gil(60, 10_000);
        Assert.Null(same.GilRow(8_000, 10_000).LootSource);
        Assert.Null(new Rig().GilRow(8_000, 1000).LootSource);
        foreach (var horn in new[] { ForayZones.SouthHorn, ForayZones.NorthHorn })
        {
            Assert.False(PacketLedger.IsChallenge(523, horn));
            var rig = new Rig(horn);
            rig.Challenge(0, 60, 1000);
            rig.Gil(48, 1000);
            Assert.Null(rig.GilRow(8_000, 1000).LootSource);
        }
        Assert.True(PacketLedger.IsChallenge(523, ForayZones.EurekaHydatos));
    }
}
