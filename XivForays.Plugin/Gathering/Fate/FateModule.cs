using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Dalamud.Game.ClientState.Fates;
using Dalamud.Plugin.Services;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using XivMate.DataGathering.Forays.Dalamud.Services;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering.Fate;

internal sealed class FateModule(
    IObjectTable objectTable,
    IFateTable fateTable,
    SchedulerService scheduler,
    IPluginLog log,
    ApiService api,
    ForayService forayService,
    ObservationService observations,
    FateRewardWindow fateRewards,
    FateRewardTracker rewardTracker,
    PlayerContextSampler playerContext,
    IPartyList partyList) : IModule
{
    private readonly FateLifecycle lifecycle = new();
    // Legacy FATE-end route records (name, level) for the FATEs the lifecycle is tracking.
    private readonly Dictionary<uint, Models.Fate> legacy = new();
    private const int MaxQueuedFates = 32;
    private readonly UploadPolicy policy = new();
    private readonly LegacyUploadQueue<Models.Fate> queue = new(MaxQueuedFates, fate => (uint)fate.TerritoryId);
    internal void RefreshConsent() => queue.Retain(api.Scope);
    private Guid visitId;
    private readonly RecordingWatch recording = new();
    private volatile bool enabled;

    public bool Enabled => enabled;
    public IEnumerable<Models.Fate> ActiveFates => legacy.Values.ToList();

    public void LoadConfig(Configuration.Configuration configuration)
    {
        if (configuration.CanCrowdsourceData == enabled)
            return;

        enabled = configuration.CanCrowdsourceData;
        if (enabled)
        {
            scheduler.ScheduleOnFrameworkThread(ZonePart.FateTimer, FateTick, StreamRates.FateScanMs);
            scheduler.ScheduleOnNewThread(FateUpload, 2500);
        }
        else
        {
            scheduler.CancelScheduledTask(FateTick);
            scheduler.CancelScheduledTask(FateUpload);
            lifecycle.Clear();
            legacy.Clear();
            rewardTracker.Clear();
            queue.Retain(default);
        }
    }

    /// <summary>A Record in toggle moved: FATEs seen before it are forgotten without a record, also when leaving.</summary>
    internal void FollowRecording()
    {
        if (!recording.Moved(forayService.RecordingVersion))
            return;
        lifecycle.Clear();
        legacy.Clear();
    }

    private void FateTick()
    {
        FollowRecording();
        if (!enabled)
            return;

        if (visitId != forayService.VisitId)
        {
            // Left the zone/instance: FateDisappeared (not FateEnded) for anything still tracked, in the old zone's
            // context, so it is only recorded while that zone's content is still ticked (the per-content toggle).
            lifecycle.LeaveVisit(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), observation =>
            {
                if (forayService.IsContentEnabled(observation.TerritoryId))
                    observations.Record(observation);
            });
            legacy.Clear();
            visitId = forayService.VisitId;
        }

        if (objectTable.LocalPlayer == null || !forayService.IsInRecordableTerritory())
        {
            lifecycle.Interrupt();
            return;
        }

        try
        {
            SampleFates(observations.GetContext());
        }
        catch (Exception ex)
        {
            log.Warning($"FATE sampling failed ({ex.GetType().Name}).");
        }
    }

    private void SampleFates(Observation context)
    {
        var snapshots = new List<FateSnapshot>();
        var byId = new Dictionary<uint, IFate>();
        foreach (var fate in fateTable)
        {
            if (fate.TerritoryType.RowId != context.TerritoryId)
                continue;

            byId[fate.FateId] = fate;
            snapshots.Add(new FateSnapshot(fate.FateId, (byte)fate.State, fate.Progress, fate.StartTimeEpoch,
                fate.Position.X, fate.Position.Y, fate.Position.Z, fate.Radius));
        }

        fateRewards.Observe(context.VisitId, snapshots, context.ObservedAtMs);
        lifecycle.Sample(context, snapshots, observation =>
        {
#if XIVFORAYS_DEV
            observation = ObserverLog.NoteObservation(observation);
#endif
            observations.Record(observation);
            var id = observation.GameId ?? 0;
            if (observation.Kind == ObservationKind.FateEnded && forayService.IsContentEnabled(observation.TerritoryId))
                SafeNoteRewardEnd(observation, id, byId, legacy);
            switch (observation.Kind)
            {
                case ObservationKind.FateStarted when byId.TryGetValue(id, out var fate):
                    legacy[id] = NewLegacy(fate, context);
                    break;
                case ObservationKind.FateEnded or ObservationKind.FateDisappeared when legacy.Remove(id, out var done):
                    QueueLegacy(done, context);
                    break;
            }
        });
    }

    private bool rewardEndFailed;

    private void SafeNoteRewardEnd(Observation end, uint id, Dictionary<uint, IFate> table, Dictionary<uint, Models.Fate> tracked)
    {
        try
        {
            NoteRewardEnd(end, id, table, tracked);
        }
        catch (Exception ex)
        {
            if (!rewardEndFailed)
            {
                rewardEndFailed = true;
                log.Warning($"FATE reward end note failed ({ex.GetType().Name}); further failures are not logged.");
            }
        }
    }

    /// <summary>A FATE end (kind 7) starts a reward record (kind 24): its level, where the player stood, job and party size.</summary>
    private void NoteRewardEnd(Observation end, uint id, Dictionary<uint, IFate> table, Dictionary<uint, Models.Fate> tracked)
    {
        byte? level = tracked.TryGetValue(id, out var started) && started.LevelId > 0 ? (byte)Math.Min(started.LevelId, 255)
            : table.TryGetValue(id, out var live) && live.Level > 0 ? live.Level : null;
        var inside = false;
        if (objectTable.LocalPlayer is { } player && end is { X: { } x, Z: { } z, Radius: { } radius })
        {
            var dx = player.Position.X - x;
            var dz = player.Position.Z - z;
            inside = dx * dx + dz * dz <= radius * radius;
        }

        var job = playerContext.CurrentJob();
        rewardTracker.NoteEnd(end, level, inside, job?.Job, job?.Level, (byte)Math.Max(1, partyList.Length));
    }

    private static Models.Fate NewLegacy(IFate fate, Observation context) => new()
    {
        FateId = fate.FateId,
        Name = fate.Name.TextValue,
        X = fate.Position.X,
        Y = fate.Position.Y,
        Z = fate.Position.Z,
        Radius = fate.Radius,
        StartedAt = fate.StartTimeEpoch,
        InstanceId = context.VisitId,
        TerritoryId = (int)context.TerritoryId,
        MapId = (int)context.MapId,
        LevelId = fate.Level
    };

    private void QueueLegacy(Models.Fate fate, Observation context)
    {
        fate.EndedAt = context.ObservedAtMs / 1000;
        queue.Enqueue(fate);
    }

    private void FateUpload(CancellationToken cancellationToken)
    {
        queue.KeepOnly(api.Owner);
        if (cancellationToken.IsCancellationRequested || !enabled || !policy.CanAttempt(Environment.TickCount64))
            return;

        if (queue.Start(() => api.Scope, item => api.UploadFate(item, cancellationToken)) is not { } attempt)
            return;
        var retry = false;
        try
        {
            var outcome = attempt.Request.GetAwaiter().GetResult();
            var failuresBefore = policy.ConsecutiveFailures;
            // Retry only transient failures (5xx/timeout), with backoff; 4xx records are dropped, a refused key keeps them.
            retry = policy.Record(outcome, Environment.TickCount64) && enabled;
            if (outcome != UploadOutcome.Accepted && failuresBefore == 0)
                log.Warning($"FATE completion upload failed ({outcome}).");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Disabling sharing or unloading cancels this worker.
        }
        catch (Exception ex)
        {
            log.Warning($"FATE completion upload failed ({ex.GetType().Name}).");
        }
        finally
        {
            queue.Complete(attempt.Item, retry);
        }
    }

    public void Dispose() => LoadConfig(new Configuration.Configuration());

}
