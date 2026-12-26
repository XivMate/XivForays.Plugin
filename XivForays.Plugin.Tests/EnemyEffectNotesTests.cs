using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class EnemyEffectNotesTests
{
    private static readonly Observation Context = new() { TerritoryId = 920, ObservedAtMs = 1 };
    private const uint Enemy = 0x40000001, Player = 0x10000001;

    [Fact]
    public void OnlyWhatTheEnemyPutOnItself()
    {
        var notes = new EnemyEffectNotes(true);
        Assert.Null(notes.See(Context, 7, Enemy, 1203, Player));
        Assert.Null(notes.See(Context, 7, Enemy, 1203, 0));
        Assert.Null(notes.See(Context, 7, Enemy, 1203, 0xE0000000));
        Assert.Null(notes.See(Context, 7, Enemy, 1203, 0x40000002));
        var own = notes.See(Context, 7, Enemy, 1203, Enemy)!;
        Assert.Equal((ObservationKind.EnemyEffect, 7u, 1203u), (own.Kind, own.GameId!.Value, own.StatusId!.Value));
        PayloadPrivacyTests.AssertReviewed(own);
        Assert.DoesNotContain("1073741825", JsonSerializer.Serialize(own, ObservationJson.Options));
        Assert.Null(notes.See(Context, 7, Enemy, 1203, Enemy));
        notes.Clear();
        Assert.NotNull(notes.See(Context, 7, Enemy, 1203, Enemy));
    }

    [Fact]
    public void SwitchedOffItSendsNothing() => Assert.Null(new EnemyEffectNotes(false).See(Context, 7, Enemy, 1203, Enemy));
}
