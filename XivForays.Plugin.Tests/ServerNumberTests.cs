using System.Buffers.Binary;
using System.Numerics;
using Xunit;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivForays.Plugin.Tests;

[Collection("ServerNumber")] // One place for the number: not beside other tests that set it.
public class ServerNumberTests
{
    private const long Now = 1_798_081_200_000;
    private readonly Guid visit = Guid.NewGuid();

    private static byte[] Header(ushort number, long timeMs = Now, ushort kind = 0x14)
    {
        var bytes = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, kind);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), number);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), (int)(timeMs / 1000));
        return bytes;
    }

    [Fact]
    public void TwoMessagesThatAgreeGiveTheNumberOfThisVisitOnly()
    {
        ServerNumber.Note(visit, Header(41), Now);
        Assert.Null(ServerNumber.For(visit));
        ServerNumber.Note(visit, Header(41), Now + 900);
        Assert.Equal((ushort)41, ServerNumber.For(visit));
        Assert.False(ServerNumber.Wanted(visit));
        var context = new Observation { VisitId = visit, TerritoryId = 975 };
        Assert.Equal((ushort)41, Heartbeat.Create(context, Vector3.Zero).ZoneServerId);
        var next = Guid.NewGuid();
        Assert.True(ServerNumber.Wanted(next));
        Assert.Null(Heartbeat.Create(context with { VisitId = next }, Vector3.Zero).ZoneServerId);
        ServerNumber.Note(next, Header(41), Now); // The first of the new visit, not the third.
        Assert.Null(ServerNumber.For(next));
    }

    [Fact]
    public void WhatIsNoMessageHeaderGivesNothing()
    {
        foreach (var wrong in new[] { Header(41, kind: 0x15), Header(41, Now - 2 * 86_400_000L), Header(41, Now + 2 * 86_400_000L), Header(0), new byte[16], new byte[8] })
            for (var i = 0; i < 3; i++)
                ServerNumber.Note(visit, wrong, Now);
        Assert.Null(ServerNumber.For(visit));
        ServerNumber.Note(visit, Header(41), Now);
        ServerNumber.Note(visit, Header(42), Now); // Two that differ settle nothing.
        Assert.Null(ServerNumber.For(visit));
    }

    [Theory]
    [InlineData(0x7FF000u, false)]
    [InlineData(0x7FF00Fu, false)]
    [InlineData(0x7FF010u, true)]
    [InlineData(0x7FFFFFu, true)]
    public void TheReadStaysInThePageTheGameReads(uint place, bool allowed) => Assert.Equal(allowed, ServerNumber.InSamePage(place));

    [Fact]
    public void ALateNumberMakesANewContextRecord()
    {
        var a = new PlayerContext { ZoneServerId = null };
        Assert.Equal(ContextRules.InstanceBit, ContextRules.Diff(a, a with { ZoneServerId = 41 }) & ContextRules.InstanceBit);
    }
}
