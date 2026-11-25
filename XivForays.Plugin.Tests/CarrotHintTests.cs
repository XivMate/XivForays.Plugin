using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class CarrotHintTests
{
    private static readonly Observation Context = new() { TerritoryId = 1, MapId = 2, ObservedAtMs = 10 };
    private static readonly Vector3 Position = new(1, 2, 3);

    [Theory]
    [InlineData(9003u, 1)]
    [InlineData(9004u, 2)]
    [InlineData(9005u, 3)]
    [InlineData(9006u, 4)]
    [InlineData(10986u, 1)]
    [InlineData(10987u, 2)]
    [InlineData(10988u, 3)]
    [InlineData(10989u, 4)]
    public void HintRowsGiveTheirLevelAndAtMostFourIntegers(uint row, int level)
    {
        var record = BunnyNotice.Structured(Context, 0, Position, row, [14, -2, 0, 7, 11])!.Value.CarrotRecord();
        Assert.Equal((byte)level, record.HintLevel);
        Assert.Equal(row, record.NoticeRow);
        Assert.Equal(new[] { 14, -2, 0, 7 }, record.NoticeParams);
        Assert.Null(record.Direction);
        Assert.Equal(1f, record.X);
        Assert.Equal(2f, record.Y);
        Assert.Equal(3f, record.Z);
    }

    [Theory]
    [InlineData(9007u)]
    [InlineData(9008u)]
    [InlineData(9009u)]
    [InlineData(9010u)]
    [InlineData(9011u)]
    [InlineData(9012u)]
    [InlineData(10990u)]
    [InlineData(10991u)]
    [InlineData(10992u)]
    [InlineData(10993u)]
    [InlineData(10994u)]
    [InlineData(10995u)]
    [InlineData(10996u)]
    public void OtherBunnyRowsHaveLevelZero(uint row)
    {
        var record = BunnyNotice.Structured(Context, 0, Position, row, [])!.Value.CarrotRecord();
        Assert.Equal((byte)0, record.HintLevel);
        Assert.Equal(row, record.NoticeRow);
    }

    [Theory]
    [InlineData("You sense something immediately to the north.", 1, 1)]
    [InlineData("You sense something to the northeast.", 2, 2)]
    [InlineData("You sense something far to the east.", 3, 3)]
    [InlineData("You sense something far, far to the southeast.", 4, 4)]
    [InlineData("You sense something immediately to the south.", 1, 5)]
    [InlineData("You sense something to the southwest.", 2, 6)]
    [InlineData("You sense something far to the west.", 3, 7)]
    [InlineData("You sense something far, far to the Northwest. ", 4, 8)]
    public void EnglishHintGivesLevelAndCompassDirection(string text, int level, int direction)
    {
        var parsed = EnglishNotices.CarrotHint(text);
        var record = BunnyNotice.Fallback(Context, 0, Position, false, parsed)!.Value.CarrotRecord();
        Assert.Equal((byte)level, record.HintLevel);
        Assert.Equal((byte)direction, record.Direction);
        Assert.Null(record.NoticeRow);
        Assert.Null(record.NoticeParams);
    }

    [Fact]
    public void EnglishFallbackOnlyRecognizesTheFixedHintAndFoundText()
    {
        Assert.Null(EnglishNotices.CarrotHint("You sense something to the north. 1"));
        Assert.Null(EnglishNotices.CarrotHint("The coffer has mysteriously vanished."));
        Assert.False(EnglishNotices.IsCofferFound("1 You discover a treasure coffer!"));
        Assert.Null(LogNotices.CarrotHintLevel(9002));
        Assert.Null(LogNotices.CarrotHintLevel(10985));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothRoutesGiveOneHintWithStructuredParametersAndEnglishDirection(bool fallbackFirst)
    {
        var pairing = new BunnyNoticePairing();
        var records = new List<Observation>();
        var row = BunnyNotice.Structured(Context, 100, Position, 10988, [7])!.Value;
        var english = BunnyNotice.Fallback(Context, 100, Position, false,
            EnglishNotices.CarrotHint("You sense something far to the southwest."))!.Value;
        void Emit(BunnyNotice notice) => records.Add(notice.CarrotRecord());

        pairing.Note(fallbackFirst ? english : row, Emit);
        pairing.Note(fallbackFirst ? row : english, Emit);
        pairing.Tick(4000, Emit);

        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(Assert.Single(records), ObservationJson.Options));
        string[] allowed = ["kind", "visitId", "territoryId", "mapId", "observedAtMs", "x", "y", "z", "noticeRow",
            "noticeParams", "hintLevel", "direction"];
        Assert.Equal(allowed.Order(), wire.RootElement.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(30, wire.RootElement.GetProperty("kind").GetInt32());
        Assert.Equal(10988, wire.RootElement.GetProperty("noticeRow").GetInt32());
        Assert.Equal(7, wire.RootElement.GetProperty("noticeParams")[0].GetInt32());
        Assert.Equal(6, wire.RootElement.GetProperty("direction").GetInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IdenticalHintsAreNeverThrottledWithOrWithoutBothRoutes(bool bothRoutes)
    {
        var pairing = new BunnyNoticePairing();
        var records = new List<Observation>();
        var parsed = EnglishNotices.CarrotHint("You sense something to the east.");
        void Emit(BunnyNotice notice) => records.Add(notice.CarrotRecord());

        for (var i = 0; i < 100; i++)
            pairing.Note(BunnyNotice.Structured(Context, 100, Position, 9004, [9])!.Value, Emit);
        if (bothRoutes)
            for (var i = 0; i < 100; i++)
                pairing.Note(BunnyNotice.Fallback(Context, 101, Position, false, parsed)!.Value, Emit);
        pairing.Tick(100 + FieldworkRows.BunnyNoticePairMs + 1, Emit);

        Assert.Equal(100, records.Count);
        Assert.All(records, r => Assert.Equal(bothRoutes ? (byte?)3 : null, r.Direction));
    }
}
