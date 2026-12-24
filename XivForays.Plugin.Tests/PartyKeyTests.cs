using XivMate.DataGathering.Forays.Dalamud.Core;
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

    [Fact]
    public void SoloOrNoPartyNumberGivesNone()
    {
        Assert.Null(PartyKey.Of(0, 3, Noon));
        Assert.Null(PartyKey.Of(Party, 0, Noon));
        Assert.Null(PartyKey.Of(Party, 1, Noon));
        Assert.Null(PartyKey.Of(Party, 9, Noon));
    }
}
