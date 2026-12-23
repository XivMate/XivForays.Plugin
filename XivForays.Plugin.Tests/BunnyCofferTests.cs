using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using static XivMate.DataGathering.Forays.Dalamud.Core.FieldworkRows;

namespace XivForays.Plugin.Tests;

public class BunnyCofferTests
{
    private sealed class Capture
    {
        public readonly BunnyCofferMatcher Matcher = new();
        public readonly List<Observation> Records = [];
        public static readonly Guid Visit = new(1, 0, 0, new byte[8]);

        public static Observation Context(long at, Guid? visit = null, uint territory = 1, long? unixMs = null) => new()
        {
            VisitId = visit ?? Visit, TerritoryId = territory, MapId = 2, ObservedAtMs = unixMs ?? 100_000 + at
        };

        public void Found(long at = 1000, long? unixMs = null) =>
            Matcher.Found(Context(at, unixMs: unixMs), at, Records.Add);

        public void Seen(long at = 3000, ulong id = 11, float distance = 5, long? unixMs = null,
            uint baseId = 12, byte grade = 3, Vector3? position = null)
        {
            var cofferPosition = position ?? new Vector3(1, 2 + distance, 3);
            var playerPosition = cofferPosition - new Vector3(0, distance, 0);
            Matcher.Seen(new CofferSighting(id, baseId, grade, cofferPosition, playerPosition,
                unixMs ?? 100_000 + at, at));
        }

        public void Gone(long at, ulong id = 11) => Matcher.Gone(id, 12, at);
        public void Loot(long at, uint item = 20, uint quantity = 2, bool defeat = false, bool fate = false, ulong? coffer = null) =>
            Matcher.Loot(item, quantity, at, defeat, fate, coffer);
        public void Tick(long at) => Matcher.Tick(at, Records.Add);
        public void End(long at) => Matcher.EndVisit(at, Records.Add);
    }

    private static bool HasFlag(Observation record, byte flag) => (record.Flags.GetValueOrDefault() & flag) != 0;

    [Fact]
    public void SilverCofferSightedAtThirtyYalmsOpensWithItemsAndGil()
    {
        var capture = new Capture();
        capture.Found(0, unixMs: 1795910396124);
        capture.Seen(1365, id: 1073765305, distance: 30, unixMs: 1795910397489, baseId: 2009531, grade: 2,
            position: new Vector3(-70.92f, 672.88f, -193.45f));
        capture.Loot(5354, 24009, 1);
        capture.Loot(5354, 18018, 1);
        capture.Loot(5354, 1, 25000);
        capture.Tick(10_001);
        capture.End(5355 + CofferClaimHoldMs);

        var record = Assert.Single(capture.Records);
        Assert.Equal(ObservationKind.BunnyCoffer, record.Kind);
        Assert.Equal(BunnyCofferOutcome.Opened, record.CofferOutcome);
        Assert.Equal(1073765305UL, record.ObjectId);
        Assert.Equal(2009531u, record.GameId);
        Assert.Equal((byte)2, record.TreasureGrade);
        Assert.Equal(30f, record.PairDistance);
        Assert.Equal(1795910396124L, record.NoticeAtMs);
        Assert.Equal(1795910397489L, record.PairedAtMs);
        Assert.Equal(1365L, record.PairedFromNoticeMs);
        Assert.Equal([[24009, 1], [18018, 1], [1, 25000]], record.ReceivedItems);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(11ul, true)]
    [InlineData(22ul, false)]
    public void APickupThatNamesAnotherCofferDoesNotOpenThisOne(ulong? named, bool opened)
    {
        var capture = new Capture();
        capture.Found(0);
        capture.Seen(100, id: 11, distance: 2);
        capture.Seen(200, id: 22, distance: 4);
        capture.Loot(500, coffer: named);
        capture.Tick(10_001);
        capture.End(1000 + CofferClaimHoldMs);
        var record = Assert.Single(capture.Records);
        Assert.Equal(11UL, record.ObjectId);
        Assert.Equal(opened, record.CofferOutcome == BunnyCofferOutcome.Opened);
        Assert.Equal(opened ? 1 : 0, record.ReceivedItems?.Length ?? 0);
    }

    [Fact]
    public void OpenedCofferCarriesSightAndEachLootNoticeEvenIfTheUtcClockChanges()
    {
        var capture = new Capture();
        capture.Found();
        capture.Seen(unixMs: 90_000);
        capture.Loot(7000, 1, 100);
        capture.Loot(7200, 21, 2);
        capture.Gone(8000);
        capture.Tick(22_000);
        capture.End(25_000);

        var record = Assert.Single(capture.Records);
        Assert.Equal(ObservationKind.BunnyCoffer, record.Kind);
        Assert.Equal(BunnyCofferOutcome.Opened, record.CofferOutcome);
        Assert.Equal(11UL, record.ObjectId);
        Assert.Equal(12u, record.GameId);
        Assert.Equal((byte)3, record.TreasureGrade);
        Assert.Equal(7f, record.Y);
        Assert.Equal(2f, record.PlayerY);
        Assert.Equal(5f, record.PairDistance);
        Assert.Equal(101_000L, record.NoticeAtMs);
        Assert.Equal(90_000L, record.PairedAtMs);
        Assert.Equal(2000L, record.PairedFromNoticeMs);
        Assert.Equal(4000L, record.OpenedAtMs);
        Assert.Equal(5000L, record.GoneAtMs);
        Assert.Equal(new[] { 1, 100 }, record.ReceivedItems![0]);
        Assert.Equal(new[] { 21, 2 }, record.ReceivedItems[1]);
        Assert.Equal(new[] { 4000, 4200 }, record.LootFromPairedMs);
    }

    [Fact]
    public void LootAloneIsEnoughForOpened()
    {
        var capture = new Capture();
        capture.Found();
        capture.Seen();
        capture.Loot(7000);
        capture.Tick(33_001);

        var record = Assert.Single(capture.Records);
        Assert.Equal(BunnyCofferOutcome.Opened, record.CofferOutcome);
        Assert.Null(record.GoneAtMs);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void LootWithAnExistingDropOrFateLinkDoesNotMatch(bool defeat, bool fate)
    {
        var capture = new Capture();
        capture.Found();
        capture.Seen();
        capture.Loot(7000, defeat: defeat, fate: fate);
        capture.Gone(8000);
        capture.Tick(12_000);

        var record = Assert.Single(capture.Records);
        Assert.Equal(BunnyCofferOutcome.Vanished, record.CofferOutcome);
        Assert.Empty(record.ReceivedItems!);
    }

    // Recorded in Pagos and Pyros, 12 and 13 Dec 2026: another player killed something shortly before or after the coffer was
    // opened, and the coffer record came out empty. Times are milliseconds from the sighting.
    [Theory]
    [InlineData(2009532u, 1997L, new uint[] { 23347, 3, 23348, 3, 5718, 1, 1, 10_000 })]
    [InlineData(2009532u, -3305L, new uint[] { 5718, 1, 1, 10_000 })]
    [InlineData(2009532u, -1770L, new uint[] { 24008, 2, 5683, 2, 1, 10_000 })]
    public void AnotherPlayersKillNearbyDoesNotEmptyTheCoffer(uint coffer, long defeatFromLoot, uint[] items)
    {
        const long opened = 7000;
        var capture = new Capture();
        capture.Found();
        capture.Seen(baseId: coffer, grade: 1);
        var ledger = new PacketLedger();
        ledger.EnsureScope(Capture.Visit, ForayZones.EurekaPagos, 1);
        if (defeatFromLoot < 0)
        {
            ledger.Add(1, (opened + defeatFromLoot) * 1000, 0x40000001, 6, 0x10000002, 0, 0, 0, 0, 0);
            capture.Matcher.Defeat(opened + defeatFromLoot);
        }
        for (var i = 0; i < items.Length; i += 2)
            if (items[i] != 1)
                ledger.Add(10 + i, opened * 1000 - 6000 + i, 0x10000001, 517, items[i + 1] == 1 ? 1232u : 1233u, items[i],
                    items[i + 1] == 1 ? 0 : items[i + 1], 0, 0, 0);
        for (var i = 0; i < items.Length; i += 2)
        {
            var row = items[i] == 1 ? 1258u : items[i + 1] == 1 ? 1232u : 1233u;
            var loot = new Observation
            {
                VisitId = Capture.Visit, TerritoryId = ForayZones.EurekaPagos, Kind = ObservationKind.Loot,
                GameId = items[i], Quantity = items[i + 1], NoticeRow = row
            };
            if (row != 1258)
                loot = PacketLootRecords.StampRow(loot, row, (int)items[i], opened * 1000, ledger, _ => null);
            capture.Matcher.Loot(items[i], items[i + 1], opened, defeatFromLoot < 0, false, null,
                PacketLootRecords.ProvenWithoutKill(loot));
        }
        if (defeatFromLoot > 0)
            capture.Matcher.Defeat(opened + defeatFromLoot);
        capture.Matcher.Gone(11, coffer, 14_000);
        capture.Tick(30_000);

        var record = Assert.Single(capture.Records);
        Assert.Equal(BunnyCofferOutcome.Opened, record.CofferOutcome);
        Assert.Equal(items.Chunk(2).Select(p => p.Select(v => (int)v).ToArray()), record.ReceivedItems);
        Assert.True(HasFlag(record, CofferFlagDefeat));
    }

    [Theory]
    [InlineData(94_000L, false)] // 12 Dec 2026 16:19:03: a kill 94 ms before the award stays a rival.
    [InlineData(150_001L, true)]
    public void AKillInTheAwardsOwnSpanProvesNothing(long deathBeforeUs, bool proven)
    {
        const long award = 5_000_000;
        var ledger = new PacketLedger();
        ledger.EnsureScope(Capture.Visit, ForayZones.EurekaPagos, 1);
        ledger.Add(1, award - deathBeforeUs, 0x40000001, 6, 0x10000002, 0, 0, 0, 0, 0);
        ledger.Add(2, award, 0x10000001, 517, 1232, 18020, 0, 0, 0, 0);
        var loot = PacketLootRecords.StampRow(new Observation
        {
            VisitId = Capture.Visit, TerritoryId = ForayZones.EurekaPagos, Kind = ObservationKind.Loot,
            GameId = 18020, Quantity = 1, NoticeRow = 1232
        }, 1232, 18020, award + 12_787, ledger, _ => null);
        Assert.Equal(proven, PacketLootRecords.ProvenWithoutKill(loot));
        // The hit check says it was a stranger's: it paid the player nothing.
        if (!proven) Assert.True(PacketLootRecords.ProvenWithoutKill(loot with { PktVerdict = (byte)LinkVerdict.Open, HitProof = (byte)HitProof.NotOurs }));
        Assert.False(PacketLootRecords.ProvenWithoutKill(loot with { PktVerdict = (byte)LinkVerdict.Open, PktCandidates = [1], HitProof = (byte)HitProof.SeenLate }));
        Assert.False(PacketLootRecords.ProvenWithoutKill(loot with { TerritoryId = 920 }));
        Assert.False(PacketLootRecords.ProvenWithoutKill(loot with { PktSeq = null, PacketPath = 2, PktVerdict = null }));
    }

    [Theory]
    [InlineData(1000u, 7000L)]   // Challenge log gil.
    [InlineData(10_000u, 7051L)] // Not right behind the item.
    public void OtherGilNearAKillStaysOutOfTheCoffer(uint amount, long at)
    {
        var capture = new Capture();
        capture.Found();
        capture.Seen();
        capture.Matcher.Defeat(6000);
        capture.Matcher.Loot(20, 1, 7000, true, false, null, true);
        capture.Loot(at, 1, amount, defeat: true);
        capture.Gone(12_000);
        capture.Tick(30_000);
        Assert.Equal([[20, 1]], Assert.Single(capture.Records).ReceivedItems);
    }

    [Theory]
    [InlineData(4000)]
    [InlineData(10_000)]
    public void NearbyDefeatExcludesLootAndFlagsTheCoffer(long defeatAt)
    {
        var capture = new Capture();
        capture.Found();
        capture.Seen();
        if (defeatAt < 7000)
            capture.Matcher.Defeat(defeatAt);
        capture.Loot(7000);
        if (defeatAt > 7000)
            capture.Matcher.Defeat(defeatAt);
        capture.Gone(12_000);
        capture.Tick(16_000);

        var record = Assert.Single(capture.Records);
        Assert.Equal(BunnyCofferOutcome.Vanished, record.CofferOutcome);
        Assert.True(HasFlag(record, CofferFlagDefeat));
    }

    [Theory]
    [InlineData(16_000, true)]
    [InlineData(16_001, false)]
    public void DisappearanceGraceAcceptsLootThroughItsBoundary(long lootAt, bool opened)
    {
        var capture = new Capture();
        capture.Found();
        capture.Seen();
        capture.Tick(12_000);
        capture.Gone(13_000);
        capture.Tick(16_000);
        Assert.Empty(capture.Records);
        capture.Loot(lootAt);
        capture.Tick(30_000);

        var record = Assert.Single(capture.Records);
        Assert.Equal(opened ? BunnyCofferOutcome.Opened : BunnyCofferOutcome.Vanished, record.CofferOutcome);
        Assert.Equal(10_000L, record.GoneAtMs);
        Assert.True(HasFlag(record, CofferFlagGoneBeforeLoot));
        if (opened)
            Assert.Equal(13_000L, record.OpenedAtMs);
        else
            Assert.Null(record.OpenedAtMs);
    }

    [Fact]
    public void VisibleCofferWithoutLootWaitsAndEndsUnknownExactlyOnce()
    {
        var capture = new Capture();
        capture.Found();
        capture.Seen();
        capture.Tick(40_000);
        Assert.Equal(1, capture.Matcher.PendingCount);
        Assert.Empty(capture.Records);
        capture.End(50_000);
        capture.End(51_000);

        var record = Assert.Single(capture.Records);
        Assert.Equal(BunnyCofferOutcome.Unknown, record.CofferOutcome);
        Assert.Null(record.OpenedAtMs);
        Assert.Null(record.GoneAtMs);
    }

    [Fact]
    public void ZoneChangeEndsTheOldVisitWithItsOwnContextAndClearsItsSightings()
    {
        var capture = new Capture();
        capture.Found();
        capture.Seen();
        capture.End(3400);

        var next = Capture.Context(3500, new Guid(2, 0, 0, new byte[8]), 3);
        capture.Matcher.Found(next, 3500, capture.Records.Add);
        capture.Tick(13_501);

        Assert.Collection(capture.Records,
            old =>
            {
                Assert.Equal(Capture.Visit, old.VisitId);
                Assert.Equal(1u, old.TerritoryId);
                Assert.Equal(BunnyCofferOutcome.Unknown, old.CofferOutcome);
                Assert.Equal(11UL, old.ObjectId);
            },
            current =>
            {
                Assert.Equal(next.VisitId, current.VisitId);
                Assert.Equal(BunnyCofferOutcome.NotSeen, current.CofferOutcome);
                Assert.Null(current.ObjectId);
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnseenOrTooFarInThreeDimensionsEmitsOnlyTheNotice(bool seenTooFar)
    {
        var capture = new Capture();
        capture.Found();
        if (seenTooFar)
            capture.Seen(distance: 45);
        capture.Tick(11_000);
        Assert.Empty(capture.Records);
        capture.Tick(11_001);

        var record = Assert.Single(capture.Records);
        Assert.Equal(BunnyCofferOutcome.NotSeen, record.CofferOutcome);
        Assert.Null(record.GameId);
        Assert.Null(record.ObjectId);
        Assert.Null(record.PlayerX);
        Assert.Null(record.PairedAtMs);
        Assert.Null(record.ReceivedItems);
    }

    [Fact]
    public void TwoCoffersInDifferentScansUseTheCloserFirstSighting()
    {
        var capture = new Capture();
        capture.Found();
        capture.Seen(distance: 8);
        capture.Seen(10_000, id: 13, distance: 3);
        capture.Tick(11_001);
        capture.End(13_000);

        var record = Assert.Single(capture.Records);
        Assert.Equal(13UL, record.ObjectId);
        Assert.True(HasFlag(record, CofferFlagAmbiguous));
    }

    [Fact]
    public void TwoTriggersShareTheWindowAndTakeDifferentCoffers()
    {
        var capture = new Capture();
        capture.Found();
        capture.Found(1200);
        capture.Seen(distance: 2);
        capture.Seen(4000, id: 13, distance: 3);
        capture.End(12_000);

        Assert.Equal(new ulong?[] { 11, 13 }, capture.Records.Select(r => r.ObjectId));
        Assert.All(capture.Records, r => Assert.True(HasFlag(r, CofferFlagAmbiguous)));
    }

    [Fact]
    public void OneCofferCannotBeClaimedTwiceEvenAfterReappearing()
    {
        var capture = new Capture();
        capture.Found();
        capture.Found(1200);
        capture.Seen();
        capture.Gone(4000);
        capture.Seen(5000);
        capture.Tick(15_000);

        Assert.Equal(2, capture.Records.Count);
        Assert.Single(capture.Records.Where(r => r.ObjectId == 11));
        Assert.Single(capture.Records.Where(r => r.CofferOutcome == BunnyCofferOutcome.NotSeen));
    }

    [Fact]
    public void PreNoticeSightingRetainsLootAndUsesASignedOffset()
    {
        var capture = new Capture();
        capture.Seen(1000, distance: 40);
        capture.Loot(2000);
        capture.Found(3000);
        capture.End(14_000);

        var record = Assert.Single(capture.Records);
        Assert.Equal(BunnyCofferOutcome.Opened, record.CofferOutcome);
        Assert.True(HasFlag(record, CofferFlagBeforeNotice));
        Assert.Equal(-2000L, record.PairedFromNoticeMs);
        Assert.Equal(1000L, record.OpenedAtMs);
    }

    [Fact]
    public void OverlappingLootGoesToTheNearestSightingEvenWhenItsNoticeArrivesLater()
    {
        var capture = new Capture();
        capture.Found();
        capture.Seen(distance: 2);
        capture.Seen(5000, id: 13, distance: 3);
        capture.Loot(5200);
        capture.Found(6900);
        capture.Tick(16_900);
        capture.Tick(16_901);
        capture.End(40_000);

        var earlier = Assert.Single(capture.Records.Where(r => r.ObjectId == 11));
        var later = Assert.Single(capture.Records.Where(r => r.ObjectId == 13));
        Assert.Equal(BunnyCofferOutcome.Unknown, earlier.CofferOutcome);
        Assert.Empty(earlier.ReceivedItems!);
        Assert.Equal(BunnyCofferOutcome.Opened, later.CofferOutcome);
        Assert.Equal(200L, later.OpenedAtMs);
        Assert.True(HasFlag(earlier, CofferFlagSharedLoot));
        Assert.True(HasFlag(later, CofferFlagSharedLoot));
    }

    [Fact]
    public void PendingCapEmitsTheOldestAsFlaggedUnknown()
    {
        var capture = new Capture();
        for (var i = 0; i <= CofferPendingCap; i++)
            capture.Found(1000 + i);

        var record = Assert.Single(capture.Records);
        Assert.Equal(101_000L, record.NoticeAtMs);
        Assert.Equal(BunnyCofferOutcome.Unknown, record.CofferOutcome);
        Assert.True(HasFlag(record, CofferFlagPendingLimit));
        Assert.Equal(CofferPendingCap, capture.Matcher.PendingCount);
        capture.End(5000);
        Assert.Equal(CofferPendingCap + 1, capture.Records.Count);
    }

    [Theory]
    [InlineData(9002u, false)]
    [InlineData(10985u, true)]
    public void RowAndEnglishRoutesProduceOneCofferInEitherOrder(uint row, bool fallbackFirst)
    {
        var capture = new Capture();
        var pairing = new BunnyNoticePairing();
        var parsed = EnglishNotices.IsCofferFound("you DISCOVER a treasure coffer! \t");
        var fallback = BunnyNotice.Fallback(Capture.Context(1000), 1000, Vector3.Zero, parsed, null)!.Value;
        var structured = BunnyNotice.Structured(Capture.Context(1000), 1000, Vector3.Zero, row, [])!.Value;
        void Found(BunnyNotice notice) => capture.Matcher.Found(notice.Context, notice.MonoMs, capture.Records.Add);

        pairing.Note(fallbackFirst ? fallback : structured, Found);
        Assert.Equal(1, capture.Matcher.PendingCount);
        pairing.Note(fallbackFirst ? structured : fallback, Found);
        Assert.Equal(1, capture.Matcher.PendingCount);
        capture.Seen();
        capture.End(6000);

        var record = Assert.Single(capture.Records);
        Assert.Equal(11UL, record.ObjectId);
        Assert.False(HasFlag(record, CofferFlagAmbiguous));
    }

    [Fact]
    public void CofferWireRecordContainsOnlyExpectedMembers()
    {
        var capture = new Capture();
        capture.Found();
        capture.Seen(id: 9_007_199_254_740_993UL);
        capture.Loot(7000);
        capture.Gone(8000, id: 9_007_199_254_740_993UL);
        capture.End(9000);
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(Assert.Single(capture.Records), ObservationJson.Options));
        string[] allowed =
        [
            "kind", "visitId", "territoryId", "mapId", "observedAtMs", "objectId", "gameId", "treasureGrade",
            "x", "y", "z", "playerX", "playerY", "playerZ", "pairDistance", "noticeAtMs", "pairedAtMs",
            "pairedFromNoticeMs", "outcome", "openedAtMs", "goneAtMs", "receivedItems", "lootFromPairedMs", "flags"
        ];
        Assert.Equal(allowed.Order(), wire.RootElement.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(29, wire.RootElement.GetProperty("kind").GetInt32());
        Assert.Equal(1, wire.RootElement.GetProperty("outcome").GetInt32());
        Assert.Equal(9_007_199_254_740_993UL, wire.RootElement.GetProperty("objectId").GetUInt64());
    }
}
