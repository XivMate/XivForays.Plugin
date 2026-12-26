#if XIVFORAYS_ROUTE
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Which kills move a number at once, before the next list has them.</summary>
public class OwnKillTests
{
    private const uint Wivre = 12913;
    private static readonly Guid Kill = Guid.Parse("1d453370-f725-413a-b45f-4d4f54c6801f");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSessionTellsOfOwnAndPartyKillsInEitherOrder(bool noticeFirst)
    {
        var kills = new List<(Guid, uint)>();
        var session = new CollectorSession { Territory = 975, OwnKill = (track, enemy) => kills.Add((track, enemy)) };
        void One(Guid track, byte by)
        {
            session.BeginScan(1000, Vector3.Zero);
            session.Seen(track, Wivre, 5, Vector3.One, Vector3.One, Vector3.One, true, 0);
            session.EndScan();
            if (noticeFirst)
                session.DefeatLinked(track, by);
            session.BeginScan(1500, Vector3.Zero);
            session.Died(track, Wivre, 5, Vector3.One, Vector3.One, 0);
            session.EndScan();
            if (!noticeFirst)
                session.DefeatLinked(track, by);
        }

        One(Kill, 1);
        Assert.Equal([(Kill, Wivre)], kills.Distinct());
        One(Guid.NewGuid(), 2);
        Assert.Equal(2, kills.Distinct().Count());
        One(Guid.NewGuid(), 3); // A stranger's.
        One(Guid.NewGuid(), 0);
        Assert.Equal(2, kills.Distinct().Count());
    }

    [Theory]
    [InlineData(827u, 60u, 0u, 60, true)]
    [InlineData(827u, 60u, 0u, 59, false)]
    [InlineData(827u, 60u, 40u, 40, true)] // synced down: from the synced level on
    [InlineData(827u, 60u, 40u, 39, false)]
    [InlineData(827u, 50u, 50u, 57, true)]
    [InlineData(827u, 50u, 50u, 58, false)] // the count leaves it out too, so the number would jump back
    [InlineData(827u, 60u, 0u, 0, false)] // no level: the count leaves it out too
    [InlineData(827u, 0u, 0u, 60, false)]
    [InlineData(975u, 0u, 0u, 3, true)]
    [InlineData(ForayZones.SouthHorn, 0u, 0u, 1, true)] // the rule there isn't known
    [InlineData(ForayZones.NorthHorn, 0u, 0u, 0, true)]
    public void InEurekaTheLiveCountLeavesOutKillsThatCantDrop(uint zone, uint own, uint synced, int level, bool counts)
    {
        var kills = 0;
        var session = new CollectorSession { Territory = zone, OwnLevel = own, SyncedLevel = synced, OwnKill = (_, _) => kills++ };
        foreach (var noticeFirst in new[] { true, false })
        {
            var track = Guid.NewGuid();
            kills = 0;
            session.BeginScan(1000, Vector3.Zero);
            session.Seen(track, Wivre, 5, Vector3.One, Vector3.One, Vector3.One, true, 0, "", (byte)level);
            session.EndScan();
            if (noticeFirst)
                session.DefeatLinked(track, 1);
            session.BeginScan(1500, Vector3.Zero);
            session.Died(track, Wivre, 5, Vector3.One, Vector3.One, 0);
            session.EndScan();
            if (!noticeFirst)
                session.DefeatLinked(track, 1);
            Assert.Equal(counts, kills > 0);
        }
    }
}
#endif
