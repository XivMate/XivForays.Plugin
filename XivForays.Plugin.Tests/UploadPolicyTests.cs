using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class UploadPolicyTests
{
    [Fact]
    public void BatchingLimitsAreTheAgreedOnes()
    {
        Assert.Equal(2000, UploadPolicy.WorkerIntervalMs);
        Assert.Equal(256, UploadPolicy.MaxBatchSize);
        Assert.Equal(16384, UploadPolicy.MaxPending);
        Assert.Equal(4096, UploadPolicy.MaxPendingBulk);
    }

    [Theory]
    [InlineData(200, UploadOutcome.Accepted)]
    [InlineData(204, UploadOutcome.Accepted)]
    [InlineData(500, UploadOutcome.Retry)]
    [InlineData(502, UploadOutcome.Retry)]
    [InlineData(503, UploadOutcome.Retry)]
    [InlineData(408, UploadOutcome.Unreachable)]
    [InlineData(429, UploadOutcome.Unreachable)]
    [InlineData(400, UploadOutcome.Drop)]
    [InlineData(413, UploadOutcome.TooLarge)]
    [InlineData(422, UploadOutcome.Drop)]
    [InlineData(302, UploadOutcome.EndpointMissing)]
    [InlineData(405, UploadOutcome.EndpointMissing)]
    [InlineData(404, UploadOutcome.EndpointMissing)]
    [InlineData(401, UploadOutcome.Unauthorized)]
    [InlineData(403, UploadOutcome.Unauthorized)]
    public void StatusCodesAreClassified(int status, object expected) =>
        Assert.Equal((UploadOutcome)expected, UploadPolicy.Classify(status, timedOut: false));

    [Fact]
    public void TimeoutsAndNetworkErrorsAreRetried()
    {
        Assert.Equal(UploadOutcome.Unreachable, UploadPolicy.Classify(null, timedOut: true));
        Assert.Equal(UploadOutcome.Unreachable, UploadPolicy.Classify(null, timedOut: false));
        var policy = new UploadPolicy();
        Assert.True(policy.Record(UploadOutcome.Unreachable, 0));
        Assert.Equal(1, policy.ConsecutiveFailures);
    }

    [Fact]
    public void BackoffIsExponentialAndCapped()
    {
        Assert.Equal(0, UploadPolicy.BackoffMs(0));
        Assert.Equal(2_000, UploadPolicy.BackoffMs(1));
        Assert.Equal(4_000, UploadPolicy.BackoffMs(2));
        Assert.Equal(8_000, UploadPolicy.BackoffMs(3));
        Assert.Equal(32_000, UploadPolicy.BackoffMs(5));
        Assert.Equal(60_000, UploadPolicy.BackoffMs(6));
        Assert.Equal(60_000, UploadPolicy.BackoffMs(1000));
    }

    [Fact]
    public void TransientFailuresAlwaysKeepTheBatchAndBackOff()
    {
        // Job 2210P: a server outage never gives a batch up (the queue is bounded instead).
        var policy = new UploadPolicy();
        long now = 1_000;
        for (var attempt = 1; attempt <= 50; attempt++)
        {
            Assert.True(policy.CanAttempt(now));
            Assert.True(policy.Record(UploadOutcome.Retry, now));
            Assert.False(policy.CanAttempt(now + UploadPolicy.BackoffMs(attempt) - 1));
            now += UploadPolicy.BackoffMs(attempt);
        }

        Assert.Equal(50, policy.ConsecutiveFailures);
        Assert.False(policy.Record(UploadOutcome.Accepted, now));
        Assert.True(policy.CanAttempt(now));
        Assert.Equal(0, policy.ConsecutiveFailures);
    }

    [Theory]
    [InlineData(UploadOutcome.Drop, 0L, false)]
    [InlineData(UploadOutcome.EndpointMissing, UploadPolicy.PermanentFailurePauseMs, true)]
    [InlineData(UploadOutcome.Unauthorized, UploadPolicy.PermanentFailurePauseMs, true)]
    public void ARefusedKeyOrAddressPausesAndKeepsTheBatchButARefusedBatchDoesNot(object outcome, long pause, bool keep)
    {
        var policy = new UploadPolicy();
        Assert.Equal(keep, policy.Record((UploadOutcome)outcome, 10_000));
        Assert.Equal(pause == 0 ? 0 : 10_000 + pause, policy.NextAttemptAtMs);
        Assert.Equal(pause == 0, policy.CanAttempt(10_000));
        policy.Reset(); // the key was changed
        Assert.True(policy.CanAttempt(10_000));
    }
}
