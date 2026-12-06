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
    public void VisitChangeKeepsKettleBaseline()
    {
        foreach (var detour in new[] { false, true })
        {
            var ledger = new PacketLedger();
            ledger.EnsureScope(Visit, 763, 1);
            Packet(ledger, 1, 100, 8, 92, 2);
            Pair(ledger, 110);
            if (detour) ledger.EnsureScope(Guid.Empty, 628, 1);
            ledger.EnsureScope(new Guid(2, 0, 0, new byte[8]), 763, 1);
            Packet(ledger, 2, 200, 9, 100);
            var gain = Pair(ledger, 210).Amount;
            Assert.Equal(AmountKind.AtLeast, gain.Kind);
            Assert.Equal(KettleWhy.FullKettle, gain.Why);
            Assert.Equal(8, gain.Amount);
            Assert.Equal(8, gain.BaseYield);
            Assert.Equal(92, gain.BaseBar);
            Assert.True(gain.BaselineCarried);
            Assert.False(gain.BaselineFromMemory);

            // A late death replays the first packet using the same carried value and territory.
            ledger.Add(3, 190, 1, 6, 2, 0, 0, 0, 0, 0);
            Assert.Equal(gain, ledger.Entries.Single(e => e.Seq == 2).Kettle);
            Assert.Equal(3, ledger.LinkOf(2)!.OwnerDeathSeq);
            Packet(ledger, 4, 300, 9, 100);
            var next = Pair(ledger, 310).Amount;
            Assert.Equal(0, next.Amount);
            Assert.False(next.BaselineCarried);
            ledger.EnsureScope(Guid.Empty, 628, 1);
            ledger.EnsureScope(Visit, 763, 1);
            Packet(ledger, 5, 400, 9, 100);
            var updated = Pair(ledger, 410).Amount;
            Assert.Equal(0, updated.Amount);
            Assert.Equal(9, updated.BaseYield);
            Assert.Equal(100, updated.BaseBar);
            Assert.True(updated.BaselineCarried);
        }
    }

    [Theory]
    [InlineData(763u, 1u)]
    [InlineData(628u, 0u)]
    public void CarriedBaselineRequiresSameTerritoryAndDirector(uint territory, uint directorOffset)
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, 763, 1);
        Packet(ledger, 1, 100, 8, 92, 2);
        ledger.EnsureScope(Guid.Empty, territory, 1);
        Packet(ledger, 2, 200, 9, 100, director: Director + directorOffset);
        var gain = Pair(ledger, 210).Amount;
        Assert.Equal(AmountKind.Unknown, gain.Kind);
        Assert.Equal(KettleWhy.NoBaseline, gain.Why);
        Assert.Null(gain.BaseYield);
        Assert.Null(gain.BaseBar);
        Assert.False(gain.BaselineCarried);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void RecordingChangeResetAndGapDropCarriedBaseline(int reset)
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, 763, 1);
        Packet(ledger, 1, 100, 8, 92, 2);
        ledger.EnsureScope(Guid.Empty, 628, 1);
        if (reset == 1) ledger.Reset("reset");
        if (reset == 2) ledger.MarkGap("gap");
        ledger.EnsureScope(Visit, 763, reset == 0 ? 2 : 1);
        Packet(ledger, 2, 200, 9, 100);
        var gain = Pair(ledger, 210).Amount;
        Assert.Equal(AmountKind.Unknown, gain.Kind);
        Assert.Equal(KettleWhy.NoBaseline, gain.Why);
        Assert.Null(gain.Amount);
        Assert.False(gain.BaselineCarried);
    }

    [Fact]
    public void DisablePreventsReusingCarriedBaseline()
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, 763, 1);
        Packet(ledger, 1, 100, 8, 92, 2);
        ledger.EnsureScope(Guid.Empty, 628, 1);
        ledger.Disable("hook");
        ledger.EnsureScope(Visit, 763, 1);
        Packet(ledger, 2, 200, 9, 100);
        Assert.True(ledger.Disabled);
        Assert.Equal(PacketPath.Off, ledger.PathState);
        Assert.Empty(ledger.Entries);
        Assert.Null(ledger.PairLight(false, 210));
    }

    [Fact]
    public void MemoryVisitMismatchKeepsPacketBaselineAndMemoryTakesPriorityOverCarried()
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, 763, 1);
        Packet(ledger, 1, 100, 8, 92, 2);
        ledger.NoteMemoryBaseline(Guid.Empty, 8, 95, 200);
        Packet(ledger, 2, 300, 9, 100);
        var gain = Pair(ledger, 310).Amount;
        Assert.Equal(5, gain.Amount);
        Assert.True(gain.BaselineFromMemory);
        Assert.False(gain.BaselineCarried);

        // A same-tick memory reading is ineligible, leaving the carried packet value available.
        ledger.Reset("reset");
        ledger.EnsureScope(Visit, 763, 1);
        Packet(ledger, 3, 400, 8, 92, 2);
        ledger.NoteMemoryBaseline(Guid.Empty, 8, 95, 500);
        Packet(ledger, 4, 500, 9, 100);
        var carried = Pair(ledger, 510).Amount;
        Assert.Equal(8, carried.Amount);
        Assert.True(carried.BaselineCarried);
        Assert.False(carried.BaselineFromMemory);
    }

    [Theory]
    [InlineData(64u)]
    [InlineData(65u)]
    public void CarriedBaselineLimitClearsMoreThanSixtyFourEntries(uint count)
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, 763, 1);
        for (uint i = 0; i < count; i++) Packet(ledger, i + 1, 100 + i, 8, 92, 2, Director + i);
        ledger.EnsureScope(Guid.Empty, 763, 1);
        Packet(ledger, 66, 200, 9, 100);
        var gain = Pair(ledger, 210).Amount;
        Assert.Equal(count > 64 ? KettleWhy.NoBaseline : KettleWhy.FullKettle, gain.Why);
        Assert.Equal(count <= 64, gain.BaselineCarried);
    }

    [Fact]
    public void FullKettleNoChangePackets()
    {
        var ledger = new PacketLedger();
        Packet(ledger, 1, 100, 8, 92, 2);
        Pair(ledger, 110);
        Packet(ledger, 2, 200, 9, 100);
        var filled = Pair(ledger, 210).Amount;
        Assert.Equal(AmountKind.AtLeast, filled.Kind);
        Assert.Equal(8, filled.Amount);
        for (var i = 0; i < 2; i++)
        {
            var tick = 300 + i * 100;
            var death = 3 + i * 2;
            ledger.Add(death, tick - 10, (uint)death, 6, 2, 0, 0, 0, 0, 0);
            Packet(ledger, death + 1, tick, 0, 0, 0);
            ledger.AddNotice(1_000_000 + tick, 9027, tick + 10, []);
            var pair = Assert.IsType<LightPairing>(ledger.PairLight(false, tick + 10));
            Assert.Equal(death + 1, pair.PacketSeq);
            Assert.Equal(death, pair.Link!.OwnerDeathSeq);
            Assert.Equal(AmountKind.Full, pair.Amount.Kind);
            Assert.Equal(KettleWhy.FullKettle, pair.Amount.Why);
            Assert.Null(pair.Amount.Amount);
            Assert.Equal(9, pair.Amount.BaseYield);
            Assert.Equal(100, pair.Amount.BaseBar);
            var stamped = PacketLightRecords.Stamp(new Observation { GainAmount = 10, GainAtLeast = 20 },
                pair, ledger.PathState, ledger.Why, ledger);
            Assert.Equal((byte)5, stamped.PktAmountKind);
            Assert.Null(stamped.GainAmount);
            Assert.Null(stamped.GainAtLeast);
            var kettle = PacketLightRecords.Kettle(stamped with { LightDelta = 10 }, ledger.PathState, ledger.Why);
            Assert.Null(kettle.LightDelta);
        }
        Assert.Equal(0, ledger.Stats.UnmatchedLightNotices);
        Assert.Equal(0, ledger.Stats.UnmatchedKettlePackets);
        Packet(ledger, 7, 500, 9, 100);
        var unchanged = Pair(ledger, 510).Amount;
        Assert.Equal(9, unchanged.BaseYield);
        Assert.Equal(100, unchanged.BaseBar);
        Assert.Equal(0, unchanged.Amount);
        Packet(ledger, 8, 600, 0, 31, 255);
        Assert.Equal(AmountKind.Forge, Pair(ledger, 610, true).Amount.Kind);
        Packet(ledger, 9, 700, 0, 41);
        var gain = Pair(ledger, 710).Amount;
        Assert.Equal(AmountKind.Exact, gain.Kind);
        Assert.Equal(10, gain.Amount);
        Assert.Equal(31, gain.BaseBar);

        // Replay must classify Full before looking for its death owner or notice pairing.
        ledger.Add(10, 250, 0, 12, 0, 0, 0, 0, 0, 0);
        Assert.Equal(AmountKind.Full, ledger.Entries.Single(e => e.Seq == 4).Kettle!.Kind);
        Assert.Equal(3, ledger.LinkOf(4)!.OwnerDeathSeq);
        Assert.Equal(0, ledger.Stats.UnmatchedLightNotices);
        Assert.Equal(0, ledger.Stats.UnmatchedKettlePackets);
    }

    [Fact]
    public void ZeroZeroWithoutKnownBaselineIsNotABaseline()
    {
        var ledger = new PacketLedger();
        Packet(ledger, 1, 100, 0, 0, 0);
        var unknown = Assert.Single(ledger.Entries).Kettle!;
        Assert.Equal(AmountKind.Unknown, unknown.Kind);
        Assert.Equal(KettleWhy.UnclassifiedA5, unknown.Why);
        Assert.Null(unknown.Amount);
        Assert.Null(unknown.BaseYield);
        Assert.Null(unknown.BaseBar);
        Packet(ledger, 2, 200, 0, 10);
        Assert.Equal(KettleWhy.NoBaseline, Pair(ledger, 210).Amount.Why);
        Packet(ledger, 3, 300, 0, 20);
        var gain = Pair(ledger, 310).Amount;
        Assert.Equal(AmountKind.Exact, gain.Kind);
        Assert.Equal(10, gain.Amount);
        Assert.Equal(10, gain.BaseBar);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullNoChangeUsesMemoryOrCarriedBaselineWithoutReplacingIt(bool fromMemory)
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, 763, 1);
        if (fromMemory) ledger.NoteMemoryBaseline(Visit, 9, 100, 1);
        else
        {
            Packet(ledger, 1, 10, 9, 100);
            ledger.EnsureScope(Guid.Empty, 763, 1);
        }
        Packet(ledger, 2, 100, 0, 0, 0);
        ledger.AddNotice(3, 9027, 110, []);
        var full = Assert.IsType<LightPairing>(ledger.PairLight(false, 110)).Amount;
        Assert.Equal(AmountKind.Full, full.Kind);
        Assert.Equal(9, full.BaseYield);
        Assert.Equal(100, full.BaseBar);
        Assert.Equal(fromMemory, full.BaselineFromMemory);
        Assert.Equal(!fromMemory, full.BaselineCarried);
        Packet(ledger, 4, 200, 9, 100);
        var gain = Pair(ledger, 210).Amount;
        Assert.Equal(0, gain.Amount);
        Assert.Equal(fromMemory, gain.BaselineFromMemory);
        Assert.Equal(!fromMemory, gain.BaselineCarried);
    }

    [Fact]
    public void ZeroZeroWithoutFullBaselineKeepsValueAndMemoryEligibility()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Visit, 0, 10, 1);
        Packet(ledger, 1, 100, 0, 0, 0);
        var unknown = Assert.Single(ledger.Entries).Kettle!;
        Assert.Equal(AmountKind.Unknown, unknown.Kind);
        Assert.Equal(KettleWhy.UnclassifiedA5, unknown.Why);
        Assert.Equal(0, unknown.BaseYield);
        Assert.Equal(10, unknown.BaseBar);
        // The notification must not block an earlier memory value for another director.
        Packet(ledger, 2, 200, 0, 20, director: Director + 1);
        var gain = Pair(ledger, 210).Amount;
        Assert.Equal(AmountKind.Exact, gain.Kind);
        Assert.Equal(10, gain.Amount);
        Assert.True(gain.BaselineFromMemory);
        Packet(ledger, 3, 300, 0, 0, 0, director: Director + 1);
        Assert.Equal(KettleWhy.UnclassifiedA5, ledger.Entries.Single(e => e.Seq == 3).Kettle!.Why);
        Packet(ledger, 4, 400, 0, 30, director: Director + 1);
        Assert.Equal(10, Pair(ledger, 410).Amount.Amount);
    }

    [Fact]
    public void ZeroZeroPacketsDoNotSeedPrefixBaselinesAfterExpiry()
    {
        var ledger = new PacketLedger();
        Packet(ledger, 1, 100, 9, 100);
        Packet(ledger, 2, 200, 0, 0, 0);
        Packet(ledger, 3, 300, 0, 0, 0);
        ledger.Settle(1_000_000);
        ledger.Advance(PacketLedger.KeepUs + 1_000_000);
        Assert.Empty(ledger.Entries);
        Packet(ledger, 5, PacketLedger.KeepUs + 2_000_000, 9, 100);
        var gain = Pair(ledger, PacketLedger.KeepUs + 2_000_010).Amount;
        Assert.Equal(AmountKind.AtLeast, gain.Kind);
        Assert.Equal(0, gain.Amount);
        Assert.Equal(9, gain.BaseYield);
        Assert.Equal(100, gain.BaseBar);
        // Replaying a late packet exercises the expired prefix rather than the live baseline dictionary.
        Packet(ledger, 4, PacketLedger.KeepUs + 1_500_000, 9, 100);
        foreach (var entry in ledger.Entries.Where(e => e.Category == 109))
        {
            Assert.Equal(AmountKind.AtLeast, entry.Kettle!.Kind);
            Assert.Equal(0, entry.Kettle.Amount);
            Assert.Equal(9, entry.Kettle.BaseYield);
            Assert.Equal(100, entry.Kettle.BaseBar);
        }
    }

    [Fact]
    public void FullAndAlreadyFullAreAlwaysBounds()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Visit, 8, 93, 1);
        Packet(ledger, 1, 100, 9, 100);
        var full = Pair(ledger, 110).Amount;
        Assert.Equal(AmountKind.AtLeast, full.Kind);
        Assert.Equal(7, full.Amount);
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

    [Theory]
    [InlineData(200L)]
    [InlineData(300L)]
    public void LaterMemoryDoesNotHideEarlierMemoryBehindCarriedBaseline(long laterTick)
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, 763, 1);
        Packet(ledger, 1, 10, 8, 92);
        ledger.EnsureScope(Guid.Empty, 763, 1);
        ledger.NoteMemoryBaseline(Guid.Empty, 8, 95, 100);
        ledger.NoteMemoryBaseline(Guid.Empty, 9, 100, laterTick);

        Packet(ledger, 3, 200, 9, 100);
        var amount = Assert.Single(ledger.Entries).Kettle!;
        Assert.Equal(AmountKind.AtLeast, amount.Kind);
        Assert.Equal(5, amount.Amount);
        Assert.Equal(8, amount.BaseYield);
        Assert.Equal(95, amount.BaseBar);
        Assert.True(amount.BaselineFromMemory);
        Assert.False(amount.BaselineCarried);

        ledger.Add(2, 190, 1, 6, 2, 0, 0, 0, 0, 0);
        Assert.Equal(amount, ledger.Entries.Single(e => e.Seq == 3).Kettle);
        Assert.Equal(2, ledger.LinkOf(3)!.OwnerDeathSeq);
        Assert.Equal(amount, Pair(ledger, 210).Amount);
        Assert.False(ledger.Disabled);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SameTickMemoryKeepsFullOwnershipAndPairingAfterRederivation(bool carry, bool memoryFirst)
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, 763, 1);
        if (carry)
        {
            Packet(ledger, 1, 10, 8, 92);
            ledger.EnsureScope(Guid.Empty, 763, 1);
        }
        var visit = carry ? Guid.Empty : Visit;
        ledger.NoteMemoryBaseline(visit, 9, 100, 100);
        ledger.Add(3, 190, 1, 6, 2, 0, 0, 0, 0, 0);
        ledger.AddNotice(4, 557, 195, []);
        if (memoryFirst) ledger.NoteMemoryBaseline(visit, 9, 100, 200);
        Packet(ledger, 5, 200, 0, 0, 0);
        if (!memoryFirst) ledger.NoteMemoryBaseline(visit, 9, 100, 200);
        ledger.AddNotice(6, 9027, 210, []);
        var pair = Assert.IsType<LightPairing>(ledger.PairingOf(6));
        Assert.Equal(AmountKind.Full, pair.Amount.Kind);
        Assert.Null(pair.Amount.Amount);
        Assert.True(pair.Amount.BaselineFromMemory);
        Assert.False(pair.Amount.BaselineCarried);
        Assert.Equal(3, pair.Link!.OwnerDeathSeq);

        // An unrelated earlier entry must not change the full baseline, ownership or full notice.
        ledger.Add(2, 150, 0, 12, 0, 0, 0, 0, 0, 0);
        var replayed = Assert.IsType<LightPairing>(ledger.PairingOf(6));
        Assert.Equal(pair.Amount, replayed.Amount);
        Assert.Equal(5, replayed.PacketSeq);
        Assert.Equal(3, replayed.Link!.OwnerDeathSeq);
        Assert.Equal(5, ledger.RewardsOf(3).KettlePacketSeq);
        Assert.Equal(LinkVerdict.Linked, ledger.LinkOf(5)!.Verdict);

        // Full uses the same reward slot as a classified gain, so a second packet cannot reuse the death.
        Packet(ledger, 7, 220, 9, 100);
        Assert.Equal(LinkVerdict.Open, ledger.LinkOf(7)!.Verdict);
        Pair(ledger, 230);
        var report = ledger.Settle(1_000_000);
        Assert.Equal(0, report.UnmatchedPackets);
        Assert.Equal(0, report.UnmatchedNotices);
        Assert.Equal(0, report.Stats.UnmatchedKettlePackets);
        Assert.Equal(0, report.Stats.Imbalanced);
        Assert.Equal(Balance.NotCheckable, ledger.BalanceOf(5));
        Assert.False(ledger.Disabled);
    }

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
