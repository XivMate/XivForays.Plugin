using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>The collector overlay draws nothing in GPose or during cutscenes (it showed in photos taken in GPose).</summary>
public class OverlayVisibilityTests
{
    [Fact]
    public void HiddenInGpose() => Assert.True(OverlayVisibility.Suppressed(inGpose: true, inCutscene: false));

    [Fact]
    public void HiddenInCutscenes() => Assert.True(OverlayVisibility.Suppressed(inGpose: false, inCutscene: true));

    [Fact]
    public void ShownInNormalPlay() => Assert.False(OverlayVisibility.Suppressed(inGpose: false, inCutscene: false));
}
