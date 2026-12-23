using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class LinkRuleTests
{
    private const long Award = 4_000_000, AwardSeq = 8;
    private const uint Recipient = 1, Item = 42, Enemy = 10;
    private static readonly DropTable Table = new(new Dictionary<uint, uint[]> { [Enemy] = [Item] });

    [Theory]
    [InlineData(Recipient, false, (byte)1)]
    [InlineData(Recipient, true, (byte)1)]
    [InlineData(2u, true, (byte)2)]
    [InlineData(2u, false, null)]
    [InlineData(0u, true, null)]
    [InlineData(0xE0000000u, true, null)]
    public void OnlyTheLastDeathDeterminesTheKind(uint killer, bool party, byte? expected)
    {
        var result = LinkRule.Evaluate(Award, AwardSeq, Recipient, Item,
            [new(Award, killer, Enemy, 7, party), new(Award, 3, Enemy, 6, Party: true)], Table);
        Assert.Equal(expected, (byte?)result.Kind);
        Assert.Equal(expected.HasValue, result.Linked);
        Assert.Equal(expected.HasValue ? 7L : (long?)null, result.DeathSeq);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(69_000, true)]
    [InlineData(1_900_000, true)]
    [InlineData(2_000_000, true)]
    [InlineData(2_000_001, false)]
    [InlineData(-1, false)]
    public void CeilingIsInclusiveAndOnlyLooksBack(long gap, bool linked)
    {
        var result = LinkRule.Evaluate(Award, AwardSeq, Recipient, Item, [new(Award - gap, Recipient, Enemy, 7)], Table);
        Assert.Equal(linked, result.Linked);
        Assert.Equal(linked ? 7L : (long?)null, result.DeathSeq);
        Assert.Equal(linked ? LinkRule.TableVerdict.Agrees : LinkRule.TableVerdict.NotChecked, result.Table);
    }

    [Fact]
    public void PsoglavAwardLinksToTheSoleOwnDeath()
    {
        var result = LinkRule.Evaluate(1_716_928_948, 15744, Recipient, 30887,
            [new(1_716_859_989, Recipient, 11853, 15730)], DropTable.Embedded);
        Assert.True(result.Linked);
        Assert.Equal(LinkRule.TableVerdict.Agrees, result.Table);
        Assert.Equal(15730L, result.DeathSeq);
    }

    [Theory]
    [InlineData(2u, Recipient)]
    [InlineData(0u, Recipient)]
    [InlineData(0xE0000000u, Recipient)]
    [InlineData(0xE0000000u, 0xE0000000u)]
    [InlineData(0u, 0u)]
    public void OtherOrMissingKillerCannotLink(uint killer, uint recipient)
    {
        var result = LinkRule.Evaluate(Award, AwardSeq, recipient, Item, [new(Award - 1, killer, Enemy, 7)], Table);
        Assert.False(result.Linked);
        Assert.Null(result.DeathSeq);
    }

    [Fact]
    public void EarlierOtherKillersDoNotBlockTheLastOwnDeath()
    {
        var result = LinkRule.Evaluate(Award, AwardSeq, Recipient, Item,
            [new(Award - 150_001, Recipient, Enemy, 1), new(Award - 3, 2, Enemy, 2),
             new(Award - 2, 0xE0000000, Enemy, 3), new(Award - 1, Recipient, Enemy, 4)], Table);
        Assert.True(result.Linked);
        Assert.Equal(4L, result.DeathSeq);
    }

    [Theory]
    [InlineData(2u)]
    [InlineData(0u)]
    [InlineData(0xE0000000u)]
    public void InterveningDeathBlocksAnEarlierOwnDeath(uint killer)
    {
        var result = LinkRule.Evaluate(Award, AwardSeq, Recipient, Item,
            [new(Award, killer, null, 7), new(Award, Recipient, Enemy, 6)], Table);
        Assert.False(result.Linked);
        Assert.Null(result.DeathSeq);
        Assert.Equal(LinkRule.TableVerdict.NotChecked, result.Table);
    }

    [Theory]
    [InlineData(4L, null)]
    [InlineData(5L, 4L)]
    [InlineData(6L, 4L)]
    [InlineData(7L, 6L)]
    public void OnlyTheLastOwnDeathStrictlyBeforeTheAwardCanLink(long awardSeq, long? expected)
    {
        var result = LinkRule.Evaluate(Award, awardSeq, Recipient, Item,
            [new(Award, Recipient, Enemy, 6), new(Award, Recipient, Enemy, 4)], Table);
        Assert.Equal(expected.HasValue, result.Linked);
        Assert.Equal(expected, result.DeathSeq);
    }

    [Fact]
    public void InvalidLastTickCannotFallBackToAnOlderDeath()
    {
        var result = LinkRule.Evaluate(Award, AwardSeq, Recipient, Item,
            [new(Award - 1, Recipient, Enemy, 1), new(Award + 1, Recipient, Enemy, 2)], Table);
        Assert.False(result.Linked);
        Assert.Null(result.DeathSeq);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0u)]
    [InlineData(11u)]
    public void UnknownBaseLinksWithFlag(uint? baseId)
    {
        var result = LinkRule.Evaluate(Award, AwardSeq, Recipient, Item, [new(Award, Recipient, baseId, 1)], Table);
        Assert.True(result.Linked);
        Assert.Equal(LinkRule.TableVerdict.TableUnknown, result.Table);
        Assert.Equal(1L, result.DeathSeq);
    }

    [Fact]
    public void TableDisagreementCannotFallBackToAnOlderDeath()
    {
        var result = LinkRule.Evaluate(Award, AwardSeq, Recipient, Item + 500_000,
            [new(Award - 120_000, Recipient, null, 1), new(Award, Recipient, Enemy, 2)], Table);
        Assert.False(result.Linked);
        Assert.Equal(LinkRule.TableVerdict.Disagrees, result.Table);
        Assert.Null(result.DeathSeq);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(69_000)]
    public void ListedEnemyRequiresExactItem(long gap)
    {
        var result = LinkRule.Evaluate(Award, AwardSeq, Recipient, Item + 500_000,
            [new(Award - gap, Recipient, Enemy, 1)], Table);
        Assert.False(result.Linked);
        Assert.Equal(LinkRule.TableVerdict.Disagrees, result.Table);
        Assert.Null(result.DeathSeq);
    }
}
