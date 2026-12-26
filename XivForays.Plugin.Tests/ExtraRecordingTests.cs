using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class ExtraRecordingTests
{
    [Fact]
    public void OnInTheMaintainersBuildsOnly()
    {
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
        const bool mine = true;
#else
        const bool mine = false;
#endif
        var switches = typeof(ExtraRecording).GetFields().Where(f => f.FieldType == typeof(bool)).ToArray();
        Assert.Equal(6, switches.Length);
        Assert.All(switches, s => Assert.Equal(mine, s.GetValue(null)));
    }
}
