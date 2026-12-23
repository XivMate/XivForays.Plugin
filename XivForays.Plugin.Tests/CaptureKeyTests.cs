using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

[CollectionDefinition("Capture key", DisableParallelization = true)]
public sealed class CaptureKeyCollection;

[Collection("Capture key")]
public sealed class CaptureKeyTests
{
    [Fact]
    public void NoticeBudget_RejectsNoiseBeforeAllocation()
    {
        var net = new NoticeNet();
        var reads = 0;
        var contexts = 0;
        void Row(uint territory, int i)
        {
            if (!net.BeginFallback(territory, i))
                return;
            reads++;
            if (net.Accept((uint)(100000 + i), [i], i))
            {
                _ = CaptureKey.Stamp(new Observation());
                contexts++;
            }
        }

        CaptureKey.Reset(71);
        for (var i = 0; i < 10000; i++)
            Row(ForayZones.BozjanSouthernFront, i);
        Assert.Equal(0, reads);
        Assert.Equal(0, contexts);
        for (var i = 10000; i < 11000; i++)
            Row(ForayZones.EurekaAnemos, i);
        Assert.Equal(12, reads);
        Assert.Equal(12, contexts);
        Assert.Equal(11013, CaptureKey.Next());
        Row(ForayZones.EurekaAnemos, 60000);
        Assert.Equal(13, contexts);
        CaptureKey.Reset();
    }

    [Fact]
    public void SequenceStartsAtOneAndIncreasesAcrossThreads()
    {
        CaptureKey.Reset(71);
        var calls = Enumerable.Range(0, 4).Select(_ => new long[1000]).ToArray();
        var threads = calls.Select(values => new Thread(() =>
        {
            for (var i = 0; i < values.Length; i++)
                values[i] = CaptureKey.Next();
        })).ToArray();
        foreach (var thread in threads)
            thread.Start();
        foreach (var thread in threads)
            thread.Join();

        Assert.All(calls, values => Assert.True(values.Zip(values.Skip(1)).All(p => p.First < p.Second)));
        Assert.Equal(Enumerable.Range(1, 4000).Select(n => (long)n), calls.SelectMany(values => values).Order());
        Assert.Equal(71, CaptureKey.SessionId);
    }

    [Fact]
    public void TickIsNonDecreasingAndSessionIsStable()
    {
        CaptureKey.Reset();
        var session = CaptureKey.SessionId;
        Assert.True(session > 0);
        var previous = CaptureKey.TickUs();
        Assert.True(previous >= 0);
        for (var i = 0; i < 1000; i++)
        {
            CaptureKey.Next();
            var tick = CaptureKey.TickUs();
            Assert.True(tick >= previous);
            Assert.Equal(session, CaptureKey.SessionId);
            previous = tick;
        }
    }

    [Fact]
    public void ResetRestartsSequenceAndSetsSession()
    {
        CaptureKey.Reset(71);
        CaptureKey.Next();
        CaptureKey.Next();
        CaptureKey.Reset(72);
        Assert.Equal(72, CaptureKey.SessionId);
        Assert.Equal(1, CaptureKey.Next());
        CaptureKey.Reset();
        Assert.True(CaptureKey.SessionId > 0);
        Assert.NotEqual(72, CaptureKey.SessionId);
        Assert.Equal(1, CaptureKey.Next());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void StampFillsOnlyMissingKeyFields(int present)
    {
        CaptureKey.Reset(71);
        var original = new Observation
        {
            Kind = ObservationKind.Loot,
            GameId = 42,
            CaptureSession = (present & 1) != 0 ? 72 : null,
            CaptureSeq = (present & 2) != 0 ? 81 : null,
            CaptureTickUs = (present & 4) != 0 ? 91 : null
        };
        var stamped = CaptureKey.Stamp(original);
        Assert.Equal(original.CaptureSession ?? 71, stamped.CaptureSession);
        Assert.Equal(original.CaptureSeq ?? 1, stamped.CaptureSeq);
        if (original.CaptureTickUs.HasValue)
            Assert.Equal(original.CaptureTickUs, stamped.CaptureTickUs);
        else
            Assert.InRange(stamped.CaptureTickUs!.Value, 0, CaptureKey.TickUs());
        Assert.Equal(original.GameId, stamped.GameId);
        Assert.Equal(original.Kind, stamped.Kind);
        Assert.Same(stamped, CaptureKey.Stamp(stamped));
        Assert.Equal((present & 2) != 0 ? 1 : 2, CaptureKey.Next());
    }

    [Fact]
    public void ContextCopiesRetainTheirCompleteKeyWithoutConsumingSequence()
    {
        CaptureKey.Reset(71);
        var context = CaptureKey.Stamp(new Observation { TerritoryId = 827 });
        var record = context with { Kind = ObservationKind.Chain, ChainNumber = 3 };
        Assert.Same(record, CaptureKey.Stamp(record));
        Assert.Equal(context.CaptureSession, record.CaptureSession);
        Assert.Equal(context.CaptureSeq, record.CaptureSeq);
        Assert.Equal(context.CaptureTickUs, record.CaptureTickUs);
        Assert.Equal(2, CaptureKey.Next());
    }

    [Fact]
    public void ConsecutiveWireRecordsHaveNumericKeysAndIncreasingSequences()
    {
        CaptureKey.Reset(71);
        var first = CaptureKey.Stamp(new Observation { Kind = ObservationKind.Loot });
        var second = CaptureKey.Stamp(new Observation { Kind = ObservationKind.Chain });
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(new[] { first, second }, ObservationJson.Options));
        foreach (var record in wire.RootElement.EnumerateArray())
        {
            foreach (var name in new[] { "captureSession", "captureSeq", "captureTickUs" })
            {
                Assert.Equal(JsonValueKind.Number, record.GetProperty(name).ValueKind);
                Assert.True(record.GetProperty(name).TryGetInt64(out _));
            }
            Assert.Equal(71, record.GetProperty("captureSession").GetInt64());
        }
        Assert.True(wire.RootElement[1].GetProperty("captureSeq").GetInt64() >
                    wire.RootElement[0].GetProperty("captureSeq").GetInt64());
        Assert.True(second.CaptureTickUs >= first.CaptureTickUs);
    }

    [Fact]
    public void MissingKeyFieldsAreOmittedFromWire()
    {
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(new Observation(), ObservationJson.Options));
        Assert.False(wire.RootElement.TryGetProperty("captureSession", out _));
        Assert.False(wire.RootElement.TryGetProperty("captureSeq", out _));
        Assert.False(wire.RootElement.TryGetProperty("captureTickUs", out _));
    }
}
