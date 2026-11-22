using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using Xunit.Abstractions;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Job 2210P: the world and instance fields on the wire. Kind 19 carries the local player's own current world and the
/// three instance fields (null ones left out); the kind 22 situation never carries the world; the envelope carries the
/// capture revision. Test values only (no real ids).
/// </summary>
public class WorldInstanceWireTests(ITestOutputHelper output)
{
    private static PlayerContext Context() => new()
    {
        CaptureRevision = ContextRules.CaptureRevision, Reason = 2, Changed = 8, EorzeaTime = 1, FrameworkUtc = 2,
        DirectorRowId = 1, CurrentWorldId = 33, InstanceStartTs = null, PublicInstanceId = null, ClassJobId = 19, Level = 90,
        GroupSize = 1, Eureka = new EurekaContext { Board = [0, 0, 0, 0, 0, 0] }
    };

    private static readonly Guid Visit = Guid.Parse("4463f91b-5bd4-4d59-8830-261375699a11");

    [Fact]
    public void Kind19CarriesTheOwnCurrentWorldAndOnlyNonZeroInstanceFields()
    {
        var record = new Observation
        {
            Kind = ObservationKind.PlayerContext, ObservedAtMs = 1794139827000, VisitId = Visit, TerritoryId = 827, MapId = 515,
            Situation = Context()
        };
        var json = JsonSerializer.Serialize(new ObservationBatch(1, Guid.Empty, [record], ContextRules.CaptureRevision),
            ObservationJson.Options);
        output.WriteLine(json);
        var situation = JsonDocument.Parse(json).RootElement.GetProperty("observations")[0].GetProperty("situation");
        Assert.True(situation.TryGetProperty("currentWorldId", out _));
        Assert.True(situation.TryGetProperty("directorRowId", out _));
        Assert.False(situation.TryGetProperty("instanceStartTs", out _)); // 0 in forays, sent as null, left out
        Assert.False(situation.TryGetProperty("publicInstanceId", out _));
        Assert.Equal(ContextRules.CaptureRevision,
            JsonDocument.Parse(json).RootElement.GetProperty("captureRevision").GetInt32());
    }

    [Fact]
    public void Kind22SituationNeverCarriesTheWorld()
    {
        var context = new Observation { Kind = ObservationKind.LightGain, ObservedAtMs = 1, VisitId = Visit, TerritoryId = 795, MapId = 467 };
        var pending = new PendingGain(1, 1001, context, Context(), 9020, 1, [5]);
        var record = GainRecords.Build(pending, null, null, null);
        var json = JsonSerializer.Serialize(record, ObservationJson.Options);
        output.WriteLine(json);
        Assert.Contains("\"directorRowId\"", json);
        Assert.DoesNotContain("currentWorldId", json);
    }
}
