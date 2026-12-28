using System;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using Xunit.Abstractions;

namespace XivForays.Plugin.Tests;

public class TetherTests(ITestOutputHelper output)
{
    private const ulong Me = 0x1000, Friend = 0x1001, Stranger = 0x1002;
    private const uint Bnpc = 500;

    private static OverlayEnemy Enemy(float x = 0, float z = 0, CoverageStatus status = CoverageStatus.Confirmed,
        MatchKind kind = MatchKind.Layout, ushort fate = 0, uint bnpc = Bnpc, bool fateRow = false, bool area = false,
        bool heightKnown = true, bool placed = true, byte level = 0, Vector3? home = null) => new()
    {
        TrackId = Guid.NewGuid(), BnpcId = bnpc, FateId = fate, Level = level, Home = home,
        Match = placed
            ? new PointMatch(new CoveragePoint
            {
                Key = "p", BnpcId = bnpc, X = x, Y = 7, Z = z, Status = status, Event = fateRow, Area = area,
                HeightKnown = heightKnown
            }, kind)
            : PointMatch.NoMatch(kind)
    };

    private static Tether In(uint zone = ForayZones.EurekaPagos, uint map = 0)
    {
        var tether = new Tether();
        tether.Reset(zone, map == 0 ? MapOf(zone) : map);
        tether.InParty(Me);
        tether.InParty(Friend);
        return tether;
    }

    // The field map of a zone, found by the plugin's own rule.
    private static uint MapOf(uint zone) =>
        Enumerable.Range(1, 2000).Select(i => (uint)i).First(m => OverlayZones.IsSupportedFieldMap(zone, m));

    private static void Offer(Tether tether, ulong id, float x, ulong target = Me, bool dead = false, float y = 0,
        uint bnpc = Bnpc) => tether.Offer(id, bnpc, new Vector3(x, y, 0), target, dead);

    [Fact]
    public void The_distance_is_flat_from_the_spawn_place()
    {
        var tether = In();
        tether.Know(1, Enemy(10, 20));
        tether.BeginFrame();
        tether.Offer(1, Bnpc, new Vector3(40, 500, 60), Me, false);
        var line = Assert.Single(tether.Lines.ToArray());
        Assert.Equal(50f, line.Distance, 3);
        Assert.Equal(new Vector3(10, 7, 20), line.Spawn);
        Assert.Equal("50 / 150", tether.Text(line.Distance, line.Limit));
    }

    [Fact]
    public void A_place_without_a_sure_height_is_drawn_at_the_enemy()
    {
        var tether = In();
        tether.Know(1, Enemy(heightKnown: false));
        tether.BeginFrame();
        Offer(tether, 1, 30, y: 12);
        Assert.Equal(12f, tether.Lines[0].Spawn.Y);
    }

    [Theory]
    [InlineData(ForayZones.EurekaAnemos, 69.9f, (int)TetherState.Fine)]
    [InlineData(ForayZones.EurekaAnemos, 70, (int)TetherState.Close)]
    [InlineData(ForayZones.EurekaAnemos, 74.9f, (int)TetherState.Close)]
    [InlineData(ForayZones.EurekaAnemos, 75, (int)TetherState.AboutToReset)]
    [InlineData(ForayZones.EurekaPagos, 0, (int)TetherState.Fine)]
    [InlineData(ForayZones.EurekaPagos, 104.9f, (int)TetherState.Fine)]
    [InlineData(ForayZones.EurekaPagos, 105, (int)TetherState.Close)]
    [InlineData(ForayZones.EurekaPagos, 119.9f, (int)TetherState.Close)]
    [InlineData(ForayZones.EurekaPagos, 120, (int)TetherState.AboutToReset)]
    [InlineData(ForayZones.EurekaPagos, 170, (int)TetherState.AboutToReset)]
    public void Colours_change_at_the_edges(uint zone, float distance, int state) =>
        Assert.Equal((TetherState)state, Tether.StateOf(distance, TetherLimits.Of(zone, Bnpc)));

    [Theory]
    [InlineData(ForayZones.EurekaAnemos, 500u, 100, 70, 75, true)]
    [InlineData(ForayZones.EurekaPagos, 500u, 150, 105, 120, true)]
    [InlineData(ForayZones.EurekaPyros, 500u, 150, 105, 120, true)]
    [InlineData(ForayZones.EurekaHydatos, 500u, 150, 105, 120, true)]
    [InlineData(ForayZones.BozjanSouthernFront, 11803u, 150, 105, 120, true)] // field
    [InlineData(ForayZones.BozjanSouthernFront, 11816u, 150, 105, 120, true)] // night
    [InlineData(ForayZones.Zadnor, 12917u, 150, 105, 120, true)]
    [InlineData(ForayZones.Zadnor, 12928u, 150, 105, 120, true)]
    [InlineData(ForayZones.BozjanSouthernFront, 11799u, 200, 140, 160, false)] // 4th Legion
    [InlineData(ForayZones.Zadnor, 12916u, 200, 140, 160, false)]
    [InlineData(ForayZones.SouthHorn, 500u, 0, 0, 0, false)] // no level
    [InlineData(ForayZones.NorthHorn, 500u, 0, 0, 0, false)]
    [InlineData(ForayZones.BozjanSouthernFront, 11815u, 0, 0, 0, false)] // a sprite: a group we don't know
    [InlineData(ForayZones.Zadnor, 500u, 0, 0, 0, false)]
    [InlineData(ForayZones.DelubrumReginae, 500u, 0, 0, 0, false)]
    [InlineData(ForayZones.DelubrumReginaeSavage, 500u, 0, 0, 0, false)]
    [InlineData(ForayZones.Gangos, 500u, 0, 0, 0, false)]
    [InlineData(135u, 500u, 0, 0, 0, false)]
    public void The_table_of_limits(uint zone, uint bnpc, float limit, float close, float about, bool shown) =>
        Assert.Equal(new TetherRule(limit, close, about, shown), TetherLimits.Of(zone, bnpc));

    [Theory]
    [InlineData(ForayZones.BozjanSouthernFront, 11799u)]
    [InlineData(ForayZones.BozjanSouthernFront, 11815u)]
    public void A_group_that_is_not_shown_has_no_line(uint zone, uint bnpc)
    {
        var tether = In(zone);
        tether.Know(1, Enemy(bnpc: bnpc));
        tether.BeginFrame();
        Offer(tether, 1, 130, bnpc: bnpc);
        Assert.Empty(tether.Lines.ToArray());
    }

    private static float World(float map) => (map - 1 - 20.5f) * 2048 / 41;

    [Theory]
    [InlineData(ForayZones.SouthHorn, 1, 50, 30, 38)]
    [InlineData(ForayZones.SouthHorn, 2, 50, 30, 38)]
    [InlineData(ForayZones.SouthHorn, 3, 150, 105, 120)]
    [InlineData(ForayZones.SouthHorn, 28, 150, 105, 120)]
    [InlineData(ForayZones.NorthHorn, 22, 150, 105, 120)]
    [InlineData(ForayZones.NorthHorn, 23, 150, 105, 120)]
    [InlineData(ForayZones.NorthHorn, 40, 150, 105, 120)]
    public void The_horns_go_by_the_knowledge_level(uint zone, int level, float limit, float close, float about)
    {
        Assert.Equal(new TetherRule(limit, close, about, true), TetherLimits.Of(zone, Bnpc, (byte)level));
        var tether = In(zone);
        tether.Know(1, Enemy(level: (byte)level));
        tether.BeginFrame();
        Offer(tether, 1, about);
        var line = Assert.Single(tether.Lines.ToArray());
        Assert.Equal(limit, line.Limit);
        Assert.Equal(TetherState.AboutToReset, line.State);
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn, 0)]
    [InlineData(ForayZones.NorthHorn, 0)]
    [InlineData(ForayZones.NorthHorn, 20)]
    [InlineData(ForayZones.NorthHorn, 21)]
    public void A_horn_level_without_a_figure_has_no_line(uint zone, int level)
    {
        var tether = In(zone);
        tether.Know(1, Enemy(level: (byte)level));
        tether.BeginFrame();
        Offer(tether, 1, 10);
        Assert.Empty(tether.Lines.ToArray());
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn, 500u, 31.1f, 35.5f, false)]
    [InlineData(ForayZones.SouthHorn, 500u, 34.3f, 37.9f, false)]
    [InlineData(ForayZones.SouthHorn, 17881u, 31.7f, 37.5f, false)]
    [InlineData(ForayZones.SouthHorn, 500u, 30.9f, 36.5f, true)]
    [InlineData(ForayZones.SouthHorn, 500u, 34.5f, 36.5f, true)]
    [InlineData(ForayZones.SouthHorn, 500u, 32.5f, 35.3f, true)]
    [InlineData(ForayZones.SouthHorn, 500u, 32.5f, 38.1f, true)]
    [InlineData(ForayZones.SouthHorn, 17857u, 36.5f, 7.7f, true)]
    [InlineData(ForayZones.NorthHorn, 20009u, 7.1f, 18.3f, false)]
    [InlineData(ForayZones.NorthHorn, 20009u, 13.2f, 13.9f, true)]
    [InlineData(ForayZones.NorthHorn, 500u, 7.1f, 18.3f, true)]
    [InlineData(ForayZones.NorthHorn, 500u, 32.5f, 36.5f, true)] // the box is South Horn's
    public void The_horn_places_that_turn_back_sooner(uint zone, uint bnpc, float mapX, float mapY, bool shown)
    {
        var tether = In(zone);
        tether.Know(1, Enemy(World(mapX), World(mapY), bnpc: bnpc, level: 25));
        tether.BeginFrame();
        tether.Offer(1, bnpc, new Vector3(World(mapX) + 60, 0, World(mapY)), Me, false);
        Assert.Equal(shown ? 1 : 0, tether.Lines.Length);
    }

    [Fact]
    public void The_home_of_an_enemy_counts_for_those_places_too()
    {
        var tether = In(ForayZones.SouthHorn);
        tether.Know(1, Enemy(level: 1, home: new Vector3(World(32), 0, World(36))));
        tether.BeginFrame();
        Offer(tether, 1, 10);
        Assert.Empty(tether.Lines.ToArray());
    }

    [Fact]
    public void A_level_1_horn_enemy_without_a_file_place_takes_the_home_the_game_gives()
    {
        var home = new Vector3(100, 3, 200);
        var tether = In(ForayZones.SouthHorn);
        tether.Know(1, Enemy(placed: false, kind: MatchKind.None, level: 1, home: home), homeAllowed: true);
        tether.BeginFrame();
        tether.Offer(1, Bnpc, new Vector3(140, 9, 200), Me, false);
        var line = Assert.Single(tether.Lines.ToArray());
        Assert.Equal(home, line.Spawn);
        Assert.Equal(40f, line.Distance, 3);
        Assert.Equal(50f, line.Limit);
    }

    [Fact]
    public void The_home_is_not_taken_when_it_cannot_be_trusted()
    {
        OverlayEnemy Unplaced(Vector3? home = null, bool inFight = false, ushort fate = 0)
        {
            var enemy = Enemy(placed: false, kind: MatchKind.None, level: 1, fate: fate, home: home);
            enemy.HomeReadInFight = inFight;
            return enemy;
        }

        var at = new Vector3(100, 0, 200);
        var tether = In(ForayZones.SouthHorn);
        tether.Know(1, Unplaced(), homeAllowed: true);                  // the game gives none
        tether.Know(2, Unplaced(at, inFight: true), homeAllowed: true); // read in a fight
        tether.Know(3, Unplaced(at, fate: 7), homeAllowed: true);
        tether.Know(4, Unplaced(at));                                   // no list, or events only
        tether.Know(5, Unplaced(new Vector3(World(32), 0, World(36))), homeAllowed: true);
        var eureka = In();
        eureka.Know(1, Unplaced(at), homeAllowed: true);
        tether.BeginFrame();
        eureka.BeginFrame();
        for (ulong i = 1; i <= 5; i++)
            Offer(tether, i, 120);
        Offer(eureka, 1, 120);
        Assert.Empty(tether.Lines.ToArray());
        Assert.Empty(eureka.Lines.ToArray());
    }

    [Theory]
    [InlineData(19976u, 20, 50, 30, 38)]
    [InlineData(20035u, 20, 50, 30, 38)]
    [InlineData(20080u, 21, 50, 30, 38)]
    [InlineData(19977u, 21, 150, 105, 120)]
    [InlineData(19978u, 21, 150, 105, 120)]
    [InlineData(20081u, 22, 150, 105, 120)]
    [InlineData(19979u, 22, 150, 105, 120)]
    [InlineData(19981u, 22, 150, 105, 120)]
    public void The_first_north_horn_enemies_go_by_their_kind(uint bnpc, int level, float limit, float close, float about) =>
        Assert.Equal(new TetherRule(limit, close, about, true), TetherLimits.Of(ForayZones.NorthHorn, bnpc, (byte)level));

    [Fact]
    public void The_weapon_has_no_figure_yet() =>
        Assert.False(TetherLimits.Of(ForayZones.NorthHorn, 19980, 20).Shown);

    private static CoveragePoint Row(string key, float x, float z = 0, uint layout = 0, uint bnpc = Bnpc, bool fate = false,
        CoverageStatus status = CoverageStatus.ToConfirm) => new()
    {
        Key = key, BnpcId = bnpc, LayoutId = layout, X = x, Y = 7, Z = z, Status = status, Event = fate, HeightKnown = true
    };

    private static CoverageSnapshot File(params CoveragePoint[] rows) => new(ForayZones.SouthHorn, "", rows);

    // An enemy first seen while it is dragged: its home is where it was first read, in the fight.
    private static OverlayEnemy Dragged(float x, uint layout = 0, Vector3? home = null, float z = 0)
    {
        var enemy = new OverlayEnemy
        {
            TrackId = Guid.NewGuid(), BnpcId = Bnpc, LayoutId = layout, Level = 5, InCombat = true,
            Home = home ?? new Vector3(x, 0, z), HomeReadInFight = true, Position = new Vector3(x, 0, z),
            Match = PointMatch.NoMatch()
        };
        return enemy;
    }

    private static TetherLine[] Lines(Tether tether, float x, ulong id = 1)
    {
        tether.BeginFrame();
        Offer(tether, id, x);
        return tether.Lines.ToArray();
    }

    [Fact]
    public void A_dragged_enemy_whose_layout_is_listed_has_its_sure_place()
    {
        var file = File(Row("a", 0, layout: 9), Row("b", 60, layout: 10));
        var enemy = Dragged(100, layout: 9);
        enemy.Match = CoverageMatcher.Match(file, Bnpc, 9, enemy.Home!.Value.X, 0);
        var tether = In(ForayZones.SouthHorn);
        tether.Know(1, enemy, true, file, [enemy]);
        var line = Assert.Single(Lines(tether, 100));
        Assert.Equal((100f, TetherMark.Seen), (line.Distance, line.Mark));
    }

    [Fact]
    public void A_place_seen_before_is_kept_when_the_enemy_leaves_view_and_returns_in_a_fight()
    {
        var tether = In(ForayZones.SouthHorn);
        var calm = Enemy(placed: false, kind: MatchKind.None, level: 5, home: new Vector3(10, 0, 0));
        tether.Know(1, calm, homeAllowed: true);
        tether.Reset(ForayZones.SouthHorn, MapOf(ForayZones.SouthHorn)); // the next half second, without it
        tether.InParty(Me);
        tether.Know(1, Dragged(100), homeAllowed: true);
        var line = Assert.Single(Lines(tether, 100));
        Assert.Equal((90f, TetherMark.Seen), (line.Distance, line.Mark));
    }

    [Fact]
    public void Another_enemy_under_the_same_id_does_not_get_the_old_place()
    {
        var tether = In(ForayZones.SouthHorn);
        tether.Know(1, Enemy(level: 5));
        tether.Know(1, Dragged(100, layout: 77), homeAllowed: true);
        Assert.Empty(Lines(tether, 100));
    }

    [Fact]
    public void The_only_place_it_can_have_come_from_is_marked_as_worked_out()
    {
        var file = File(Row("a", 0), Row("b", 400), Row("e", 20, fate: true), Row("o", 90, bnpc: Bnpc + 1));
        var tether = In(ForayZones.SouthHorn);
        tether.Know(1, Dragged(100), true, file);
        var line = Assert.Single(Lines(tether, 100));
        Assert.Equal((100f, TetherMark.WorkedOut), (line.Distance, line.Mark));
        Assert.Equal("100 / 150 ?", tether.Text(line.Distance, line.Limit, line.Mark));
    }

    [Fact]
    public void Several_places_give_no_line_and_neither_does_one_beyond_the_limit()
    {
        var tether = In(ForayZones.SouthHorn);
        tether.Know(1, Dragged(100), true, File(Row("a", 0), Row("b", 120)));
        tether.Know(2, Dragged(151), true, File(Row("a", 0)));
        Assert.Empty(Lines(tether, 100));
        Assert.Empty(Lines(tether, 151, 2));
    }

    [Fact]
    public void A_place_another_one_of_its_kind_stands_on_is_not_it()
    {
        var file = File(Row("a", 0), Row("b", 120));
        var other = Dragged(121);
        other.InCombat = false;
        var enemy = Dragged(100);
        var tether = In(ForayZones.SouthHorn);
        tether.Know(1, enemy, true, file, [enemy, other]);
        Assert.Equal(100f, Assert.Single(Lines(tether, 100)).Distance);

        // And a worked-out place goes when somebody turns out to stand on it.
        var there = Dragged(2);
        there.InCombat = false;
        tether.Know(1, enemy, true, file, [enemy, there]);
        Assert.Empty(Lines(tether, 100));
    }

    [Fact]
    public void A_spot_of_another_layout_is_never_it_and_a_listed_layout_holds_it_to_its_spots()
    {
        var tether = In(ForayZones.SouthHorn);
        tether.Know(1, Dragged(100, layout: 9), true, File(Row("a", 0, layout: 8)));
        Assert.Empty(Lines(tether, 100));
        tether.Know(2, Dragged(100, layout: 9), true,
            File(Row("a", 0, layout: 9), Row("b", 900, layout: 9), Row("c", 90, layout: 8)));
        Assert.Equal(100f, Assert.Single(Lines(tether, 100, 2)).Distance);
    }

    [Fact]
    public void A_calm_enemy_gets_no_worked_out_place()
    {
        var enemy = Dragged(100);
        enemy.InCombat = false;
        var tether = In(ForayZones.SouthHorn);
        tether.Know(1, enemy, true, File(Row("a", 0)));
        Assert.Empty(Lines(tether, 100));
    }

    [Fact]
    public void A_home_several_enemies_share_or_far_from_every_known_place_is_not_used()
    {
        var home = new Vector3(500, 0, 0);
        var one = Enemy(level: 5, placed: false, kind: MatchKind.None, home: home);
        var two = Dragged(500, home: home);
        var tether = In(ForayZones.SouthHorn);
        tether.Know(1, one, true, null, [one, two]);
        tether.Know(2, one, true, File(Row("a", 0)), [one]);
        Assert.Empty(Lines(tether, 510));
        Assert.Empty(Lines(tether, 510, 2));
        tether.Know(3, one, true, File(Row("a", 400)), [one]);
        Assert.Equal(10f, Assert.Single(Lines(tether, 510, 3)).Distance);
    }

    [Fact]
    public void A_match_by_position_from_a_home_read_in_a_fight_is_not_taken()
    {
        var enemy = Dragged(100);
        enemy.Match = new PointMatch(Row("a", 100), MatchKind.Position);
        var tether = In(ForayZones.SouthHorn);
        tether.Know(1, enemy, true);
        Assert.Empty(Lines(tether, 110));
    }

    [Theory]
    [InlineData((int)CoverageStatus.WalkPast, false)]
    [InlineData((int)CoverageStatus.Confirmed, true)]
    public void A_walkers_place_is_marked_as_about(int status, bool workedOut)
    {
        var enemy = Enemy(level: 5);
        enemy.Match = new PointMatch(new CoveragePoint
        {
            Key = "w", BnpcId = Bnpc, Status = (CoverageStatus)status, WorkedOut = workedOut
        }, MatchKind.Layout);
        var tether = In(ForayZones.SouthHorn);
        tether.Know(1, enemy);
        var line = Assert.Single(Lines(tether, 40));
        Assert.Equal(TetherMark.About, line.Mark);
        Assert.Equal("~40 / 150", tether.Text(line.Distance, line.Limit, line.Mark));
    }

    [Fact]
    public void Horn_event_enemies_have_no_line()
    {
        var tether = In(ForayZones.SouthHorn);
        tether.Know(1, Enemy(level: 5, fate: 7));
        tether.Know(2, Enemy(level: 5, fateRow: true));
        tether.BeginFrame();
        Offer(tether, 1, 10);
        Offer(tether, 2, 10);
        Assert.Empty(tether.Lines.ToArray());
    }

    [Fact]
    public void The_line_goes_when_the_enemy_lets_go()
    {
        var tether = In();
        tether.Know(1, Enemy());
        tether.BeginFrame();
        Offer(tether, 1, 60);
        Assert.Single(tether.Lines.ToArray());
        tether.BeginFrame();
        Offer(tether, 1, 60, target: 0); // its player fell and nobody else is on its list
        Assert.Empty(tether.Lines.ToArray());
    }

    [Fact]
    public void Only_enemies_that_go_for_the_player_or_the_party()
    {
        var tether = In();
        for (ulong i = 1; i <= 4; i++)
            tether.Know(i, Enemy());
        tether.BeginFrame();
        Offer(tether, 1, 10, target: 0);
        Offer(tether, 2, 20, target: Stranger);
        Offer(tether, 3, 30, target: Me);
        Offer(tether, 4, 40, target: Friend);
        Assert.Equal(new[] { 40f, 30f }, tether.Lines.ToArray().Select(l => l.Distance));
    }

    [Fact]
    public void A_dead_enemy_has_no_line_and_neither_has_another_one_in_its_slot()
    {
        var tether = In();
        tether.Know(1, Enemy());
        tether.BeginFrame();
        Offer(tether, 1, 10, dead: true);
        Offer(tether, 1, 10, bnpc: Bnpc + 1);
        Assert.Empty(tether.Lines.ToArray());
    }

    [Fact]
    public void An_unknown_or_unsure_place_has_no_line()
    {
        var unsure = new[]
        {
            Enemy(placed: false, kind: MatchKind.None), Enemy(placed: false, kind: MatchKind.NewSpot),
            Enemy(status: CoverageStatus.NeverSeen),
            Enemy(status: CoverageStatus.Unknown), Enemy(area: true), Enemy(fate: 5), Enemy(fateRow: true)
        };
        foreach (var enemy in unsure)
        {
            var tether = In();
            tether.Know(1, enemy);
            tether.BeginFrame();
            Offer(tether, 1, 10);
            Assert.Empty(tether.Lines.ToArray());
        }

        var known = In();
        known.Know(1, Enemy(status: CoverageStatus.ToConfirm, kind: MatchKind.Position));
        known.BeginFrame();
        Offer(known, 1, 10);
        Assert.Single(known.Lines.ToArray());
    }

    [Fact]
    public void Nothing_in_a_raid_or_outside_the_field_zones()
    {
        var places = new (uint Zone, uint Map)[]
        {
            (ForayZones.DelubrumReginae, 1), (ForayZones.BozjanSouthernFront, 616), (ForayZones.Zadnor, 673),
            (ForayZones.EurekaHydatos, 520), (ForayZones.SouthHorn, 1), (135, 16)
        };
        foreach (var (zone, map) in places)
        {
            var tether = In(zone, map);
            tether.Know(1, Enemy());
            tether.BeginFrame();
            Offer(tether, 1, 10);
            Assert.Empty(tether.Lines.ToArray());
        }
    }

    [Fact]
    public void A_zone_change_forgets_places_and_party()
    {
        var tether = In();
        tether.Know(1, Enemy());
        tether.BeginFrame();
        Offer(tether, 1, 10);
        Assert.Single(tether.Lines.ToArray());

        tether.Reset(ForayZones.EurekaPyros, MapOf(ForayZones.EurekaPyros));
        Assert.Empty(tether.Lines.ToArray());
        tether.BeginFrame();
        Offer(tether, 1, 10);
        Assert.Empty(tether.Lines.ToArray());
        tether.Know(1, Enemy());
        Offer(tether, 1, 10);
        Assert.Empty(tether.Lines.ToArray()); // the party is read again too
    }

    [Fact]
    public void The_five_with_the_fewest_yalms_left()
    {
        var tether = In();
        for (ulong i = 1; i <= 12; i++)
            tether.Know(i, Enemy());
        tether.BeginFrame();
        foreach (var i in new ulong[] { 3, 9, 1, 11, 5, 7, 2, 12, 10, 4, 8, 6 })
            Offer(tether, i, i * 10);
        Assert.Equal(new[] { 120f, 110f, 100f, 90f, 80f }, tether.Lines.ToArray().Select(l => l.Distance));
        Assert.Equal(new[] { 30f, 40f, 50f, 60f, 70f }, tether.Lines.ToArray().Select(l => l.Left));
    }

    [Fact]
    public void Numbers_never_lie_on_each_other()
    {
        var taken = new Vector4[Tether.MaxLines];
        for (var i = 0; i < taken.Length; i++)
        {
            var box = Tether.Free(new Vector4(100, 100, 170, 120), taken.AsSpan(0, i));
            foreach (var other in taken.Take(i))
                Assert.False(box.X < other.Z && other.X < box.Z && box.Y < other.W && other.Y < box.W);
            taken[i] = box;
        }

        Assert.Equal(new Vector4(100, 100, 170, 120), taken[0]);
    }

    [Fact]
    public void A_frame_with_thirty_enemies_is_cheap_and_allocates_nothing()
    {
        var tether = In();
        for (ulong i = 1; i <= 30; i++)
            tether.Know(i, Enemy());
        var boxes = new Vector4[Tether.MaxLines];

        void Frame()
        {
            tether.BeginFrame();
            for (ulong i = 1; i <= 30; i++)
                tether.Offer(i, Bnpc, new Vector3(i * 5, 0, 0), Me, false);
            var lines = tether.Lines;
            for (var i = 0; i < lines.Length; i++)
            {
                _ = tether.Text(lines[i].Distance, lines[i].Limit);
                boxes[i] = Tether.Free(new Vector4(100, 100, 170, 120), boxes.AsSpan(0, i));
            }
        }

        for (var i = 0; i < 200; i++)
            Frame();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp(); // a Stopwatch object would count as an allocation
        for (var i = 0; i < 2000; i++)
            Frame();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds / 2000;
        output.WriteLine($"{ms * 1000:0.0} us a frame, {allocated} bytes over 2000 frames");
        Assert.Equal(0, allocated);
        Assert.True(ms < 0.2, $"{ms} ms");
    }
}
