using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class ExtraRecordingTests
{
    [Fact]
    public void SevenSwitchesAllOnInEveryBuild()
    {
        var switches = typeof(ExtraRecording).GetFields().Where(f => f.FieldType == typeof(bool)).ToArray();
        Assert.Equal(7, switches.Length);
        Assert.All(switches, s => Assert.Equal(true, s.GetValue(null)));
    }
}
