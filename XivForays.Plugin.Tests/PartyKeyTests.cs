using System.Reflection;
using System.Runtime.Loader;
using Dalamud.Plugin.Services;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;
using Xunit;

namespace XivForays.Plugin.Tests;

public class PartyKeyTests
{
    private const long Noon = 1_797_984_000 / 86_400 * 86_400 + 43_200;
    private const long Party = 1001; // Made up.

    [Fact]
    public void TheSamePartyOnTheSameDayGivesTheSameNumber()
    {
        var key = PartyKey.Of(Party, 3, Noon);
        Assert.NotNull(key);
        Assert.Equal(key, PartyKey.Of(Party, 3, Noon + 43_199));
        Assert.InRange(key.Value, 0, (1L << 53) - 1);
        Assert.NotEqual(Party, key);
    }

    [Fact]
    public void AnotherPartySizeOrDayGivesAnotherNumber()
    {
        var key = PartyKey.Of(Party, 3, Noon);
        Assert.NotEqual(key, PartyKey.Of(Party + 1, 3, Noon));
        Assert.NotEqual(key, PartyKey.Of(Party, 4, Noon));
        Assert.NotEqual(key, PartyKey.Of(Party, 3, Noon + 43_200));
    }

    // The bench: two copies of the built plugin, loaded apart as two PCs would have them, share nothing but the party.
    [Fact]
    public void TwoSeparateCopiesOfThePluginGiveTheSameNumber()
    {
        var first = OwnCopy();
        var second = OwnCopy();
        Assert.NotSame(first, second);
        foreach (var at in new[] { Noon, Noon + 43_199 })
            Assert.Equal(first.Invoke(null, [Party, 4, at]), second.Invoke(null, [Party, 4, at]));
        Assert.Equal((object?)PartyKey.Of(Party, 4, Noon), first.Invoke(null, [Party, 4, Noon]));
        // Nothing else can go in.
        Assert.Equal([typeof(long), typeof(int), typeof(long)], first.GetParameters().Select(p => p.ParameterType));
    }

    private static MethodInfo OwnCopy()
    {
        var context = new AssemblyLoadContext(null, isCollectible: false);
        var copy = context.LoadFromAssemblyPath(typeof(PartyKey).Assembly.Location);
        return copy.GetType(typeof(PartyKey).FullName!)!.GetMethod(nameof(PartyKey.Of))!;
    }

    // What the game hands over, on two PCs. Only the party's number and size may be read: the player's own character, home world,
    // language, join moment and place in the list are all behind the other members of IPartyList, and reading any one of them
    // throws here, which gives no number.
    [Fact]
    public void NothingAboutThePlayerEntersTheNumber()
    {
        var mine = FakeParty.Of(Party, 4);
        var theirs = FakeParty.Of(Party, 4);
        for (var tries = 0; ; tries++)
        {
            var before = DateTimeOffset.UtcNow.UtcDateTime.Date;
            var one = GameClock.PartyKey(mine, 0);
            var two = GameClock.PartyKey(theirs, 0);
            if (DateTimeOffset.UtcNow.UtcDateTime.Date != before && tries == 0)
                continue; // Midnight fell in between.
            Assert.NotNull(one);
            Assert.Equal(one, two);
            break;
        }
        Assert.Equal(["get_Length", "get_PartyId"], ((FakeParty)mine).Read.Order().Distinct());
    }

    public class FakeParty : DispatchProxy
    {
        private long id;
        private int size;
        public List<string> Read { get; } = [];

        internal static IPartyList Of(long id, int size)
        {
            var party = Create<IPartyList, FakeParty>();
            var fake = (FakeParty)(object)party;
            (fake.id, fake.size) = (id, size);
            return party;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Read.Add(method!.Name);
            return method.Name switch
            {
                "get_PartyId" => id,
                "get_Length" => size,
                _ => throw new InvalidOperationException(method.Name)
            };
        }
    }

    // A server day ends at midnight UTC: the last second before it and the first after it give two numbers for one party.
    [Fact]
    public void AroundMidnightUtcOnePartyHasTwoNumbers()
    {
        const long midnight = 1_797_984_000 / 86_400 * 86_400 + 86_400;
        var before = PartyKey.Of(Party, 3, midnight - 1);
        var after = PartyKey.Of(Party, 3, midnight);
        Assert.NotEqual(before, after);
        Assert.Equal(before, PartyKey.Of(Party, 3, midnight - 86_400));
        Assert.Equal(after, PartyKey.Of(Party, 3, midnight + 86_399));
    }

    [Fact]
    public void SoloOrNoPartyNumberGivesNone()
    {
        Assert.Null(PartyKey.Of(0, 3, Noon));
        Assert.Null(PartyKey.Of(Party, 0, Noon));
        Assert.Null(PartyKey.Of(Party, 1, Noon));
        Assert.Null(PartyKey.Of(Party, 9, Noon));
    }
}
