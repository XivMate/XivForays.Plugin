using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class TreasureSampleTests
{
    private const ulong RuntimeId = 9_007_199_254_740_993UL;
    private static readonly Observation Context = new() { TerritoryId = 1, MapId = 2 };

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void EveryTreasureKindCarriesTheUnsignedObjectId(int kind)
    {
        var sample = new TreasureSample(RuntimeId, 11, (byte)kind, null, Vector3.Zero);
        var record = Assert.IsType<Observation>(sample.Record(Context, null));
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(record, ObservationJson.Options));
        Assert.Equal(11, wire.RootElement.GetProperty("kind").GetInt32());
        Assert.Equal(kind, wire.RootElement.GetProperty("treasureKind").GetInt32());
        Assert.Equal(RuntimeId, wire.RootElement.GetProperty("objectId").GetUInt64());
    }

    [Fact]
    public void AMovingBunnyIsSilentUntilItLeavesAndReturns()
    {
        var first = new TreasureSample(RuntimeId, 11, 2, null, Vector3.Zero);
        var moved = first with { Position = new Vector3(0, 0, 6) };
        Assert.NotNull(first.Record(Context, null));
        Assert.Null(moved.Record(Context, first));
        Assert.Equal(RuntimeId, moved.Record(Context, null)!.ObjectId);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public void OtherTreasureResendsAtTwoUnitsFromTheLastRecord(int kind)
    {
        var first = new TreasureSample(RuntimeId, 11, (byte)kind, null, Vector3.Zero);
        var below = first with { Position = new Vector3(0, 1.9f, 0) };
        var moved = first with { Position = new Vector3(0, 2, 0) };
        Assert.Null(below.Record(Context, first));
        Assert.Equal(RuntimeId, moved.Record(Context, first)!.ObjectId);
    }
}
