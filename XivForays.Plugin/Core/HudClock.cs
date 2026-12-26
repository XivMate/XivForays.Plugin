using System;
using System.Collections.Generic;
using System.Globalization;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>A stretch of time in which an enemy can be up, Unix ms. The end is not part of it.</summary>
internal readonly record struct HudWindow(long Start, long End);

/// <summary>One row of the zone's weather table, in the table's order.</summary>
internal readonly record struct HudWeather(byte Id, byte Rate, string Name);

/// <summary>
/// The Eorzea hours and the weather of a zone, reckoned from the clock like the game does it (<see cref="EorzeaClock.WeatherTarget"/>).
/// The table comes from the game's own sheets, so it needs no file and no other site.
/// </summary>
internal sealed class HudForecast(IReadOnlyList<HudWeather> table)
{
    private const long Hour = EorzeaClock.EtHourMs;

    /// <summary>Rare weathers can stay away for days. Longer than this is "not known".</summary>
    private const int MaxHours = 32 * 494;

    // Every enemy of a kind asks the same thing on every tick.
    private readonly Dictionary<HudWhen, (long From, long To, HudWindow? Window)> last = new(ReferenceEqualityComparer.Instance);

    public HudWeather? At(long unixMs)
    {
        var target = EorzeaClock.WeatherTarget(unixMs);
        var sum = 0;
        foreach (var weather in table)
            if (weather.Rate > 0 && target < (sum += weather.Rate))
                return weather;
        return null;
    }

    public static bool HoursHold(HudWhen when, long unixMs) =>
        !when.HasHours || EorzeaClock.InHours(EorzeaClock.EtHour(unixMs), when.From, when.To);

    public bool WeatherHolds(HudWhen when, long unixMs) => !when.HasWeather || At(unixMs) is { } now && Matches(when, now);

    private static bool Matches(HudWhen when, HudWeather weather) =>
        Array.IndexOf(when.WeatherIds, weather.Id) >= 0 ||
        when.WeatherNames.Length > 0 && Array.IndexOf(when.WeatherNames, ConditionCheck.Normalize(weather.Name)) >= 0;

    private bool Holds(HudWhen when, long unixMs) => HoursHold(when, unixMs) && WeatherHolds(when, unixMs);

    /// <summary>The English name of the first weather of this zone that would do, or "".</summary>
    public string NameOf(HudWhen when)
    {
        foreach (var weather in table)
            if (weather.Rate > 0 && Matches(when, weather))
                return weather.Name;
        return "";
    }

    /// <summary>The window at this time or the next one. Null: always up, or this zone never has such a time.</summary>
    public HudWindow? Window(HudWhen when, long unixMs)
    {
        if (when.Always || when.HasWeather && NameOf(when).Length == 0)
            return null;
        if (last.TryGetValue(when, out var known) && unixMs >= known.From && unixMs < known.To)
            return known.Window;

        // Hours and weather only ever turn on a full Eorzea hour.
        var asked = unixMs / Hour * Hour;
        var start = asked;
        var steps = 0;
        if (Holds(when, start))
        {
            while (steps++ < MaxHours && Holds(when, start - 1))
                start -= Hour;
        }
        else
        {
            while (!Holds(when, start))
            {
                if (steps++ >= MaxHours)
                    return Keep(null, unixMs + EorzeaClock.EtDayMs);
                start += Hour;
            }
        }

        var end = Math.Max(start, asked) + Hour;
        for (steps = 0; steps < MaxHours && Holds(when, end); steps++)
            end += Hour;
        return Keep(new HudWindow(start, end), end);

        HudWindow? Keep(HudWindow? window, long until)
        {
            if (last.Count > 256)
                last.Clear();
            last[when] = (asked, until, window);
            return window;
        }
    }
}

/// <summary>What is told at a dead enemy.</summary>
internal enum HudClockKind : byte
{
    None,

    /// <summary>Nobody knows when it is back: "dead 2:10".</summary>
    Up,

    /// <summary>"Respawn 0:25"</summary>
    Down,

    /// <summary>"Respawn now", for a minute.</summary>
    Due,

    /// <summary>Its night, its day or its weather is over: the time until the next one.</summary>
    Wait,

    /// <summary>Its night or weather has begun. The first ones stand there within four minutes.</summary>
    Soon
}

/// <param name="Left">For the clock face: the share of the time that is left, 1 to 0.</param>
internal readonly record struct HudClockView(HudClockKind Kind, HudSign Sign, string Text, float Left)
{
    /// <summary>It belongs to "Help us collect". Everything else is something we know.</summary>
    public bool Asks => Kind == HudClockKind.Up;
}

/// <summary>
/// The clock of one dead enemy. It never counts down to a moment at which the enemy can't come back: when its night or weather is
/// over by then, it says when the next one begins. Reckoned once per death, and again when the list says something new.
/// </summary>
/// <param name="BackAtMs">0: not known.</param>
/// <param name="ClosedFromMs">From here on it can't come back until <paramref name="OpensAtMs"/>. 0: that isn't so, or not known.</param>
/// <param name="OpensAtMs">0 with a <paramref name="ClosedFromMs"/>: no next time within a month.</param>
internal readonly record struct HudClock(long DiedAtMs, long BackAtMs, long ClosedFromMs, long OpensAtMs, HudWhen? When)
{
    /// <summary>"Respawn now" stands for this long, then the sign goes: it is there, or somebody else was quicker.</summary>
    public const long DueMs = 60_000;

    /// <summary>The first ones of a night or a weather came 44 to 228 seconds after it began (Eureka, measured).</summary>
    public const long SoonMs = 240_000;

    /// <summary>A time that isn't known counts up for this long at most.</summary>
    public const long UpMs = 600_000;

    /// <summary>A longer wait than this is shown for ten minutes only.</summary>
    public const long LongWaitMs = 3_600_000;

    /// <summary>Further away than this nobody could see it come back.</summary>
    public const float SeenYalms = OverlayRates.RespawnWatchYalms;

    public static HudClock Of(long diedAtMs, int respawnSeconds, HudWhen? when, HudForecast? forecast)
    {
        var back = respawnSeconds > 0 ? diedAtMs + respawnSeconds * 1000L : 0;
        if (when == null || forecast?.Window(when, diedAtMs) is not { } window)
            return new HudClock(diedAtMs, back, 0, 0, when);
        if (window.Start > diedAtMs) // Killed after its time was over: it stood there from before.
            return new HudClock(diedAtMs, back, diedAtMs, window.Start, when);
        if (back > 0 && back < window.End)
            return new HudClock(diedAtMs, back, 0, 0, when);
        var next = forecast.Window(when, window.End);
        return new HudClock(diedAtMs, back, back > 0 ? diedAtMs : window.End, next is { } opens ? opens.Start : 0, when);
    }

    /// <summary>When nothing will ever be shown for this death any more.</summary>
    public long GoneAtMs
    {
        get
        {
            if (ClosedFromMs > 0)
                return OpensAtMs == 0 ? Math.Min(ClosedFromMs, DiedAtMs + UpMs)
                    : OpensAtMs - DiedAtMs > LongWaitMs ? DiedAtMs + UpMs : Math.Max(OpensAtMs, BackAtMs) + SoonMs;
            return BackAtMs > 0 ? BackAtMs + DueMs : DiedAtMs + UpMs;
        }
    }

    /// <param name="away">How far the player has been from the place since it died, at most.</param>
    public HudClockView At(long nowMs, float away, HudForecast? forecast)
    {
        if (nowMs >= GoneAtMs)
            return default;
        if (ClosedFromMs > 0 && nowMs >= ClosedFromMs)
            return away > SeenYalms ? default
                : nowMs >= OpensAtMs ? new HudClockView(HudClockKind.Soon, HudSign.Back, "Respawn soon", 0f) : Wait(nowMs, forecast);

        if (BackAtMs > 0)
        {
            var left = BackAtMs - nowMs;
            return left > 0
                ? new HudClockView(HudClockKind.Down, HudSign.Back, "Respawn " + RespawnText.Clock((int)((left + 999) / 1000)),
                    Math.Clamp(left / (float)(BackAtMs - DiedAtMs), 0f, 1f))
                // Its night or weather ended within that minute: then nothing says it is back.
                : When == null || forecast == null || HudForecast.HoursHold(When, nowMs) && forecast.WeatherHolds(When, nowMs)
                    ? new HudClockView(HudClockKind.Due, HudSign.Back, "Respawn now", 0f) : default;
        }

        // Also ten minutes at most when its night goes on for longer.
        return away > SeenYalms || nowMs - DiedAtMs >= UpMs ? default
            : new HudClockView(HudClockKind.Up, HudSign.Respawn, "dead " + RespawnText.Clock((int)(Math.Max(0, nowMs - DiedAtMs) / 1000)), 0f);
    }

    private HudClockView Wait(long nowMs, HudForecast? forecast)
    {
        // When both are missing, the weather is the rarer one and the reason for most of the wait.
        var weather = When!.HasWeather && !(When.HasHours && forecast?.WeatherHolds(When, nowMs) == true);
        // Where more than one weather does, the one the next window opens with.
        var what = weather ? "in " + (forecast?.At(OpensAtMs)?.Name is { Length: > 0 } name ? name : "its weather") : When.Night ? "at night" : "by day";
        return new HudClockView(HudClockKind.Wait, weather ? HudSign.Weather : When.Night ? HudSign.Night : HudSign.Day,
            "Respawns " + what + ", " + Until(OpensAtMs - nowMs), 0f);
    }

    /// <summary>"12 min", "2 h 10 min". Rounded up, never 0.</summary>
    internal static string Until(long ms)
    {
        var minutes = Math.Max(1, (ms + 59_999) / 60_000);
        return minutes < 60 ? minutes.ToString(CultureInfo.InvariantCulture) + " min"
            : string.Create(CultureInfo.InvariantCulture, $"{minutes / 60} h {minutes % 60} min");
    }
}
