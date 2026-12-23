using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Field coffers of 23 Dec 2026, North Horn. Items, amounts, ticks, coffer ids and the distances to the two nearest coffers are
/// the stored records'. The build before needed the coffer as the target and left those from 17:00 on without a source. No
/// target goes into the rule any more. Whether another player stood there was not stored.
/// </summary>
public sealed partial class OccultPayTests
{
    private static Observation[] Bronze(long tick, ulong coffer, float near, ulong other, float far, Action<Rig>? around = null)
    {
        var rig = new Rig(ForayZones.NorthHorn) { Coffer = coffer, CofferDistance = near };
        rig.MoreCoffers[other] = far;
        around?.Invoke(rig);
        rig.Row(tick, 1232, 8143, 0);
        return rig.Finish(tick);
    }

    [Theory]
    [InlineData(69657410, 1073742715ul, 3.3f, 1073742751ul, 90f)] // 16:08:26, named before too; the second coffer is made up
    [InlineData(354993681, 1073742717ul, 2.9f, 1073742716ul, 167.5f)] // 16:13:11, named before too
    [InlineData(3222049352, 1073742736ul, 2.0f, 1073742692ul, 535.6f)] // 17:00:58
    [InlineData(3243607918, 1073742732ul, 3.1f, 1073742736ul, 274.3f)] // 17:01:20
    [InlineData(3265313034, 1073742709ul, 1.9f, 1073742753ul, 78.1f)] // 17:01:42
    public void ABronzeCofferIsTheOnlyOneInReach(long tick, ulong coffer, float near, ulong other, float far)
    {
        var item = Assert.Single(Bronze(tick, coffer, near, other, far));
        Assert.Equal(((byte?)LootSource.Coffer, (ulong?)coffer, (byte?)CofferProof.OnlyOne), (item.LootSource, item.ObjectId, item.CofferProof));
        Assert.Null(item.CofferCandidates);
    }

    [Fact]
    public void TheSilverCofferOf170201NamesItsGoldAndItsItem()
    {
        const ulong coffer = 1073742753;
        var rig = new Rig(ForayZones.NorthHorn) { Coffer = coffer, CofferDistance = 2.4f };
        rig.MoreCoffers[1073742709] = 78.8f;
        rig.Packet(3284368161, 517, 4592, 160, 51976);
        rig.Packet(3284368224, 517, 4592, 16, 51976);
        rig.Row(3284373919, 4592, 160, 51976, 0, 0, 0);
        rig.Row(3284373991, 4592, 16, 51976, 0, 0, 0);
        rig.Row(3284374003, 1232, 20477, 0);
        var loot = rig.Finish(3284374003);
        Assert.Equal(new (uint?, uint?)[] { (51976, 160), (51976, 16), (20477, 1) }, loot.Select(o => (o.GameId, o.Quantity)));
        Assert.All(loot, o => Assert.Equal(((byte?)LootSource.Coffer, (ulong?)coffer), (o.LootSource, o.ObjectId)));
    }

    [Theory]
    [InlineData("two in reach", CofferProof.Several)]
    [InlineData("a stranger beside it", CofferProof.Stranger)]
    [InlineData("a stranger further off", CofferProof.OnlyOne)]
    [InlineData("none in reach", CofferProof.NotSeen)]
    [InlineData("my kill", CofferProof.OtherPayer)]
    [InlineData("another player's kill", CofferProof.OnlyOne)]
    [InlineData("a FATE ends", CofferProof.OtherPayer)]
    [InlineData("an encounter ends", CofferProof.OtherPayer)]
    public void ADoubtLeavesTheFieldCofferOpenWithItsCandidatesAndTheReason(string doubt, object why)
    {
        const ulong coffer = 1073742736;
        const long tick = 3222049352;
        var item = Assert.Single(Bronze(tick, coffer, doubt == "none in reach" ? 10.1f : 2f, coffer + 1, doubt == "two in reach" ? 9f : 78f, rig =>
        {
            if (doubt.StartsWith("a stranger ")) rig.Strangers.Add(doubt == "a stranger beside it" ? 6.9f : 7.1f);
            if (doubt.EndsWith("kill"))
            {
                var by = doubt == "my kill" ? Me : Me + 1;
                rig.Packet(tick - 2_000_000, 6, by, by, entity: Enemy);
                rig.Defeat(tick - 1_996_000, by: by == Me ? ObjectCategory.Self : ObjectCategory.OtherPlayer);
            }
            if (doubt == "a FATE ends") rig.Linker.NoteFateEnd(Visit, 2072, tick / 1000 - 1_000);
            if (doubt == "an encounter ends") rig.Linker.NoteEncounterEnd(Visit, 38, tick / 1000 - 1_000, true);
        }));
        Assert.Equal((byte)(CofferProof)why, item.CofferProof);
        var named = (CofferProof)why == CofferProof.OnlyOne;
        Assert.Equal(((byte?)(named ? LootSource.Coffer : LootSource.NotKnown), named ? coffer : (ulong?)null), (item.LootSource, item.ObjectId));
        Assert.Null(item.DefeatTrackId);
        Assert.Null(item.FateRewardId);
        Assert.Null(item.EncounterId);
        Assert.Equal(named || doubt == "none in reach" ? null : doubt == "two in reach" ? [coffer, coffer + 1] : new[] { coffer },
            item.CofferCandidates);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AwardedGoldBetweenTwoCoffersOrBesideAStrangerStaysOpen(bool stranger)
    {
        var rig = Field();
        if (stranger) rig.Strangers.Add(2f);
        else rig.MoreCoffers[FieldEntity + 1] = 8f;
        FieldPackets(rig);
        FieldRows(rig);
        var loot = FieldLoot(rig);
        Assert.Equal(3, loot.Length);
        Assert.All(loot, o => Assert.True(IsOpen(o)));
        Assert.All(loot, o => Assert.Equal((byte)(stranger ? CofferProof.Stranger : CofferProof.Several), o.CofferProof));
        Assert.All(loot, o => Assert.Equal(stranger ? [FieldEntity] : new[] { FieldEntity, FieldEntity + 1 }, o.CofferCandidates));
    }
}
