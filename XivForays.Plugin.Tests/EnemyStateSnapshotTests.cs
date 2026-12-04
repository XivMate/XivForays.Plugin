using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class EnemyStateSnapshotTests
{
    private static EnemyStateSnapshot State(long tick = 100_000) => new(20, null, 60, 3, 1, 2, 3, 7, tick);

    [Fact]
    public void SnapshotOverridesAllStateWithoutChangingIdentity()
    {
        var record = new Observation { EnemyMatch = 6, EnemyCombatLevel = 1, X = 9 };
        var result = EnemyStateSelection.Apply(record, State(), State() with { Form = 0 }, true, 300_000, 100_000);
        Assert.Equal((byte)1, result.StateConfidence);
        Assert.Equal(0u, result.StateAgeMs);
        Assert.Equal((byte)20, result.EnemyElementalLevel);
        Assert.Null(result.EnemyKnowledgeLevel);
        Assert.Equal((byte)60, result.EnemyCombatLevel);
        Assert.Equal((byte)3, result.Form);
        Assert.True(result.IsMutated);
        Assert.True(result.IsAdapted);
        Assert.Equal((1f, 2f, 3f), (result.X, result.Y, result.Z));
        Assert.Equal(record.EnemyMatch, result.EnemyMatch);
    }

    [Fact]
    public void CacheAgeIsSinceTheCachedRead()
    {
        var result = EnemyStateSelection.Apply(new Observation(), null, State(100_000), true, 345_999, 200_000);
        Assert.Equal((byte)2, result.StateConfidence);
        Assert.Equal(245u, result.StateAgeMs);
    }

    [Fact]
    public void ResolveAgeIsSinceTheDeathPacket()
    {
        var result = EnemyStateSelection.Apply(new Observation(), null, State(300_000), false, 345_999, 200_000);
        Assert.Equal((byte)3, result.StateConfidence);
        Assert.Equal(145u, result.StateAgeMs);
        Assert.Null(EnemyStateSelection.Apply(new Observation(), null, State(), false, 345_999, null).StateAgeMs);
    }

    [Fact]
    public void AgesClampWithoutOverflow()
    {
        Assert.Equal(0u, EnemyStateSelection.Apply(new Observation(), null, State(), true, 0, null).StateAgeMs);
        Assert.Equal(uint.MaxValue, EnemyStateSelection.Apply(new Observation(), null, State(long.MinValue), true,
            long.MaxValue, null).StateAgeMs);
    }

    [Fact]
    public void ProviderCapturesHookStampAndMissingProviderStaysOptional()
    {
        var capture = new EnemyStateCapture();
        Assert.Null(capture.Capture(21, 9, 123, null, () => Assert.Fail()));
        Assert.Null(capture.Capture(21, 9, 123, _ => null, () => Assert.Fail()));
        var result = capture.Capture(21, 9, 123, entity => { Assert.Equal(21u, entity); return State(); }, () => Assert.Fail());
        Assert.Equal(9, result!.CaptureSeq);
        Assert.Equal(123, result.TickUs);
    }

    [Fact]
    public void ThrowingProviderDisablesOnlySnapshotPathAndWarnsOnce()
    {
        var capture = new EnemyStateCapture();
        var calls = 0;
        var warnings = 0;
        EnemyStateSnapshot? Provider(uint _) { calls++; throw new InvalidOperationException(); }
        void Warning() { warnings++; throw new InvalidOperationException(); }
        Assert.Null(capture.Capture(21, 9, 123, Provider, Warning));
        Assert.Null(capture.Capture(21, 10, 124, Provider, Warning));
        Assert.Equal(1, calls);
        Assert.Equal(1, warnings);
        var evidence = new ActorDeathEvidence();
        evidence.Add(Guid.Empty, 1, 100, new ActorDeath(21, 9));
        Assert.NotNull(Match(evidence, 21).Death);
    }

    private static ActorDeathEvidence.Match Match(ActorDeathEvidence evidence, uint entity) =>
        evidence.Resolve(Guid.Empty, 1, 1, 7, 100, 200, 1,
            death => death.Entity == entity ? (true, 7u, ObjectCategory.Self) : default);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyTheMatchedDeathSuppliesSnapshot(bool present)
    {
        var evidence = new ActorDeathEvidence();
        evidence.Add(Guid.Empty, 1, 100, new ActorDeath(21, 9), present ? State() : null, 100_000);
        evidence.Add(Guid.Empty, 1, 101, new ActorDeath(22, 9), State() with { X = 99 }, 101_000);
        var result = Match(evidence, 21);
        Assert.Equal(21u, result.Death!.Value.Entity);
        Assert.Equal(present ? State() : null, result.Snapshot);
        Assert.Equal(100_000, result.DeathTickUs);
    }

    [Fact]
    public void OpenOrExpiredEvidenceDoesNotSupplySnapshot()
    {
        var evidence = new ActorDeathEvidence();
        evidence.Add(Guid.Empty, 1, 100, new ActorDeath(21, 9), State(), 100_000);
        evidence.Add(Guid.Empty, 1, 101, new ActorDeath(22, 9), State(), 101_000);
        var open = evidence.Resolve(Guid.Empty, 1, 1, 7, 100, 200, 1, _ => (true, 7, ObjectCategory.Self));
        Assert.True(open.Open);
        Assert.Null(open.Snapshot);
        Assert.Null(open.DeathTickUs);
        evidence.Clear();
        Assert.Null(Match(evidence, 21).Snapshot);
    }

    [Fact]
    public void ObservationSerializesStateEvidenceWithoutRuntimeEntity()
    {
        var result = EnemyStateSelection.Apply(new Observation(), State(), State(), true, 100_000, 100_000);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result, ObservationJson.Options));
        Assert.Equal(1, json.RootElement.GetProperty("stateConfidence").GetByte());
        Assert.Equal(0u, json.RootElement.GetProperty("stateAgeMs").GetUInt32());
        Assert.False(json.RootElement.TryGetProperty("entity", out _));
        Assert.False(json.RootElement.TryGetProperty("snapshot", out _));
        using var empty = JsonDocument.Parse(JsonSerializer.Serialize(new Observation(), ObservationJson.Options));
        Assert.False(empty.RootElement.TryGetProperty("stateAgeMs", out _));
        Assert.False(empty.RootElement.TryGetProperty("stateConfidence", out _));
    }
}
