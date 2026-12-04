using System;
using System.Collections.Generic;
using System.Globalization;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal sealed class ChecklistState
{
    private readonly Dictionary<(int Level, int TaskId), int> counts = new();

    public ChecklistState(IReadOnlyDictionary<string, int>? persisted = null)
    {
        if (persisted == null)
            return;

        foreach (var (key, count) in persisted)
        {
            var separator = key.IndexOf(':');
            if (count > 0 && separator > 0 &&
                int.TryParse(key.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out var level) &&
                int.TryParse(key.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var taskId) &&
                ChecklistTasks.IsLevel(level) && ChecklistTasks.IsTask(taskId) && key == Key(level, taskId))
                counts[(level, taskId)] = count;
        }
    }

    public int Get(int level, int taskId) => counts.GetValueOrDefault((level, taskId));

    public bool Increment(int level, int taskId)
    {
        var count = Get(level, taskId);
        if (!ChecklistTasks.IsLevel(level) || !ChecklistTasks.IsTask(taskId) || count == int.MaxValue)
            return false;

        counts[(level, taskId)] = count + 1;
        return true;
    }

    public bool Decrement(int level, int taskId)
    {
        var count = Get(level, taskId);
        if (count == 0)
            return false;

        if (count == 1)
            counts.Remove((level, taskId));
        else
            counts[(level, taskId)] = count - 1;
        return true;
    }

    public bool Reset(int level)
    {
        var changed = false;
        foreach (var taskId in ChecklistTasks.TaskIds)
            changed |= counts.Remove((level, taskId));
        return changed;
    }

    public int Total(int level) => ChecklistTasks.IsLevel(level) ? ChecklistTasks.TaskIds.Length : 0;

    public int Done(int level)
    {
        var done = 0;
        foreach (var taskId in ChecklistTasks.TaskIds)
        {
            if (Get(level, taskId) >= ChecklistTasks.Wanted(taskId))
                done++;
        }
        return done;
    }

    public static string CountText(int count, int taskId) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} of {ChecklistTasks.Wanted(taskId)}");

    public Dictionary<string, int> PersistedCounts()
    {
        var persisted = new Dictionary<string, int>(counts.Count);
        foreach (var (key, count) in counts)
            persisted.Add(Key(key.Level, key.TaskId), count);
        return persisted;
    }

    private static string Key(int level, int taskId) =>
        string.Create(CultureInfo.InvariantCulture, $"{level}:{taskId}");
}
