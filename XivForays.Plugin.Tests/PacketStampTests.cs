using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

[Collection("Capture key")] // the capture sequence is global: these tests use small literal sequence numbers
public class PacketStampTests
{
    public PacketStampTests() => CaptureKeyFloor.Raise();

    private const uint Director = 0x80040001;
    private static readonly Guid Track = new(1, 0, 0, new byte[8]);
    private static readonly Observation Owner = new()
    {
        GameId = 71, EnemyTrackId = Track, Form = 3, IsMutated = true, IsAdapted = true,
        EnemyCombatLevel = 70, EnemyElementalLevel = 60
    };

    public static IEnumerable<object[]> Cases()
    {
        foreach (var kind in new[] { ObservationKind.Chain, ObservationKind.KettleLight, ObservationKind.LightGain, ObservationKind.ElementalExp })
            foreach (var verdict in new[] { LinkVerdict.Linked, LinkVerdict.GroupedSeveralDeaths, LinkVerdict.GroupedDeathAndFate,
                         LinkVerdict.FateAssociated, LinkVerdict.Open })
                yield return [(int)kind, (byte)verdict];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void RewardKindsStampTheRealPairingWithoutChangingExistingLinks(int kindValue, byte verdictValue)
    {
        var kind = (ObservationKind)kindValue;
        var verdict = (LinkVerdict)verdictValue;
        var ledger = new PacketLedger();
        if (verdict is LinkVerdict.Linked or LinkVerdict.GroupedSeveralDeaths or LinkVerdict.GroupedDeathAndFate)
            ledger.Add(1, 100, 11, 6, 99, 0, 0, 0, 0, 0);
        if (verdict == LinkVerdict.GroupedSeveralDeaths) ledger.Add(2, 101, 12, 6, 99, 0, 0, 0, 0, 0);
        if (verdict is LinkVerdict.FateAssociated or LinkVerdict.GroupedDeathAndFate)
            ledger.Add(3, 102, 0, 2353, 15, 7, 0, 0, 0, 0);
        if (kind == ObservationKind.Chain) ledger.Add(4, 110, 0, 12, 7, 3000, 0, 0, 0, 0);
        else if (kind == ObservationKind.ElementalExp) ledger.Add(4, 110, 0, 109, Director, 0x80000010, 123, 500, 23, 10);
        else ledger.Add(4, 110, 0, 109, Director, 6, 0, 10, 1, 0);
        var pair = kind == ObservationKind.Chain ? ledger.PairChain(7, 120) :
            kind == ObservationKind.ElementalExp ? ledger.PairExp(23, 120) : ledger.PairLight(false, 120);
        var original = new Observation { Kind = kind, DefeatTrackId = Track, ExpLinkMethod = 0, EnemyCandidates = 6 };
        var result = PacketStamp.ForNotice(original, pair, ledger.PathState, ledger.Why, ledger, ledger.Entries.Single(e => e.Seq == 4));
        Assert.Equal(4, result.PktSeq);
        Assert.Equal(verdictValue, result.PktVerdict);
        Assert.Equal(verdict == LinkVerdict.Linked ? 1L : (long?)null, result.PktOwnerSeq);
        Assert.Equal(verdict == LinkVerdict.GroupedSeveralDeaths ? new long[] { 1, 2 } :
            verdict is LinkVerdict.Linked or LinkVerdict.GroupedDeathAndFate ? new long[] { 1 } : null, result.PktCandidates);
        Assert.Equal(Track, result.DefeatTrackId);
        Assert.Equal(original.ExpLinkMethod, result.ExpLinkMethod);
        Assert.Equal(original.EnemyCandidates, result.EnemyCandidates);
        Assert.Null(result.PktBalance);
        if (kind == ObservationKind.Chain)
        {
            Assert.Equal(7u, result.PktChainNumber);
            Assert.Equal(3000u, result.PktChainSecondsX100);
        }
        if (kind == ObservationKind.ElementalExp)
        {
            Assert.Equal(123u, result.PktExpTotalAfter);
            Assert.Equal(500u, result.PktExpToNext);
            Assert.Equal(23u, result.PktExpAmount);
            Assert.Equal(10u, result.PktExpBonus);
        }
        if (kind is ObservationKind.KettleLight or ObservationKind.LightGain)
        {
            var tracks = new[] { Track, new Guid(2, 0, 0, new byte[8]) };
            result = PacketStamp.LightIdentity(result, Owner, tracks);
            Assert.Equal(verdict == LinkVerdict.Linked ? Owner.GameId : null, result.GameId);
            Assert.Equal(verdict == LinkVerdict.Linked ? Track : (Guid?)null, result.DefeatTrackId);
            Assert.Equal(verdict == LinkVerdict.Linked ? Owner.Form : null, result.Form);
            Assert.Equal(verdict == LinkVerdict.Linked ? Owner.EnemyCombatLevel : null, result.EnemyCombatLevel);
            Assert.Equal(kind == ObservationKind.KettleLight && verdict is LinkVerdict.GroupedSeveralDeaths or LinkVerdict.GroupedDeathAndFate
                ? tracks : null, result.LightCandidateTracks);
        }
    }

    [Theory]
    [InlineData(9)] [InlineData(10)] [InlineData(13)] [InlineData(20)] [InlineData(22)] [InlineData(25)]
    public void OffAndUnpairedKindsHaveNoPacketNumbers(int kind)
    {
        var original = new Observation { Kind = (ObservationKind)kind, PktSeq = 4, PktOwnerSeq = 1,
            PktVerdict = 1, PktCandidates = [1], PktBalance = 1, PktExpAmount = 4, PktChainNumber = 7,
            PktFateSeqs = [2], PktFateTicksUs = [100], PktFateCategories = [2353], PktFateIds = [71], PktFateStates = [5] };
        foreach (var off in new[] { false, true })
        {
            var result = PacketStamp.ForNotice(original, null, off ? PacketPath.Off : PacketPath.On, PacketPathWhy.Guard, new PacketLedger());
            Assert.Equal(off ? (byte)0 : (byte)2, result.PacketPath);
            Assert.Equal((byte)(off ? PacketPathWhy.Guard : PacketPathWhy.Unpaired), result.PacketPathWhy);
            Assert.Null(result.PktSeq); Assert.Null(result.PktVerdict); Assert.Null(result.PktOwnerSeq);
            Assert.Null(result.PktCandidates); Assert.Null(result.PktBalance);
            Assert.Null(result.PktExpAmount); Assert.Null(result.PktChainNumber);
            Assert.Null(result.PktFateSeqs); Assert.Null(result.PktFateTicksUs); Assert.Null(result.PktFateCategories);
            Assert.Null(result.PktFateIds); Assert.Null(result.PktFateStates);
        }
    }

    [Fact]
    public void DefeatSequenceJoinsTheOwnerAndAmbiguityIsRetained()
    {
        var ledger = new PacketLedger();
        ledger.Add(11, 100, 71, 6, 91, 0, 0, 0, 0, 0);
        ledger.Add(12, 101, 72, 6, 91, 0, 0, 0, 0, 0);
        var result = PacketStamp.ForNotice(new Observation { Kind = ObservationKind.SelfDefeat }, ledger.PairDefeat(110),
            ledger.PathState, ledger.Why, ledger);
        Assert.Equal(11, result.PktSeq);
        Assert.True(result.PktAmbiguous);
        Assert.Null(result.PktOwnerSeq);
        Assert.Null(result.PktVerdict);
    }

    [Fact]
    public void BalanceIsOnlyStampedWhenKnownAtEmitAndOffClearsIt()
    {
        var ledger = new PacketLedger();
        ledger.Add(1, 100, 71, 6, 91, 0, 0, 0, 0, 0);
        ledger.Add(2, 110, 0, 109, Director, 0x80000010, 123, 500, 23, 10);
        var record = PacketStamp.ForNotice(new Observation { Kind = ObservationKind.ElementalExp }, ledger.PairExp(23, 120),
            ledger.PathState, ledger.Why, ledger);
        Assert.Null(PacketStamp.AtEmit(record, ledger.PathState, ledger.Why, ledger.BalanceOf(2)).PktBalance);
        ledger.Settle(1_000_000);
        Assert.Equal((byte)Balance.Balanced, PacketStamp.AtEmit(record, ledger.PathState, ledger.Why, ledger.BalanceOf(2)).PktBalance);
        Assert.Null(PacketStamp.AtEmit(record, PacketPath.Off, PacketPathWhy.Guard, Balance.Balanced).PktBalance);
        Assert.Equal((byte)Balance.Imbalanced, PacketStamp.AtEmit(record, PacketPath.On, PacketPathWhy.None, Balance.Imbalanced).PktBalance);
        Assert.Equal((byte)Balance.NotCheckable, PacketStamp.AtEmit(record, PacketPath.On, PacketPathWhy.None, Balance.NotCheckable).PktBalance);
    }

    [Fact]
    public void LightStampPreservesVerdictAndDelayedKind22Balance()
    {
        var ledger = new PacketLedger();
        ledger.NoteMemoryBaseline(Track, 0, 0, 1);
        ledger.Add(1, 100, 71, 6, 91, 0, 0, 0, 0, 0);
        ledger.Add(2, 110, 0, 109, Director, 6, 0, 10, 1, 0);
        var notice = PacketLightRecords.Stamp(new Observation(), ledger.PairLight(false, 120), ledger.PathState, ledger.Why, ledger);
        var record = GainRecords.Build(new PendingGain(0, 1800, notice, null, 9020, 1, []), null, null, null);
        ledger.Settle(1_800_000);
        record = PacketStamp.AtEmit(PacketStamp.LightIdentity(record, Owner), ledger.PathState, ledger.Why, ledger.BalanceOf(2));
        Assert.Equal(1L, record.PktOwnerSeq); Assert.Equal((byte)1, record.PktVerdict);
        Assert.Equal((byte)1, record.PktBalance); Assert.Equal(10, record.GainAmount);
        Assert.Equal(Track, record.DefeatTrackId);
        Assert.Equal((byte)70, record.EnemyCombatLevel);
    }

    [Fact]
    public void NullPacketFieldsDoNotAlterOldStyleJson()
    {
        var record = new Observation { Kind = ObservationKind.Chain, ChainNumber = 7 };
        Assert.Equal("{\"kind\":10,\"observedAtMs\":0,\"visitId\":\"00000000-0000-0000-0000-000000000000\",\"territoryId\":0,\"mapId\":0,\"chainNumber\":7}",
            JsonSerializer.Serialize(record, ObservationJson.Options));
    }
}
