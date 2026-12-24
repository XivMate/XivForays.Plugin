using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The one thing to do at a place, word for word as on the site, and behind it when the enemy is up where the file
/// says so. Drops are another question and never stand here.
/// </summary>
internal static class PlaceWords
{
    public const string Known = "Nothing to do here, we know this place.";
    public const string Confirm = "Kill it once and stay until it comes back.";
    public const string WalkPast = "Walk by and look if it stands here.";

    /// <param name="standing">The enemy stands here right now, so there is nothing left to look for.</param>
    public static string Do(CoverageStatus status, bool standing = false) => status switch
    {
        CoverageStatus.Confirmed => Known,
        _ when standing => Confirm,
        CoverageStatus.ToConfirm => Confirm,
        CoverageStatus.WalkPast or CoverageStatus.NeverSeen => WalkPast,
        _ => ""
    };

    // The game labels ask every frame. A zone has a few dozen conditions, so the finished texts are kept.
    private static readonly ConcurrentDictionary<string, string> whens = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<(string Task, string When), string> lines = new();

    /// <summary>What to do and when, for example "Walk by and look if it stands here. Only at night."</summary>
    public static string Line(CoverageStatus status, string condition, bool standing = false)
    {
        var task = Do(status, standing);
        var when = When(condition);
        return when.Length == 0 ? task : task.Length == 0 ? when :
            lines.GetOrAdd((task, when), static key => key.Task + " " + key.When);
    }

    /// <summary>"Only in rain or wind at night." from the file's condition. "" for any time and for anything not known.</summary>
    public static string When(string condition) =>
        condition.Length == 0 ? "" : whens.GetOrAdd(condition, static text => Build(text));

    private static string Build(string condition)
    {
        // As on the site: an event decides alone, whatever weather it needs.
        if (condition.Contains("during its FATE", StringComparison.Ordinal))
            return "Only during its event.";
        var weather = "";
        var time = "";
        foreach (var raw in condition.Split(" + "))
        {
            var part = raw.Trim();
            if (part is "night" || ConditionCheck.TryNightHours(part, out _, out _))
                time = "at night";
            else if (part is "day")
                time = "during the day";
            else if (part.StartsWith("weather ", StringComparison.Ordinal))
                weather = Weathers(part["weather ".Length..]);
            else
                return "";
        }

        return weather.Length == 0 && time.Length == 0 ? "" :
            "Only " + weather + (weather.Length > 0 && time.Length > 0 ? " " : "") + time + ".";
    }

    private static string Weathers(string list)
    {
        var names = new List<string>();
        foreach (var option in list.Replace(',', '/').Split('/'))
            if (option.Trim().Length > 0)
                names.Add(ConditionCheck.Normalize(option) switch
                {
                    "fair" => "fair skies", "heat" => "heat waves", "blizzard" => "blizzards", var name => name
                });
        return names.Count == 0 ? "" : "in " + string.Join(" or ", names);
    }

    /// <summary>The tooltip of one place on the map: name, level, what to do and when, then what is odd about the place.</summary>
    public static string Tooltip(string name, string level, CoveragePoint point, CoverageStatus status, bool standing)
    {
        var text = new StringBuilder(name);
        foreach (var line in new[] { level, Line(status, point.Condition, standing), Extra(point) })
            if (line.Length > 0)
                text.Append('\n').Append(line);
        return text.ToString();
    }

    /// <summary>What is odd about a place: a doubtful row, an area instead of a spot, a height nobody measured.</summary>
    public static string Extra(CoveragePoint point)
    {
        var qualifier = CoverageStatusMap.QualifierText(point.Qualifier);
        var place = point.Area ? point.AreaSize is > 0 ? FormattableString.Invariant($"{point.AreaSize:0.#} y area") : "area" :
            point.HeightKnown ? "" : "height uncertain";
        return qualifier.Length > 0 && place.Length > 0 ? qualifier + ", " + place : qualifier + place;
    }
}
