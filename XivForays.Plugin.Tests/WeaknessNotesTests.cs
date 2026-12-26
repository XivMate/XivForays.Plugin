#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class WeaknessNotesTests
{
    [Theory]
    [InlineData(5321u, 0)]
    [InlineData(5322u, 1)]
    [InlineData(5323u, 2)]
    [InlineData(5324u, 4)]
    [InlineData(5325u, 8)]
    [InlineData(5326u, 0)]
    public void OnlyTheFourWeaknessStatusesCount(uint status, int bit) => Assert.Equal((byte)bit, WeaknessNotes.Bit(status));

    [Fact]
    public void EachEnemyTypeLevelAndElementIsNotedOnceAVisit()
    {
        var notes = new WeaknessNotes();
        Assert.Null(notes.Note(100, 20, 0));
        Assert.Equal((byte)8, notes.Note(100, 20, 8));
        Assert.Null(notes.Note(100, 20, 8));
        Assert.Equal((byte)9, notes.Note(100, 20, 9));
        Assert.Null(notes.Note(100, 20, 1));
        Assert.Equal((byte)8, notes.Note(100, 21, 8));
        Assert.Equal((byte)8, notes.Note(101, 20, 8));
        notes.Clear();
        Assert.Equal((byte)8, notes.Note(100, 20, 8));
    }
}
#endif
