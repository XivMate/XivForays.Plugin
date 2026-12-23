using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// All 21 demiatma of one player's combat logs, South Horn, 28 May to 1 Jun 2025. From the log: the item, the event, the lines
/// beside it, every enemy that died around it, who hit and who killed it, and when the engagement ended. No plugin capture of a
/// demiatma exists, so the packets and their spacing are placed as captured for other rewards of the same events (a soul shard
/// on 8 Dec 2026, a FATE's notes on 23 Dec 2026). The log gives chat lines to about half a second. Item ids are fixtures.
/// </summary>
public sealed partial class OccultPayTests
{
    private const long DemiAt = 500_000_000;
    private const HitProof Ours = HitProof.Hit, Theirs = HitProof.NotOurs, Unseen = HitProof.SeenLate;

    private static void Die(Rig rig, int i, int ms, HitProof proof, ObjectCategory by)
    {
        var at = DemiAt + ms * 1000L;
        var killer = by == ObjectCategory.Self ? Me : by == ObjectCategory.Party ? Me + 1 : Me + 9;
        rig.Packet(at, 6, killer, killer, entity: Enemy + (uint)i, proof: proof);
        rig.Defeat(at + 4_000, new Guid(30 + i, 0, 0, new byte[8]), by);
    }

    [Theory]
    [InlineData("28 May 22:05:23", 1, 5, 21, 10, true, 0, 0)]
    [InlineData("29 May 19:15:21", 1, 5, 97, 10, true, 0, 0)]
    [InlineData("29 May 20:46:51", 3, 13, -13, 10, false, 1987, 3)]
    [InlineData("29 May 21:09:24", 2, 15, -297, 10, false, 1687, 3)]
    [InlineData("29 May 21:52:51", 3, 9, -302, 10, true, 1705, 2)]
    [InlineData("29 May 23:03:22", 2, 15, 12, 0, false, 2010, 3)]
    [InlineData("29 May 23:24:52", 3, 13, 6, 0, false, 1995, 3)]
    [InlineData("31 May 13:42:28", 3, 11, -311, 0, false, 1692, 3)]
    [InlineData("31 May 16:09:35", 1, 5, -438, 0, false, 1554, 3)]
    [InlineData("31 May 16:20:37", 5, 2, 79, 0, false, 2076, 3)]
    [InlineData("31 May 19:33:10", 4, 14, -38, 0, false, 1960, 3)]
    [InlineData("1 Jun 00:14:54", 0, 1, 7, 0, false, 2007, 3)]
    public void AnEngagementsDemiatmaNamesIt(string when, uint kind, uint engagement, int endMs, uint tomestones, bool extra,
        int bossMs, int bossBy)
    {
        var item = 47744 + kind;
        var rig = new Rig();
        Exp(rig, DemiAt - 10_000, 480);
        if (tomestones > 0) rig.Packet(DemiAt - 9_760, 517, 2164, tomestones, Tomestone);
        rig.Packet(DemiAt - 9_700, 517, 4592, 200, Silver);
        rig.Packet(DemiAt - 8_850, 517, 1232, item);
        if (extra) rig.Packet(DemiAt - 8_800, 517, 1232, 47000);
        if (tomestones > 0) rig.Row(DemiAt, 2164, (int)tomestones, (int)Tomestone, 0, 0, 0);
        rig.Row(DemiAt + 3, 4592, 200, (int)Silver, 0, 0, 0);
        rig.Row(DemiAt + 22, 1232, (int)item, 0, 0, 0, 0);
        if (extra) rig.Row(DemiAt + 23, 1232, 47000, 0, 0, 0, 0);
        rig.Linker.NoteEncounterEnd(Visit, engagement, DemiAt / 1000 + endMs, true);
        // The boss falls about two seconds after the reward.
        if (bossMs > 0) Die(rig, 0, bossMs, Ours, (ObjectCategory)bossBy);
        var loot = rig.Finish(DemiAt + 3_000_000);
        Assert.True(loot.Length == 2 + (tomestones > 0 ? 1 : 0) + (extra ? 1 : 0), when);
        Assert.Single(loot, o => o.GameId == item && o.Quantity == 1);
        Assert.All(loot, o => Assert.Equal(((byte?)LootSource.CriticalEngagement, (uint?)engagement, (Guid?)null),
            (o.LootSource, o.EncounterId, o.DefeatTrackId)));
    }

    private static Observation FateDemiatma(uint kind, uint fate, (int Ms, HitProof Proof, ObjectCategory By)[] deaths,
        (uint Fate, int BeforeMs)? other = null)
    {
        var item = 47744 + kind;
        var rig = new Rig { FateCandidate = fate };
        var end = DemiAt - 129_232;
        if (other is { } o && o.BeforeMs > 1000) rig.Packet(end - o.BeforeMs * 1000L, 2357, o.Fate);
        for (var i = 0; i < deaths.Length; i++) Die(rig, i, deaths[i].Ms, deaths[i].Proof, deaths[i].By);
        if (other is { } near && near.BeforeMs <= 1000) rig.Packet(end - near.BeforeMs * 1000L, 2357, near.Fate);
        rig.Packet(end, 2357, fate);
        rig.Packet(end + 366, 2353, fate, 10);
        Exp(rig, DemiAt - 17_094, 80, 0);
        rig.Packet(DemiAt - 16_826, 517, 4592, 30, Silver);
        rig.Row(DemiAt - 1_629, 4592, 30, (int)Silver, 0, 0, 0);
        rig.Row(DemiAt, 2071, (int)item);
        var drop = Assert.Single(rig.Finish(DemiAt + 3_000_000), l => l.NoticeRow == 2071);
        Assert.Equal((item, 1u), (drop.GameId!.Value, drop.Quantity!.Value));
        Assert.Null(drop.DefeatTrackId);
        return drop;
    }

    private const ObjectCategory Stranger = ObjectCategory.OtherPlayer;

    public static TheoryData<string, uint, uint, object> FateCases => new()
    {
        { "29 May 20:15:02", 1, 1969, new[] { (-971, Ours, Stranger) } },
        { "29 May 20:48:46", 0, 1963, new[] { (-1201, Ours, Stranger) } },
        { "29 May 21:22:15", 4, 1972, new[] { (-868, Ours, Stranger) } },
        { "29 May 22:54:34", 3, 1965, new[] { (-1337, Ours, Stranger) } },
        { "30 May 11:03:58", 3, 1965, new[] { (-1379, Ours, Stranger) } },
        { "31 May 13:03:35", 2, 1966, new[] { (-1201, Ours, Stranger), (-534, Theirs, Stranger) } },
        { "31 May 16:12:12", 5, 1971, new[] { (-1291, Ours, Stranger), (-1287, Unseen, Stranger), (-1287, Theirs, Stranger) } },
        { "31 May 17:18:38", 1, 1969, new[] { (-982, Ours, ObjectCategory.Self) } }
    };

    [Theory]
    [MemberData(nameof(FateCases))]
    public void AFatesDemiatmaNamesItAndNotTheEnemyThatFellWithIt(string when, uint kind, uint fate, object deaths)
    {
        var drop = FateDemiatma(kind, fate, ((int, HitProof, ObjectCategory)[])deaths);
        Assert.True((drop.LootSource, drop.FateRewardId) == ((byte?)LootSource.Skirmish, (uint?)fate), when);
    }

    // 30 May 11:01:58: FATE 1976 left the map 1.424 s before FATE 1971. He hit 1971's boss, and 1971 gave the same demiatma the
    // next day. When both ends fall into the line's moment, nothing says which of them paid.
    [Theory]
    [InlineData(1424, true)]
    [InlineData(100, false)]
    [InlineData(0, false)]
    public void TwoFatesThatEndTogetherStayOpenWithBothAsCandidates(int apartMs, bool named)
    {
        var drop = FateDemiatma(5, 1971, [(-909, Ours, Stranger), (-909, Unseen, Stranger), (-909, Unseen, Stranger)], (1976, apartMs));
        if (named)
            Assert.Equal(((byte?)LootSource.Skirmish, (uint?)1971), (drop.LootSource, drop.FateRewardId));
        else
        {
            Assert.Equal(((byte?)LootSource.NotKnown, (uint?)null), (drop.LootSource, drop.FateRewardId));
            Assert.Equal([1971u, 1976u], drop.PktFateIds!.Order());
        }
    }
}
