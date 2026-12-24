using System;
using System.Collections.Generic;
using System.Threading;
using Dalamud.Plugin.Services;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using XivMate.DataGathering.Forays.Dalamud.Services;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering.Enemy;

internal sealed class EnemyLocationGatherer(
    EnemyTrackingService enemies,
    PoseCaptureService poseCapture,
    ObservationService observations,
    SchedulerService scheduler,
    IPluginLog log,
    ApiService api,
    ForayService forayService) : IModule
{
    private const int MaxQueuedSnapshots = 10;
    private readonly UploadPolicy policy = new();
    private readonly LegacyUploadQueue<List<EnemyPosition>> queue = new(MaxQueuedSnapshots, snapshot => (uint)snapshot[0].TerritoryId);
    internal void RefreshConsent() => queue.Retain(api.Scope);
    private readonly RecordingWatch recording = new();
    private long lastSnapshot;
    private long lastPeriodicSample;
    private volatile bool enabled;
    private volatile bool legacySnapshots;

    public bool Enabled => enabled;

    public void LoadConfig(Configuration.Configuration configuration)
    {
        poseCapture.CapturePass = configuration.CapturePass;
        legacySnapshots = configuration.LegacyEnemySnapshots;
        if (!legacySnapshots)
            queue.Retain(default);
        if (configuration.CanCrowdsourceData == enabled)
            return;

        enabled = configuration.CanCrowdsourceData;
        if (enabled)
        {
            lastSnapshot = 0;
            lastPeriodicSample = 0;
            scheduler.ScheduleOnFrameworkThread(ZonePart.EnemyTimer, EnemyTick, StreamRates.EnemyScanMs);
            scheduler.ScheduleOnNewThread(EnemyUpload, 3000);
        }
        else
        {
            scheduler.CancelScheduledTask(EnemyTick);
            scheduler.CancelScheduledTask(EnemyUpload);
            enemies.Reset();
            queue.Retain(default);
        }
    }

    /// <summary>A Record in toggle moved: enemies seen before it are forgotten without a record.</summary>
    internal void FollowRecording()
    {
        if (recording.Moved(forayService.RecordingVersion))
            enemies.Reset();
    }

    private void EnemyTick()
    {
        FollowRecording();
        if (!enabled || !enemies.IsInRecordableTerritory())
            return;

        try
        {
            var now = Environment.TickCount64;
            // The legacy snapshot (with monster names) only when the setting is on (off by default).
            var snapshotDue = legacySnapshots && (now - lastSnapshot >= StreamRates.LegacySnapshotMs || lastSnapshot == 0);
            var periodicDue = now - lastPeriodicSample >= StreamRates.EnemyPeriodicSampleMs || lastPeriodicSample == 0;
            if (periodicDue)
                lastPeriodicSample = now;
            var snapshot = enemies.Sample(observations.GetContext(), snapshotDue, periodicDue, observations.Record);
            if (!snapshotDue)
                return;

            lastSnapshot = now;
            if (snapshot.Count > 0)
            {
                queue.Enqueue(snapshot);
            }
        }
        catch (Exception ex)
        {
            log.Warning($"Enemy sampling failed ({ex.GetType().Name}).");
        }
    }

    private void EnemyUpload(CancellationToken cancellationToken)
    {
        queue.KeepOnly(api.Owner);
        if (cancellationToken.IsCancellationRequested || !enabled || !policy.CanAttempt(Environment.TickCount64))
            return;

        if (queue.Start(() => api.Scope, item => api.UploadEnemyPosition(item, cancellationToken)) is not { } attempt)
            return;
        var retry = false;
        try
        {
            var outcome = attempt.Request.GetAwaiter().GetResult();
            var failuresBefore = policy.ConsecutiveFailures;
            // Retry only transient failures (5xx/timeout), with backoff; 4xx batches are dropped, a refused key keeps them.
            retry = policy.Record(outcome, Environment.TickCount64) && enabled;
            if (outcome != UploadOutcome.Accepted && failuresBefore == 0)
                log.Warning($"Enemy position upload failed ({outcome}).");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Disabling sharing or unloading cancels this worker.
        }
        catch (Exception ex)
        {
            log.Warning($"Enemy position upload failed ({ex.GetType().Name}).");
        }
        finally
        {
            queue.Complete(attempt.Item, retry);
        }
    }

    public void Dispose() => LoadConfig(new Configuration.Configuration());
}
