using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class ChatFilterCheckTests
{
    private const uint Local = 1, Enemy = 0x40000001;

    private static JsonElement HeartbeatJson(ChatFilterCheck.Status status) =>
        JsonSerializer.SerializeToElement(Heartbeat.Create(new Observation(), default, filters: status),
            ObservationJson.Options);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LocalPacketsAndNoticesGiveIndependentNumericFlags(bool lootHidden, bool defeatHidden)
    {
        var check = new ChatFilterCheck();
        check.Packet(517, Local, 1232, Local, 0);
        check.Packet(6, Enemy, Local, Local, 0);
        if (!lootHidden)
            check.LootNotice();
        if (!defeatHidden)
            check.DefeatNotice(557, 1);

        var status = check.Read(ChatFilterCheck.WindowMs);
        Assert.Equal(new ChatFilterCheck.Status(lootHidden, defeatHidden), status);
        Assert.Equal(lootHidden || defeatHidden, status.Warning != null);
        var wire = HeartbeatJson(status);
        Assert.Equal(lootHidden ? 1 : 0, wire.GetProperty("lootSilent").GetInt32());
        Assert.Equal(defeatHidden ? 1 : 0, wire.GetProperty("defeatSilent").GetInt32());
    }

    [Fact]
    public void AnAwardOrKillWhileTheScreenLoadsExpectsNoChatLine()
    {
        var check = new ChatFilterCheck();
        check.Packet(517, Local, 1232, Local, 0, loading: true);
        check.Packet(6, Enemy, Local, Local, 0, loading: true);
        Assert.Equal(default, check.Read(ChatFilterCheck.WindowMs));
        check.Packet(517, Local, 1232, Local, 10_000);
        Assert.True(check.Read(10_000 + ChatFilterCheck.WindowMs).LootHidden);
    }

    [Fact]
    public void OnlyOwnNumericDefeatClearsSilence()
    {
        var check = new ChatFilterCheck();
        check.Packet(6, Enemy, Local, Local, 0);
        check.DefeatNotice(0, 1);
        check.DefeatNotice(549, 1);
        check.DefeatNotice(557, 2);
        check.DefeatNotice(557, 3);
        Assert.True(check.Read(3000).DefeatHidden);
        check.DefeatNotice(557, 1);
        Assert.False(check.Read(3001).DefeatHidden);
    }

    [Fact]
    public void UnknownAndPendingChannelsStayAbsent()
    {
        var check = new ChatFilterCheck();
        check.Packet(517, 2, 1233, Local, 0);
        check.Packet(517, Local, 3743, Local, 0);
        check.Packet(6, Enemy, 2, Local, 0);
        check.Packet(6, 2, Local, Local, 0);
        check.Packet(6, Enemy, 0, 0, 0);
        check.Packet(517, Local, 1233, Local, 1);
        var status = check.Read(ChatFilterCheck.WindowMs);
        Assert.Null(status.Warning);
        var wire = HeartbeatJson(status);
        Assert.False(wire.TryGetProperty("lootSilent", out _));
        Assert.False(wire.TryGetProperty("defeatSilent", out _));

        var later = HeartbeatJson(check.Read(ChatFilterCheck.WindowMs + 1));
        Assert.Equal(1, later.GetProperty("lootSilent").GetInt32());
        Assert.False(later.TryGetProperty("defeatSilent", out _));
    }

    [Fact]
    public void BurstDoesNotPostponeWarningAndNewNoticesClearIt()
    {
        var check = new ChatFilterCheck();
        check.LootNotice();
        check.Packet(517, Local, BozjaPickups.ClusterRow, Local, 10);
        check.Packet(517, Local, 1233, Local, 20);
        check.Packet(6, Enemy, Local, Local, 10);
        var now = 10 + ChatFilterCheck.WindowMs;
        Assert.Equal(new ChatFilterCheck.Status(true, true), check.Read(now));
        check.LootNotice();
        Assert.Equal(new ChatFilterCheck.Status(false, true), check.Read(now));
        check.DefeatNotice(557, 1);
        Assert.Null(check.Read(now).Warning);
    }
}
