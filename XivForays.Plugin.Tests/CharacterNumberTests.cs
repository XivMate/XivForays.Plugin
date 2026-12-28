using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class CharacterNumberTests
{
    private const ulong First = 0x0040000012345678, Second = 0x00400000ABCDEF01;

    private static Observation Beat(Guid visit) =>
        Heartbeat.Create(new Observation { VisitId = visit, TerritoryId = 732, ObservedAtMs = 1 }, Vector3.Zero);

    [Fact]
    public void EachCharacterKeepsItsNumberAlsoAfterAReload()
    {
        var book = new CharacterBook();
        Assert.Equal(1, book.Number(First, out var added));
        Assert.True(added);
        Assert.Equal(1, book.Number(First, out added));
        Assert.False(added);
        Assert.Equal(2, book.Number(Second, out _));
        Assert.Equal(1, book.Number(First, out _));

        // The settings file is written and read by Newtonsoft in the game; the properties are plain.
        var reloaded = Newtonsoft.Json.JsonConvert.DeserializeObject<CharacterBook>(Newtonsoft.Json.JsonConvert.SerializeObject(book))!;
        Assert.Equal(2, reloaded.Number(Second, out added));
        Assert.False(added);
        Assert.Equal(book.Numbering, reloaded.Numbering);
        Assert.InRange(reloaded.Numbering, 1, 999_999);
    }

    [Fact]
    public void AnUnknownCharacterLeavesBothFieldsOutAndIsAskedAgain()
    {
        var book = new CharacterBook();
        var stamp = new CharacterStamp();
        var saved = 0;
        var visit = Guid.NewGuid();
        var none = stamp.Apply(Beat(visit), book, 0, () => saved++);
        Assert.Null(none.CharacterNumber);
        Assert.Null(none.CharacterNumbering);
        Assert.Empty(book.Marks);
        Assert.Equal(0, saved);
        Assert.Equal(1, stamp.Apply(Beat(visit), book, First, () => saved++).CharacterNumber);
        Assert.Equal(1, saved);
    }

    [Fact]
    public void TheNumberGoesOnceAVisitAndAgainForAnotherCharacter()
    {
        var book = new CharacterBook();
        var stamp = new CharacterStamp();
        var visit = Guid.NewGuid();
        int? Send(Guid v, ulong id) => stamp.Apply(Beat(v), book, id, () => { }).CharacterNumber;
        Assert.Equal(1, Send(visit, First));
        Assert.Null(Send(visit, First));
        Assert.Equal(2, Send(visit, Second));
        Assert.Equal(1, Send(Guid.NewGuid(), First));
    }

    [Fact]
    public void TheSentRecordHoldsNoNameIdSaltOrHash()
    {
        var book = new CharacterBook();
        var record = new CharacterStamp().Apply(Beat(Guid.NewGuid()), book, First, () => { });
        var json = JsonSerializer.Serialize(record, ObservationJson.Options);
        Assert.Contains("\"characterNumber\":1", json);
        Assert.DoesNotContain(First.ToString(), json);
        Assert.DoesNotContain(First.ToString("X"), json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(book.Salt, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(book.Marks[0], json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("name", json, StringComparison.OrdinalIgnoreCase);
    }
}
