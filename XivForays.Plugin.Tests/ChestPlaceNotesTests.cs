using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class ChestPlaceNotesTests
{
    private static readonly ChestPlace[] Places = [new(1252, 967, 4, 100, 100)];

    private static List<Observation> Walk(ChestPlaceNotes notes, params (long Ms, float X, bool Chest)[] steps)
    {
        var sent = new List<Observation>();
        foreach (var (ms, x, chest) in steps)
            notes.See(new() { TerritoryId = 1252, MapId = 967, ObservedAtMs = ms }, new Vector3(x, 0, 100),
                chest ? [new Vector3(101, 0, 100)] : [], sent.Add);
        return sent;
    }

    [Fact]
    public void OneNotePerPlaceAndVisitWithoutThePlayerPosition()
    {
        var notes = new ChestPlaceNotes(true, Places);
        var sent = Walk(notes, (1000, 80, false), (2000, 90, false), (3000, 100, false), (4000, 110, false), (5000, 110, false),
            (6000, 200, false), (7000, 100, false), (8000, 100, false), (9000, 100, false), (10_000, 100, false));
        var note = Assert.Single(sent);
        Assert.Equal((ObservationKind.ChestPlaceEmpty, (ushort)4), (note.Kind, note.ChestPlace!.Value));
        Assert.Null(note.X);
        Assert.Null(note.PlayerX);
        PayloadPrivacyTests.AssertReviewed(note);
    }

    [Fact]
    public void ARideByOrAChestThereGivesNothing()
    {
        Assert.Empty(Walk(new(true, Places), (1000, 80, false), (2000, 100, false), (3000, 120, false), (4000, 140, false)));
        var opened = new ChestPlaceNotes(true, Places);
        Assert.Empty(Walk(opened, (1000, 100, true), (2000, 100, true), (3000, 100, false), (4000, 100, false), (5000, 100, false),
            (6000, 100, false), (7000, 100, false)));
        Assert.Single(Walk(opened, (8000, 200, false), (9000, 100, false), (10_000, 100, false), (11_000, 100, false), (12_000, 100, false)));
    }

    [Fact]
    public void TheShippedListHolds68PlacesPerHorn()
    {
        var places = ChestPlaceNotes.Shipped();
        Assert.Equal(new[] { 68, 68 }, places.GroupBy(p => p.Territory).Select(g => g.Select(p => p.Number).Distinct().Count()));
    }

    [Fact]
    public void SwitchedOffItSendsNothing() => Assert.Empty(Walk(new(false, Places), (1000, 100, false), (2000, 100, false),
        (3000, 100, false), (4000, 100, false), (5000, 100, false)));
}
