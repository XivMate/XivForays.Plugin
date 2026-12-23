using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Zone-in stamping in both builds. Native dispatch needs the two-client check.</summary>
[Collection("ZoneServer")] // ZoneServer is static: these tests must not run in parallel with each other
public class ZoneServerTests : IDisposable
{
    public ZoneServerTests() => ZoneServer.Clear();
    public void Dispose() => ZoneServer.Clear();

    [Fact]
    public void StampingFollowsPacketTerritoryAcrossMapChangesAndClearsAtOptOut()
    {
        var scope = new UploadScope(true, false, true, false, false, false);
        var context = new Observation { TerritoryId = 937, MapId = 1 };
        ZoneServer.Note(1234, 937);
        ZoneServer.Retain(scope);
        Assert.Null(Heartbeat.Create(context with { TerritoryId = 936 }, Vector3.Zero).ZoneServerId);
        var heartbeat = Heartbeat.Create(context with { MapId = 2 }, Vector3.Zero);
        var situation = new PlayerContext { ZoneServerId = ZoneServer.For(context.TerritoryId) };
        Assert.Equal((ushort)1234, heartbeat.ZoneServerId);
        Assert.Equal(heartbeat.ZoneServerId, situation.ZoneServerId);
        ZoneServer.Retain(scope with { Bozja = false });
        ZoneServer.Retain(scope);
        Assert.Null(Heartbeat.Create(context, Vector3.Zero).ZoneServerId);
        ZoneServer.Note(5678, 937);
        ZoneServer.Retain(scope with { Sharing = false });
        Assert.Null(ZoneServer.For(937));
    }

    [Fact]
    public void TheIdIsGivenOnlyForTheTerritoryOfTheLastZoneIn()
    {
        Assert.Null(ZoneServer.For(65001));
        ZoneServer.Note(1234, 65001);
        Assert.Equal((ushort)1234, ZoneServer.For(65001));
        Assert.Null(ZoneServer.For(65002)); // another zone: stale, not given
        ZoneServer.Note(77, 65002);
        Assert.Null(ZoneServer.For(65001));
        Assert.Equal((ushort)77, ZoneServer.For(65002));
        ZoneServer.Note(0, 65002); // 0 is no id
        Assert.Null(ZoneServer.For(65002));
        ZoneServer.Note(ushort.MaxValue, ushort.MaxValue);
        Assert.Equal(ushort.MaxValue, ZoneServer.For(ushort.MaxValue));
    }

    [Fact]
    public void Kind14CarriesItWhenSeenAndLeavesItOutOtherwise()
    {
        var context = new Observation { ObservedAtMs = 1, VisitId = Guid.NewGuid(), TerritoryId = 65001, MapId = 414 };
        var without = JsonSerializer.Serialize(Heartbeat.Create(context, Vector3.Zero), ObservationJson.Options);
        Assert.DoesNotContain("zoneServerId", without);
        ZoneServer.Note(1234, 65001);
        var with = JsonSerializer.Serialize(Heartbeat.Create(context, Vector3.Zero), ObservationJson.Options);
        Assert.Contains("\"zoneServerId\":1234", with);
    }

    [Fact]
    public void Kind19CarriesItAndAChangeIsAnInstanceChange()
    {
        var a = new PlayerContext { ZoneServerId = 1234 };
        var json = JsonSerializer.Serialize(new Observation { Kind = ObservationKind.PlayerContext, Situation = a }, ObservationJson.Options);
        Assert.Contains("\"zoneServerId\":1234", json);
        Assert.Equal(ContextRules.InstanceBit, ContextRules.Diff(a, a with { ZoneServerId = 99 }) & ContextRules.InstanceBit);
    }
}
