using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

internal readonly record struct ChecklistRow(int TaskId, string CountText, bool Done);

internal sealed record ChecklistSnapshot(int Level, string ProgressText, IReadOnlyList<ChecklistRow> Rows);

internal sealed class ChecklistService(Plugin plugin, IPluginLog log)
{
    private readonly object gate = new();
    private readonly ChecklistState state = new(plugin.Configuration.ChecklistCounts);
    private readonly ChecklistTracker tracker = new();
    private readonly SaveGate edits = new();
    private ChecklistSnapshot? snapshot;

    public void Note(Observation observation)
    {
        lock (gate)
        {
            if (tracker.Note(observation) is { } tick && state.Increment(tick.Level, tick.TaskId))
                Changed();
        }
    }

    public ChecklistSnapshot Snapshot(int level)
    {
        lock (gate)
        {
            if (snapshot is { } cached && cached.Level == level)
                return cached;

            var taskIds = ChecklistTasks.TaskIds;
            var rows = new ChecklistRow[taskIds.Length];
            for (var i = 0; i < taskIds.Length; i++)
            {
                var taskId = taskIds[i];
                var count = state.Get(level, taskId);
                rows[i] = new ChecklistRow(taskId, ChecklistState.CountText(count, taskId), count >= ChecklistTasks.Wanted(taskId));
            }

            return snapshot = new ChecklistSnapshot(level, $"{state.Done(level)} of {state.Total(level)} done at level {level}",
                Array.AsReadOnly(rows));
        }
    }

    // The caller runs this on the framework thread to use the same context and gate as the mark command.
    public bool ManualDone(int level, int taskId)
    {
        lock (gate)
        {
            if (!ChecklistTasks.IsLevel(level) || !ChecklistTasks.IsManual(taskId) ||
                !plugin.TryRecordMark(ChecklistTasks.MarkExperiment, ChecklistTasks.MarkStep(level, taskId)))
                return false;

            if (state.Increment(level, taskId))
                Changed();
        }
        Flush();
        return true;
    }

    public void Undo(int level, int taskId)
    {
        lock (gate)
        {
            if (taskId is >= ChecklistTasks.ContributionPlain and <= ChecklistTasks.ContributionOneInStance &&
                state.Decrement(level, taskId))
                Changed();
        }
        Flush();
    }

    public void Reset(int level)
    {
        lock (gate)
        {
            if (state.Reset(level))
                Changed();
        }
        Flush();
    }

    private void Changed()
    {
        snapshot = null;
        edits.Mark();
    }

    public void EndFrame(IFramework _)
    {
        if (edits.Dirty)
            Flush();
    }

    public void Flush()
    {
        lock (gate)
        {
            if (!edits.Take())
                return;
            plugin.Configuration.ChecklistCounts = state.PersistedCounts();
        }

        try
        {
            plugin.Configuration.Save();
        }
        catch (Exception)
        {
            log.Warning("Checklist counts could not be saved.");
        }
    }
}
