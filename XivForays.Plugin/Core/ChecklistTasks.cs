using System;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static class ChecklistTasks
{
    public const int MinLevel = 1;
    public const int MaxLevel = 60;
    public const int MinGap = -1;
    public const int MaxGap = 5;
    public const int SoloFirst = 10;
    public const int SoloLast = SoloFirst + MaxGap - MinGap;
    public const int DuoFirst = 20;
    public const int DuoLast = DuoFirst + MaxGap - MinGap;
    public const int ContributionPlain = 40;
    public const int ContributionTankStance = 41;
    public const int ContributionOneInStance = 42;
    public const int ChallengeLog = 50;
    public const int MarkExperiment = 40;
    private const int StepMultiplier = 100;

    private static readonly int[] taskIds =
    [
        10, 11, 12, 13, 14, 15, SoloLast,
        20, 21, 22, 23, 24, 25, DuoLast,
        ContributionPlain, ContributionTankStance, ContributionOneInStance, ChallengeLog
    ];

    public static ReadOnlySpan<int> TaskIds => taskIds;

    public static bool IsLevel(int level) => level is >= MinLevel and <= MaxLevel;

    public static bool IsManual(int taskId) => taskId is >= ContributionPlain and <= ContributionOneInStance or ChallengeLog;

    public static bool IsTask(int taskId) =>
        taskId is >= SoloFirst and <= SoloLast or >= DuoFirst and <= DuoLast || IsManual(taskId);

    public static int Wanted(int taskId) => taskId == ChallengeLog ? 1 : 3;

    public static int? KillTask(int groupSize, int gap) => (groupSize, gap) switch
    {
        (1, >= MinGap and <= MaxGap) => SoloFirst + (gap - MinGap),
        (2, >= MinGap and <= MaxGap) => DuoFirst + (gap - MinGap),
        _ => null
    };

    public static int MarkStep(int level, int taskId)
    {
        if (!IsLevel(level))
            throw new ArgumentOutOfRangeException(nameof(level));
        if (!IsTask(taskId))
            throw new ArgumentOutOfRangeException(nameof(taskId));
        return level * StepMultiplier + taskId;
    }

    public static bool TryParseMarkStep(int step, out int level, out int taskId)
    {
        var parsedLevel = step / StepMultiplier;
        var parsedTask = step % StepMultiplier;
        if (IsLevel(parsedLevel) && IsTask(parsedTask))
        {
            level = parsedLevel;
            taskId = parsedTask;
            return true;
        }

        level = taskId = 0;
        return false;
    }
}
