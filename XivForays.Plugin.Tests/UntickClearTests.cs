using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Record in unticked for the zone the player is in (job 2356P): the signal tick drops this visit's pending EXP notices
/// and the followed chain without recording, so reticking within one visit cannot join reads across the gap.
/// </summary>
public class UntickClearTests
{
    private static readonly Guid Visit = Guid.Parse("6a63f91b-5bd4-4d59-8830-261375699a13");
    private static readonly Guid Other = Guid.Parse("7b63f91b-5bd4-4d59-8830-261375699a14");
    private const long T0 = 1793940205000;

    private static Observation At(long ms) => new()
    {
        ObservedAtMs = T0 + ms, VisitId = Visit, TerritoryId = 827, MapId = 520, PlayerElementalLevel = 55
    };

    [Fact]
    public void UntickedOnlyForAGatedForayZoneWhoseContentIsOff()
    {
        Assert.True(ForayZones.IsUnticked(827, _ => false));
        Assert.False(ForayZones.IsUnticked(827, _ => true));
        Assert.True(ForayZones.IsUnticked(ForayZones.Zadnor, t => !ForayZones.IsBozja(t)));
        Assert.True(ForayZones.IsUnticked(ForayZones.SouthHorn, t => ForayZones.IsEureka(t)));
        Assert.False(ForayZones.IsUnticked(ForayZones.SouthHorn, t => ForayZones.IsOccultCrescent(t)));
        // Outside the gate (a city) nothing counts as unticked.
        Assert.False(ForayZones.IsUnticked(129, _ => false));
    }

    [Fact]
    public void ClearedChainGivesNoEndAcrossTheGap()
    {
        var d = new ChainEndDetector();
        Assert.Null(d.Notice(At(0), 4, 30));
        Assert.Null(d.Sample(At(1_000), 29f, 30));
        Assert.True(d.Running);

        d.Clear();
        Assert.False(d.Running);
        // Reticked later in the same visit: the old chain's timer is gone; no end record joins the two sides.
        Assert.Null(d.Sample(At(40_000), 0, 30));
        Assert.Null(d.Follow(Other, T0 + 41_000));
    }

    [Fact]
    public void ClearedExpQueueEmitsNothing()
    {
        var q = new ExpQueue();
        var c = At(0);
        q.Notice(new PendingExp(c.ObservedAtMs, c.ObservedAtMs + FieldworkRows.ExpAfterDelayMs, c, null,
            FieldworkRows.ExpGainRow, [0, 500, 0], null, null, 1));
        Assert.Equal(1, q.PendingCount);

        q.Clear();
        Assert.Equal(0, q.PendingCount);
        Assert.Empty(q.FlushOtherVisits(Other));
    }
}
