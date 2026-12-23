using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class OverlayDiagnosticsTests
{
    [Fact]
    public void VisibilityReasons()
    {
        Assert.Equal("displays off", OverlayDiagnostics.Visibility(false, false, false, false, false, false));
        Assert.Equal("stopped", OverlayDiagnostics.Visibility(true, false, false, false, false, false));
        Assert.Equal("outside field", OverlayDiagnostics.Visibility(true, true, false, false, false, false));
        Assert.Equal("combat", OverlayDiagnostics.Visibility(true, true, true, true, false, false));
        Assert.Equal("GPose", OverlayDiagnostics.Visibility(true, true, true, false, true, false));
        Assert.Equal("cutscene", OverlayDiagnostics.Visibility(true, true, true, false, false, true));
        Assert.Null(OverlayDiagnostics.Visibility(true, true, true, false, false, false));
    }

    [Fact]
    public void IndependentSwitchesAndSharedStops()
    {
        var d = new OverlayDiagnostics();
        d.Begin(false, false, true, true);
        Assert.Equal("unsupported zone", d.WorldReason);
        Assert.Equal(d.WorldReason, d.MapReason);
        d.Begin(true, false, true, true);
        Assert.Equal("no player", d.MapReason);
        Assert.Equal(d.MapReason, d.WorldReason);
        d.Begin(true, true, false, true);
        Assert.Equal("game off", d.WorldReason);
        Assert.Equal("closed", d.MapReason);
        d.Begin(true, true, true, false);
        Assert.Equal("no candidates", d.WorldReason);
        Assert.Equal("map off", d.MapReason);
        d.Stop("update error");
        Assert.Equal("update error", d.MapReason);
        Assert.Equal(d.MapReason, d.WorldReason);
    }

    [Fact]
    public void WorldRejectsKeepProjectionReasonOverLaterFilterSkips()
    {
        Assert.Equal("out of range", OverlayDiagnostics.EmptyGate(false, true, true));
        Assert.Equal("unknown height", OverlayDiagnostics.EmptyGate(true, false, true));
        Assert.Equal("spawn filter", OverlayDiagnostics.EmptyGate(true, true, false));
        Assert.Null(OverlayDiagnostics.EmptyGate(true, true, true));
        var d = new OverlayDiagnostics();
        d.Begin(true, true, true, true);
        d.Filtered("confirmed hidden");
        Assert.Equal("confirmed hidden", d.WorldReason);
        Assert.False(d.TryLabel(false, false, false));
        Assert.Equal("behind camera", d.WorldReason);
        Assert.False(d.TryLabel(true, false, false));
        d.Filtered("out of range");
        Assert.Equal("off screen", d.WorldReason);
        Assert.False(d.TryLabel(true, true, false));
        Assert.Equal("duplicate label", d.WorldReason);
        Assert.Equal(3, d.Candidates);
        Assert.Equal(0, d.Drawn);
    }

    [Fact]
    public void SingleMapFieldsRequireTheRightSelectionEvenWhenTheAgentLags()
    {
        Assert.True(OverlayDiagnostics.IsOwnMap(732, 414, 467, 414));
        Assert.True(OverlayDiagnostics.IsOwnMap(763, 467, 467, 467));
        Assert.True(OverlayDiagnostics.IsOwnMap(763, 467, 414, 467));
        Assert.True(OverlayDiagnostics.IsOwnMap(763, 467, 0, 467));
        Assert.True(OverlayDiagnostics.IsOwnMap(795, 484, 467, 484));
        Assert.False(OverlayDiagnostics.IsOwnMap(763, 0, 467, 467));
        Assert.False(OverlayDiagnostics.IsOwnMap(763, 414, 467, 467));
        Assert.False(OverlayDiagnostics.IsOwnMap(763, 467, 467, 414));
        Assert.False(OverlayDiagnostics.IsOwnMap(763, 414, 414, 414));
        Assert.False(OverlayDiagnostics.IsOwnMap(827, 515, 520, 515));
    }

    [Fact]
    public void MapGateAndProjectionReasons()
    {
        Assert.True(OverlayDiagnostics.IsOwnMap(920, 606, 606, 606));
        Assert.True(OverlayDiagnostics.IsOwnMap(975, 665, 0, 665));
        Assert.False(OverlayDiagnostics.IsOwnMap(920, 0, 0, 0));
        Assert.False(OverlayDiagnostics.IsOwnMap(920, 606, 616, 606));
        Assert.False(OverlayDiagnostics.IsOwnMap(920, 606, 606, 616));
        Assert.False(OverlayDiagnostics.IsOwnMap(920, 616, 616, 616));
        Assert.False(OverlayDiagnostics.IsOwnMap(975, 673, 673, 673));
        Assert.False(OverlayDiagnostics.IsOwnMap(827, 520, 520, 520));
        Assert.Equal("no map agent", OverlayDiagnostics.MapGate(false, false, false, false, false));
        Assert.Equal("no map component", OverlayDiagnostics.MapGate(true, false, false, false, false));
        Assert.Equal("no map image", OverlayDiagnostics.MapGate(true, true, false, true, false));
        Assert.Equal("another map", OverlayDiagnostics.MapGate(true, true, true, false, false));
        Assert.Equal("image hidden", OverlayDiagnostics.MapGate(true, true, true, true, false));
        Assert.Null(OverlayDiagnostics.MapGate(true, true, true, true, true));
        Assert.Equal("map sheet unavailable", OverlayDiagnostics.Projection(false, true));
        Assert.Equal("invalid view", OverlayDiagnostics.Projection(true, false));
        Assert.Null(OverlayDiagnostics.Projection(true, true));
        var d = new OverlayDiagnostics();
        d.Begin(true, true, true, true);
        d.FinishMap(0, "no catalogue");
        Assert.Equal("no catalogue", d.MapReason);
        d.Points = 3;
        d.FinishMap(0, "no matching points");
        Assert.Equal("outside view", d.MapReason);
    }

    [Fact]
    public void LinesAreSharedForHalfASecondAndCountersResetEveryFrame()
    {
        var d = new OverlayDiagnostics();
        d.Begin(true, true, true, true);
        Assert.True(d.TryLabel(true, true, true));
        d.Drawn++;
        d.Open = d.OwnMap = true;
        d.Points = 4;
        d.FinishMap(2, "preparing");
        d.Format(1000);
        Assert.Equal("World: zone supported yes, player yes, candidates 1, drawn 1", d.WorldLine);
        Assert.Equal("Map: open yes, own map yes, points 4, in view 2", d.MapLine);
        var world = d.WorldLine;
        var map = d.MapLine;
        d.Begin(true, true, true, true);
        d.Format(1499);
        Assert.Same(world, d.WorldLine);
        Assert.Same(map, d.MapLine);
        d.Format(1500);
        Assert.Equal("World: zone supported yes, player yes, candidates 0, drawn 0 (no candidates)", d.WorldLine);
        Assert.Equal("Map: open no, own map no, points 0, in view 0 (closed)", d.MapLine);
    }
}
