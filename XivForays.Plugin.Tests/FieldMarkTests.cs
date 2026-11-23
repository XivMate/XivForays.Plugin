using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Kind 27 field mark (field work P6, job 2356P): "/xivforays mark E S", two integers, no free text.</summary>
public class FieldMarkTests
{
    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("config")]
    [InlineData("marks 1 2")]
    public void OtherArgumentsAreNotAMark(string? args) => Assert.Null(FieldMark.Parse(args));

    [Theory]
    [InlineData("mark 3 1", 3, 1)]
    [InlineData("  MARK   12\t7 ", 12, 7)]
    [InlineData("mark 0 0", 0, 0)]
    [InlineData("mark 9999 9999", 9999, 9999)]
    [InlineData("mark 007 08", 7, 8)]
    public void TwoNumbersInRangeAreTaken(string args, int experiment, int step)
    {
        var mark = FieldMark.Parse(args);
        Assert.NotNull(mark);
        Assert.True(mark!.Value.IsValid);
        Assert.Equal(experiment, mark.Value.Experiment);
        Assert.Equal(step, mark.Value.Step);
    }

    [Theory]
    [InlineData("mark")]
    [InlineData("mark 1")]
    [InlineData("mark 1 2 3")]
    [InlineData("mark 1 two")]
    [InlineData("mark -1 2")]
    [InlineData("mark +1 2")]
    [InlineData("mark 1 10000")]
    [InlineData("mark 1.5 2")]
    [InlineData("mark 1,000 2")]
    [InlineData("mark 99999999999 1")]
    [InlineData("mark 1 2 note")]
    public void AnythingElseIsRefused(string args)
    {
        var mark = FieldMark.Parse(args);
        Assert.NotNull(mark);
        Assert.False(mark!.Value.IsValid);
        Assert.Null(mark.Value.Experiment);
        Assert.Null(mark.Value.Step);
    }

    [Fact]
    public void TheRecordKeepsTheSharedContext()
    {
        var visit = Guid.NewGuid();
        var context = new Observation
        {
            ObservedAtMs = 1793940205000, VisitId = visit, TerritoryId = 827, MapId = 520, WeatherId = 2,
            PlayerElementalLevel = 55, PlayerEffectiveElementalLevel = 55
        };
        var record = FieldMark.Record(context, 4, 2);
        Assert.Equal(ObservationKind.FieldMark, record.Kind);
        Assert.Equal(27, (int)record.Kind);
        Assert.Equal(4, record.MarkExperiment);
        Assert.Equal(2, record.MarkStep);
        Assert.Equal(visit, record.VisitId);
        Assert.Equal(827u, record.TerritoryId);
        Assert.Equal((byte?)2, record.WeatherId);
        Assert.Equal(55u, record.PlayerElementalLevel);
        Assert.Equal(1793940205000, record.ObservedAtMs);
    }

    [Fact]
    public void TheChatLineSaysWhatHappened()
    {
        Assert.Equal("XivForays: mark 3 1 recorded", FieldMark.Reply(new FieldMarkArgs(3, 1), true));
        Assert.Contains("not recording", FieldMark.Reply(new FieldMarkArgs(3, 1), false));
        Assert.Contains(FieldMark.Usage, FieldMark.Reply(new FieldMarkArgs(null, null), true));
        Assert.DoesNotContain((char)0x2014, FieldMark.Reply(new FieldMarkArgs(null, null), false));
    }
}
