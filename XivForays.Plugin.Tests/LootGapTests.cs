using System.Text;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>The gap between a death and its loot: one number in one file, and what a longer one may link.</summary>
public sealed class LootGapTests
{
    private const uint Tormentor = 11833, Sprite = 11845, Care = 30888, Awakening = 30889, Skill = 30886, Support = 30890, Cluster = 31135;

    public static TheoryData<long> Gaps => new() { 2_000, 20_000, 150_000 };

    private static DropRule.Entry Death(long seq, long us, uint? enemy = Tormentor, bool hit = true) => new(seq, us, true, enemy, 0, hit);
    private static DropRule.Entry Loot(long seq, long us, uint item = Awakening, bool own = true) => new(seq, us, own, null, item);

    // A party member is away: the hardest case, a far kill could have paid.
    private static (DropRule.Answer, long?) At(long gap, params DropRule.Entry[] run) => At(gap, false, run);

    private static (DropRule.Answer, long?) At(long gap, bool between, params DropRule.Entry[] run)
    {
        var result = DropRule.Evaluate(run, run[^1].Seq, true, DropTable.Embedded, between, gap)!.Value;
        return (result.Answer, result.DeathSeq);
    }

    private static void NoLink((DropRule.Answer Answer, long?) result) => Assert.NotEqual(DropRule.Answer.Linked, result.Answer);

    [Fact]
    public void TheFileHoldsTheNumberAndNothingElse()
    {
        using var stream = typeof(LootGap).Assembly.GetManifestResourceStream("loot-gap.json")!;
        using var reader = new StreamReader(stream);
        Assert.Equal($"{{\"directUs\":{DropRule.DirectUs}}}", reader.ReadToEnd());
        Assert.InRange(DropRule.DirectUs, DropRule.AtOnceUs, BozjaPickups.DeathUs);
    }

    [Theory]
    [InlineData("{\"directUs\":2000}", 2_000)]
    [InlineData("{\"directUs\":150000}", 150_000)]
    [InlineData("{\"directUs\":150001}", 0)] // A pickup looks back on 150 ms of deaths, so a longer number would not do what it says.
    [InlineData("{\"directUs\":-1}", 0)]
    [InlineData("{\"directUs\":\"x\"}", 0)]
    [InlineData("{}", 0)]
    [InlineData("", 0)]
    public void AnUnusableNumberMakesNothingStraight(string json, long expected) =>
        Assert.Equal(expected, LootGap.Read(new MemoryStream(Encoding.UTF8.GetBytes(json))));

    [Fact]
    public void AMissingFileMakesNothingStraight() => Assert.Equal(0, LootGap.Read(null));

    // No other span cuts a longer gap short: not the 12 ms of one run, not the 100 ms of late loot.
    [Theory]
    [MemberData(nameof(Gaps))]
    public void LootIsLinkedUpToTheNumberAndNotAfterIt(long gap)
    {
        foreach (var us in new[] { 300, 2_000, 5_000, 12_000, 12_001, 19_999, 20_000, 60_000, 100_000, 100_001, 149_999, 150_000 })
            if (us <= gap)
                Assert.Equal((DropRule.Answer.Linked, 1), At(gap, Death(1, 0), Loot(2, us)));
            else
                NoLink(At(gap, Death(1, 0), Loot(2, us)));
        NoLink(At(gap, Death(1, 0), Loot(2, gap + 1)));
        Assert.Equal((DropRule.Answer.Linked, 1), At(gap, Death(1, 0, 11839), Loot(2, gap, 31573))); // a memory
    }

    [Theory]
    [MemberData(nameof(Gaps))]
    public void NothingMayStandBetween(long gap)
    {
        NoLink(At(gap, Death(1, 0), Loot(2, gap / 2, 12345, own: false), Loot(3, gap)));
        NoLink(At(gap, Death(1, 0), Loot(2, gap / 2, Cluster), Loot(3, gap)));
        NoLink(At(gap, true, Death(1, 0), Loot(2, gap)));
        // The nearest death is one nobody of the party hit.
        NoLink(At(gap, Death(1, 0), Death(2, gap / 2, hit: false), Loot(3, gap)));
        NoLink(At(gap, Death(1, 0, hit: false), Loot(2, gap)));
    }

    [Theory]
    [MemberData(nameof(Gaps))]
    public void OfTwoDeathsWithoutLootNeitherTakesALaterOne(long gap)
    {
        foreach (var second in new long[] { 100, 1_000, 5_000, 12_001, 13_000, 50_000, 99_000, 140_000 })
            foreach (var after in new long[] { 2_001, 5_000, 12_001, 20_000, 60_000, 100_000 })
                if (second + after <= Math.Max(gap, DropRule.LateUs))
                    NoLink(At(gap, Death(1, 0), Death(2, second), Loot(3, second + after)));
        // The first one has its own already: the later one is the second's, as far as the gap goes.
        var paid = At(gap, Death(1, 0), Loot(2, 300), Death(3, 5_000), Loot(4, 5_000 + gap));
        Assert.Equal((DropRule.Answer.Linked, 3), paid);
        // An enemy that never pays a fragment does not compete for one.
        Assert.Equal((DropRule.Answer.Linked, 2), At(gap, Death(1, 0, 11839), Death(2, 13_000), Loot(3, 13_000 + gap)));
    }

    [Theory]
    [MemberData(nameof(Gaps))]
    public void AtOnceBehindTheSecondDeathStaysAsItWas(long gap)
    {
        Assert.Equal((DropRule.Answer.Linked, 2), At(gap, Death(1, 0), Death(2, 12_001), Loot(3, 12_301)));
        NoLink(At(gap, Death(1, 0), Death(2, 12_000), Loot(3, 12_300)));
    }

    [Theory]
    [MemberData(nameof(Gaps))]
    public void TwoLateOnesBehindOneDeathStayOpen(long gap)
    {
        DropRule.Entry[] two = [Death(1, 0), Loot(2, 14_000), Loot(3, 16_000)];
        foreach (var award in new long[] { 2, 3 })
            Assert.Equal(new DropRule.Result(DropRule.Answer.Open, null),
                DropRule.Evaluate(two, award, true, DropTable.Embedded, gap: gap));
        // A kill that has its item does not take a second one.
        NoLink(At(gap, Death(1, 0), Loot(2, 300), Loot(3, 16_000)));
    }

    // The order proves it only for loot that comes at once. Later the list has its say, whatever the gap.
    [Theory]
    [MemberData(nameof(Gaps))]
    public void ALaterItemTheListDoesNotNameStaysOpen(long gap)
    {
        Assert.Equal((DropRule.Answer.Linked, 1), At(gap, Death(1, 0), Loot(2, 2_000, Skill)));
        NoLink(At(gap, Death(1, 0), Loot(2, 2_001, Skill)));
        NoLink(At(gap, Death(1, 0), Loot(2, gap + 1, Skill)));
        if (gap > 2_000) NoLink(At(gap, Death(1, 0), Loot(2, gap, Skill)));
        // Recorded on 22 Dec 2026: 59 ms behind a kill that had paid already.
        NoLink(At(gap, Death(1, 0, Sprite), Loot(2, 500, Care), Loot(3, 59_586, Support)));
    }
}
