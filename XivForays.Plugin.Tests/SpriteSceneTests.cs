using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Southern Front, 24 December 2026: nine Lightning Sprites were killed and came back together about 130 s later, up to
/// 9 yalms beside their last spot under the same layout ids. The overlay kept waiting for eight of them.
/// </summary>
public class SpriteSceneTests
{
    private const uint Sprite = 11840;
    private const long Start = 1_000_000;
    private static readonly Vector3 Player = new(405, 41.5f, 495);

    /// <summary>Layout id, spot when killed, killed at (ms), spot when it came back, back at (ms).</summary>
    internal static readonly (uint Layout, Vector3 Old, long Died, Vector3 New, long Back)[] Scene =
    [
        (8367101, new(423.5f, 41.5f, 484.9f), 0, new(422.77f, 41.6f, 481.23f), 129_875),
        (8367108, new(401.3f, 41.2f, 490.5f), 0, new(393.00f, 41.5f, 487.26f), 129_875),
        (8367107, new(405.8f, 42.7f, 464.7f), 2_501, new(401.37f, 41.2f, 468.47f), 133_894),
        (8367104, new(405.4f, 41.7f, 503.1f), 8_563, new(401.88f, 41.1f, 509.57f), 139_895),
        (8367105, new(383.4f, 42.1f, 506.6f), 8_563, new(388.12f, 42.0f, 511.01f), 139_895),
        (8366777, new(393.1f, 42.1f, 517.5f), 8_563, new(396.70f, 42.0f, 521.40f), 139_895),
        (8367103, new(410.6f, 42.2f, 518.5f), 9_067, new(410.56f, 42.0f, 518.80f), 139_895),
        (8367102, new(416.7f, 42.2f, 519.6f), 9_561, new(420.94f, 42.0f, 514.56f), 139_895),
        (8367106, new(415.6f, 42.1f, 508.2f), 12_606, new(416.89f, 41.3f, 505.14f), 143_396)
    ];

    private static CoveragePoint Row(string key, uint layout, Vector3 at, string condition) => new()
    {
        Key = key, BnpcId = Sprite, LayoutId = layout, X = at.X, Y = at.Y, Z = at.Z, HeightKnown = true,
        Status = CoverageStatus.WalkPast, Condition = condition, Name = "Sprite"
    };

    public static TheoryData<uint, string, string> Zones()
    {
        var data = new TheoryData<uint, string, string>();
        foreach (var zone in new uint[] { 732, 763, 795, 827, 920, 975, 1252, 1346 })
        foreach (var condition in new[] { "weather Thunder", "night" }) // sprites, and Ashkin
        foreach (var file in new[] { "no places", "places", "places come while waiting", "places move while waiting", "two places each" })
            data.Add(zone, condition, file);
        return data;
    }

    [Theory]
    [MemberData(nameof(Zones))]
    public void CirclesFollowBirthsDeathsAndZoneChanges(uint zone, string condition, string file)
    {
        CoverageSnapshot Places(bool moved) => new(zone, "", Scene.Select(s =>
            Row("layout:" + s.Layout, s.Layout, moved ? s.New : s.Old, condition)).ToArray());
        var session = new CollectorSession { PackEnabled = true, Territory = zone };
        session.SetSnapshot(file switch
        {
            "no places" or "places come while waiting" => new CoverageSnapshot(zone, "", []),
            "two places each" => new CoverageSnapshot(zone, "", Scene.SelectMany(s => new[]
            {
                Row("layout:" + s.Layout, s.Layout, s.Old, condition),
                Row("layout:" + s.Layout + ":2", s.Layout, s.Old + 15 * Vector3.UnitX, condition)
            }).ToArray()),
            _ => Places(false)
        });
        var old = Scene.ToDictionary(s => s.Layout, _ => Guid.NewGuid());
        var born = Scene.ToDictionary(s => s.Layout, _ => Guid.NewGuid());
        var known = new HashSet<uint>();
        for (var now = -5_000L; now <= 145_000; now += 500)
        {
            session.BeginScan(Start + now, Player);
            foreach (var s in Scene)
            {
                if (now < s.Died)
                    session.Seen(old[s.Layout], Sprite, s.Layout, s.Old, s.Old, s.Old, false, 0);
                else if (now < s.Died + 500)
                    Kill(session, old[s.Layout], s.Layout, s.Old);
                else if (now >= s.Back)
                {
                    session.Seen(born[s.Layout], Sprite, s.Layout, s.New, s.New, s.New, false, 0);
                    if (known.Add(s.Layout))
                        session.Evidence(new Observation
                        {
                            Kind = ObservationKind.EnemyAppeared, EnemyTrackId = born[s.Layout], GameId = Sprite, LayoutId = s.Layout,
                            HomePosition = [s.New.X, s.New.Y, s.New.Z], SeenSpawning = true,
                            Respawn = new EnemyRespawn
                            {
                                PreviousTrackId = old[s.Layout], AnchorDistance = Vector3.Distance(s.Old, s.New), MaxPlayerDistance = 45
                            }
                        });
                }
            }

            session.EndScan();
            if (now == 60_000 && file == "places come while waiting")
                session.SetSnapshot(Places(false));
            if (now == 60_000 && file == "places move while waiting")
                session.SetSnapshot(Places(true));
            if (now < 13_500)
                continue;
            if (now == 13_500)
                Assert.Equal(Scene.Select(s => s.Old), Scene.Select(s =>
                    Assert.Single(session.Pack.Points, p => p.Death!.TrackId == old[s.Layout]).Anchor));
            // A birth takes its circle in the same scan, and the text counts what is left.
            var left = Scene.Count(s => now < s.Back);
            Assert.Equal(left, session.Pack.PendingCount);
            var line = session.Pack.Status(Player, 60, Start + now, _ => true, -1).Line;
            Assert.Equal(left == 0 ? "All good: 9 of 9 respawned, 9 confirmed, 0 already done. Move on."
                : $"In range of all {left}, waiting: next unknown", line);
        }

        Assert.Empty(session.Deaths);
        Assert.All(session.Pack.Points, p => Assert.True(session.PackConfirmed(p)));

        // Killed again: each birth was seen, so there is nothing left to wait for and no circle.
        session.BeginScan(Start + 150_000, Player);
        foreach (var s in Scene)
            Kill(session, born[s.Layout], s.Layout, s.New);
        Assert.Equal(0, session.Pack.PendingCount);

        // Another zone: nothing of the old one stays, and its first kill is the only circle.
        session.Clear();
        session.SetSnapshot(new CoverageSnapshot(zone == 920 ? 975u : 920u, "", []));
        Assert.Equal(PackStatus.Empty, session.Pack.Status(Player, 60, Start + 151_000, _ => true, -1));
        var first = Guid.NewGuid();
        session.BeginScan(Start + 160_000, Vector3.Zero);
        session.Seen(first, Sprite, 5, Vector3.One, Vector3.One, Vector3.One, false, 0);
        Kill(session, first, 5, Vector3.One);
        Assert.Equal(Vector3.One, Assert.Single(session.Pack.Points).Anchor);
    }

    // One layout id can stand for several places. A birth at another one says nothing about the place of the kill.
    [Theory]
    [InlineData("one place", 20.5f, true, PackOutcome.Pending, false)]
    [InlineData("two places", 100f, true, PackOutcome.Pending, false)]
    [InlineData("no places", 100f, true, PackOutcome.Pending, false)]
    [InlineData("one place", 15f, true, PackOutcome.Respawned, true)]
    [InlineData("two places", 15f, true, PackOutcome.Respawned, true)]
    [InlineData("no places", 15f, true, PackOutcome.Respawned, true)]
    [InlineData("two places", 15f, false, PackOutcome.Respawned, false)]
    [InlineData("no places", 15f, false, PackOutcome.Respawned, false)]
    public void OnlyASeenReturnNearbyConfirmsThePlaceOfTheKill(string file, float yalms, bool seen, object outcome, bool confirmed)
    {
        var a = new Vector3(100, 40, 100);
        var b = a + yalms * Vector3.UnitX;
        var neighbour = Row("layout:7:2", 7, b, "any time");
        var rows = new List<CoveragePoint>();
        if (file != "no places")
            rows.Add(Row("layout:7", 7, a, "any time"));
        if (file == "two places")
            rows.Add(new CoveragePoint
            {
                Key = neighbour.Key, BnpcId = Sprite, LayoutId = 7, X = b.X, Y = b.Y, Z = b.Z, HeightKnown = true,
                Status = CoverageStatus.Confirmed, Condition = "any time", Name = "Sprite"
            });
        var session = new CollectorSession { PackEnabled = true, Territory = 920 };
        session.SetSnapshot(new CoverageSnapshot(920, "", rows.ToArray()));
        var (dead, back) = (Guid.NewGuid(), Guid.NewGuid());
        session.BeginScan(Start, a);
        session.Seen(dead, Sprite, 7, a, a, a, false, 0);
        session.EndScan();
        session.BeginScan(Start + 500, a);
        Kill(session, dead, 7, a);
        session.EndScan();
        session.BeginScan(Start + 130_000, a);
        session.Seen(back, Sprite, 7, b, b, b, false, 0);
        session.Evidence(new Observation
        {
            Kind = ObservationKind.EnemyAppeared, EnemyTrackId = back, GameId = Sprite, LayoutId = 7,
            HomePosition = [b.X, b.Y, b.Z], SeenSpawning = seen,
            Respawn = new EnemyRespawn { PreviousTrackId = dead, AnchorDistance = yalms, MaxPlayerDistance = seen ? 30 : 140 }
        });
        session.EndScan();
        var point = Assert.Single(session.Pack.Points);
        Assert.Equal(outcome, point.Outcome);
        string Line(long at) => session.Pack.Status(a, 60, Start + at, session.PackConfirmed, -1).Line;
        if (point.Outcome == PackOutcome.Pending)
            Assert.Equal("In range of all 1, waiting: next unknown", Line(140_000));
        else if (confirmed)
            Assert.Equal("All good: 1 of 1 respawned, 1 confirmed, 0 already done. Move on.", Line(130_000));
        else
        {
            Assert.Equal("All good: 1 of 1 respawned, 0 confirmed, 0 already done. Checking.", Line(130_000));
            Assert.Equal("All good: 1 of 1 respawned, 0 confirmed, 0 already done.", Line(134_000));
        }
    }

    private static void Kill(CollectorSession session, Guid track, uint layout, Vector3 home)
    {
        session.Died(track, Sprite, layout, home, home + 5 * Vector3.UnitZ, 0);
        session.DefeatLinked(track, 1);
    }
}
