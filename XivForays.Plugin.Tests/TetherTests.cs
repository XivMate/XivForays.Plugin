#if XIVFORAYS_ROUTE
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
        bool heightKnown = true, bool placed = true) => new()
    {
        TrackId = Guid.NewGuid(), BnpcId = bnpc, FateId = fate,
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
    [InlineData(ForayZones.SouthHorn, 500u, 150, 105, 120, false)]
    [InlineData(ForayZones.NorthHorn, 500u, 150, 105, 120, false)]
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
    [InlineData(ForayZones.SouthHorn, 500u)]
    [InlineData(ForayZones.NorthHorn, 500u)]
    public void A_group_that_is_not_shown_has_no_line(uint zone, uint bnpc)
    {
        var tether = In(zone);
        tether.Know(1, Enemy(bnpc: bnpc));
        tether.BeginFrame();
        Offer(tether, 1, 130, bnpc: bnpc);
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
            Enemy(status: CoverageStatus.WalkPast), Enemy(status: CoverageStatus.NeverSeen),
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
#endif
