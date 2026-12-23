using System;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class BuildStampTests
{
    [Fact]
    public void EveryBatchEnvelopeCarriesTheCaptureRevisionAndTheBuild()
    {
        var batcher = new ObservationBatcher();
        batcher.Enqueue(new Observation { Kind = ObservationKind.EnemyDied, ObservedAtMs = 1 });
        var json = JsonSerializer.Serialize(batcher.Next()!, ObservationJson.Options);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(ContextRules.CaptureRevision, doc.RootElement.GetProperty("captureRevision").GetInt32());
        Assert.Equal(BuildInfo.Commit, doc.RootElement.GetProperty("buildCommit").GetUInt32());
        Assert.Equal(BuildInfo.Dev, doc.RootElement.GetProperty("buildDev").GetBoolean());
    }

    [Theory]
    [InlineData("0.0.0.26+abc12345", 0xabc12345u)]
    [InlineData("0.0.0.26+g1a2b3c4d5e-dirty", 0x1a2b3c4du)]
    [InlineData("0.0.0.26+0-abc12345-dirty", 0xabc12345u)]
    [InlineData("0.0.0.26", 0u)]
    [InlineData(null, 0u)]
    public void ParseCommitReadsTheGitHashOrZero(string? info, uint expected) =>
        Assert.Equal(expected, BuildInfo.ParseCommit(info));
}
