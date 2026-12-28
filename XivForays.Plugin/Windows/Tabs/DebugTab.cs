using System;
using System.Linq;
using System.Numerics;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Bindings.ImGui;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Gathering.Fate;
using XivMate.DataGathering.Forays.Dalamud.Models;
using XivMate.DataGathering.Forays.Dalamud.Services;

namespace XivMate.DataGathering.Forays.Dalamud.Windows.Tabs;

internal class DebugTab(
    FateModule fateModule,
    EnemyTrackingService enemyTrackingService,
    PoseCaptureService poseCapture,
    PlayerContextSampler playerContext,
    ForayService forays,
    LightGainLog lightGains,
    PacketLedger ledger,
    Plugin plugin,
    ObservationService observations) : ITab
{
    private static readonly Vector4 StatusGood = new(0.52f, 0.90f, 0.55f, 1f);
    private static readonly Vector4 StatusBad = new(1f, 0.53f, 0.53f, 1f);

    private bool Debug;

    private readonly DebugEnemyTable enemyTable = new(enemyTrackingService.GetVisibleEnemies);

    /// <inheritdoc />
    public int Index => 4;

    /// <inheritdoc />
    public string TabTitle => "Debug";

    /// <inheritdoc />
    public void Draw(Configuration.Configuration configuration)
    {
        var uploads = observations.Status();
        var now = DateTimeOffset.UtcNow;
        var territory = forays.TerritoryId;
        var ready = Plugin.ObjectTable.LocalPlayer != null && (forays.IsInRecordableTerritory() ||
            forays.IsInQuestRecordingTerritory() || forays.IsInKuganeOptIn());
        ImGui.TextUnformatted("Summary");
        ImGui.PushTextWrapPos(0);
        if (forays.ChatFilterWarning is { } warning)
            ImGui.TextUnformatted(warning);
        foreach (var line in DebugSummary.Lines(territory, configuration.CanCrowdsourceData,
                     configuration.RecordsIn(territory), ready, plugin.RecorderLease is { Recording: false },
                     uploads, LootCounters.BozjaDrops(), poseCapture.LastError, forays.Attribution.Snapshot()))
            ImGui.TextUnformatted(line);
        ImGui.PopTextWrapPos();
        ImGui.Spacing();
#if XIVFORAYS_ROUTE
        RenderRoute(plugin.RouteOverlay);
#endif
        if (!ImGui.CollapsingHeader("Details"))
            return;

        RenderStatus(configuration, uploads, now);
        ImGui.Spacing();

        ImGui.TextUnformatted("Show Debug Info");
        ImGui.SameLine();

        if (ImGui.Checkbox("##CrowdsourceData", ref Debug)) { }

        var fullNotes = configuration.FullLogNotes;
        if (ImGui.Checkbox("Full notes in the log##FullLogNotes", ref fullNotes))
        {
            configuration.FullLogNotes = fullNotes;
            LogNotes.Full = fullNotes;
            configuration.Save();
        }

        var capturePass = configuration.CapturePass;
        if (ImGui.Checkbox("Capture pass: 60 s idle tracks after each spawn pose (kind 17)##CapturePass", ref capturePass))
        {
            configuration.CapturePass = capturePass;
            configuration.Save();
            poseCapture.CapturePass = capturePass;
        }

        if (!ImGui.CollapsingHeader("Technical details"))
            return;

        ImGui.PushTextWrapPos(0);
        RenderUploads(uploads, now);
        ImGui.TextUnformatted(DebugStatus.Ledger(ledger.Stats));
        ImGui.TextUnformatted($"Death packets dropped at visit limit: {observations.DroppedDeathLimit}");
        ImGui.TextUnformatted(LootCounters.Line());
        ImGui.TextUnformatted(LootCounters.RowsLine());
        ImGui.TextUnformatted(LootCounters.BozjaLine());
#if XIVFORAYS_DEV
        ImGui.TextUnformatted(plugin.ObserverStatus);
#endif
        ImGui.PopTextWrapPos();
        RenderPoseTable();

        if (ForayZones.IsEureka(territory))
            RenderLightGains();
        if (Debug)
        {
            var enemies = enemyTable.Rows(Environment.TickCount64, forays.VisitId, forays.CurrentMapId,
                enemyTrackingService.IsInRecordableTerritory());

            ImGui.TextUnformatted($"Fates on map {fateModule.ActiveFates.Count()}");
            RenderFateTable();

            ImGui.TextUnformatted($"Enemies on map {enemies.Length}");
            RenderEnemiesTable(enemies);
        }
    }

#if XIVFORAYS_ROUTE
    // A walk on the game's own map. Not in a published build (docs/ROUTE_ON_MAP.md).
    private static void RenderRoute(CollectorOverlayService overlay)
    {
        var route = overlay.Route;
        route.TakeLoaded();
        if (!ImGui.CollapsingHeader("Route on the map", ImGuiTreeNodeFlags.DefaultOpen))
            return;
        if (ImGui.Button("Paste a route##RoutePaste"))
            route.Paste(ImGui.GetClipboardText());
        ImGui.SameLine();
        if (ImGui.Button("Newest from folder##RouteNewest"))
            route.LoadNewest();
        ImGui.SameLine();
        if (ImGui.Button("Clear##RouteClear"))
            route.Clear();
        ImGui.InputText("Folder##RouteFolder", ref route.Folder, 260);
        ImGui.SameLine();
        if (ImGui.Button("Keep##RouteFolderKeep"))
            route.SaveFolder();

        using var wrap = ImRaii.TextWrapPos(0f);
        if (route.Message.Length > 0)
            ImGui.TextUnformatted(route.Message);
        if (route.HasRoute)
        {
            var chosen = route.Chosen;
            if (route.Names.Length > 1 && ImGui.Combo("Walk##RouteWalk", ref chosen, route.Names, route.Names.Length))
                route.Choose(chosen);
            else if (route.Names.Length == 1)
                ImGui.TextUnformatted(route.Names[0]);
            if (ImGui.Button("< Back one##RouteBack"))
                route.Step(-1);
            ImGui.SameLine();
            if (ImGui.Button("Next one >##RouteForward"))
                route.Step(1);
            ImGui.TextUnformatted(route.Status);
            if (!overlay.MapDisplayOn)
                ImGui.TextUnformatted("Not drawn: turn on Enable Collector Map Overlay under General.");
            else if (!route.Followed)
                ImGui.TextUnformatted("Not drawn here: this zone is not ticked under Record in.");
            else if (!route.Here)
                ImGui.TextUnformatted("Not drawn here: this walk belongs to another map.");
        }

        ImGui.Spacing();
    }
#endif

    private void RenderLightGains()
    {
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted("Last light gains (newest first): " + lightGains.Source);
        ImGui.PopTextWrapPos();
        if (ImGui.BeginTable("LightGainTable", 7, ImGuiTableFlags.Borders | ImGuiTableFlags.SizingStretchProp))
        {
            foreach (var head in new[] { "Time", "Chain", "Light", "Amount", "Enemy", "Party", "EXP buffs" })
                ImGui.TableSetupColumn(head);
            ImGui.TableHeadersRow();
            foreach (var r in lightGains.Table)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(r.At.ToLocalTime().ToString("HH:mm:ss"));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(r.Chain?.ToString() ?? "-");
                ImGui.TableNextColumn(); ImGui.TextUnformatted(r.LightName);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(r.AmountText);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(r.EnemyText);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(r.Party.ToString());
                ImGui.TableNextColumn(); ImGui.TextUnformatted(r.Buffs);
            }

            ImGui.EndTable();
        }
    }

    private void RenderStatus(Configuration.Configuration configuration, UploadStatus uploads, DateTimeOffset now)
    {
        var territory = forays.TerritoryId;
        var recording = new DebugStatus.Recording(territory, !configuration.RecordsNothing,
            forays.IsContentEnabled(territory),
            Plugin.ObjectTable.LocalPlayer != null && forays.IsInRecordableTerritory() && forays.IsRecorder);

        ImGui.TextUnformatted("Status");
        ImGui.PushTextWrapPos(0);
        foreach (var line in DebugStatus.Format(
#if XIVFORAYS_DEV
                     plugin.RecorderStatus, plugin.UnattachedObserverHooks,
#endif
                     configuration.CanCrowdsourceData, recording, uploads, now,
                     poseCapture.ReadFailures, poseCapture.DroppedNonFinite,
                     plugin.RecorderLease is { } lease ? new DebugStatus.LeaseStatus(lease.State, lease.Takeovers, !lease.Recording) : null))
            ImGui.TextColored(line.Ok ? StatusGood : StatusBad, line.Text);
        ImGui.PopTextWrapPos();
    }

    // Pose capture v2: what this visit recorded, as the same name-free lines written to dalamud.log.
    private void RenderPoseTable()
    {
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(
            $"Poses this visit: spawn {poseCapture.CountOf(ObservationKind.EnemySpawnPose)}, " +
            $"form {poseCapture.CountOf(ObservationKind.EnemyFormChange)}, idle {poseCapture.CountOf(ObservationKind.EnemyIdleTrack)}, " +
            $"aggro {poseCapture.CountOf(ObservationKind.EnemyAggro)}, died {poseCapture.CountOf(ObservationKind.EnemyDied)}, " +
            $"respawns {poseCapture.RespawnCount}, spawn points seen {poseCapture.SpawnPointCount}");
        ImGui.TextUnformatted($"Player context records {playerContext.Recorded}: {playerContext.LastLine}");
        ImGui.TextUnformatted($"Group (job/level/role foray effective/current): {playerContext.LastGroupLine}");
        ImGui.TextUnformatted(
            $"Tracked {poseCapture.TrackedCount}, dedupe keys {poseCapture.DedupeCount}, pending deaths {poseCapture.PendingDeaths}, " +
            $"full reads last scan {poseCapture.LastScanFullReads}, dropped non-finite {poseCapture.DroppedNonFinite}, " +
            $"read failures {poseCapture.ReadFailures}");
        ImGui.PopTextWrapPos();
        using var table = ImRaii.Table("##Poses", 1,
                                       ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY,
                                       new Vector2(0, 220));
        if (!table)
            return;
        ImGui.TableSetupColumn("Pose records (newest first)");
        ImGui.TableHeadersRow();
        foreach (var line in poseCapture.Recent)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(line);
        }
    }

    private void RenderFateTable()
    {
        using var table = ImRaii.Table("##FatesOnMap", 8,
                                       ImGuiTableFlags.Resizable | ImGuiTableFlags.Sortable | ImGuiTableFlags.Borders |
                                       ImGuiTableFlags.RowBg);
        if (table)
        {
            // Add table headers
            ImGui.TableSetupColumn("Fate ID");
            ImGui.TableSetupColumn("Level");
            ImGui.TableSetupColumn("Position X");
            ImGui.TableSetupColumn("Position Y");
            ImGui.TableSetupColumn("Position Z");
            ImGui.TableSetupColumn("Territory ID");
            ImGui.TableSetupColumn("Map ID");
            ImGui.TableSetupColumn("Last Updated");
            ImGui.TableHeadersRow();

            // Add table rows
            foreach (var fatePair in fateModule.ActiveFates)
            {
                var fate = fatePair!;
                ImGui.TableNextRow();
                // Column 0: ID
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(fate.FateId.ToString());
                // Column 1: Type ID
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(fate.LevelId.ToString());

                // Column 4: X
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(fate.X.ToString("F1"));

                // Column 5: Y
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(fate.Y.ToString("F1"));

                // Column 6: Z
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(fate.Z.ToString("F1"));

                // Column 7: Adapted
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(fate.Radius+"");

                // Column 8: Mutated
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(fate.EndedAt.ToString());

                // Column 12: Territory ID
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(fate.TerritoryId.ToString());

                // Column 13: Map ID
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(fate.MapId.ToString());

                // // Column 14: Timestamp
                // ImGui.TableNextColumn();
                // var dateTime = DateTimeOffset.FromUnixTimeSeconds(fate.TimeStamp).DateTime;
                // ImGui.TextUnformatted(dateTime.ToString("HH:mm:ss"));
            }
        }
    }

    private static void RenderEnemiesTable(string[][] enemies)
    {
        using var table = ImRaii.Table("##EnemiesOnMap", 15,
                                       ImGuiTableFlags.Resizable | ImGuiTableFlags.Sortable | ImGuiTableFlags.Borders |
                                       ImGuiTableFlags.RowBg);
        if (table)
        {
            // Add table headers
            ImGui.TableSetupColumn("ID");
            ImGui.TableSetupColumn("Type ID");
            ImGui.TableSetupColumn("Name");
            ImGui.TableSetupColumn("Level");
            ImGui.TableSetupColumn("X");
            ImGui.TableSetupColumn("Y");
            ImGui.TableSetupColumn("Z");
            ImGui.TableSetupColumn("Adapted");
            ImGui.TableSetupColumn("Mutated");
            ImGui.TableSetupColumn("Element");
            ImGui.TableSetupColumn("In Combat");
            ImGui.TableSetupColumn("Has Been In Combat");
            ImGui.TableSetupColumn("Territory ID");
            ImGui.TableSetupColumn("Map ID");
            ImGui.TableSetupColumn("Timestamp");
            ImGui.TableHeadersRow();

            // Add table rows
            foreach (var row in enemies)
            {
                ImGui.TableNextRow();
                foreach (var cell in row)
                {
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(cell);
                }
            }
        }
    }

    // Upload queue (job 2210P): numbers only, read from memory.
    private static void RenderUploads(UploadStatus s, DateTimeOffset now)
    {
        var last = s.LastAcceptedAt is { } at ? $"{(int)(now - at).TotalSeconds} s ago" : "not yet";
        ImGui.TextUnformatted(
            $"Uploads: last accepted {last}, last result {s.LastOutcome?.ToString() ?? "-"}, failures in a row {s.ConsecutiveFailures}" +
            (s.NextAttemptInSeconds > 0 ? $", next try in {s.NextAttemptInSeconds} s" : ""));
        ImGui.TextUnformatted(
            $"Queue: {s.Pending} waiting, {s.InFlight} in batches ({s.RetryBatches} waiting to retry), {s.Accepted} accepted; dropped: " +
            $"{s.DroppedQueueFull} queue full, {s.DroppedBulkFull} enemy samples, {s.DroppedRefused} refused, " +
            $"{s.DroppedTooLarge} too large, {s.DroppedInvalid} invalid");
    }
}
