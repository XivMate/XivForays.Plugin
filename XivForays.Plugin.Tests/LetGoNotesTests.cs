using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class LetGoNotesTests
{
    private static readonly Guid Track = Guid.Parse("4463f91b-5bd4-4d59-8830-261375699a11");

    private static Observation? See(LetGoNotes notes, long ms, float x, bool target, bool alive = true) =>
        notes.See(new() { TerritoryId = 920, ObservedAtMs = ms }, Track, 7, 3, new Vector3(x, 0, 0), new Vector3(0, 5, 0), alive, target);

    [Fact]
    public void OneRecordWhenItLetsGoWithWhereHowFarAndHowLong()
    {
        var notes = new LetGoNotes(true);
        Assert.Null(See(notes, 1000, 2, true));
        Assert.Null(See(notes, 9000, 150, true));
        Assert.Null(See(notes, 9500, 151, false));
        var note = See(notes, 10_000, 148, false)!;
        Assert.Equal((ObservationKind.EnemyLetGo, 151f, 151f, 149f, 8500u),
            (note.Kind, note.X!.Value, note.HomeDistance!.Value, note.PullDistance!.Value, note.ChaseMs!.Value));
        PayloadPrivacyTests.AssertReviewed(note);
        Assert.Null(See(notes, 10_500, 140, false));
    }

    [Fact]
    public void NoRecordForAMomentWithoutATargetAShortFightADeathOrOutOfView()
    {
        var notes = new LetGoNotes(true);
        See(notes, 1000, 0, true);
        See(notes, 2000, 40, true);
        Assert.Null(See(notes, 2500, 40, false));
        Assert.Null(See(notes, 3000, 40, true));
        Assert.Null(See(notes, 3500, 40, true, alive: false));
        Assert.Null(See(notes, 4000, 40, false));

        See(notes, 5000, 0, true);
        See(notes, 5500, 9, false);
        Assert.Null(See(notes, 6000, 9, false));

        See(notes, 7000, 0, true);
        See(notes, 7500, 40, true);
        notes.EndScan(8000);
        Assert.Null(See(notes, 8500, 40, false));
        Assert.Null(See(notes, 9000, 40, false));
    }

    [Fact]
    public void SwitchedOffItSendsNothing()
    {
        var notes = new LetGoNotes(false);
        See(notes, 1000, 0, true);
        See(notes, 2000, 100, true);
        See(notes, 2500, 100, false);
        Assert.Null(See(notes, 3000, 100, false));
    }
}
