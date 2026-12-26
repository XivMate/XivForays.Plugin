using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class EnemyCastNotesTests
{
    private static readonly Observation Context = new() { TerritoryId = 920, ObservedAtMs = 1 };

    [Fact]
    public void EachTypeAndSkillOnceAVisitWithNoTarget()
    {
        var notes = new EnemyCastNotes(true);
        var cast = notes.See(Context, 11837, true, 500, 1, 2.7f)!;
        Assert.Equal((ObservationKind.EnemyCast, 11837u, 500u, 2700u), (cast.Kind, cast.GameId!.Value, cast.ActionId!.Value, cast.CastMs!.Value));
        PayloadPrivacyTests.AssertReviewed(cast);
        Assert.Null(notes.See(Context, 11837, true, 500, 1, 2.7f));
        Assert.Null(notes.See(Context, 11837, false, 501, 1, 2.7f));
        Assert.NotNull(notes.See(Context, 11838, true, 500, 1, 2.7f));
        notes.Clear();
        Assert.NotNull(notes.See(Context, 11837, true, 500, 1, 2.7f));
    }

    [Fact]
    public void AtMostSoManyAVisit()
    {
        var notes = new EnemyCastNotes(true);
        for (var i = 1u; i <= EnemyCastNotes.MaxPerVisit; i++)
            Assert.NotNull(notes.See(Context, 1, true, i, 1, 1));
        Assert.Null(notes.See(Context, 1, true, 99999, 1, 1));
    }

    [Fact]
    public void SwitchedOffItSendsNothing()
    {
        var notes = new EnemyCastNotes(false);
        for (var i = 1u; i < 50; i++)
            Assert.Null(notes.See(Context, i, true, i, 1, 3));
    }
}
