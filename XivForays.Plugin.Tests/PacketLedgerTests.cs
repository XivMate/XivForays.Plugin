using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class PacketLedgerTests
{
    private const uint Director = 0x80040001;
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);
    private static void Packet(PacketLedger ledger, long seq, long tick, uint yield, uint bar, uint a5 = 1, uint director = Director) =>
        ledger.Add(seq, tick, 0, 109, director, 6, yield, bar, a5, 0);
    private static LightPairing Pair(PacketLedger ledger, long tick, bool forge = false)
    {
        ledger.AddNotice(1_000_000 + tick, forge ? 3743u : 9020u, tick, []);
        return Assert.IsType<LightPairing>(ledger.PairLight(forge, tick));
    }

    [Fact]
    public void TwoKillsInOneBurstHaveSeparateTenPointGains()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Visit, 0, 31, 1);
        ledger.Add(1, 50, 1, 6, 2, 0, 0, 0, 0, 0);
        Packet(ledger, 2, 100, 0, 41);
        ledger.Add(3, 150, 3, 6, 2, 0, 0, 0, 0, 0);
        Packet(ledger, 4, 200, 0, 51);
        var first = Pair(ledger, 300);
        var second = Pair(ledger, 400);
        Assert.Equal(10, first.Amount.Amount);
        Assert.Equal(10, second.Amount.Amount);
        Assert.True(first.PairingAmbiguous);
        Assert.False(second.PairingAmbiguous);
        Assert.Equal(2, first.PacketSeq);
        Assert.Equal(4, second.PacketSeq);
        Assert.Equal(0, ledger.Stats.UnmatchedKettlePackets);
        Assert.Equal(0, ledger.Stats.UnmatchedLightNotices);
    }

    [Fact]
    public void ForgeKeepsResidualForNextGain()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Visit, 8, 21, 1);
        Packet(ledger, 1, 100, 8, 31);
        Assert.Equal(10, Pair(ledger, 110).Amount.Amount);
        Packet(ledger, 2, 200, 0, 31, 255);
        Assert.Equal(AmountKind.Forge, Pair(ledger, 210, true).Amount.Kind);
        Packet(ledger, 3, 300, 0, 41);
        var gain = Pair(ledger, 310).Amount;
        Assert.Equal(31, gain.BaseBar);
        Assert.Equal(10, gain.Amount);
    }

    [Fact]
    public void FullAndAlreadyFullAreAlwaysBounds()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Visit, 8, 93, 1);
        Packet(ledger, 1, 100, 9, 100);
        var full = Pair(ledger, 110).Amount;
        Assert.Equal(AmountKind.AtLeast, full.Kind);
        Assert.Equal(107, full.Amount);
        Packet(ledger, 2, 200, 9, 100);
        var again = Pair(ledger, 210).Amount;
        Assert.Equal(AmountKind.AtLeast, again.Kind);
        Assert.Equal(0, again.Amount);
    }

    [Fact]
    public void FirstGainWithoutBaselineIsUnknownIncludingReload()
    {
        foreach (var ledger in new[] { new PacketLedger(), new PacketLedger() })
        {
            Packet(ledger, 1, 100, 0, 10);
            var amount = Pair(ledger, 110).Amount;
            Assert.Equal(AmountKind.Unknown, amount.Kind);
            Assert.Equal(KettleWhy.NoBaseline, amount.Why);
            Assert.Null(amount.Amount);
        }
    }

    [Fact]
    public void MemoryMustPrecedeFirstPacketAndFollowOtherDirector()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Visit, 0, 31, 1);
        Packet(ledger, 1, 100, 0, 41);
        Assert.True(Pair(ledger, 110).Amount.BaselineFromMemory);
        Packet(ledger, 2, 200, 0, 50, director: Director + 1);
        Assert.Equal(KettleWhy.NoBaseline, Pair(ledger, 210).Amount.Why);
        ledger.NoteMemoryBaseline(Visit, 0, 50, 220);
        Packet(ledger, 3, 300, 0, 60, director: Director + 2);
        Assert.Equal(10, Pair(ledger, 310).Amount.Amount);
        ledger.Reset("visit");
        ledger.NoteMemoryBaseline(Visit, 0, 31, 400);
        Packet(ledger, 4, 400, 0, 41);
        Assert.Equal(KettleWhy.NoBaseline, Pair(ledger, 410).Amount.Why);
    }

    [Fact]
    public void NegativeStepLosesContinuityThenUsesNewBaseline()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Visit, 0, 90, 1);
        Packet(ledger, 1, 100, 0, 10);
        var amount = Pair(ledger, 110).Amount;
        Assert.Equal(KettleWhy.ContinuityLost, amount.Why);
        Assert.Equal(1u, amount.A5);
        Assert.Null(amount.Amount);
        Packet(ledger, 2, 200, 0, 20);
        Assert.Equal(10, Pair(ledger, 210).Amount.Amount);
    }

    [Fact]
    public void NoticeBeforePacketIsUnpairedAndCountedWithoutThrowing()
    {
        var ledger = new PacketLedger();
        ledger.AddNotice(9020, 100, []);
        Assert.Null(ledger.PairLight(false, 100));
        Packet(ledger, 1, 200, 0, 10);
        Assert.Null(ledger.PairLight(false, 100));
        Assert.Equal(1, ledger.Stats.UnmatchedLightNotices);
        Assert.Equal(1, ledger.Stats.UnmatchedKettlePackets);
        Assert.Null(ledger.PairLight(false, 500_201));
    }

    [Fact]
    public void GuardDisablesPermanentlyWithOneWarningAndNoPacketFields()
    {
        var warnings = 0;
        var ledger = new PacketLedger(() => warnings++);
        Assert.False(ledger.Guard(() => throw new InvalidOperationException()));
        ledger.Disable("hook");
        ledger.Reset("visit");
        ledger.EnsureScope(Visit, 1, 1);
        Packet(ledger, 1, 100, 0, 10);
        Assert.True(ledger.Disabled);
        Assert.Equal(1, warnings);
        Assert.Null(ledger.PairLight(false, 110));
        for (var i = 0; i < 3; i++)
        {
            var record = PacketLightRecords.Stamp(new Observation(), null, ledger.PathState, ledger.Why, ledger);
            Assert.Equal((byte)0, record.PacketPath);
            Assert.Null(record.PktAmountKind);
        }
    }

    [Fact]
    public void JournalIsBoundedAndScopeAndGapClearBaselines()
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, 1, 1);
        ledger.NoteMemoryBaseline(Visit, 0, 1, 1);
        for (var i = 1; i <= 300; i++) ledger.Add(i, i, 0, 12, 0, 0, 0, 0, 0, 0);
        Assert.Equal(300, ledger.Stats.Size);
        ledger.Settle(1_000_000);
        ledger.AddNotice(557, 30_000_301, []);
        Assert.Single(ledger.Entries);
        ledger.MarkGap("thread");
        Assert.Equal(PacketPath.Off, ledger.PathState);
        ledger.EnsureScope(Visit, 1, 2);
        Assert.Empty(ledger.Entries);
        Packet(ledger, 1, 100, 0, 10);
        Assert.Equal(KettleWhy.NoBaseline, Pair(ledger, 110).Amount.Why);
        ledger.EnsureScope(Guid.Empty, 2, 2);
        Assert.Empty(ledger.Entries);
    }

    [Fact]
    public void DedupeOnlySuppressesUnpairedDuplicateAndFallbackKeepsOldValues()
    {
        var context = new Observation();
        var pending = new PendingGain(1000, 2800, context, null, 9020, 1, [0, 3]);
        Assert.True(PacketLightRecords.Dedupe([pending], 9020, [0, 3], 1200, false));
        Assert.False(PacketLightRecords.Dedupe([pending], 9020, [0, 3], 1200, true));
        Assert.False(PacketLightRecords.Dedupe([pending], 9020, [0, 3], 1401, false));
        foreach (var path in new[] { PacketPath.Off, PacketPath.On })
        {
            var stamped = PacketLightRecords.Stamp(context, null, path, PacketPathWhy.Hook, new PacketLedger());
            var result = GainRecords.Build(pending with { Context = stamped }, Sample(20), null, Sample(0));
            Assert.Equal(20, result.GainAmount);
            Assert.Equal(path == PacketPath.Off ? (byte)0 : (byte)2, result.PacketPath);
            Assert.Null(result.PktAmountKind);
        }
    }

    private static GainSample Sample(int bar) => new(0, 0, bar, null, null, null, null, null);

    [Fact]
    public void NoticeAmountSurvivesLaterSamplesAndKettleUsesSamePacket()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Visit, 0, 31, 1);
        Packet(ledger, 1, 100, 0, 41);
        var pair = Pair(ledger, 110);
        var context = PacketLightRecords.Stamp(new Observation(), pair, ledger.PathState, ledger.Why, ledger);
        var pending = new PendingGain(1000, 2800, context, null, 9020, 1, []);
        var record = GainRecords.Build(pending, Sample(51), null, Sample(31));
        Assert.Equal(10, record.GainAmount);
        Assert.Contains("pkt=1:10 old=20", LightGainLog.Line(record));
        var kettle = PacketLightRecords.Kettle(context with { LightDelta = 20 }, ledger.PathState, ledger.Why);
        Assert.Equal(10, kettle.LightDelta);
        Assert.Equal(31, kettle.LightBarBefore);
        Assert.Equal(41, kettle.LightBarAfter);
        var json = JsonSerializer.Serialize(record, ObservationJson.Options);
        Assert.Contains("\"pktAmountKind\":1", json);
        Assert.DoesNotContain("Entity", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MemoryDoesNotReplacePacketBaselineAndBurstKeepsEverySplit()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Visit, 0, 10, 1);
        var expected = new[] { 3, 3, 3, 2, 3 };
        uint bar = 10;
        for (var i = 0; i < expected.Length; i++)
        {
            bar += (uint)expected[i];
            Packet(ledger, i + 1, 100 + i * 10, 0, bar);
        }
        ledger.NoteMemoryBaseline(Visit, 0, 99, 200);
        for (var i = 0; i < expected.Length; i++) Assert.Equal(expected[i], Pair(ledger, 300 + i).Amount.Amount);
        Packet(ledger, 6, 400, 0, bar + 10);
        Assert.Equal(10, Pair(ledger, 410).Amount.Amount);
    }

    [Fact]
    public void UnknownPacketSuppressesSampleAmountAndForgeUsesPacketResidualInTracker()
    {
        var ledger = new PacketLedger();
        Packet(ledger, 1, 100, 8, 31);
        var unknown = Pair(ledger, 110);
        var context = PacketLightRecords.Stamp(new Observation(), unknown, ledger.PathState, ledger.Why, ledger);
        var pending = new PendingGain(1000, 2800, context, null, 9020, 1, []);
        var gain = GainRecords.Build(pending, Sample(51), null, Sample(31));
        Assert.Null(gain.GainAmount);
        Assert.Null(gain.GainAtLeast);
        Assert.Equal((byte)AmountKind.Unknown, gain.PktAmountKind);

        Packet(ledger, 2, 200, 0, 31, 255);
        var forge = Pair(ledger, 210, true);
        var tracker = new LightTracker();
        var snapshot = new LightSnapshot(null, null, 1);
        tracker.Value(900, Visit, ForayZones.EurekaPyros, new KettleReading(8, 21), snapshot, new Observation());
        // The sample starts an event first; the paired notice must replace its context with the packet snapshot.
        tracker.Value(1000, Visit, ForayZones.EurekaPyros, new KettleReading(0, 31), snapshot, new Observation());
        tracker.Notice(1100, Visit, ForayZones.EurekaPyros, 3743, snapshot,
            PacketLightRecords.Stamp(new Observation(), forge, ledger.PathState, ledger.Why, ledger));
        var evt = Assert.Single(tracker.Flush());
        var record = PacketLightRecords.Kettle(evt.ToObservation(new Observation()), ledger.PathState, ledger.Why);
        Assert.Equal(8, record.LightYieldBefore);
        Assert.Equal(31, record.LightBarBefore);
        Assert.Equal(0, record.LightYieldAfter);
        Assert.Equal(31, record.LightBarAfter);
        Assert.True(record.ForgeEmptied);
        Assert.Null(record.LightDelta);
        Assert.Null(record.GainAmount);
    }

    [Fact]
    public void ArithmeticExceptionInAddTripsGuardAndDoesNotEscape()
    {
        var warnings = 0;
        var ledger = new PacketLedger(() => warnings++);
        Packet(ledger, 1, 100, uint.MaxValue, 0);
        Assert.True(ledger.Disabled);
        Assert.Equal(PacketPath.Off, ledger.PathState);
        Assert.Equal(1, warnings);
        Packet(ledger, 2, 200, uint.MaxValue, 0);
        Assert.Equal(1, warnings);
    }
}
