using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class LibraNotesTests
{
    private static readonly Observation Context = new() { TerritoryId = 1252, ObservedAtMs = 1 };
    private const uint Enemy = 0x40000001;

    [Fact]
    public void OnlyWhenNothingCameOfTheOwnCast()
    {
        var notes = new LibraNotes(true);
        Assert.Null(notes.See(Context, Enemy, 7, 20, false, 5000));
        notes.Cast(Enemy, 1000);
        Assert.Null(notes.See(Context, 0x40000002, 7, 20, false, 5000));
        Assert.Null(notes.See(Context, Enemy, 7, 20, false, 2000));
        var note = notes.See(Context, Enemy, 7, 20, false, 4000)!;
        Assert.Equal((ObservationKind.LibraNothing, 7u, (byte)20), (note.Kind, note.GameId!.Value, note.EnemyKnowledgeLevel!.Value));
        PayloadPrivacyTests.AssertReviewed(note);
        Assert.Null(notes.See(Context, Enemy, 7, 20, false, 4500));
        notes.Cast(Enemy, 10_000);
        Assert.Null(notes.See(Context, Enemy, 7, 20, false, 14_000));
    }

    [Fact]
    public void AWeaknessOrALateLookGivesNothing()
    {
        var notes = new LibraNotes(true);
        notes.Cast(Enemy, 1000);
        Assert.Null(notes.See(Context, Enemy, 7, 20, true, 1500));
        Assert.Null(notes.See(Context, Enemy, 7, 20, false, 5000));
        notes.Cast(Enemy, 10_000);
        Assert.Null(notes.See(Context, Enemy, 7, 20, false, 30_000));
    }

    [Fact]
    public void SwitchedOffItSendsNothing()
    {
        var notes = new LibraNotes(false);
        notes.Cast(Enemy, 1000);
        Assert.False(notes.Waits(Enemy));
        Assert.Null(notes.See(Context, Enemy, 7, 20, false, 5000));
    }
}
