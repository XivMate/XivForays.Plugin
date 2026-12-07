using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Job 0022L: item loot in every build and language, level fields, challenge EXP source, roster flag.</summary>
public sealed class Release0023Tests
{
    private static Observation Notice(ObservationKind kind, long at, long ordinal) => new()
    {
        Kind = kind, TerritoryId = 827, ObservedAtMs = at, NoticeMonoMs = at, NoticeOrdinal = ordinal
    };

    // The same loot path the module runs, with no build flag in it: chat or row, then the route pairing.
    private static List<(uint Item, uint Quantity)> Run(IEnumerable<(uint Item, uint Quantity)> chat, string template,
        string name, bool english)
    {
        var pairing = new LootPairing();
        var records = new List<(uint, uint)>();
        long now = 0;
        foreach (var (item, quantity) in chat)
        {
            now += 5000;
            var text = english
                ? quantity == 1 ? $"You obtain a {name}." : $"You obtain {quantity:N0} {name}s."
                : string.Format(template, quantity, name);
            if (LootChatNotice.Read([item], text, name) is { } read &&
                pairing.Records(LootPairing.Route.Fallback, Guid.Empty, read.ItemId, read.Quantity, now))
                records.Add((read.ItemId, read.Quantity ?? 1));
        }
        return records;
    }

    [Fact]
    public void RecordedDevLootReplaysToTheSameRecordsInEnglish()
    {
        Assert.Equal(LootReplayData.Chat, Run(LootReplayData.Chat, "", "Anemos Crystal", true));
    }

    [Theory]
    [InlineData("{0}個の{1}を入手した。")]
    [InlineData("Vous obtenez {0} {1}.")]
    [InlineData("Du erhältst {0}x {1}.")]
    public void RecordedDevLootReplaysToTheSameRecordsInOtherLanguages(string template)
    {
        // Quantity 1 prints no number in English; other languages print or omit it, so only the item and the
        // multi-quantity count are compared strictly.
        var records = Run(LootReplayData.Chat, template, "Anemos Crystal", false);
        Assert.Equal(LootReplayData.Chat.Length, records.Count);
        Assert.Equal(LootReplayData.Chat.Select(c => c.Item), records.Select(r => r.Item));
        Assert.Equal(LootReplayData.Chat.Where(c => c.Quantity > 1).Select(c => c.Quantity),
            records.Zip(LootReplayData.Chat).Where(z => z.Second.Quantity > 1).Select(z => z.First.Quantity));
    }

    [Fact]
    public void RecordedGilRowsGiveTheGilRecords()
    {
        foreach (var (row, item, quantity) in LootReplayData.Rows)
            Assert.Equal((item, quantity), LogNotices.Loot(row, i => i == 0 ? (int)quantity : null));
    }

    [Fact]
    public void ItemNameDigitsAreNotTheQuantity()
    {
        Assert.Equal(3u, LootChatNotice.Quantity("Vous obtenez 3 Pierre de 70.", "Pierre de 70"));
        Assert.Equal(1200u, LootChatNotice.Quantity("1 200 x Foo", "Foo"));
        Assert.Null(LootChatNotice.Quantity("Foo wurde erhalten.", "Foo"));
    }

    [Theory]
    [InlineData("You discard a Foo.")]
    [InlineData("You cast lots on a Foo.")]
    public void EnglishTextThatIsNotAPickupIsNeverTaken(string text) =>
        Assert.Null(LootChatNotice.Read([21801u], text, "Foo"));

    [Fact]
    public void TwoLinksOrNoLinkAreNotAnItemPickup()
    {
        Assert.Null(LootChatNotice.Read([1u, 2u], "Vous obtenez Foo et Bar.", null));
        Assert.Null(LootChatNotice.Read([], "Vous obtenez 5 gils.", null));
        Assert.Equal((1u, (uint?)1200), LootChatNotice.Read([], "You obtain 1,200 gil.", null));
    }

    [Fact]
    public void ChatAndRowOfTheSamePickupMakeOneRecord()
    {
        var pairing = new LootPairing();
        Assert.True(pairing.Records(LootPairing.Route.Structured, Guid.Empty, 21801, 3, 100));
        Assert.False(pairing.Records(LootPairing.Route.Fallback, Guid.Empty, 21801, 3, 150));
    }

    private static PacketLedger LedgerWithGain(long tick = 100)
    {
        var ledger = new PacketLedger();
        ledger.Add(1, tick, 0, 109, 0x80040001, 0x80000010, 150, 1000, 50, 20);
        ledger.AddNotice(2, 9051, tick + 10, [0, 50, 20]);
        Assert.NotNull(ledger.PairExp(50, tick + 10));
        return ledger;
    }

    [Fact]
    public void PartyMemberLevelNoticesNeverSetTheOwnLevels()
    {
        var ledger = LedgerWithGain();
        ledger.AddNotice(3, 9053, 120, [21, 20, 0]); // a party member
        ledger.AddNotice(4, 9053, 125, [11, 10, 0]); // the player
        ledger.AddNotice(5, 9053, 130, [11, 10, 0]); // the same notice again
        var levels = ledger.ExpLevelsOf(1, 10);
        Assert.Equal(new ExpEventLevels(10, 11), levels);
    }

    [Fact]
    public void OnlyPartyMemberLevelNoticesGiveNoLevels()
    {
        var ledger = LedgerWithGain();
        ledger.AddNotice(3, 9053, 120, [21, 20, 0]);
        Assert.Null(ledger.ExpLevelsOf(1, 10));
        Assert.Null(ledger.ExpLevelsOf(1, null));
    }

    [Fact]
    public void TwoOwnLevelsInARowChain()
    {
        var ledger = LedgerWithGain();
        ledger.AddNotice(3, 9053, 120, [11, 10, 0]);
        ledger.AddNotice(4, 9053, 125, [12, 11, 0]);
        Assert.Equal(new ExpEventLevels(10, 12), ledger.ExpLevelsOf(1, 10));
    }

    private static List<Observation> Finish(ExpQueue queue) =>
        queue.Sample(Guid.Empty, new GainSample(7000, null, null, 100, 1000, 20, 20, false), 7000);

    private static void Gain(ExpQueue queue, long at, long ordinal, int amount, int bonus) =>
        queue.Notice(new PendingExp(at, at + 1000, Notice(ObservationKind.ElementalExp, at, ordinal),
            null, FieldworkRows.ExpGainRow, [0, amount, bonus], null, null, 1));

    private static ExpQueue WithKillAndMarker()
    {
        var queue = new ExpQueue();
        var defeat = Notice(ObservationKind.SelfDefeat, 1000, 1) with
        {
            DefeatBy = (byte)ObjectCategory.Self, EnemyTrackId = new Guid(1, 0, 0, new byte[8]), EnemyElementalLevel = 20
        };
        queue.DefeatFinished(queue.DefeatNotice(defeat), defeat);
        queue.NoteChallenge(Guid.Empty, 1010);
        return queue;
    }

    [Fact]
    public void ChallengeGainWithNoBonusIsLabelledChallenge()
    {
        var queue = WithKillAndMarker();
        Gain(queue, 1020, 2, 5000, 0);
        var gain = Assert.Single(Finish(queue), r => r.NoticeRow == FieldworkRows.ExpGainRow);
        Assert.Equal(ExpSource.Challenge, gain.ExpSource);
        Assert.Null(gain.DefeatTrackId);
    }

    [Fact]
    public void GainWithABonusNextToAChallengeMarkerStaysAmbiguous()
    {
        var queue = WithKillAndMarker();
        Gain(queue, 1020, 2, 5000, 30);
        var gain = Assert.Single(Finish(queue), r => r.NoticeRow == FieldworkRows.ExpGainRow);
        Assert.Equal(ExpSource.Ambiguous, gain.ExpSource);
    }

    [Fact]
    public void RosterWithEffectiveLevelsIsComplete()
    {
        var burst = new BurstContext();
        var roster = new PlayerContext { GroupSize = 3, Group = [[21, 20, 1, 0, 20, 0], [27, 20, 3, 0, 19, 1]] };
        var flags = burst.Observe(Notice(ObservationKind.ElementalExp, 1000, 1), 1000, false, roster);
        Assert.Equal(BurstFlags.None, flags & BurstFlags.IncompleteRoster);
        var missing = new PlayerContext { GroupSize = 3, Group = [[21, 20, 1, 0, 20, 0], [27, 20, 3, 0, 0, 0]] };
        var other = new BurstContext();
        Assert.Equal(BurstFlags.IncompleteRoster, other.Observe(Notice(ObservationKind.ElementalExp, 1000, 1), 1000, false, missing) & BurstFlags.IncompleteRoster);
    }
}
