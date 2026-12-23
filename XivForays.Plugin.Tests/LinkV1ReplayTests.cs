using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class LinkV1ReplayTests
{
    private static LinkRule.Result Replay(
        LinkV1ReplayData.Case award, DropTable table)
    {
        const long tick = 4_000_000;
        // These fixtures have gaps only. Assign synthetic sequences in chronological
        // order, leaving a slot for the award before any negative-gap deaths.
        var awardSeq = award.Deaths.Count(d => d.GapUs >= 0) + 1L;
        var deaths = award.Deaths.OrderByDescending(d => d.GapUs).Select((d, i) =>
            new LinkRule.Death(tick - d.GapUs, d.Killer == 3 ? 0xE0000000u : (uint)d.Killer, d.Base,
                i + (d.GapUs >= 0 ? 1L : 2L))).ToArray();
        return LinkRule.Evaluate(tick, awardSeq, 1, award.Item, deaths, table);
    }

    [Fact]
    public void EmbeddedTableMatchesConfirmedRewardsAndLeavesOtherSourcesOpen()
    {
        var results = LinkV1ReplayData.Cases.Select(c => (Award: c, Link: Replay(c, DropTable.Embedded))).ToArray();
        var confirmed = results.Where(r => r.Award.Confirmed != null).ToArray();
        Assert.Equal(6, confirmed.Length);
        Assert.All(confirmed, r =>
        {
            Assert.True(r.Link.Linked);
            Assert.Equal((long)r.Award.Deaths.Count(d => d.GapUs >= 0), r.Link.DeathSeq);
            Assert.Equal(LinkRule.TableVerdict.Agrees, r.Link.Table);
        });
        Assert.All(results.Where(r => r.Award.Item is 30888 or 30889 or 30892 or 31351 or 31357 or 30893),
            r => Assert.False(r.Link.Linked));
        var care = Assert.Single(results, r => r.Award.Time == "22:55:21" && r.Award.Item == 30888);
        Assert.False(care.Link.Linked);

        // 134 awards: 8 linked, 126 unknown, 0 links with an unknown table entry.
        Assert.Equal(8, results.Count(r => r.Link.Linked));
        Assert.Equal(126, results.Count(r => !r.Link.Linked));
        Assert.Equal(0, results.Count(r => r.Link.Table == LinkRule.TableVerdict.TableUnknown));
    }

    [Fact]
    public void MissingEnemyDoesNotVetoAnOtherwiseConfirmedLink()
    {
        var nimrod = Assert.Single(LinkV1ReplayData.Cases, c => c.Confirmed == "nimrod");
        var link = Replay(nimrod, new DropTable([]));
        Assert.True(link.Linked);
        Assert.Equal(LinkRule.TableVerdict.TableUnknown, link.Table);
    }
}
