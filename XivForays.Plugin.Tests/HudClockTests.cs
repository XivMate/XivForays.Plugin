using System.Globalization;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>The clock of a dead enemy never counts down to a moment at which it can't come back.</summary>
public class HudClockTests
{
    private const long Hour = EorzeaClock.EtHourMs, Minute = 60_000;

    /// <summary>Midnight of an Eorzea day.</summary>
    private const long Day = 428_000 * EorzeaClock.EtDayMs;

    private static readonly HudWhen Night = new(18, 6, [], []);
    private static readonly HudWhen HornNight = new(22, 4, [], []);
    private static readonly HudForecast Plain = new([new HudWeather(2, 100, "Fair Skies")]);
    private static readonly HudForecast Zadnor = new([new(2, 60, "Fair Skies"), new(7, 10, "Rain"), new(5, 10, "Wind"), new(9, 10, "Thunder"), new(15, 10, "Snow")]);

    private static (HudClockKind, HudSign, string) At(HudClock clock, long ms, HudForecast forecast, float away = 0)
    {
        var view = clock.At(ms, away, forecast);
        return (view.Kind, view.Sign, view.Text);
    }

    [Fact]
    public void AKnownTimeCountsDownThenSaysNowThenIsGone()
    {
        var clock = HudClock.Of(Day, 41, HudWhen.AnyTime, Plain);
        Assert.Equal((HudClockKind.Down, HudSign.Back, "Respawn 0:41"), At(clock, Day, Plain));
        Assert.Equal((HudClockKind.Down, HudSign.Back, "Respawn 0:01"), At(clock, Day + 40_500, Plain));
        Assert.Equal(0.5f, clock.At(Day + 20_500, 0, Plain).Left);
        Assert.Equal((HudClockKind.Due, HudSign.Back, "Respawn now"), At(clock, Day + 41_000, Plain));
        Assert.Equal(HudClockKind.None, At(clock, Day + 41_000 + HudClock.DueMs, Plain).Item1);
    }

    [Fact]
    public void ANightEnemyCountsDownWhileItsNightLastsLongEnough()
    {
        var clock = HudClock.Of(Day + 5 * Hour, 101, Night, Plain); // 175 s before the night ends
        Assert.Equal((HudClockKind.Down, HudSign.Back, "Respawn 1:41"), At(clock, Day + 5 * Hour, Plain));
    }

    [Fact]
    public void WhenTheNightIsOverByThenTheMoonSaysHowLongUntilTheNextOne()
    {
        var died = Day + 6 * Hour - 60_000;
        var clock = HudClock.Of(died, 101, Night, Plain);
        // At once, not only when the night has ended: 60 s and then twelve Eorzea hours.
        Assert.Equal((HudClockKind.Wait, HudSign.Night, "Respawns at night, 36 min"), At(clock, died, Plain));
        Assert.Equal((HudClockKind.Wait, HudSign.Night, "Respawns at night, 1 min"), At(clock, Day + 18 * Hour - 1, Plain));
        Assert.Equal((HudClockKind.Soon, HudSign.Back, "Respawn soon"), At(clock, Day + 18 * Hour, Plain));
        Assert.Equal(HudClockKind.None, At(clock, Day + 18 * Hour + HudClock.SoonMs, Plain).Item1);
    }

    [Fact]
    public void TheSameToTheSecondAtTheEdge()
    {
        var end = Day + 6 * Hour;
        Assert.Equal(HudClockKind.Down, At(HudClock.Of(end - 101_001, 101, Night, Plain), end - 101_001, Plain).Item1);
        Assert.Equal(HudClockKind.Wait, At(HudClock.Of(end - 101_000, 101, Night, Plain), end - 101_000, Plain).Item1);
    }

    [Fact]
    public void InTheHornsTheNightIsShorter()
    {
        var died = Day + 3 * Hour + 100_000;
        Assert.Equal((HudClockKind.Wait, HudSign.Night, "Respawns at night, 54 min"), At(HudClock.Of(died, 131, HornNight, Plain), died, Plain));
        Assert.Equal(HudClockKind.Down, At(HudClock.Of(died, 131, Night, Plain), died, Plain).Item1);
    }

    [Fact]
    public void KilledAfterItsNightItWaitsForTheNextOne()
    {
        var died = Day + 7 * Hour; // It stood there from the night before.
        Assert.Equal((HudClockKind.Wait, HudSign.Night, "Respawns at night, 33 min"), At(HudClock.Of(died, 101, Night, Plain), died, Plain));
        Assert.Equal(HudClockKind.Wait, At(HudClock.Of(died, 0, Night, Plain), died, Plain).Item1);
    }

    [Fact]
    public void TheNightCanBeginBeforeTheTimeIsUp()
    {
        var died = Day + 18 * Hour - 30_000;
        var clock = HudClock.Of(died, 101, Night, Plain);
        Assert.Equal("Respawns at night, 1 min", At(clock, died, Plain).Item3);
        Assert.Equal("Respawn soon", At(clock, died + 31_000, Plain).Item3); // Never "Respawns at night, 1 min" while it is night.
        Assert.Equal("Respawn soon", At(clock, died + 101_000 + HudClock.SoonMs - 1, Plain).Item3);
    }

    [Fact]
    public void AnUnknownTimeCountsUpAndChangesToTheMoonWhenItsNightEnds()
    {
        var died = Day + 6 * Hour - 60_000;
        var clock = HudClock.Of(died, 0, Night, Plain);
        Assert.Equal((HudClockKind.Up, HudSign.Respawn, "dead 0:59"), At(clock, died + 59_000, Plain));
        Assert.True(clock.At(died, 0, Plain).Asks);
        Assert.Equal((HudClockKind.Wait, HudSign.Night, "Respawns at night, 35 min"), At(clock, died + 60_000, Plain));
        Assert.False(clock.At(died + 60_000, 0, Plain).Asks);
    }

    [Fact]
    public void AnUnknownTimeStopsAfterTenMinutesAndWhenNobodyCouldSeeIt()
    {
        var clock = HudClock.Of(Day, 0, null, Plain);
        Assert.Equal("dead 2:10", At(clock, Day + 130_000, Plain).Item3);
        Assert.Equal(HudClockKind.Up, At(clock, Day + 130_000, Plain, HudClock.SeenYalms).Item1);
        Assert.Equal(HudClockKind.None, At(clock, Day + 130_000, Plain, HudClock.SeenYalms + 1).Item1);
        Assert.Equal(HudClockKind.None, At(clock, Day + HudClock.UpMs, Plain).Item1);
    }

    [Fact]
    public void BackNowEndsWithItsNight()
    {
        var died = Day + 6 * Hour - 111_000; // back 10 s before the night ends
        var clock = HudClock.Of(died, 101, Night, Plain);
        Assert.Equal(HudClockKind.Due, At(clock, died + 101_000, Plain).Item1);
        Assert.Equal(HudClockKind.None, At(clock, Day + 6 * Hour, Plain).Item1);
    }

    [Fact]
    public void TheWaitNamesTheWeatherTheNextWindowOpensWith()
    {
        var either = new HudWhen(-1, -1, [15, 7], []);
        var named = new HashSet<string>();
        var at = Day;
        for (var i = 0; i < 40; i++)
        {
            var window = Zadnor.Window(either, at)!.Value;
            var next = Zadnor.Window(either, window.End)!.Value;
            var opens = Zadnor.At(next.Start)!.Value.Name;
            Assert.StartsWith("Respawns in " + opens + ", ", At(HudClock.Of(window.End - 1000, 131, either, Zadnor), window.End - 1000, Zadnor).Item3);
            named.Add(opens);
            at = window.End;
        }

        Assert.Equal(["Rain", "Snow"], named.Order());
    }

    [Fact]
    public void AStarTakesHalfAnHour()
    {
        var clock = HudClock.Of(Day, 1810, HudWhen.AnyTime, Plain);
        Assert.Equal("Respawn 30:10", At(clock, Day, Plain).Item3);
        Assert.Equal("Respawn 10:10", At(clock, Day + 20 * Minute, Plain, 500).Item3); // Known, so walking away changes nothing.
        Assert.Equal(1870_000, clock.GoneAtMs - Day);
    }

    [Fact]
    public void AWeatherEnemyWaitsForItsWeatherByName()
    {
        var rain = new HudWhen(-1, -1, [7], []);
        var now = Zadnor.Window(rain, Day)!.Value;
        now = Zadnor.Window(rain, now.End)!.Value;
        Assert.Equal("Rain", Zadnor.At(now.Start)!.Value.Name);
        Assert.NotEqual("Rain", Zadnor.At(now.End)!.Value.Name);
        Assert.Equal("Respawn 2:11", At(HudClock.Of(now.Start, 131, rain, Zadnor), now.Start, Zadnor).Item3);

        var next = Zadnor.Window(rain, now.End)!.Value;
        var clock = HudClock.Of(now.End - 1000, 131, rain, Zadnor);
        var (kind, sign, text) = At(clock, now.End - 1000, Zadnor);
        Assert.Equal((HudClockKind.Wait, HudSign.Weather), (kind, sign));
        Assert.Equal("Respawns in Rain, " + HudClock.Until(next.Start - now.End + 1000), text);
        // The coverage file has the name instead of the number. It is the same weather.
        Assert.Equal(now, Zadnor.Window(new HudWhen(-1, -1, [], ["rain"]), now.Start));
    }

    [Fact]
    public void NightAndWeatherMustBothHold()
    {
        var both = new HudWhen(18, 6, [15], []);
        var at = Day;
        for (var i = 0; i < 20; i++)
        {
            var window = Zadnor.Window(both, at)!.Value;
            for (var ms = window.Start; ms < window.End; ms += Hour)
                Assert.True(HudForecast.HoursHold(Night, ms) && Zadnor.At(ms)!.Value.Id == 15);
            Assert.False(HudForecast.HoursHold(Night, window.End) && Zadnor.At(window.End)!.Value.Id == 15);
            var (kind, sign, text) = At(HudClock.Of(window.End, 131, both, Zadnor), window.End, Zadnor);
            Assert.True(kind is HudClockKind.Wait or HudClockKind.None);
            if (kind == HudClockKind.Wait)
                Assert.StartsWith(sign == HudSign.Weather ? "Respawns in Snow, " : "Respawns at night, ", text);
            at = window.End;
        }
    }

    [Fact]
    public void AWeatherThisZoneNeverHasSaysNothingAboutTheTime()
    {
        Assert.Null(Plain.Window(new HudWhen(-1, -1, [7], []), Day));
        Assert.Equal(HudClockKind.Down, At(HudClock.Of(Day, 131, new HudWhen(-1, -1, [7], []), Plain), Day, Plain).Item1);
        Assert.Equal(HudClockKind.Down, HudClock.Of(Day, 131, Night, null).At(Day, 0, null).Kind); // No table: no window either.
    }

    [Theory]
    [InlineData(1, "1 min")]
    [InlineData(60_000, "1 min")]
    [InlineData(60_001, "2 min")]
    [InlineData(59 * Minute, "59 min")]
    [InlineData(130 * Minute, "2 h 10 min")]
    public void TheWaitIsRoundedUp(long ms, string text) => Assert.Equal(text, HudClock.Until(ms));

    [Theory]
    [InlineData("night", 975u, 18, 6)]
    [InlineData("night", ForayZones.SouthHorn, 22, 4)]
    [InlineData("night 22:00 to 4:00", ForayZones.NorthHorn, 22, 4)]
    [InlineData("day", 975u, 6, 18)]
    public void TheHoursComeFromTheCoverageFileToo(string condition, uint zone, int from, int to)
    {
        var when = HudWhen.Parse(condition, zone)!;
        Assert.Equal((from, to), (when.From, when.To));
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("during its FATE (1602)")]
    public void AConditionThatIsntATimeIsNotKnown(string condition) => Assert.Null(HudWhen.Parse(condition, 920));

    /// <summary>Twenty windows of every condition we use, in all eight zones, reckoned by the site's own forecast code.</summary>
    [Fact]
    public void TheWindowsAreTheOnesOfTheSite()
    {
        var tables = new Dictionary<string, HudForecast>();
        var zones = new HashSet<string>();
        var compared = 0;
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "ForecastWindows.txt")).Where(l => l[0] != '#'))
        {
            var parts = line.Split(';');
            if (parts[1] == "rates")
            {
                byte id = 0;
                tables[parts[0]] = new HudForecast(parts[2].Split(',').Select(r => new HudWeather(++id,
                    byte.Parse(r[(r.LastIndexOf(' ') + 1)..], CultureInfo.InvariantCulture), r[..r.LastIndexOf(' ')])).ToArray());
                continue;
            }

            var when = HudWhen.Parse(parts[1], uint.Parse(parts[0], CultureInfo.InvariantCulture));
            Assert.True(when != null, line[..40]);
            var times = parts[2].Split(',').Select(t => long.Parse(t, CultureInfo.InvariantCulture) * 1000).ToArray();
            Assert.Equal(40, times.Length);
            var at = 1798275600_000; // 26 Dec 2026 09:00 UTC
            for (var i = 0; i < times.Length; i += 2)
            {
                Assert.True(tables[parts[0]].Window(when!, at) == new HudWindow(times[i], times[i + 1]), $"{parts[0]} {parts[1]} window {i / 2}");
                at = times[i + 1];
                compared++;
            }

            zones.Add(parts[0]);
        }

        Assert.Equal(8, zones.Count);
        Assert.True(compared >= 8 * 3 * 20, compared.ToString(CultureInfo.InvariantCulture));
    }

#if HAS_LUMINA
    /// <summary>The tables above are the ones the game has: that is where the plugin reads them.</summary>
    [Fact]
    public void TheGameHasTheSameTables()
    {
        var path = Environment.GetEnvironmentVariable("XIV_SQPACK") is { Length: > 0 } set ? set
            : @"C:\Program Files (x86)\Steam\steamapps\common\FINAL FANTASY XIV Online\game\sqpack";
        if (!Directory.Exists(path))
            return;
        var game = new Lumina.GameData(path, new Lumina.LuminaOptions { PanicOnSheetChecksumMismatch = false });
        var names = game.GetExcelSheet<Lumina.Excel.Sheets.Weather>()!;
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "ForecastWindows.txt")).Where(l => l.Contains(";rates;")))
        {
            var parts = line.Split(';');
            var territory = game.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>()!.GetRow(uint.Parse(parts[0], CultureInfo.InvariantCulture));
            var rates = game.GetExcelSheet<Lumina.Excel.Sheets.WeatherRate>()!.GetRow(territory.WeatherRate.RowId);
            var table = Enumerable.Range(0, Math.Min(rates.Weather.Count, rates.Rate.Count)).Where(i => rates.Rate[i] > 0)
                .Select(i => ConditionCheck.Normalize(names.GetRow(rates.Weather[i].RowId).Name.ExtractText()) + " " + rates.Rate[i]);
            Assert.Equal(parts[2].Split(',').Select(r => ConditionCheck.Normalize(r[..r.LastIndexOf(' ')]) + r[r.LastIndexOf(' ')..]), table);
        }
    }
#endif
}
