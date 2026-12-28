using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using static XivForays.Plugin.Tests.HudPackTests;
using PluginConfiguration = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

/// <summary>The signs in the game, on the map and in the list, from one place (docs/SIGNS.md).</summary>
public class HudBoardTests
{
    private const uint Bozja = 920;
    private const uint Antlion = 11837;

    /// <summary>Noon of an Eorzea day, at scan time 0. Half an hour after the list of <see cref="HudPackTests.Good"/>.</summary>
    private const long Noon = 428_158 * EorzeaClock.EtDayMs + 12 * EorzeaClock.EtHourMs;

    private readonly CollectorSession session = new() { Territory = Bozja };
    private readonly PluginConfiguration config = new();
    private readonly LiveFieldMarkers rows = new();
    private readonly HudBoard board = new() { Forecast = new HudForecast([new HudWeather(2, 100, "Fair Skies")]) };

    private void Known(bool on) => board.Rules.Settings = HudRulesTests.Everything with { Times = on, KnownWeakness = on };

    public HudBoardTests() => Known(true);

    private List<HudMark> Tick(long now, Vector3 player = default, params (Guid Track, uint Enemy, uint Layout, Vector3 At)[] living)
    {
        session.BeginScan(now, player);
        foreach (var (track, enemy, layout, at) in living)
            session.Seen(track, enemy, layout, at, at, at, false, 0);
        session.EndScan();
        return Prepare(now, player);
    }

    private List<HudMark> Prepare(long now, Vector3 player = default, string? pinnedKey = null)
    {
        rows.PrepareCatalogue(session, session.Territory, now);
        board.PrepareClocks(session, now, Noon + now, pinnedKey);
        board.PrepareWorld(rows, player, config.OverlayFeatures, new SpawnConditions(), pinnedKey);
        return board.World;
    }

    private Guid Kill(long now, uint enemy, Vector3 at, uint layout = 5, ushort fate = 0)
    {
        var track = Guid.NewGuid();
        session.BeginScan(now, Vector3.Zero);
        session.Seen(track, enemy, layout, at, at, at, true, fate);
        session.Died(track, enemy, layout, at, at, fate);
        session.EndScan();
        return track;
    }

    /// <summary>For the tests of other parts: how many rows of signs stand in the game.</summary>
    internal static int Count(CollectorSession of, uint zone, long now, PluginConfiguration config)
    {
        of.Territory = zone;
        var board = new HudBoard { Rules = { Settings = HudRulesTests.Everything } };
        var markers = new LiveFieldMarkers();
        markers.PrepareCatalogue(of, zone, now);
        board.PrepareClocks(of, now, Noon + now);
        board.PrepareWorld(markers, Vector3.Zero, config.OverlayFeatures, new SpawnConditions(), null);
        return board.World.Count;
    }

    private static CoveragePoint Point(string key, uint enemy, uint layout, Vector3 at, CoverageStatus status, string condition = "any time") => new()
        { Key = key, BnpcId = enemy, LayoutId = layout, X = at.X, Y = at.Y, Z = at.Z, Status = status, Condition = condition };

    private static string One(HudMark mark) => string.Join("+", mark.Row.Select(i => i.Sign + (i.Text.Length > 0 ? " " + i.Text : "")));

    [Fact]
    public void ALivingEnemyWithoutAKnownPlaceHasTheXAndADeadOneItsClock()
    {
        Kill(1000, 1, new Vector3(9, 0, 0));
        var world = Tick(1500, default, (Guid.NewGuid(), 2, 6, new Vector3(5, 0, 0)));
        Assert.Equal(["Place", "Respawn dead 0:00"], world.Select(One));
        Assert.True(world[1].Clock);

        config.OverlayEnemyMarkers = false; // Then only the clocks are left.
        Assert.Equal(["Respawn dead 0:00"], Prepare(1500).Select(One));
        config.OverlayGameEnabled = false;
        Assert.Empty(Prepare(1500));
    }

    [Fact]
    public void AKnownTimeIsForWhoeverWantsItAnUnknownOneIsAskedOfAll()
    {
        board.Rules.Pack = Good("""{"id":1,"known":{"respawn":41,"when":{}}},{"id":2,"want":[{"kind":"respawn"}]},{"id":3}""");
        Kill(1000, 1, new Vector3(1, 0, 0), 11);
        Kill(1000, 2, new Vector3(20, 0, 0), 12);
        Kill(1000, 3, new Vector3(40, 0, 0), 13); // The list neither knows its time nor asks for it.
        Assert.Equal(["Back Respawn 0:31", "Respawn dead 0:10", "Respawn dead 0:10"], Tick(11_000).Select(One));
        Known(false);
        Assert.Equal(["Respawn dead 0:10"], Prepare(11_000).Select(One));
        board.Rules.Settings = board.Rules.Settings with { RespawnAsked = false };
        Assert.Empty(Prepare(11_000));
        Assert.Empty(board.Dead);
    }

    [Fact]
    public void ADeadEnemyOnlyHasItsClockAndALivingOneNever()
    {
        var at = new Vector3(3, 0, 3);
        session.SetSnapshot(new CoverageSnapshot(Bozja, "", [Point("p", Antlion, 5, at, CoverageStatus.NeverSeen)]));
        board.Rules.Pack = Good("""{"id":11837,"want":[{"kind":"respawn"},{"kind":"drops","have":1,"need":300},{"kind":"night"}]}""");
        Kill(1000, Antlion, at);
        Assert.Equal(["Respawn dead 0:01"], Tick(2000).Select(One));
        Assert.Equal(["Place+Drops 1/300"], Tick(60_000, default, (Guid.NewGuid(), Antlion, 5, at)).Select(One)
            .Select(r => string.Join("+", r.Split('+').Order(StringComparer.Ordinal).Reverse())));
        Assert.Empty(board.Dead);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)] // somebody else's kill
    public void WhoKilledItMakesNoDifferenceToTheClock(byte by)
    {
        board.Rules.Pack = Good("""{"id":1,"known":{"respawn":41,"when":{}}}""");
        session.DefeatLinked(Kill(1000, 1, Vector3.One), by);
        Assert.Equal(["Back Respawn 0:40"], Tick(2000).Select(One));
        Assert.Equal(["Back Respawn now"], Tick(43_000).Select(One));
        Assert.Empty(Tick(102_001));
    }

    [Fact]
    public void TheSameLayoutFarAwayIsAnotherEnemy()
    {
        Kill(1000, 1, new Vector3(10, 0, 0));
        Assert.Equal(2, Tick(50_000, default, (Guid.NewGuid(), 1, 5, new Vector3(10 + PackWatch.SameLayoutYalms + 1, 0, 0))).Count);
        Assert.Equal(["Place"], Tick(60_000, default, (Guid.NewGuid(), 1, 5, new Vector3(20, 0, 0))).Select(One));
    }

    [Fact]
    public void WithoutARowTheClockEndsWhenTheSameKindStandsThereAgain()
    {
        Kill(1000, 1, new Vector3(10, 0, 0), 0);
        Assert.Equal(2, Tick(50_000, default, (Guid.NewGuid(), 1, 0, new Vector3(14, 0, 0))).Count); // Another one, 4 yalms off.
        Assert.Equal(["Place"], Tick(60_000, default, (Guid.NewGuid(), 1, 0, new Vector3(12, 0, 0))).Select(One));
    }

    [Fact]
    public void TheNewestDeathOfAPlaceIsTheOneThatCounts()
    {
        Kill(1000, 1, new Vector3(10, 0, 0));
        Kill(61_000, 1, new Vector3(10, 0, 0));
        Assert.Equal(["Respawn dead 0:09"], Tick(70_000).Select(One));
    }

    [Fact]
    public void AStarKeepsItsClockForHalfAnHour()
    {
        board.Rules.Pack = Good("""{"id":1,"known":{"respawn":1810,"when":{}}}""");
        Kill(1000, 1, Vector3.One);
        for (var minute = 0; minute <= 29; minute++)
            Tick(1000 + minute * 60_000L);
        Assert.Equal(["Back Respawn 1:10"], board.World.Select(One));
        Assert.Equal(["Back Respawn now"], Tick(1000 + 1_815_000).Select(One));
    }

    [Fact]
    public void ANightEnemyKilledAtNoonHasTheMoon()
    {
        board.Rules.Pack = Good("""{"id":1,"known":{"respawn":101,"when":{"hours":[18,6]}}}""");
        Kill(0, 1, Vector3.One);
        Assert.Equal(["Night Respawns at night, 18 min"], Prepare(0).Select(One)); // six Eorzea hours
        Known(false);
        Assert.Empty(Prepare(0));
    }

    [Fact]
    public void AFateEnemyHasNoClock()
    {
        session.ShowEventEnemies = true;
        Kill(1000, 1, Vector3.One, fate: 9);
        Assert.Empty(Tick(1500));
    }

    private Guid HornFoe(ushort fate = 9)
    {
        session.Territory = ForayZones.SouthHorn;
        var track = Guid.NewGuid();
        session.BeginScan(1000, Vector3.Zero);
        session.Seen(track, 1, 2, Vector3.One, Vector3.One, Vector3.One, false, fate);
        session.IdentifyFoe(track, 100, true, 1.25f);
        session.EndScan();
        return track;
    }

    [Fact]
    public void AFateEnemyShowsOnlyKnownElementsEvenWhenTheListAsksForMore()
    {
        var track = HornFoe();
        board.Rules.WeaknessOf = _ => 1;
        board.Rules.Pack = Good("""{"id":1,"known":{"weak":["wind"]},"want":[{"kind":"weakness"},{"kind":"night"},{"kind":"drops"}]}""", session.Territory);
        Assert.True(session.Hides(session.Live[track]));
        var mark = Assert.Single(Prepare(1000));
        Assert.Equal(1.25f, mark.Up); // The middle of its body.
        Assert.Equal("Fire+Wind", One(mark));
        Assert.Equal(["Weak to fire.", "Weak to wind."], mark.Row.Select(i => i.Words));
    }

    [Fact]
    public void AHiddenFateShowsNeitherAnInferredWeaknessNorAFlash()
    {
        var track = HornFoe();
        board.Rules.WeaknessOf = _ => 0;
        board.Rules.WeaknessElsewhere = (_, _) => 4;
        board.Rules.Pack = Good("""{"id":1,"want":[{"kind":"weakness"}]}""", session.Territory);
        Assert.Empty(Prepare(1000));
        Assert.NotNull(session.Evidence(new Observation
        {
            Kind = ObservationKind.EnemyAppeared, TerritoryId = session.Territory, MapId = 1, GameId = 1, LayoutId = 2,
            EnemyTrackId = track, HomePosition = [1, 1, 1], SeenSpawning = true
        }));
        board.Rules.WeaknessOf = _ => 2;
        Assert.Equal("Ice", One(Assert.Single(Prepare(1500))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NotShownHidesEvenAKnownWeakness(bool show)
    {
        session.ShowEventEnemies = show;
        session.SetSnapshot(new CoverageSnapshot(ForayZones.SouthHorn, "", [], notShown: new HashSet<uint> { 1 }));
        HornFoe();
        board.Rules.WeaknessOf = _ => 1;
        Assert.Empty(Prepare(1000));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFieldEnemyAndAnEnabledFateKeepTheirPlaceAndWeakness(bool fate)
    {
        session.ShowEventEnemies = fate;
        HornFoe(fate ? (ushort)9 : (ushort)0);
        board.Rules.WeaknessOf = _ => 4;
        Assert.Equal("Place+Lightning", One(Assert.Single(Prepare(1000))));
    }

    [Fact]
    public void EventWeaknessFollowsTheSameSwitchesDistanceAndScanAsAFieldSign()
    {
        HornFoe();
        board.Rules.WeaknessOf = _ => 1;
        config.HudKnown = false;
        board.Rules.Settings = config.Hud;
        Assert.Empty(Prepare(1000));
        config.HudKnown = true;
        config.OverlayWeaknessKnown = false;
        board.Rules.Settings = config.Hud;
        Assert.Empty(Prepare(1000));
        config.OverlayWeaknessKnown = true;
        config.HudCollect = false;
        board.Rules.Settings = config.Hud;
        config.OverlayEnemyMarkers = false;
        Assert.Empty(Prepare(1000));
        config.OverlayEnemyMarkers = true;
        config.OverlayDisplayYalms = 50;
        Assert.Empty(Prepare(1000, new Vector3(52, 1, 1)));
        Assert.Equal("Fire", One(Assert.Single(Prepare(1000, new Vector3(51, 1, 1)))));
        Assert.Empty(Prepare(3000));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEngagementOnlyInEventsShowsItsListedWeaknessWithoutAFateId(bool matched)
    {
        var point = new CoveragePoint { Key = "e", BnpcId = 1, LayoutId = matched ? 2u : 3u, X = 80, Event = true };
        session.SetSnapshot(new CoverageSnapshot(ForayZones.SouthHorn, "", [point]));
        var track = HornFoe(0);
        Assert.Equal(matched, session.Live[track].Match.Point != null);
        board.Rules.WeaknessOf = _ => 0;
        board.Rules.Pack = Good("""{"id":1,"known":{"weak":["ice"],"respawn":41},"want":[{"kind":"night"}]}""", session.Territory);
        Assert.Equal("Ice", One(Assert.Single(Prepare(1000))));
        session.Died(track, 1, 2, Vector3.One, Vector3.One, 0);
        Assert.Empty(Prepare(1500));
    }

    [Fact]
    public void TheTickStandsForThreeSeconds()
    {
        var track = Guid.NewGuid();
        Tick(1000, default, (track, 1, 2, Vector3.One));
        session.Evidence(new Observation
        {
            Kind = ObservationKind.EnemyAppeared, TerritoryId = Bozja, MapId = 606, GameId = 1, LayoutId = 2,
            EnemyTrackId = track, HomePosition = [1, 1, 1], SeenSpawning = true
        });
        Assert.Equal(["Done"], Prepare(1000).Select(One));
        Assert.Empty(Tick(1000 + OverlayRates.ConfirmFlashMs, default, (track, 1, 2, Vector3.One)));
    }

    [Fact]
    public void AWeaknessJustReadIsTickedThenGoneWithTheHelpOff()
    {
        byte book = 0;
        session.Territory = ForayZones.SouthHorn;
        board.Rules.WeaknessOf = _ => book;
        board.Rules.Pack = Good("""{"id":1,"want":[{"kind":"weakness"}]}""", ForayZones.SouthHorn);
        board.Rules.Settings = new HudSettings(false, false, true, false, false, false, false);
        var track = Guid.NewGuid();
        void Scan(long now)
        {
            session.BeginScan(now, Vector3.Zero);
            session.Seen(track, 1, 2, Vector3.One, Vector3.One, Vector3.One, false, 0);
            session.LiveValues.First().NameId = 100;
            session.LiveValues.First().Foe = true;
            session.EndScan();
        }

        Scan(1000);
        Assert.Equal(["Weakness"], Prepare(1000).Select(One));
        book = 2;
        Assert.Equal(["Done"], Prepare(1500).Select(One));
        Scan(6000);
        Assert.Empty(Prepare(6000));
        Known(true);
        Assert.Contains("Ice", One(Assert.Single(Prepare(6000))));
    }

    [Fact]
    public void APlaceTheListAsksForHasItsWords()
    {
        board.Rules.Pack = Good("", rest: ""","places":[{"x":5,"y":0,"z":0,"kind":"night"},{"x":45,"y":0,"z":0,"kind":"night"}]""");
        Assert.Equal(["Asked kill at night"], Tick(1000).Select(One)); // Beyond 40 yalms its words don't show, so neither does the sign.
        Known(false);
        Assert.Single(Prepare(1000));
    }

    [Fact]
    public void OnTheMapEachPlaceHasItsMostImportantSignAndTheRestInTheHover()
    {
        var missing = Point("m", Antlion, 5, Vector3.One, CoverageStatus.NeverSeen);
        var known = Point("k", Antlion, 6, Vector3.UnitX, CoverageStatus.Confirmed);
        var done = Point("d", 7, 7, Vector3.UnitZ, CoverageStatus.Confirmed);
        session.SetSnapshot(new CoverageSnapshot(Bozja, "", [missing, known, done]));
        board.Rules.Pack = Good("""{"id":11837,"known":{"respawn":41,"when":{}},"want":[{"kind":"drops","have":118,"need":300}]}""");
        Prepare(0);
        board.Rules.NowMs = board.Rules.Pack.AsOfMs;

        var items = board.AtPlace(missing, CoverageStatus.NeverSeen, true);
        Assert.Equal((HudSign.Drops, "118/300"), (HudBoard.Top(items).Sign, HudBoard.Top(items).Text));
        Assert.Equal(["More kills for drop statistics: 118/300.", "Spawn not known. " + PlaceWords.Do(CoverageStatus.NeverSeen, false), "Respawns 0:41 after it dies."],
            board.Lines(missing, items));
        Assert.Equal("drops 118/300, spawn", HudBoard.Short(items));
        Assert.True(board.Lacks(known) && board.Asks(known));
        Assert.False(board.Lacks(done) || board.Asks(done));
        Assert.Equal(HudSign.None, HudBoard.Top(board.AtPlace(done, CoverageStatus.Confirmed, false)).Sign);
        Assert.Equal(("Nothing missing here.", HudSign.None), HudBoard.Missing(board.AtPlace(done, CoverageStatus.Confirmed, false)));
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn)]
    [InlineData(ForayZones.EurekaPagos)]
    public void TheMapHasNoCountsInTheHornsAndInEureka(uint zone)
    {
        var point = Point("k", 1, 6, Vector3.UnitX, CoverageStatus.Confirmed);
        session.Territory = zone;
        session.SetSnapshot(new CoverageSnapshot(zone, "", [point]));
        board.Rules.Pack = Good("""{"id":1,"want":[{"kind":"drops","have":118,"need":300}]}""", zone);
        Prepare(0);
        Assert.False(board.Lacks(point));
    }

    [Fact]
    public void WithTheHelpOffNothingKnownIsOnTheMapInTheListOrInThePackHelper()
    {
        var at = Vector3.One;
        var point = Point("k", Antlion, 5, at, CoverageStatus.Confirmed, "night");
        session.SetSnapshot(new CoverageSnapshot(Bozja, "", [point]));
        board.Rules.Pack = Good("""{"id":11837,"known":{"respawn":41,"when":{"hours":[18,6]}}}""");
        Kill(1000, Antlion, at);
        Prepare(1000);
        Assert.Equal(HudSign.Night, HudBoard.Top(board.AtPlace(point, CoverageStatus.Confirmed, false)).Sign);
        Assert.Equal(3, board.Lines(point, board.AtPlace(point, CoverageStatus.Confirmed, false)).Count());

        Known(false);
        Prepare(1000);
        var items = board.AtPlace(point, CoverageStatus.Confirmed, false);
        Assert.Empty(items.Where(i => i.Sign != HudSign.None));
        Assert.Empty(board.Lines(point, items).Where(l => l.Length > 0));
        Assert.False(board.Lacks(point));
        Assert.Equal(PackWatch.NotTold, board.NextBack([], 1000));
    }

    [Fact]
    public void ThePackHelperTellsTheFirstOneThatCanComeBack()
    {
        board.Rules.Pack = Good("""{"id":1,"known":{"respawn":41,"when":{}}},{"id":2,"known":{"respawn":30,"when":{"hours":[18,6]}}}""");
        Prepare(0);
        PackPoint Killed(uint enemy) => new() { Key = "k", BnpcId = enemy, DiedAtMs = 0, Condition = "any time" };
        Assert.Equal(31, board.NextBack([Killed(1), Killed(2)], 10_000)); // The night one can't: it is noon.
        Assert.Equal(-1, board.NextBack([Killed(2)], 10_000));
    }

    [Fact]
    public void AKnownPlaceIsOnTheMapOnlyWhenItLacksSomethingOrHasAClock()
    {
        session.SetSnapshot(new CoverageSnapshot(Bozja, "", [
            Point("done", 1, 5, Vector3.One, CoverageStatus.Confirmed), Point("drops", 2, 6, Vector3.One, CoverageStatus.Confirmed),
            Point("night", 3, 7, Vector3.One, CoverageStatus.Confirmed, "night"), Point("dead", 4, 8, Vector3.One, CoverageStatus.Confirmed, "night"),
            Point("new", 5, 9, Vector3.One, CoverageStatus.NeverSeen)]));
        var conditions = new SpawnConditions();
        conditions.Refresh("Fair Skies", false, [], 12);
        var points = new MapPoint[20];
        string Map(bool confirmed = false, bool neverSeen = true, bool upNow = true, bool pendingOnly = false) => string.Join(",", points
            .Take(MapPoint.Prepare(true, session, new MapFilter(confirmed, true, true, neverSeen, upNow, pendingOnly), null, Vector3.Zero,
                new() { ["dead"] = "" }, conditions, points, lacks: p => p.Key is "drops" or "night" or "dead"))
            .Select(p => p.Point!.Key).Order(StringComparer.Ordinal));
        Assert.Equal("dead,drops,new", Map());
        Assert.Equal("dead,drops,new,night", Map(upNow: false));
        Assert.Equal("dead,drops", Map(neverSeen: false));
        Assert.Equal("dead,done,drops,new", Map(confirmed: true));
        Assert.Equal("dead", Map(pendingOnly: true));
    }

    [Fact]
    public void TheMapHasTheQuestionMarkOfAnEnemyOnceAtTheNearestPlaceThatIsUp()
    {
        session.Territory = ForayZones.SouthHorn;
        board.Rules.WeaknessOf = _ => 0;
        board.Rules.Pack = Good("""{"id":1,"nameId":100,"known":{},"want":[{"kind":"weakness"}]},{"id":2,"nameId":100,"known":{},"want":[{"kind":"weakness"}]},{"id":3,"nameId":300,"known":{},"want":[{"kind":"weakness"}]}""",
            ForayZones.SouthHorn);
        Prepare(1000);
        MapPoint At(string key, uint enemy, float distance, bool notUp = false, CoverageStatus status = CoverageStatus.Confirmed) =>
            new(Point(key, enemy, 1, Vector3.One, status), status, false, false, false, distance, NotUp: notUp);
        MapPoint[] points = [At("far", 1, 50, status: CoverageStatus.NeverSeen), At("not up", 2, 5, true), At("near", 2, 20), At("other", 3, 90, true)];
        var items = points.Select(p => board.AtPlace(p.Point!, p.Status, p.Status == CoverageStatus.NeverSeen).ToArray()).ToArray();
        var places = new HashSet<int>();
        board.LibraPlaces(points, items, places);
        Assert.Equal([HudSign.Weakness, HudSign.None, HudSign.Weakness, HudSign.Weakness],
            points.Select((_, i) => HudBoard.Top(items[i], places.Contains(i)).Sign));
        Assert.Contains("Libra", string.Join(" ", board.Lines(points[0].Point!, items[0])));
    }
}
