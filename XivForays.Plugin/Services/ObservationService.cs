using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Gathering;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

internal sealed class ObservationService(
    IClientState clientState,
    IDataManager dataManager,
    ForayService forayService,
    SchedulerService scheduler,
    ApiService api,
    PacketLedger ledger,
    IPluginLog log) : IModule
{
    private readonly object gate = new();
    private readonly ObservationBatcher batcher = new();
    private readonly UploadPolicy policy = new();
    private int uploading;
    private volatile bool enabled;
    private UploadOutcome? lastWarned;
    private UploadOutcome? lastOutcome;
    private DateTimeOffset? lastAcceptedAt;
    private int failuresBeforeRecovery;
    private int droppedAtFirstFailure;
    private readonly Dictionary<uint, (byte WeatherId, byte Rate)[]> weatherTables = new();

    public bool Enabled => enabled;

    /// <summary>The upload queue now (Debug tab, job 2210P). Numbers only, in memory only.</summary>
    internal UploadStatus Status()
    {
        lock (gate)
        {
            var now = Environment.TickCount64;
            return new UploadStatus(batcher.PendingCount, batcher.InFlightCount, batcher.RetryBatches, batcher.Accepted,
                batcher.DroppedQueueFull, batcher.DroppedBulkFull, batcher.DroppedRefused, batcher.DroppedTooLarge,
                policy.ConsecutiveFailures, lastOutcome, lastAcceptedAt,
                policy.NextAttemptAtMs > now ? (int)((policy.NextAttemptAtMs - now) / 1000) : 0);
        }
    }

    private int DroppedTotal() => batcher.DroppedQueueFull + batcher.DroppedBulkFull + batcher.DroppedRefused + batcher.DroppedTooLarge;

    public void LoadConfig(Configuration.Configuration configuration)
    {
        if (configuration.CanCrowdsourceData == enabled)
            return;

        lock (gate)
        {
            enabled = configuration.CanCrowdsourceData;
            if (!enabled)
                batcher.Clear();
        }

        if (enabled)
            scheduler.ScheduleOnNewThread(UploadObservations, UploadPolicy.WorkerIntervalMs);
        else
            scheduler.CancelScheduledTask(UploadObservations);
    }

    // All game reads are performed by the producer on the framework thread.
    public unsafe Observation GetContext()
    {
        var territory = clientState.TerritoryType;
        var weather = WeatherManager.Instance();
        var shownWeatherId = weather == null ? (byte)0 : weather->GetCurrentWeather();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var weatherId = CalculatedWeather.Pick(now, WeatherTable(territory));
        var player = PlayerState.Instance();
        var result = CaptureKey.Stamp(new Observation
        {
            ObservedAtMs = now,
            VisitId = forayService.VisitId,
            TerritoryId = territory,
            MapId = clientState.MapId,
            WeatherId = weatherId == 0 ? null : weatherId,
            ShownWeatherId = shownWeatherId == 0 ? null : shownWeatherId
        });

        if (player == null)
            return result;

        if (ForayZones.IsEureka(territory))
        {
            return WithElementalLevels(result, player);
        }

        if (ForayZones.IsOccultCrescent(territory))
        {
            return result with
            {
                PlayerEffectiveKnowledgeLevel = Nonzero(player->GetContentValue(6)),
                PlayerKnowledgeLevel = Nonzero(player->GetContentValue(7))
            };
        }

        return result;
    }

    internal unsafe Observation GetQuestContext(Vector3 position, uint[][]? activeQuests)
    {
        var territory = forayService.TerritoryId;
        var context = CaptureKey.Stamp(new Observation
        {
            ObservedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            VisitId = forayService.VisitId,
            TerritoryId = territory,
            MapId = forayService.CurrentMapId,
            PlayerX = position.X,
            PlayerY = position.Y,
            PlayerZ = position.Z,
            ActiveQuests = activeQuests
        });
        return ForayZones.IsEureka(territory) ? WithElementalLevels(context, PlayerState.Instance()) : context;
    }

    private static unsafe Observation WithElementalLevels(Observation context, PlayerState* player)
    {
        if (player == null)
            return context;

        var effective = player->GetContentValue(2);
        return context with
        {
            PlayerEffectiveElementalLevel = Nonzero(effective),
            PlayerElementalLevel = Nonzero(player->GetContentValue(4)),
            PlayerElementalSynced = effective == 0 ? null : player->GetContentValue(3) != 0
        };
    }

    // The zone's weather rate table, read once per territory from the TerritoryType and WeatherRate sheets.
    private ReadOnlySpan<(byte WeatherId, byte Rate)> WeatherTable(uint territory)
    {
        if (weatherTables.TryGetValue(territory, out var cached))
            return cached;

        var table = Array.Empty<(byte, byte)>();
        try
        {
            if (dataManager.GetExcelSheet<TerritoryType>().TryGetRow(territory, out var row)
                && row.WeatherRate.RowId != 0
                && dataManager.GetExcelSheet<WeatherRate>().TryGetRow(row.WeatherRate.RowId, out var rates))
            {
                var list = new List<(byte, byte)>();
                for (var i = 0; i < rates.Weather.Count && i < rates.Rate.Count; i++)
                    list.Add(((byte)rates.Weather[i].RowId, rates.Rate[i]));
                table = list.ToArray();
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Weather rate table read failed for territory {Territory}", territory);
        }

        weatherTables[territory] = table;
        return table;
    }

    private static uint? Nonzero(uint value) => value == 0 ? null : value;

    public void Record(Observation observation) => TryRecord(observation);

    internal bool TryRecord(Observation observation)
    {
        // Standby backstop (job 1508G): while another copy of the plugin records in this game, nothing new is queued.
        // Records queued before stay and keep uploading.
        // A visit-end flush of a visit this copy recorded in is still admitted after it gave the lease up (it is not fresh capture).
        if (!forayService.Admits(observation.VisitId))
            return false;
        // Quest signals are tied to the current visit and its recording toggle. Outside Eureka, other signals
        // require the existing independent Kugane lockbox path.
        if (QuestCapture.IsQuestKind(observation.Kind))
        {
            if (!forayService.IsInQuestRecordingTerritory() || observation.TerritoryId != forayService.TerritoryId ||
                observation.VisitId != forayService.VisitId || observation.MapId != forayService.CurrentMapId)
                return false;
        }
        else if (ForayZones.QuestZones.Contains(observation.TerritoryId) && !ForayZones.IsEureka(observation.TerritoryId) &&
                 !KuganeRecords.IsAllowed(observation))
            return false;
        lock (gate)
        {
            if (!enabled)
                return false;

            // The ledger lock covers both the path decision and enqueue, including off-thread gap notifications.
            if (!ledger.Guard(() => batcher.Enqueue(CaptureKey.Stamp(
                    PacketStamp.AtEnqueue(observation, ledger.PathState, ledger.Why)))))
                batcher.Enqueue(CaptureKey.Stamp(PacketStamp.AtEnqueue(observation, PacketPath.Off, ledger.Why)));
            return true;
        }
    }

    private void UploadObservations(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref uploading, 1) != 0)
            return;

        try
        {
            ObservationBatch? batch;
            lock (gate)
            {
                if (cancellationToken.IsCancellationRequested || !enabled || !batcher.HasWork ||
                    !policy.CanAttempt(Environment.TickCount64))
                    return;

                // At most 256 records and 400 KB serialized per batch; a 413 splits it (see ObservationBatcher).
                batch = batcher.Next();
                if (batch == null)
                    return;
            }

            if (!enabled)
                return;

            var outcome = api.UploadObservations(batch, cancellationToken).GetAwaiter().GetResult();
            int failures, dropped;
            lock (gate)
            {
                failures = policy.ConsecutiveFailures;
                var keep = policy.Record(outcome, Environment.TickCount64);
                batcher.Complete(batch, outcome, keep);
                lastOutcome = outcome;
                if (outcome == UploadOutcome.Accepted)
                    lastAcceptedAt = DateTimeOffset.UtcNow;
                dropped = DroppedTotal();
                if (outcome is UploadOutcome.Retry or UploadOutcome.Unreachable && failures == 0)
                    droppedAtFirstFailure = dropped;
            }

            if (outcome == UploadOutcome.Accepted && failures > 0)
                failuresBeforeRecovery = failures;
            Report(outcome, dropped);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Disabling sharing or unloading cancels this worker.
        }
        catch (Exception ex)
        {
            log.Warning($"Foray observation upload failed ({ex.GetType().Name}).");
        }
        finally
        {
            Volatile.Write(ref uploading, 0);
        }
    }

    // One line per change of state, never the key, URL or body.
    private void Report(UploadOutcome outcome, int dropped)
    {
        if (outcome == UploadOutcome.Accepted)
        {
            if (failuresBeforeRecovery > 0)
                log.Information($"XivForays: uploads work again after {failuresBeforeRecovery} failed attempts; " +
                                $"{dropped - droppedAtFirstFailure} records were dropped meanwhile (queue full), the rest are being sent.");
            failuresBeforeRecovery = 0;
            lastWarned = null;
            return;
        }

        if (outcome == UploadOutcome.TooLarge)
        {
            if (lastWarned != outcome)
                log.Warning("XivForays: the server refused an observation batch as too large (413); it is split and resent.");
            lastWarned = outcome;
            return;
        }

        if (lastWarned == outcome)
            return;

        lastWarned = outcome;
        log.Warning(outcome switch
        {
            UploadOutcome.EndpointMissing =>
                "XivForays: observations endpoint returned 404; the web friends branch is not deployed. New data is being dropped.",
            UploadOutcome.Unauthorized =>
                "XivForays: the server refused the API key (401/403). Check the key in /xivforays config. Uploads paused.",
            UploadOutcome.Drop => "XivForays: the server rejected an observation batch (HTTP 4xx); it was dropped.",
            _ => "XivForays: observation upload failed (server error or timeout); records are kept in memory and retried " +
                 "about every minute until the server is back (oldest dropped when the queue is full)."
        });
    }

    public void Dispose()
    {
        if (!enabled)
            return;

        LoadConfig(new Configuration.Configuration());
    }
}
