using System;
using System.Globalization;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>The parsed "/xivforays mark E S" arguments: the two numbers, or why they were refused.</summary>
internal readonly record struct FieldMarkArgs(int? Experiment, int? Step)
{
    public bool IsValid => Experiment != null && Step != null;
}

/// <summary>
/// Kind 27 field mark (field work P6, job 2356P): "/xivforays mark &lt;experiment&gt; &lt;step&gt;" records the two
/// integers (each <see cref="FieldworkRows.MarkMin"/> to <see cref="FieldworkRows.MarkMax"/>) with the shared context,
/// so a field test can be lined up with the records around it. No free text is ever taken. Pure so it can be tested.
/// </summary>
internal static class FieldMark
{
    public const string Verb = "mark";

    public const string Usage = "/xivforays mark <experiment> <step>";

    /// <summary>
    /// The command arguments (the text after /xivforays): null when they are not a mark command, else the two numbers
    /// (both null when the numbers are missing, extra, not whole numbers or out of range).
    /// </summary>
    public static FieldMarkArgs? Parse(string? args)
    {
        var parts = (args ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !string.Equals(parts[0], Verb, StringComparison.OrdinalIgnoreCase))
            return null;
        if (parts.Length != 3 || Number(parts[1]) is not { } experiment || Number(parts[2]) is not { } step)
            return new FieldMarkArgs(null, null);
        return new FieldMarkArgs(experiment, step);
    }

    private static int? Number(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
        value is >= FieldworkRows.MarkMin and <= FieldworkRows.MarkMax
            ? value
            : null;

    /// <summary>The kind 27 record: the shared context with the two numbers.</summary>
    public static Observation Record(Observation context, int experiment, int step) => context with
    {
        Kind = ObservationKind.FieldMark,
        MarkExperiment = experiment,
        MarkStep = step
    };

    /// <summary>The one local chat line (never sent anywhere).</summary>
    public static string Reply(FieldMarkArgs args, bool recording)
    {
        if (!args.IsValid)
            return $"XivForays: mark not recorded, use {Usage} with two whole numbers from {FieldworkRows.MarkMin} to {FieldworkRows.MarkMax}";
        if (!recording)
            return "XivForays: mark not recorded, not recording (sharing is off or this zone is not recorded)";
        return $"XivForays: mark {args.Experiment} {args.Step} recorded";
    }
}
