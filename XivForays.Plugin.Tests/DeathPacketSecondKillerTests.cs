using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class DeathPacketSecondKillerTests
{
    private const uint Nobody = 0xE0000000, Player = 0x10000011;

    private static Observation Row(ObjectCategory? second) => DeathPackets.Create(new(1, 0, 0, new byte[8]), 920, 1, 1, 2, 3, 4,
        ObjectCategory.None, null, null, second);

    [Fact]
    public void OnlyAPlayerBehindAnEmptyFirstFieldCounts()
    {
        Assert.Equal(Player, DeathPackets.SecondKiller(Nobody, Player));
        Assert.Equal(Player, DeathPackets.SecondKiller(0, Player));
        Assert.Null(DeathPackets.SecondKiller(0x10000012, Player));
        Assert.Null(DeathPackets.SecondKiller(Player, Player));
        Assert.Null(DeathPackets.SecondKiller(Nobody, 0x40000011));
        Assert.Null(DeathPackets.SecondKiller(Nobody, Nobody));
    }

    [Theory]
    [InlineData((byte)ObjectCategory.Self)]
    [InlineData((byte)ObjectCategory.Party)]
    [InlineData((byte)ObjectCategory.OtherPlayer)]
    public void TheCategoryIsRecordedBesideTheFirst(byte second)
    {
        var row = Row((ObjectCategory)second);
        Assert.Equal(second, row.DeathPacketSecondBy);
        Assert.Equal((byte)ObjectCategory.None, row.DeathPacketDefeatBy);
        Assert.DoesNotContain(Player.ToString(), JsonSerializer.Serialize(row));
    }

    [Fact]
    public void AnUnresolvedPlayerIsZeroAndNoSecondPlayerIsAbsent()
    {
        Assert.Equal((byte)0, Row(ObjectCategory.Unknown).DeathPacketSecondBy);
        Assert.Null(Row(null).DeathPacketSecondBy);
    }
}
