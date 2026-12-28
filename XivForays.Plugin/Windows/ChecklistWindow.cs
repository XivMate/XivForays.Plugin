using System;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;

namespace XivMate.DataGathering.Forays.Dalamud.Windows;

internal sealed class ChecklistWindow : Window
{
    private static readonly Vector4 DoneColor = new(0.40f, 0.90f, 0.46f, 1);
    private static readonly Vector4 WantedColor = new(0.97f, 0.78f, 0.41f, 1);
    private static readonly Vector4 ErrorColor = new(1, 0.38f, 0.38f, 1);

    private readonly Plugin plugin;
    private readonly ChecklistService checklist;
    private readonly ObservationService observations;
    private readonly IFramework framework;
    private readonly string[] enemyLabels = new string[ChecklistTasks.MaxGap - ChecklistTasks.MinGap + 1];
    private long nextContextAt = long.MinValue;
    private volatile int playerLevel;
    private volatile bool recording;
    private bool followLevel = true;
    private int viewedLevel = ChecklistTasks.MinLevel;
    private int labelLevel;
    private string levelLabel = "";
    private int? resetLevel;
    private Task<bool>? pendingMark;
    private string? markError;

    public ChecklistWindow(Plugin plugin, ChecklistService checklist, ObservationService observations, IFramework framework)
        : base("Data capturing 1 to 60")
    {
        this.plugin = plugin;
        this.checklist = checklist;
        this.observations = observations;
        this.framework = framework;
        Size = new Vector2(650, 690);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void PreOpenCheck()
    {
        if (!plugin.Configuration.ShowChecklist)
            IsOpen = false;
    }

    // Runs with the game's frames only while the window is open.
    public override void OnOpen() => framework.Update += RefreshContext;

    internal void RefreshContext(IFramework _)
    {
        var now = Environment.TickCount64;
        if (now < nextContextAt)
            return;
        nextContextAt = now + 1000;

        try
        {
            var context = observations.GetContext();
            playerLevel = ForayZones.IsEureka(context.TerritoryId) && Plugin.ObjectTable.LocalPlayer != null &&
                          context.PlayerElementalLevel is >= ChecklistTasks.MinLevel and <= ChecklistTasks.MaxLevel
                ? (int)context.PlayerElementalLevel.Value
                : 0;
            recording = plugin.CanRecordMark();
        }
        catch (Exception)
        {
            playerLevel = 0;
            recording = false;
        }
    }

    public override void OnClose()
    {
        framework.Update -= RefreshContext;
        resetLevel = null;
        markError = null;
        playerLevel = 0;
        recording = false;
    }

    public override void Draw()
    {
        using var _ = Core.SlowPart.Draw("checklist window");
        CheckMarkResult();

        var currentLevel = playerLevel;
        if (followLevel && currentLevel != 0)
            viewedLevel = currentLevel;
        var level = viewedLevel;
        if (labelLevel != level)
        {
            CacheLabels();
            resetLevel = null;
        }

        ImGui.TextUnformatted(levelLabel);
        if (currentLevel == 0)
            ImGui.TextUnformatted("Not in Eureka, or elemental level not known");
        ImGui.TextUnformatted(recording ? "Recording: yes" : "Recording: no");
        ImGui.Checkbox("Follow my level", ref followLevel);
        if (!followLevel || currentLevel == 0)
        {
            ImGui.SameLine();
            if (ImGui.Button("-"))
                viewedLevel = Math.Max(ChecklistTasks.MinLevel, viewedLevel - 1);
            ImGui.SameLine();
            if (ImGui.Button("+"))
                viewedLevel = Math.Min(ChecklistTasks.MaxLevel, viewedLevel + 1);
        }

        if (markError != null)
            DrawColored(markError, ErrorColor);

        var snapshot = checklist.Snapshot(level);
        DrawSection("Solo kills", snapshot, ChecklistTasks.SoloFirst, ChecklistTasks.SoloLast);
        DrawSection("Duo kills", snapshot, ChecklistTasks.DuoFirst, ChecklistTasks.DuoLast);
        DrawSection("Contribution tests", snapshot, ChecklistTasks.ContributionPlain, ChecklistTasks.ContributionOneInStance);
        DrawSection("Challenge log", snapshot, ChecklistTasks.ChallengeLog, ChecklistTasks.ChallengeLog);

        ImGui.TextUnformatted(snapshot.ProgressText);
        ImGui.BeginDisabled(pendingMark != null);
        try
        {
            if (ImGui.Button(resetLevel == level ? "Press again to reset" : "Reset this level"))
            {
                if (resetLevel == level)
                {
                    checklist.Reset(level);
                    resetLevel = null;
                }
                else
                    resetLevel = level;
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
    }

    private void DrawSection(string title, ChecklistSnapshot snapshot, int firstTaskId, int lastTaskId)
    {
        ImGui.Spacing();
        ImGui.TextUnformatted(title);
        var manual = ChecklistTasks.IsManual(firstTaskId);
        using var table = ImRaii.Table(title, manual ? 3 : 2, ImGuiTableFlags.RowBg);
        if (!table)
            return;

        ImGui.TableSetupColumn("Task", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Count", ImGuiTableColumnFlags.WidthFixed);
        if (manual)
            ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed);
        for (var i = 0; i < snapshot.Rows.Count; i++)
        {
            var row = snapshot.Rows[i];
            if (row.TaskId < firstTaskId || row.TaskId > lastTaskId)
                continue;

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.PushTextWrapPos(0);
            try
            {
                ImGui.TextUnformatted(RowLabel(row.TaskId));
            }
            finally
            {
                ImGui.PopTextWrapPos();
            }
            ImGui.TableNextColumn();
            DrawColored(row.CountText, row.Done ? DoneColor : WantedColor);

            if (manual)
            {
                ImGui.TableNextColumn();
                DrawManualButtons(snapshot.Level, row.TaskId);
            }
        }
    }

    private void DrawManualButtons(int level, int taskId)
    {
        ImGui.PushID(taskId);
        ImGui.BeginDisabled(pendingMark != null);
        try
        {
            if (ImGui.Button(taskId == ChecklistTasks.ChallengeLog ? "Noted" : "Done"))
            {
                markError = null;
                pendingMark = framework.RunOnFrameworkThread(() => checklist.ManualDone(level, taskId));
            }
            if (taskId != ChecklistTasks.ChallengeLog)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("-1"))
                    checklist.Undo(level, taskId);
            }
        }
        finally
        {
            ImGui.EndDisabled();
            ImGui.PopID();
        }
    }

    private void CheckMarkResult()
    {
        if (pendingMark is not { IsCompleted: true } finished)
            return;

        if (finished.IsCompletedSuccessfully)
            markError = finished.Result ? null : "Not recording: sharing is off or this zone is not recorded";
        else
        {
            _ = finished.Exception;
            markError = "Field mark could not be recorded";
        }
        pendingMark = null;
    }

    private void CacheLabels()
    {
        labelLevel = viewedLevel;
        levelLabel = $"Level {viewedLevel}";
        for (var gap = ChecklistTasks.MinGap; gap <= ChecklistTasks.MaxGap; gap++)
        {
            var offset = gap switch
            {
                0 => "",
                > 0 => $"+{gap}",
                _ => gap.ToString()
            };
            enemyLabels[gap - ChecklistTasks.MinGap] = $"Enemy level L{offset} ({viewedLevel + gap})";
        }
    }

    private string RowLabel(int taskId) => taskId switch
    {
        ChecklistTasks.ContributionPlain => "Two solo players, both hit one enemy for about 50 percent damage each, then one kills it",
        ChecklistTasks.ContributionTankStance => "The same with a tank stance on",
        ChecklistTasks.ContributionOneInStance => "The same with only one player in stance",
        ChecklistTasks.ChallengeLog => "Open the challenge log at this level and note it",
        >= ChecklistTasks.DuoFirst => enemyLabels[taskId - ChecklistTasks.DuoFirst],
        _ => enemyLabels[taskId - ChecklistTasks.SoloFirst]
    };

    private static void DrawColored(string text, Vector4 color)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        try
        {
            ImGui.TextUnformatted(text);
        }
        finally
        {
            ImGui.PopStyleColor(1);
        }
    }
}
