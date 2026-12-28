using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivForays.Plugin.Tests;

/// <summary>The one switch for what is read about other party members.</summary>
public class PartyFieldsTests
{
    private static readonly Observation Defeat = new()
    {
        Kind = ObservationKind.SelfDefeat, PartyTotal = 3, PartyWithin30 = 2, PartyFarthest = 12,
        PartyNear = [[19, 41, 4]], PartyDamage = [[19, 41, 500]],
        Situation = new PlayerContext { Group = [[19, 70, 1, 40, 40, 0, 1], [24, 70, 4, 45, 45, 0]] }
    };

    [Fact]
    public void ThisBuildSendsThemOnlyWhenItIsTheOwnersOwn()
    {
#if XIVFORAYS_ROUTE || XIVFORAYS_DEV
        Assert.True(PartyFields.Send);
#else
        Assert.False(PartyFields.Send);
#endif
    }

    [Fact]
    public void WhenOffNothingNewAboutOtherMembersIsLeft()
    {
        var sent = PartyFields.Apply(Defeat, send: false);
        Assert.Null(sent.PartyNear);
        Assert.Null(sent.PartyDamage);
        Assert.Equal(new[] { new[] { 19, 70, 1, 40, 40, 0 }, new[] { 24, 70, 4, 45, 45, 0 } }, sent.Situation!.Group);
        // What earlier versions sent stays.
        Assert.Equal((3, 2, 12), ((int)sent.PartyTotal!, (int)sent.PartyWithin30!, sent.PartyFarthest!.Value));
    }

    [Fact]
    public void WhenOnTheRecordIsAsItWas() => Assert.Same(Defeat, PartyFields.Apply(Defeat, send: true));

    [Fact]
    public void ARecordWithoutThemIsLeftAlone()
    {
        var bare = new Observation { Kind = ObservationKind.Loot };
        Assert.Equal(bare, PartyFields.Apply(bare, send: false));
    }
}
