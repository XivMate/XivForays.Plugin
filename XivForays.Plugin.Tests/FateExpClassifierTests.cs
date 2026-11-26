using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class FateExpClassifierTests
{
    private const long X = 10_000;
    private const uint Territory = 827;
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);
    private static readonly Guid OtherVisit = new(2, 0, 0, new byte[8]);
    private static readonly Guid Track = new(3, 0, 0, new byte[8]);

    private static FateExpCompletion End(uint id, long at, int? startedAt = 10, Guid? visit = null) =>
        new(visit ?? Visit, Territory, id, startedAt, at, null, true, null);

    private static FateExpCompletion Window(uint id, long at, uint? amount = 500, Guid? visit = null) =>
        new(visit ?? Visit, Territory, id, null, null, at, true, amount);

    private static FateExpClassifier.Gain Notice(FateExpClassifier classifier, long at = X, int amount = 500,
        bool defeat = true, Guid? visit = null) => classifier.Notice(visit ?? Visit, Territory, at, at, amount, defeat);

    private static FateExpResult Finish(FateExpClassifier classifier, FateExpClassifier.Gain gain)
    {
        classifier.Advance(gain.Deadline + 1);
        return Assert.IsType<FateExpResult>(gain.Result);
    }

    private static PendingExp QueueNotice(long at = X, Guid? visit = null, uint row = 9051, int amount = 500) =>
        new(at, at + FieldworkRows.ExpAfterDelayMs, new Observation
        {
            VisitId = visit ?? Visit,
            TerritoryId = Territory,
            MapId = 1,
            ObservedAtMs = at
        }, null, row, [0, amount, 0], 2, 100, 1);

    private static GainSample Sample(long at, uint amount) => new(at, null, null, amount, 10_000, 55, 55, false);

    [Fact]
    public void RewardWindowAndEndBeforeNoticeGiveSignedGaps()
    {
        var classifier = new FateExpClassifier();
        classifier.NoteCompletion(End(11, X - 400), X - 400);
        classifier.NoteCompletion(Window(11, X - 100), X - 100);
        var gain = Notice(classifier);
        Assert.Null(gain.Result);
        var result = Finish(classifier, gain);
        Assert.Equal(ExpSource.FateReward, result.Source);
        Assert.Equal(ExpSourceReason.MatchedUniquely, result.Reason);
        Assert.Equal(11u, result.FateId);
        Assert.Equal(400L, result.EndGapMs);
        Assert.Equal(100L, result.WindowGapMs);
        Assert.Equal([11u], result.Candidates);
    }

    [Fact]
    public void LateWindowAtHoldEndpointCanMatchWithoutAnEnd()
    {
        var classifier = new FateExpClassifier();
        var gain = classifier.Notice(Visit, Territory, X, 500, 500, true);
        classifier.NoteCompletion(Window(11, X + 3_000), 3_500);
        classifier.Advance(3_500);
        Assert.Null(gain.Result);
        var result = Finish(classifier, gain);
        Assert.Equal(ExpSource.FateReward, result.Source);
        Assert.Equal(ExpSourceReason.MatchedLateInsideHold, result.Reason);
        Assert.Null(result.EndGapMs);
        Assert.Equal(-3_000L, result.WindowGapMs);
    }

    [Fact]
    public void LateArrivalUsesTheMonotonicClockAndKeepsTheRecordedGap()
    {
        var classifier = new FateExpClassifier();
        var gain = classifier.Notice(Visit, Territory, X, 500, 500, true);
        classifier.NoteCompletion(Window(11, X - 100), 600);
        var result = Finish(classifier, gain);
        Assert.Equal(ExpSourceReason.MatchedLateInsideHold, result.Reason);
        Assert.Equal(100L, result.WindowGapMs);
    }

    [Fact]
    public void WindowArrivingPastMonotonicDeadlineLeavesSuccessfulEndWithoutAnAmount()
    {
        var classifier = new FateExpClassifier();
        var gain = classifier.Notice(Visit, Territory, X, 500, 500, true);
        classifier.NoteCompletion(End(11, X + 100), 600);
        classifier.NoteCompletion(Window(11, X + 2_900), 3_501);
        var result = Assert.IsType<FateExpResult>(gain.Result);
        Assert.Equal(ExpSource.Ambiguous, result.Source);
        Assert.Equal(ExpSourceReason.FateRewardAmountUnusable, result.Reason);
        Assert.Equal([11u], result.Candidates);
        classifier.NoteCompletion(Window(11, X + 3_200), 3_700);
        Assert.Same(result, gain.Result);
    }

    [Fact]
    public void AnEndOnlyAtDeadlineIsUncertainAndNeverCorrected()
    {
        var classifier = new FateExpClassifier();
        var gain = Notice(classifier);
        classifier.NoteCompletion(End(11, X + 100), X + 100);
        var result = Finish(classifier, gain);
        Assert.Equal(ExpSource.Ambiguous, result.Source);
        Assert.Equal(ExpSourceReason.FateRewardAmountUnusable, result.Reason);
        Assert.Equal([11u], result.Candidates);
        classifier.NoteCompletion(Window(11, X + 3_100), X + 3_100);
        Assert.Same(result, gain.Result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EitherOrderOfEqualCandidateWindowsStaysAmbiguous(bool reverse)
    {
        var classifier = new FateExpClassifier();
        classifier.NoteCompletion(Window(reverse ? 12u : 11u, X - 100), X - 100);
        var gain = Notice(classifier);
        classifier.Advance(X + 1_000);
        Assert.Null(gain.Result);
        classifier.NoteCompletion(Window(reverse ? 11u : 12u, X + 2_000), X + 2_000);
        var result = Finish(classifier, gain);
        Assert.Equal(ExpSource.Ambiguous, result.Source);
        Assert.Equal(ExpSourceReason.EqualAmounts, result.Reason);
        Assert.Equal([11u, 12u], result.Candidates.Order());
    }

    [Fact]
    public void OneRewardAndTwoNoticesRemainAmbiguousAcrossBothDeadlines()
    {
        var classifier = new FateExpClassifier();
        classifier.NoteCompletion(Window(11, X), X);
        var first = Notice(classifier);
        var second = Notice(classifier, X + 250);
        foreach (var gain in new[] { first, second })
        {
            var result = Finish(classifier, gain);
            Assert.Equal(ExpSource.Ambiguous, result.Source);
            Assert.Equal(ExpSourceReason.TwoNoticesOneReward, result.Reason);
            Assert.Null(result.FateId);
        }
    }

    [Fact]
    public void TwoDifferentAmountsMatchOnceEachWithReversedArrival()
    {
        var classifier = new FateExpClassifier();
        classifier.NoteCompletion(Window(12, X - 100, 700), X - 100);
        var first = Notice(classifier);
        var second = Notice(classifier, X + 100, 700);
        classifier.NoteCompletion(Window(11, X + 200), X + 200);
        classifier.NoteCompletion(End(11, X + 300), X + 300);
        classifier.NoteCompletion(End(12, X + 400), X + 400);
        Assert.Equal(11u, Finish(classifier, first).FateId);
        Assert.Equal(12u, Finish(classifier, second).FateId);
    }

    [Fact]
    public void ExplicitZeroDoesNotCompeteWithAUniquePositiveMatch()
    {
        var classifier = new FateExpClassifier();
        classifier.NoteCompletion(End(11, X - 400), X - 400);
        classifier.NoteCompletion(Window(11, X - 200, 0), X - 200);
        var gain = Notice(classifier);
        classifier.NoteCompletion(Window(12, X + 100), X + 100);
        var result = Finish(classifier, gain);
        Assert.Equal(ExpSource.FateReward, result.Source);
        Assert.Equal(ExpSourceReason.MatchedLateInsideHold, result.Reason);
        Assert.Equal(12u, result.FateId);
        Assert.Equal([11u, 12u], result.Candidates.Order());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0u)]
    public void SuccessfulEndWithNoPositiveAmountKeepsLargeGainAmbiguous(uint? amount)
    {
        var classifier = new FateExpClassifier();
        classifier.NoteCompletion(End(11, X - 400), X - 400);
        if (amount != null)
            classifier.NoteCompletion(Window(11, X - 200, amount), X - 200);

        var result = Finish(classifier, Notice(classifier, amount: 9_224_093));
        Assert.Equal(ExpSource.Ambiguous, result.Source);
        Assert.Equal(ExpSourceReason.FateRewardAmountUnusable, result.Reason);
        Assert.Equal([11u], result.Candidates);
        Assert.Null(result.FateId);
        Assert.Null(result.EndGapMs);
        Assert.Null(result.WindowGapMs);
    }

    [Theory]
    [InlineData(-3_501, false)]
    [InlineData(-3_500, true)]
    [InlineData(3_000, true)]
    [InlineData(3_001, false)]
    public void ZeroWindowCanSupplyEvidenceAtEitherInclusiveEdge(int offset, bool inside)
    {
        var classifier = new FateExpClassifier();
        var at = X + offset;
        if (offset < 0)
            classifier.NoteCompletion(Window(11, at, 0), at);
        var gain = Notice(classifier, amount: 9_224_093);
        if (offset >= 0)
            classifier.NoteCompletion(Window(11, at, 0), at);

        var result = Finish(classifier, gain);
        Assert.Equal(inside ? ExpSource.Ambiguous : ExpSource.Kill, result.Source);
        Assert.Equal(inside ? ExpSourceReason.FateRewardAmountUnusable : ExpSourceReason.NoFateEvidence, result.Reason);
        Assert.Equal(inside ? [11u] : Array.Empty<uint>(), result.Candidates);
    }

    [Fact]
    public void FailedEndAndZeroWindowLeaveTheDefeatAsTheOnlyEvidence()
    {
        var classifier = new FateExpClassifier();
        classifier.NoteCompletion(End(11, X - 400) with { Success = false }, X - 400);
        var gain = Notice(classifier);
        classifier.NoteCompletion(Window(11, X + 200, 0) with { Success = false }, X + 200);

        var result = Finish(classifier, gain);
        Assert.Equal(ExpSource.Kill, result.Source);
        Assert.Equal(ExpSourceReason.NoFateEvidence, result.Reason);
        Assert.Empty(result.Candidates);
    }

    [Fact]
    public void EitherSuccessfulSignalQualifiesAnOccurrenceWithZeroAmount()
    {
        var classifier = new FateExpClassifier();
        classifier.NoteCompletion(End(11, X - 400), X - 400);
        classifier.NoteCompletion(Window(11, X - 300, 0) with { Success = false }, X - 300);
        classifier.NoteCompletion(End(12, X - 200) with { Success = false }, X - 200);
        classifier.NoteCompletion(Window(12, X - 100, 0), X - 100);

        var result = Finish(classifier, Notice(classifier));
        Assert.Equal(ExpSource.Ambiguous, result.Source);
        Assert.Equal(ExpSourceReason.FateRewardAmountUnusable, result.Reason);
        Assert.Equal([11u, 12u], result.Candidates.Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PositiveMismatchKeepsItsReasonAlongsideAnUnusableAmount(bool unknown)
    {
        var classifier = new FateExpClassifier();
        classifier.NoteCompletion(unknown ? End(11, X - 200) : Window(11, X - 200, 0), X - 200);
        classifier.NoteCompletion(Window(12, X - 100, 501), X - 100);

        var result = Finish(classifier, Notice(classifier));
        Assert.Equal(unknown ? ExpSource.Ambiguous : ExpSource.Unknown, result.Source);
        Assert.Equal(ExpSourceReason.AmountMismatch, result.Reason);
        Assert.Equal([11u, 12u], result.Candidates.Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACompetingCompletionWithUnknownAmountBlocksAUniqueWindow(bool windowRead)
    {
        var classifier = new FateExpClassifier();
        var gain = Notice(classifier);
        classifier.NoteCompletion(Window(11, X + 100), X + 100);
        var unknown = windowRead ? Window(12, X + 200, null) : End(12, X + 200);
        classifier.NoteCompletion(unknown, X + 200);
        var result = Finish(classifier, gain);
        Assert.Equal(ExpSource.Ambiguous, result.Source);
        Assert.Equal(ExpSourceReason.UnknownCompetingAmount, result.Reason);
    }

    [Fact]
    public void MismatchedAmountStaysUnresolvedWithDefeatPinned()
    {
        var classifier = new FateExpClassifier();
        classifier.NoteCompletion(Window(11, X - 100, 501), X - 100);
        var result = Finish(classifier, Notice(classifier));
        Assert.Equal(ExpSource.Unknown, result.Source);
        Assert.Equal(ExpSourceReason.AmountMismatch, result.Reason);
        Assert.Null(result.FateId);
    }

    [Theory]
    [InlineData(-3_501, false)]
    [InlineData(-3_500, true)]
    [InlineData(3_000, true)]
    [InlineData(3_001, false)]
    public void EndEnvelopeAndWindowOnlyFallbackHaveInclusiveEdges(int offset, bool inside)
    {
        foreach (var includeEnd in new[] { false, true })
        {
            var classifier = new FateExpClassifier();
            var at = X + offset;
            void Read()
            {
                if (includeEnd)
                    classifier.NoteCompletion(End(11, at), at);
                classifier.NoteCompletion(Window(11, at), at);
            }

            if (offset < 0)
                Read();
            var gain = Notice(classifier);
            if (offset >= 0)
                Read();
            var result = Finish(classifier, gain);
            Assert.Equal(inside ? ExpSource.FateReward : ExpSource.Kill, result.Source);
            Assert.Equal(inside && includeEnd ? -(long)offset : (long?)null, result.EndGapMs);
        }
    }

    [Fact]
    public void AWindowBeforeTheFreshnessEnvelopeCannotSupplyTheEndsAmount()
    {
        var classifier = new FateExpClassifier();
        classifier.NoteCompletion(Window(11, X - 3_501), X - 3_501);
        classifier.NoteCompletion(End(11, X - 300), X - 300);
        var result = Finish(classifier, Notice(classifier));
        Assert.Equal(ExpSource.Ambiguous, result.Source);
        Assert.Equal(ExpSourceReason.FateRewardAmountUnusable, result.Reason);
        Assert.Null(result.FateId);
    }

    [Fact]
    public void RefreshDoesNotMoveTheFirstReadOrRestoreAUsedReward()
    {
        var classifier = new FateExpClassifier();
        classifier.NoteCompletion(Window(11, X - 100), X - 100);
        var first = Notice(classifier);
        classifier.NoteCompletion(Window(11, X + 600, 700), X + 600);
        var result = Finish(classifier, first);
        Assert.Equal(100L, result.WindowGapMs);
        Assert.Equal([11u], result.Candidates);

        var second = Notice(classifier, X + 3_100);
        classifier.NoteCompletion(Window(11, X + 3_200), X + 3_200);
        Assert.Equal(ExpSourceReason.IncompleteEvidence, Finish(classifier, second).Reason);

        var third = Notice(classifier, X + 20_000);
        classifier.NoteCompletion(Window(11, X + 20_050), X + 20_050);
        Assert.Equal(ExpSource.Kill, Finish(classifier, third).Source);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(20)]
    public void ANewEndAndFrontChangeAllowAnotherOccurrenceOfTheSameFate(int? secondStart)
    {
        var classifier = new FateExpClassifier();
        classifier.NoteCompletion(End(11, X - 200, secondStart.HasValue ? 10 : null), X - 200);
        classifier.NoteCompletion(Window(11, X - 100), X - 100);
        Assert.Equal(ExpSource.FateReward, Finish(classifier, Notice(classifier)).Source);
        classifier.NoteCompletion(End(11, X + 3_150, secondStart), X + 3_150);
        classifier.NoteCompletion(Window(11, X + 3_175), X + 3_175);
        classifier.NoteEmptyFront();
        classifier.NoteCompletion(Window(11, X + 3_200), X + 3_200);
        var result = Finish(classifier, Notice(classifier, X + 3_250));
        Assert.Equal(ExpSource.FateReward, result.Source);
        Assert.Equal(50L, result.WindowGapMs);
    }

    [Fact]
    public void SixtyFifthNoticeFlushesTheOldestAndDoesNotInventAWinner()
    {
        Assert.Equal(64, FateExpClassifier.MaxPending);
        var queue = new ExpQueue();
        queue.NoteCompletion(Window(11, X - 100), X - 100);
        for (var i = 0; i < 64; i++)
            Assert.Empty(queue.Notice(QueueNotice(X + i)));
        var overflow = Assert.Single(queue.Notice(QueueNotice(X + 64)));
        Assert.Equal(X, overflow.ObservedAtMs);
        Assert.Equal(ExpSourceReason.QueueOverflow, overflow.ExpSourceReason);
        Assert.Equal(64, queue.PendingCount);
        var rest = queue.Sample(Visit, Sample(X + 3_100, 1_000), X + 3_100);
        Assert.Equal(64, rest.Count);
        Assert.All(rest, record => Assert.Equal(ExpSource.Unknown, record.ExpSource));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void NinthCandidateMakesThePotentialMatchIncomplete(bool noticeFirst, bool zero)
    {
        Assert.Equal(8, FateExpClassifier.MaxCandidates);
        var classifier = new FateExpClassifier();
        var gain = noticeFirst ? Notice(classifier) : null;
        for (uint id = 1; id <= 9; id++)
        {
            var at = X + id;
            var amount = zero ? 0u : id == 1 ? 500u : 501u;
            classifier.NoteCompletion(Window(id, at, amount), at);
        }

        gain ??= Notice(classifier, X + 10);
        var result = Finish(classifier, gain);
        Assert.Equal(ExpSource.Unknown, result.Source);
        Assert.Equal(ExpSourceReason.CandidateEvicted, result.Reason);
        Assert.Equal(8, result.Candidates.Length);
        Assert.True(result.Truncated);
    }

    [Fact]
    public void OverflowingOccurrenceHistoryCannotProduceAFateMatch()
    {
        Assert.Equal(64, FateExpClassifier.MaxOccurrenceMarkers);
        Assert.Equal(10_500L, FateExpClassifier.OccurrenceLifetimeMs);
        var classifier = new FateExpClassifier();
        for (uint id = 1; id <= 64; id++)
            classifier.NoteCompletion(Window(id, X - 100, 0) with { Success = false }, X - 100);
        var gain = Notice(classifier);
        classifier.NoteCompletion(Window(65, X + 100), X + 100);
        var result = Finish(classifier, gain);
        Assert.Equal(ExpSource.Unknown, result.Source);
        Assert.Equal(ExpSourceReason.IncompleteEvidence, result.Reason);
        Assert.True(result.Truncated);
    }

    [Fact]
    public void RecordingOffDropsPendingAndBlocksThePreviouslyReadFront()
    {
        var queue = new ExpQueue();
        queue.NoteCompletion(Window(11, X - 100), X - 100);
        queue.Notice(QueueNotice());
        queue.Clear();
        Assert.Empty(queue.Tick(Visit, X + 4_000, X + 4_000));
        Assert.Equal(0, queue.PendingCount);
        queue.NoteCompletion(Window(11, X + 4_100), X + 4_100);
        queue.Notice(QueueNotice(X + 4_200));
        var record = Assert.Single(queue.Sample(Visit, Sample(X + 7_201, 1_000), X + 7_201));
        Assert.Equal(ExpSource.Unknown, record.ExpSource);
        Assert.Null(record.FateRewardId);
    }

    [Fact]
    public void AnUnverifiedFrontAfterRecordingResumesLeavesTheGainInterrupted()
    {
        var classifier = new FateExpClassifier();
        classifier.Clear();
        var gain = Notice(classifier);
        classifier.NoteCompletion(Window(11, X + 100), X + 100);
        var result = Finish(classifier, gain);
        Assert.Equal(ExpSource.Unknown, result.Source);
        Assert.Equal(ExpSourceReason.Interrupted, result.Reason);
    }

    [Fact]
    public void VisitExitKeepsOnlyOldVisitEvidenceAndTheFirstAfterSample()
    {
        var queue = new ExpQueue();
        queue.Notice(QueueNotice());
        queue.NoteCompletion(Window(11, X + 200), X + 200);
        Assert.Empty(queue.Sample(Visit, Sample(X + 1_000, 1_000), X + 1_000));
        var departed = Assert.Single(queue.FlushOtherVisits(OtherVisit, X + 1_100));
        Assert.Equal(ExpSourceReason.VisitChangedWhilePending, departed.ExpSourceReason);
        Assert.Equal(11u, departed.FateRewardId);
        Assert.Equal(1_000u, departed.ExpAfter);

        queue.NoteCompletion(Window(11, X + 1_101, visit: OtherVisit), X + 1_101);
        queue.Notice(QueueNotice(X + 1_200, OtherVisit));
        var next = Assert.Single(queue.Sample(OtherVisit, Sample(X + 4_201, 2_000), X + 4_201));
        Assert.Equal(ExpSource.Unknown, next.ExpSource);
        Assert.Null(next.FateRewardId);
    }

    [Fact]
    public void AnotherScopesWindowCannotClassifyTheDepartedNotice()
    {
        var classifier = new FateExpClassifier();
        var gain = Notice(classifier);
        classifier.NoteCompletion(Window(11, X + 100, visit: OtherVisit), X + 100);
        classifier.NoteCompletion(Window(12, X + 200) with { TerritoryId = 795 }, X + 200);
        classifier.FlushOtherVisits(OtherVisit, X + 300);
        var result = Assert.IsType<FateExpResult>(gain.Result);
        Assert.Equal(ExpSourceReason.VisitChangedWhilePending, result.Reason);
        Assert.Equal(ExpSource.Unknown, result.Source);
        Assert.Empty(result.Candidates);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoFateEvidenceUsesOnlyTheOrdinaryDefeatPin(bool defeat)
    {
        var classifier = new FateExpClassifier();
        var result = Finish(classifier, Notice(classifier, defeat: defeat));
        Assert.Equal(defeat ? ExpSource.Kill : ExpSource.Unknown, result.Source);
        Assert.Equal(ExpSourceReason.NoFateEvidence, result.Reason);
    }

    [Theory]
    [InlineData(9051u, 0)]
    [InlineData(9051u, -1)]
    [InlineData(9052u, 500)]
    [InlineData(9053u, 500)]
    [InlineData(9054u, 500)]
    [InlineData(9061u, 500)]
    public void OtherNoticesFinishAfterSamplingWithoutClassification(uint row, int amount)
    {
        var queue = new ExpQueue();
        queue.NoteCompletion(Window(11, X - 100), X - 100);
        queue.Notice(QueueNotice(row: row, amount: amount));
        var record = Assert.Single(queue.Sample(Visit, Sample(X + 1_000, 1_000), X + 1_000));
        Assert.Equal(ExpSource.Unknown, record.ExpSource);
        Assert.Null(record.ExpSourceReason);
        Assert.Null(record.FateRewardId);
    }

    [Theory]
    [InlineData(456160, 456160u, 0u, (int)ExpSource.FateReward, (int)ExpSourceReason.MatchedUniquely)]
    [InlineData(31545, 31545u, 0u, (int)ExpSource.FateReward, (int)ExpSourceReason.MatchedUniquely)]
    [InlineData(456160, 31545u, 456160u, (int)ExpSource.Unknown, (int)ExpSourceReason.AmountMismatch)]
    [InlineData(31545, 0u, 31545u, (int)ExpSource.Ambiguous, (int)ExpSourceReason.FateRewardAmountUnusable)]
    public void TrackerClassifiesElementalExperienceAndRetainsItsItemPeriod(int amount, uint elementalExperience,
        uint experience, int expectedSource, int expectedReason)
    {
        var tracker = new FateRewardTracker();
        var queue = new ExpQueue();
        tracker.ExpCompletion += completion => queue.NoteCompletion(completion, completion.EndMs ?? completion.WindowMs!.Value);
        var context = QueueNotice().Context;
        tracker.NoteEnd(context with { GameId = 11, StartedAt = 10, Outcome = FateOutcome.Success }, null, true, null, null, 1);
        var window = new RewardWindowRead(11, true, true, 0, experience, elementalExperience, 0, 0, [], []);
        tracker.NoteWindow(context with { ObservedAtMs = X + 100 }, window, null, null, null, 1);
        queue.Notice(QueueNotice(X + 200, amount: amount));
        var gain = Assert.Single(queue.Sample(Visit, Sample(X + 3_201, 1_000), X + 3_201));
        Assert.Equal((ExpSource)expectedSource, gain.ExpSource);
        Assert.Equal((ExpSourceReason)expectedReason, gain.ExpSourceReason);
        Assert.Equal((ExpSource)expectedSource == ExpSource.FateReward ? 11u : (uint?)null, gain.FateRewardId);

        var rewards = new List<Observation>();
        tracker.Tick(X + 10_499, rewards.Add);
        Assert.Empty(rewards);
        tracker.Tick(X + 10_500, rewards.Add);
        Assert.Equal(ObservationKind.FateReward, Assert.Single(rewards).Kind);
    }

    [Fact]
    public void UploadBatchSerializesNumericSourceAndKeepsOnlyDiagnosticDefeatEvidenceForFate()
    {
        var queue = new ExpQueue();
        var defeat = QueueNotice(X - 500).Context with { Kind = ObservationKind.SelfDefeat, DefeatBy = 1, GameId = 21, EnemyTrackId = Track };
        var key = queue.DefeatNotice(defeat);
        queue.DefeatFinished(key, defeat);
        queue.NoteCompletion(End(11, X - 400), X - 400);
        queue.Notice(QueueNotice());
        queue.NoteCompletion(Window(11, X + 100), X + 100);
        queue.Sample(Visit, Sample(X + 1_000, 1_000), X + 1_000);
        queue.Sample(Visit, Sample(X + 2_000, 2_000), X + 2_000);
        var record = Assert.Single(queue.Tick(Visit, X + 3_001, X + 3_001));
        var batcher = new ObservationBatcher();
        batcher.Enqueue(record);
        batcher.Enqueue(ElementalExp.Build(QueueNotice(row: 9052)));
        batcher.Enqueue(record with { ExpFateCandidatesTruncated = 1 });
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(batcher.Next(), ObservationJson.Options));
        var observations = document.RootElement.GetProperty("observations");
        var gain = observations[0];
        Assert.Equal(2, gain.GetProperty("expSource").GetInt32());
        Assert.Equal(2, gain.GetProperty("expSourceReason").GetInt32());
        Assert.Equal(11u, gain.GetProperty("fateRewardId").GetUInt32());
        Assert.Equal(400L, gain.GetProperty("expFateGapMs").GetInt64());
        Assert.Equal(-100L, gain.GetProperty("expFateWindowGapMs").GetInt64());
        Assert.Equal(1, gain.GetProperty("expFateCandidateCount").GetInt32());
        Assert.Equal(11u, gain.GetProperty("expFateCandidateIds")[0].GetUInt32());
        Assert.False(gain.TryGetProperty("gameId", out _));
        Assert.Equal(1_000u, gain.GetProperty("expAfter").GetUInt32());
        Assert.Equal(2u, gain.GetProperty("chainNumber").GetUInt32());
        Assert.False(gain.TryGetProperty("defeatTrackId", out _));
        Assert.Equal(5, gain.GetProperty("expLinkMethod").GetByte());
        Assert.Equal(1, gain.GetProperty("expLinkCandidates").GetInt32());
        Assert.Equal(Track, gain.GetProperty("expKillCandidateTrackId").GetGuid());
        Assert.Equal(500, gain.GetProperty("expKillCandidateAgeMs").GetInt32());
        Assert.Equal(1, gain.GetProperty("expKillCandidateBy").GetInt32());
        Assert.False(gain.TryGetProperty("expFateCandidatesTruncated", out _));
        Assert.Equal(0, observations[1].GetProperty("expSource").GetInt32());
        Assert.False(observations[1].TryGetProperty("expSourceReason", out _));
        Assert.False(observations[1].TryGetProperty("expFateCandidateIds", out _));
        Assert.Equal(1, observations[2].GetProperty("expFateCandidatesTruncated").GetInt32());
    }

    [Theory]
    [InlineData(500, (int)ExpSource.FateReward)]
    [InlineData(0, (int)ExpSource.Ambiguous)]
    public void FateAndAmbiguousGainsLeaveTheDefeatForTheNextKill(int rewardAmount, int expected)
    {
        var queue = new ExpQueue();
        queue.NoteCompletion(End(11, X - 3_400), X - 3_400);
        queue.NoteCompletion(Window(11, X - 3_390, (uint)rewardAmount), X - 3_390);
        var defeat = QueueNotice(X - 500).Context with
        {
            Kind = ObservationKind.SelfDefeat, DefeatBy = 1, EnemyTrackId = Track, EnemyElementalLevel = 56
        };
        queue.DefeatFinished(queue.DefeatNotice(defeat), defeat);
        queue.Notice(QueueNotice());
        queue.Notice(QueueNotice(X + 200, amount: 700));

        var gains = queue.Sample(Visit, Sample(X + 3_201, 1_000), X + 3_201);

        Assert.Collection(gains, fate =>
        {
            Assert.Equal((ExpSource)expected, fate.ExpSource);
            Assert.Equal(Track, fate.ExpKillCandidateTrackId);
            Assert.Null(fate.DefeatTrackId);
            Assert.Equal((byte)ExpLinkMethod.Open, fate.ExpLinkMethod);
            Assert.False(fate.HasCleanDefeatLink);
        }, kill =>
        {
            Assert.Equal(ExpSource.Kill, kill.ExpSource);
            Assert.Equal(Track, kill.ExpKillCandidateTrackId);
            Assert.Null(kill.DefeatTrackId);
            Assert.Equal(1, kill.ExpLinkCandidates);
            Assert.False(kill.HasCleanDefeatLink);
        });
    }

    [Fact]
    public void ZeroWindowSerializesAmbiguousReasonAndCandidatesWithoutMatchGaps()
    {
        var queue = new ExpQueue();
        var defeat = QueueNotice(X - 500).Context with
        {
            Kind = ObservationKind.SelfDefeat, DefeatBy = 1, GameId = 21, EnemyTrackId = Track
        };
        queue.DefeatFinished(queue.DefeatNotice(defeat), defeat);
        queue.NoteCompletion(End(11, X - 400), X - 400);
        queue.Notice(QueueNotice(amount: 9_224_093));
        queue.NoteCompletion(Window(11, X + 3_000, 0), X + 3_000);

        var record = Assert.Single(queue.Sample(Visit, Sample(X + 3_001, 1_000), X + 3_001));
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(record, ObservationJson.Options));
        var gain = document.RootElement;
        Assert.Equal(3, gain.GetProperty("expSource").GetInt32());
        Assert.Equal(14, gain.GetProperty("expSourceReason").GetInt32());
        Assert.Equal(1, gain.GetProperty("expFateCandidateCount").GetInt32());
        Assert.Equal(11u, gain.GetProperty("expFateCandidateIds")[0].GetUInt32());
        Assert.Equal(1, gain.GetProperty("expKillCandidateBy").GetInt32());
        Assert.False(gain.TryGetProperty("fateRewardId", out _));
        Assert.False(gain.TryGetProperty("expFateGapMs", out _));
        Assert.False(gain.TryGetProperty("expFateWindowGapMs", out _));
    }
}
