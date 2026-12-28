using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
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
    IFramework framework,
    IChatGui chat,
    IPluginLog log) : IModule
{
    private readonly ObservationBatcher batcher = new();
    private readonly UploadPolicy policy = new();
    private readonly ConcurrentQueue<UploadNotice> notices = new();
    private ObservationUploader? uploaderField;
    private int uploading;

    // In memory only: this plugin leaves nothing on the player's PC but its settings.
    private readonly UnsentQueue queue = new();
    private ObservationUploader uploader => uploaderField ??= new(batcher, queue, policy,
        () => api.Scope, () => api.Owner, api.UploadObservations, () => Environment.TickCount64, Tell) { Attempted = Attempted };

    private object gate => uploader.Gate;
    private UploadOutcome? lastWarned;
    private UploadOutcome? lastOutcome;
    private DateTimeOffset? lastAcceptedAt;
    private DebugSummary.Error? lastFailure, queueError;
    private int failuresBeforeRecovery;
    private int droppedAtFirstFailure;
    private long accepted;
    private readonly Dictionary<uint, (byte WeatherId, byte Rate)[]> weatherTables = new();

    public bool Enabled => uploader.Enabled;

    /// <summary>A key or address problem now, for the settings window; empty when none.</summary>
    internal string Problem => uploader.Problem;
    internal QueueStatus Waiting => queue.Status;

    /// <summary>The player says the records of an earlier key are their own (System tab).</summary>
    internal void ClaimEarlierRecords() => queue.ClaimHeld(api.Owner); // at once, so it is only about what was shown

    internal int PendingCount { get { lock (gate) return batcher.PendingCount; } }

    private void Tell(UploadNotice notice)
    {
        if (notice.Red)
            log.Warning(notice.Text);
        else
            log.Information(notice.Text);
        notices.Enqueue(notice);
    }

    // Chat lines wait until the player is in the game; at the title screen nobody would see them.
    internal void ShowNotices()
    {
        if (notices.IsEmpty || !clientState.IsLoggedIn)
            return;
        while (notices.TryDequeue(out var notice))
        {
            if (notice.Red)
                chat.PrintError(notice.Text);
            else
                chat.Print(notice.Text);
        }
    }
    internal int DroppedDeathLimit { get { lock (gate) return batcher.DroppedDeathLimit; } }
    internal ConfirmationUploads Confirmations { get; } = new();

    /// <summary>The upload queue now (Debug tab, job 2210P). Numbers only, in memory only.</summary>
    internal UploadStatus Status()
    {
        lock (gate)
        {
            var now = Environment.TickCount64;
            var kept = Waiting;
            return new UploadStatus(batcher.PendingCount, batcher.InFlightCount + (int)Math.Min(kept.Records, int.MaxValue / 2), kept.Batches, accepted,
                batcher.DroppedQueueFull + (int)Math.Min(kept.LostFull, int.MaxValue / 2), batcher.DroppedBulkFull, batcher.DroppedRefused + (int)Math.Min(kept.RefusedRecords, int.MaxValue / 2), batcher.DroppedTooLarge + (int)Math.Min(kept.TooLargeRecords, int.MaxValue / 2),
                policy.ConsecutiveFailures, lastOutcome, lastAcceptedAt,
                policy.NextAttemptAtMs > now ? (int)((policy.NextAttemptAtMs - now) / 1000) : 0, batcher.DroppedInvalid, lastFailure, queueError);
        }
    }

    /// <summary>Records dropped since the plugin was started, by cause (Observation.RecordsLost).</summary>
    internal int[] Lost()
    {
        lock (gate)
        {
            var kept = queue.Status;
            static int Of(long n) => (int)Math.Min(n, int.MaxValue);
            return [Of(batcher.DroppedQueueFull + kept.LostFull), batcher.DroppedBulkFull, Of(batcher.DroppedRefused + kept.RefusedRecords),
                Of(batcher.DroppedTooLarge + kept.TooLargeRecords), batcher.DroppedInvalid, batcher.DroppedDeathLimit];
        }
    }

    internal void RefreshConsent()
    {
        lock (gate)
            uploader.RefreshConsent();
    }

    private int DroppedTotal() => batcher.DroppedQueueFull + batcher.DroppedBulkFull + batcher.DroppedRefused +
                                  batcher.DroppedTooLarge + batcher.DroppedInvalid +
                                  (int)Math.Min(queue.Status.LostFull + queue.Status.RefusedRecords + queue.Status.TooLargeRecords, int.MaxValue / 2);

    private bool loaded;

    public void LoadConfig(Configuration.Configuration configuration)
    {
        var on = configuration.CanCrowdsourceData;
        if (loaded && on == uploader.Enabled)
            return;

        loaded = true;
        if (on)
        {
            uploader.Enable();
            scheduler.ScheduleOnNewThread(UploadObservations, UploadPolicy.WorkerIntervalMs);
        }
        else
        {
            uploader.Stop();
            scheduler.CancelScheduledTask(UploadObservations);
        }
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

        // The same key as a party member's rank (ContextRules.MemberRow).
        if (ForayZones.IsBozja(territory))
            return result with { PlayerResistanceRank = Nonzero(player->GetContentValue(5)) };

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
        // Every upload record passes here, so no quest outside the list can be queued from any route (job 1832R).
        if (EurekaQuests.Keep(observation) is not { } kept)
            return false;
        observation = PartyFields.Apply(kept, PartyFields.Send);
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
        if (observation.TerritoryId == ForayZones.Gangos && !AppraisalRecords.IsAllowed(observation))
            return false;
        var queued = observation;
        void Enqueue(PacketPath path)
        {
            queued = CaptureKey.Stamp(PacketStamp.AtEnqueue(observation, path, ledger.Why));
            batcher.Enqueue(queued);
        }

#if XIVFORAYS_DEV
        var meter = HookMeter.Start();
#endif
        lock (gate)
        {
#if XIVFORAYS_DEV
            HookMeter.Stop("record lock wait", meter);
#endif
            if (!uploader.Enabled || !api.Scope.Allows(observation))
                return false;

            uploader.CheckOwner();
            var full = batcher.DroppedQueueFull + batcher.DroppedBulkFull;
            // The ledger lock covers both the path decision and enqueue, including off-thread gap notifications.
            if (!ledger.Guard(() => Enqueue(ledger.PathState)))
                Enqueue(PacketPath.Off);
            if (batcher.DroppedQueueFull + batcher.DroppedBulkFull != full)
                queueError = new(DateTimeOffset.UtcNow, DebugSummary.Problem.QueueFull);
        }

        if (queued.Kind is ObservationKind.SelfDefeat or ObservationKind.EnemyDied or ObservationKind.Loot)
            forayService.Attribution.Note(queued, queued.Kind == ObservationKind.Loot ? DebugItemName(queued.GameId) : null);
        return true;
    }

    private string? DebugItemName(uint? itemId)
    {
        if (itemId is not { } id)
            return null;
        try
        {
            if (BozjaPickups.IsKeyItem(id))
                return dataManager.GetExcelSheet<EventItem>().TryGetRow(id, out var key) ? key.Name.ExtractText() : null;
            return dataManager.GetExcelSheet<Item>().TryGetRow(id % 500_000, out var item) ? item.Name.ExtractText() : null;
        }
        catch (Exception)
        {
            // A missing display name must not interrupt capture.
            return null;
        }
    }

    private void UploadObservations(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref uploading, 1) != 0)
            return;

        try
        {
            var invalid = batcher.DroppedInvalid;
            uploader.Tick(cancellationToken);
            if (batcher.DroppedInvalid != invalid)
                lock (gate)
                    queueError = new(DateTimeOffset.UtcNow, DebugSummary.Problem.InvalidRecord);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Disabling sharing or unloading cancels this worker.
        }
        catch (Exception ex)
        {
            lock (gate)
            {
                lastOutcome = null;
                lastFailure = new(DateTimeOffset.UtcNow, DebugSummary.Problem.Upload);
            }
            log.Warning($"Foray observation upload failed ({ex.GetType().Name}).");
        }
        finally
        {
            Volatile.Write(ref uploading, 0);
        }
    }

    private void Attempted(UploadResult result, ObservationBatch batch)
    {
        var outcome = result.Outcome;
        int dropped;
        lock (gate)
        {
            lastOutcome = outcome;
            if (outcome == UploadOutcome.Accepted)
            {
                accepted += batch.Observations.Length;
                lastAcceptedAt = DateTimeOffset.UtcNow;
                Confirmations.Accepted(batch);
            }
            else
                lastFailure = new(DateTimeOffset.UtcNow, DebugSummary.Problem.Upload, outcome);
            dropped = DroppedTotal();
            if (outcome is UploadOutcome.Retry or UploadOutcome.Unreachable)
            {
                if (failuresBeforeRecovery == 0)
                    droppedAtFirstFailure = dropped;
                failuresBeforeRecovery = policy.ConsecutiveFailures;
            }
        }
        Report(outcome, dropped);
    }

    // One line per change of state, never the key, URL or body.
    private void Report(UploadOutcome outcome, int dropped)
    {
        if (outcome == UploadOutcome.Accepted)
        {
            if (failuresBeforeRecovery > 0)
                log.Information($"XivForays: uploads work again after {failuresBeforeRecovery} failed attempts; " +
                                $"{dropped - droppedAtFirstFailure} records were dropped meanwhile, the rest are being sent.");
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
                "XivForays: the upload address returned 404 or a redirect. Records are kept in memory and tried again every 5 minutes.",
            UploadOutcome.Unauthorized =>
                "XivForays: the server refused the API key (401/403). Records are kept in memory. Check the key in /xivforays config.",
            UploadOutcome.Drop => "XivForays: the server rejected an observation batch (HTTP 4xx); it is lost.",
            _ => "XivForays: observation upload failed (server error or timeout); records are kept in memory and tried again " +
                 "about every minute until the server is back."
        });
    }

    // What was not sent yet is lost: nothing is written to the player's PC.
    public void Dispose()
    {
        if (!loaded)
            return;
        if (uploader.Enabled)
            scheduler.CancelScheduledTask(UploadObservations);
        if (uploader.Stop() is > 0 and var lost)
            log.Information($"XivForays: {lost} records were not sent before the plugin closed; they are lost.");
    }
}
