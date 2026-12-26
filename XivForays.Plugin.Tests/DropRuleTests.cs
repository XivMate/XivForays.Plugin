using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

// Drop rule version 2 (job 2027R). The numbers in the names are its steps.
public sealed class DropRuleTests
{
    private const uint Matamata = 11803, Sprite = 11849, Tormentor = 11833, Legion = 11839;
    private const uint Skill = 30886, Care = 30888, Awakening = 30889, Memory = 31573, Cluster = 31135, Lockbox = 31357;

    private static DropRule.Entry Death(long seq, long us, uint? enemy, bool own = true) => new(seq, us, own, enemy, 0);
    private static DropRule.Entry Reward(long seq, long us, uint item, bool own = true) => new(seq, us, own, null, item);

    // The rule's own examples stand on this gap. LootGapTests has the longer ones and the number the plugin carries.
    private const long Short = 2_000;

    private static void Check(DropRule.Answer answer, long? death, long award, bool away, params DropRule.Entry[] evidence) =>
        Assert.Equal(new DropRule.Result(answer, death), DropRule.Evaluate(evidence, award, away, DropTable.Embedded, gap: Short));

    private static void Linked(long death, long award, params DropRule.Entry[] evidence) =>
        Check(DropRule.Answer.Linked, death, award, false, evidence);
    private static void Open(long award, params DropRule.Entry[] evidence) =>
        Check(DropRule.Answer.Open, null, award, false, evidence);
    private static void Far(long award, params DropRule.Entry[] evidence) =>
        Check(DropRule.Answer.OutOfSight, null, award, false, evidence);

    [Fact]
    public void Step1ARunWithALockboxIsAPayout()
    {
        DropRule.Entry[] run = [Death(1, 0, Matamata), Reward(2, 1_000, Skill), Reward(3, 21_000, 12345), Reward(4, 41_000, Lockbox)];
        Check(DropRule.Answer.Event, null, 2, false, run);
        // 20 ms apart at most, and any player's lockbox marks it.
        Check(DropRule.Answer.Event, null, 2, false, [.. run[..3], Reward(4, 41_000, Lockbox, own: false)]);
        Linked(1, 2, [.. run[..3], Reward(4, 41_001, Lockbox)]);
    }

    [Theory]
    [InlineData(12_000, true)]
    [InlineData(12_001, false)]
    public void Step2StraightBehindIsTwelveMilliseconds(long gap, bool linked)
    {
        DropRule.Entry[] run = [Death(1, 0, Legion, own: false), Reward(2, gap, Cluster)];
        if (linked) Linked(1, 2, run);
        else Open(2, run);
    }

    [Fact]
    public void Step2AMemoryFollowsItsFragmentClusterOrDeath()
    {
        Linked(1, 3, Death(1, 0, Tormentor), Reward(2, 9_000, Awakening), Reward(3, 20_000, Memory));
        Linked(1, 3, Death(1, 0, Legion), Reward(2, 9_000, Cluster), Reward(3, 20_000, Memory));
        Linked(1, 2, Death(1, 0, Legion), Reward(2, 9_000, Memory));
    }

    [Fact]
    public void Step2AnEnemyCannotPayTheOtherSort()
    {
        Far(2, Death(1, 0, Legion), Reward(2, 300, Skill));
        Far(2, Death(1, 0, Matamata), Reward(2, 300, Cluster));
        // An enemy never seen before could pay either.
        Linked(1, 2, Death(1, 0, null), Reward(2, 300, Cluster));
    }

    [Fact]
    public void Step3aASecondFragmentOpensBoth()
    {
        DropRule.Entry[] run = [Death(1, 0, Tormentor), Reward(2, 300, Awakening), Reward(3, 600, Awakening)];
        Open(2, run);
        Open(3, run);
    }

    // Capture revision 58. Recorded Dec 2026: one of each, less than 0.5 ms behind the death.
    private const uint Payer = 12921, One = 33769, Two = 33770;

    [Fact]
    public void Step3dTwoDifferentItemsRightBehindOneDeathAreBothItsOwn()
    {
        DropRule.Entry[] run = [Death(1, 0, Payer), Reward(2, 136, One), Reward(3, 191, Two)];
        Linked(1, 2, run);
        Linked(1, 3, run);
        // A pull: each death with its own items.
        DropRule.Entry[] pull = [.. run, Death(4, 300, Payer, own: false), Reward(5, 400, Two), Reward(6, 450, One), Death(7, 600, Payer), Reward(8, 700, One)];
        Linked(1, 3, pull);
        Linked(4, 5, pull);
        Linked(4, 6, pull);
        Linked(7, 8, pull);
        // While a member is away both are certain only for an enemy that was hit, with nobody's item between.
        DropRule.Entry[] away = [HitDeath(1, 0, Payer), Reward(2, 136, One), Reward(3, 191, Two)];
        Check(DropRule.Answer.Linked, 1, 2, true, away);
        Check(DropRule.Answer.Linked, 1, 3, true, away);
        Check(DropRule.Answer.Likely, 1, 3, true, run);
        Check(DropRule.Answer.Likely, 1, 4, true, HitDeath(1, 0, Payer), Reward(2, 136, One), Reward(3, 150, 12345, own: false), Reward(4, 191, Two));
    }

    [Fact]
    public void Step3dNeverGuesses()
    {
        void Both(params DropRule.Entry[] run)
        {
            foreach (var reward in run.Where(e => !e.IsDeath)) Open(reward.Seq, run);
        }
        // The same item twice, also with a different one before, between or behind it.
        Both(Death(1, 0, Payer), Reward(2, 100, One), Reward(3, 150, One));
        Both(Death(1, 0, Payer), Reward(2, 100, One), Reward(3, 150, Two), Reward(4, 200, One));
        Both(Death(1, 0, Payer), Reward(2, 100, One), Reward(3, 150, One), Reward(4, 200, Two));
        Both(Death(1, 0, Payer), Reward(2, 100, Two), Reward(3, 150, One), Reward(4, 200, One));
        // An enemy that is not listed, or not with both: one can be from a kill nobody saw.
        Both(Death(1, 0, null), Reward(2, 100, One), Reward(3, 150, Two));
        Both(Death(1, 0, Tormentor), Reward(2, 100, Awakening), Reward(3, 150, Skill));
        Both(Death(1, 0, Payer), Reward(2, 100, One), Reward(3, 150, Skill));
        // Too late for one payout.
        Both(Death(1, 0, Payer), Reward(2, 100, One), Reward(3, 2_001, Two));
        // Two deaths together, or an own kill still owed its item.
        Both(Death(1, 0, Payer), Death(2, 100, Payer), Reward(3, 200, One), Reward(4, 250, Two));
        Both(Death(1, 0, Sprite), Death(2, 50_000, Payer), Reward(3, 50_100, One), Reward(4, 50_150, Two));
    }

    // Capture revision 78. The table said Desperation for three enemies that pay Compassion, and 52 pickups of one evening stayed open.
    [Fact]
    public void Step7TheListOfFragmentsNeverSpeaksAgainstAnAwardStraightBehindItsDeath()
    {
        Linked(1, 2, HitDeath(1, 0, Tormentor), Reward(2, 2_000, Skill));
        Check(DropRule.Answer.Linked, 1, 2, true, HitDeath(1, 0, Tormentor), Reward(2, 2_000, Skill));
        // A moment later, not hit by us, or with something between, the order alone is no proof: the list has its say.
        Open(2, HitDeath(1, 0, Tormentor), Reward(2, 2_001, Skill));
        Open(2, Death(1, 0, Tormentor), Reward(2, 300, Skill));
        Open(3, HitDeath(1, 0, Tormentor), Reward(2, 200, 12345), Reward(3, 300, Skill));
        Open(3, HitDeath(1, 0, Tormentor), HitDeath(2, 100, Tormentor), Reward(3, 300, Skill));
        Assert.Equal(new DropRule.Result(DropRule.Answer.Open, null), DropRule.Evaluate(
            [HitDeath(1, 0, Tormentor), Reward(2, 300, Skill)], 2, false, DropTable.Embedded, eventBetween: true, gap: Short));
    }

    [Theory]
    [InlineData(12969u, 30893u)] // Zadnor Wivre
    [InlineData(12970u, 30893u)] // Zadnor Golem
    [InlineData(12971u, 30893u)] // Zadnor Gagana
    [InlineData(12925u, 30885u)] // Zadnor Bhoot
    [InlineData(12928u, 30885u)] // Zadnor Dullahan
    public void TheTableListsWhatRecordingsShow(uint enemy, uint item)
    {
        Assert.Equal(LinkRule.TableVerdict.Agrees, DropTable.Embedded.Check(enemy, item));
        Assert.Equal(LinkRule.TableVerdict.Disagrees, DropTable.Embedded.Check(enemy, 33774));
        // A little late, so that the table counts.
        Assert.Equal((byte)1, Pickup(item, enemy, gap: 5_000, zone: 975, proof: HitProof.Hit).LinkTable);
    }

    [Fact]
    public void Step3bTwoDeathsTogetherStayOpenUnlessARewardOrSortSeparatesThem()
    {
        Open(3, Death(1, 0, Tormentor), Death(2, 12_000, Tormentor), Reward(3, 12_300, Awakening));
        Linked(2, 3, Death(1, 0, Tormentor), Death(2, 12_001, Tormentor), Reward(3, 12_300, Awakening));
        Linked(2, 3, Death(1, 0, Legion), Death(2, 1_000, Tormentor), Reward(3, 1_300, Awakening));
        Linked(3, 4, Death(1, 0, Tormentor), Reward(2, 200, Awakening), Death(3, 1_000, Tormentor), Reward(4, 1_300, Awakening));
    }

    [Fact]
    public void Step3cAnOwnKillThatAlwaysPaysIsServedFirst()
    {
        Open(3, Death(1, 0, Sprite), Death(2, 50_000, Tormentor, own: false), Reward(3, 50_300, Awakening));
        Linked(2, 3, Death(1, 0, Sprite, own: false), Death(2, 50_000, Tormentor, own: false), Reward(3, 50_300, Awakening));
        Linked(2, 3, Death(1, 0, Sprite), Death(2, 100_301, Tormentor, own: false), Reward(3, 100_301, Awakening));
    }

    [Fact]
    public void Step4ALateFragmentReturnsOnlyToTheOneOwnKillThatAlwaysPays()
    {
        Linked(1, 2, Death(1, 0, Matamata), Reward(2, 78_000, Skill));
        Open(2, Death(1, 0, Matamata, own: false), Reward(2, 78_000, Skill));
        Open(2, Death(1, 0, Tormentor), Reward(2, 78_000, Awakening));
        Open(3, Death(1, 0, Matamata), Death(2, 20_000, Tormentor), Reward(3, 78_000, Skill));
        DropRule.Entry[] two = [Death(1, 0, Matamata), Reward(2, 40_000, Skill), Reward(3, 78_000, Skill)];
        Open(2, two);
        Open(3, two);
    }

    [Fact]
    public void Step5NothingWithinATenthOfASecondIsOutOfSight()
    {
        Far(2, Death(1, 0, Matamata), Reward(2, 100_001, Skill));
        Far(1, Reward(1, 0, Skill));
        Far(3, Death(1, 0, Matamata), Reward(2, 300, Skill), Reward(3, 50_000, Skill));
    }

    [Fact]
    public void Step6AKillThatMayHavePaidNothingIsOnlyLikelyWhileAMemberIsAway()
    {
        Check(DropRule.Answer.Likely, 1, 2, true, Death(1, 0, Legion), Reward(2, 300, Cluster));
        Check(DropRule.Answer.Likely, 1, 2, true, Death(1, 0, Tormentor), Reward(2, 300, Awakening));
        Check(DropRule.Answer.Likely, 1, 3, true, Death(1, 0, Tormentor), Reward(2, 300, Awakening), Reward(3, 600, Memory));
        Check(DropRule.Answer.Likely, 1, 2, true, Death(1, 0, Matamata), Reward(2, 300, Memory));
        Check(DropRule.Answer.Linked, 1, 2, true, Death(1, 0, Matamata, own: false), Reward(2, 300, Skill));
        Check(DropRule.Answer.Linked, 1, 3, true, Death(1, 0, Matamata), Reward(2, 300, Skill), Reward(3, 600, Memory));
    }

    private static DropRule.Entry HitDeath(long seq, long us, uint? enemy, bool own = true) => Death(seq, us, enemy, own) with { Hit = true };

    // Capture revision 49.
    // Revision 58 stepped over any own item of the same kind, also over one that another kill paid.
    [Fact]
    public void Step6AnOwnItemOfAnotherKillStandsBetweenWhileAMemberIsAway()
    {
        DropRule.Entry[] run = [HitDeath(1, 0, Payer), Reward(2, 136, Cluster), Reward(3, 191, Two)];
        Check(DropRule.Answer.Likely, 1, 3, true, run);
        Check(DropRule.Answer.Linked, 1, 3, false, run);
        Check(DropRule.Answer.Linked, 1, 3, true, run[0], run[2]);
    }

    [Fact]
    public void Step6StraightBehindAnEnemyThatWasHitIsCertainWhileAMemberIsAway()
    {
        Check(DropRule.Answer.Linked, 1, 2, true, HitDeath(1, 0, Legion), Reward(2, 2_000, Cluster));
        Check(DropRule.Answer.Likely, 1, 2, true, HitDeath(1, 0, Legion), Reward(2, 2_001, Cluster));
        Check(DropRule.Answer.Linked, 1, 2, true, HitDeath(1, 0, Tormentor, own: false), Reward(2, 300, Memory));
        // Nobody of the party hit it, or somebody's item came in between.
        Check(DropRule.Answer.Likely, 1, 2, true, Death(1, 0, Legion), Reward(2, 300, Cluster));
        Check(DropRule.Answer.Likely, 1, 3, true, HitDeath(1, 0, Legion), Reward(2, 200, 12345, own: false), Reward(3, 300, Cluster));
        // A second item stands behind the first one's block.
        DropRule.Entry[] both = [HitDeath(1, 0, Tormentor), Reward(2, 300, Awakening), Reward(3, 600, Memory)];
        Check(DropRule.Answer.Linked, 1, 2, true, both);
        Check(DropRule.Answer.Likely, 1, 3, true, both);
        Assert.Equal(new DropRule.Result(DropRule.Answer.Likely, 1),
            DropRule.Evaluate([HitDeath(1, 0, Legion), Reward(3, 300, Cluster)], 3, true, DropTable.Embedded, eventBetween: true, gap: Short));
    }

    [Fact]
    public void Step6DoesNotDecideBetweenTwoDeathsThatStandTogether()
    {
        // Recorded 23 Dec 2026, 17:29:01: each item in front of the next death, 0.33 ms apart.
        DropRule.Entry[] closed = [HitDeath(1, 0, Tormentor), Reward(2, 200, Awakening), HitDeath(3, 330, Tormentor), Reward(4, 530, Awakening)];
        Check(DropRule.Answer.Linked, 1, 2, true, closed);
        Check(DropRule.Answer.Linked, 3, 4, true, closed);
        Check(DropRule.Answer.Open, null, 3, true, HitDeath(1, 0, Tormentor), HitDeath(2, 330, Tormentor), Reward(3, 530, Awakening));
    }

    // 22 Dec 2026: the kill had paid its own Care, then Support came 59 ms behind it from a kill out of sight.
    [Fact]
    public void TheLateItemOfAKillOutOfSightStaysOpen() =>
        Check(DropRule.Answer.OutOfSight, null, 3, true, HitDeath(1, 0, 11845), Reward(2, 500, Care), Reward(3, 59_586, 30890));

    // 23 Dec 2026, 17:28:55: an own kill of a kind that always pays, 58.8 ms before its item.
    [Fact]
    public void TheLateItemOfAnOwnSurePayerKeepsItsLink() =>
        Check(DropRule.Answer.Linked, 1, 2, true, HitDeath(1, 0, 11815), Reward(2, 58_780, 30885));

    [Fact]
    public void OtherPlayersRewardsAndOtherItemsAreNotAnswered()
    {
        DropRule.Entry[] run = [Death(1, 0, Matamata), Reward(2, 100, Skill, own: false), Reward(3, 200, 12345), Reward(4, 300, Skill)];
        Linked(1, 4, run);
        Assert.Null(DropRule.Evaluate(run, 2, false, DropTable.Embedded));
        Assert.Null(DropRule.Evaluate(run, 3, false, DropTable.Embedded));
    }

    // ---- in the plugin ----

    private const uint Front = 920, Local = 16, Partner = 17, Outsider = 0x10000099, Nobody = 0xE0000000;
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);

    [Fact]
    public void ThePluginSendsBothItemsOfOneKillWithTheSameKill()
    {
        var cache = new SeenEnemyCache();
        cache.Reset(Visit);
        cache.Remember(0x40000001, Payer, 1, new Guid(7, 0, 0, new byte[8]));
        var party = new BozjaParty(Local, 2, [Local, Partner]);
        var sent = new List<Observation>();
        var route = new BozjaPickups(o => sent.Add(PacketStamp.AtEnqueue(o, PacketPath.On, PacketPathWhy.None)),
            fieldParty: () => party, seenActor: cache.SeenActor, ownerOf: _ => null);
        const long death = 3_000_000;
        route.Follow(Visit, 1, 1_000_000);
        for (var us = 1_100_000L; us <= death; us += 100_000) route.Drain(us);
        route.Packet(Visit, 975, 1, 10, death, 0x40000001, 6, Local, Local, 0, null, HitProof.Killer);
        route.Packet(Visit, 975, 1, 11, death + 136, Local, 517, 1232, One, 0);
        route.Packet(Visit, 975, 1, 12, death + 191, Local, 517, 1232, Two, 0);
        foreach (var item in new[] { One, Two })
            route.TakeRow(new Observation { Kind = ObservationKind.Loot, VisitId = Visit, TerritoryId = 975, PartyTotal = 2, PartyWithin30 = 1 },
                1232, item, 1, death + 4_000, party: party);
        for (var us = death + 100_000; us <= death + 2_000_000; us += 100_000) route.Drain(us);
        Assert.Equal([One, Two], sent.Select(o => o.GameId!.Value));
        Assert.All(sent, o =>
        {
            Assert.Equal((byte)LootSource.Enemy, o.LootSource);
            Assert.Equal(10, o.PktOwnerSeq);
            Assert.Equal((byte)DropRule.Answer.Linked, o.DropAnswer);
        });
        Assert.Equal(sent[0].DefeatTrackId, sent[1].DefeatTrackId);
    }

    private static Observation Pickup(uint item, uint enemy, uint killer = Local, long gap = 300, byte? total = 2,
        byte? near = 1, uint zone = Front, bool seen = true, uint[]? quests = null, PacketPath path = PacketPath.On,
        Func<Observation, Observation>? change = null, uint? owner = null, HitProof proof = HitProof.NotAsked)
    {
        const uint entity = 0x40000001;
        var cache = new SeenEnemyCache();
        cache.Reset(Visit);
        if (seen) cache.Remember(entity, enemy, 1, new Guid(7, 0, 0, new byte[8]));
        var party = new BozjaParty(Local, 2, [Local, Partner]);
        var sent = new List<Observation>();
        var route = new BozjaPickups(o => sent.Add(PacketStamp.AtEnqueue(change?.Invoke(o) ?? o, path, PacketPathWhy.None)),
            fieldParty: () => party, seenActor: cache.SeenActor, ownerOf: _ => owner);
        const long death = 3_000_000;
        route.Follow(Visit, 1, 1_000_000);
        for (var us = 1_100_000L; us <= death; us += 100_000) route.Drain(us);
        route.Packet(Visit, zone, 1, 10, death, entity, 6, killer, killer, 0, null, proof);
        var next = death + 100_000;
        for (; next < death + gap; next += 100_000) route.Drain(next);
        var cluster = item == Cluster;
        route.Packet(Visit, zone, 1, 11, death + gap, Local, 517, cluster ? 4576u : 1232u, cluster ? 1u : item, cluster ? item : 0);
        route.TakeRow(new Observation
        {
            Kind = ObservationKind.Loot, VisitId = Visit, TerritoryId = zone, PartyTotal = total, PartyWithin30 = near,
            ActiveRelicQuests = quests
        }, cluster ? 4576u : 1232u, item, 1, death + gap + 100, party: party);
        for (; next <= death + 2_000_000; next += 100_000) route.Drain(next);
        return Assert.Single(sent);
    }

    private static void AssertNoLink(Observation loot, DropRule.Answer? answer)
    {
        Assert.Equal((byte?)answer, loot.DropAnswer);
        Assert.Equal((byte)LootSource.NotKnown, loot.LootSource);
        Assert.NotEqual((byte)LinkVerdict.Linked, loot.PktVerdict);
        Assert.Null(loot.PktOwnerSeq);
        Assert.Null(loot.DefeatTrackId);
        Assert.Null(loot.LinkRule);
        Assert.Null(loot.LinkKind);
        Assert.Null(loot.KillerFromNotice);
    }

    [Theory]
    [InlineData(Local, (byte)1)]
    [InlineData(Partner, (byte)2)]
    [InlineData(Outsider, (byte)3)]
    [InlineData(Nobody, (byte)4)]
    public void ALinkSaysWhoseKillItWas(uint killer, byte kind)
    {
        var loot = Pickup(Cluster, Legion, killer);
        Assert.Equal((byte)DropRule.Answer.Linked, loot.DropAnswer);
        Assert.Equal((byte)LootSource.Enemy, loot.LootSource);
        Assert.Equal(LinkRule.V4, loot.LinkRule);
        Assert.Equal(kind, loot.LinkKind);
        Assert.Equal(10L, loot.PktOwnerSeq);
        Assert.Equal(new Guid(7, 0, 0, new byte[8]), loot.DefeatTrackId);
        var wire = JsonSerializer.SerializeToElement(loot, ObservationJson.Options);
        Assert.Equal(1, wire.GetProperty("dropAnswer").GetInt32());
    }

    // A summoned creature's kill is its owner's. With no readable owner it is nobody's, not "another player's".
    [Theory]
    [InlineData(Local, (byte)1)]
    [InlineData(Partner, (byte)2)]
    [InlineData(Outsider, (byte)3)]
    [InlineData(null, (byte)4)]
    public void ASummonsKillIsItsOwners(uint? owner, byte kind)
    {
        var loot = Pickup(Cluster, Legion, 0x40000777, owner: owner);
        Assert.Equal(10L, loot.PktOwnerSeq);
        Assert.Equal(kind, loot.LinkKind);
        // The late step serves the recorder's own kill only. Within the plugin's own number any kill keeps its item.
        Assert.Equal(owner == Local || 78_000 <= DropRule.DirectUs, Pickup(Skill, Matamata, 0x40000777, gap: 78_000, owner: owner).PktOwnerSeq == 10);
    }

    // What a kill that need not have paid gets while a member is away, for an item later than the plugin's own number.
    private static DropRule.Answer TooLate(long gap) => gap <= DropRule.StepUs ? DropRule.Answer.Likely :
        gap <= DropRule.LateUs ? DropRule.Answer.Open : DropRule.Answer.OutOfSight;

    [Theory]
    [InlineData((byte)3, (byte)1)]
    [InlineData((byte)2, null)]
    [InlineData(null, null)]
    public void LikelyIsNeverALinkButNamesItsDeath(byte? total, byte? near)
    {
        // One moment later than the plugin's own number. Behind a longer one no kill is near enough to be named.
        var later = DropRule.DirectUs + 1;
        var loot = Pickup(Cluster, Legion, gap: later, total: total, near: near, proof: HitProof.Hit);
        var named = later <= DropRule.StepUs;
        AssertNoLink(loot, TooLate(later));
        Assert.Equal(named ? (byte?)HitProof.Hit : null, loot.HitProof);
        Assert.Equal(later <= BozjaPickups.DeathUs ? 10L : null, loot.PktOrderDeathSeq);
        Assert.Equal(10L, Pickup(Cluster, Legion, gap: DropRule.DirectUs, total: total, near: near, proof: HitProof.Hit).PktOwnerSeq);
    }

    // Six items of 23 Dec 2026, 17:17:59 to 17:18:12, party away: 0.29 to 0.48 ms behind own kills, only "likely" up to revision 48.
    [Theory]
    [InlineData(Awakening, 11833u, 479)]
    [InlineData(Awakening, 11834u, 305)]
    [InlineData(31574u, 11834u, 339)]
    [InlineData(Awakening, 11834u, 368)]
    [InlineData(Awakening, 11834u, 297)]
    [InlineData(Awakening, 11833u, 260)]
    public void AnItemStraightBehindAnOwnOrPartyKillIsLinkedWhileThePartyIsAway(uint item, uint enemy, long gap)
    {
        foreach (var killer in new[] { Local, Partner })
        {
            var loot = Pickup(item, enemy, killer, gap, total: 7, near: 0, proof: HitProof.Killer);
            Assert.Equal(((byte?)DropRule.Answer.Linked, (long?)10, LinkRule.V4, (byte?)HitProof.Killer),
                (loot.DropAnswer, loot.PktOwnerSeq, loot.LinkRule, loot.HitProof));
        }
        // A stranger finished it: only a hit of the player or the party makes it theirs.
        Assert.Equal(10L, Pickup(item, enemy, Outsider, gap, total: 7, near: 0, proof: HitProof.Hit).PktOwnerSeq);
        AssertNoLink(Pickup(item, enemy, Outsider, gap, total: 7, near: 0, proof: HitProof.NotOurs), DropRule.Answer.Likely);
    }

    [Fact]
    public void OpenAndOutOfSightCarryTheAnswerOnly()
    {
        foreach (var gap in new long[] { 78_000, 100_001 }.Select(us => Math.Max(us, DropRule.DirectUs + 1)))
            AssertNoLink(Pickup(Awakening, Tormentor, gap: gap), TooLate(gap));
        AssertNoLink(Pickup(Cluster, Matamata), DropRule.Answer.OutOfSight);
    }

    // The plugin's own checks only take a link away.
    [Fact]
    public void AnUnseenEnemyOrALateFragmentItIsNotListedWithStaysOpen()
    {
        AssertNoLink(Pickup(Skill, Matamata, seen: false), DropRule.Answer.Open);
        AssertNoLink(Pickup(Care, Matamata, gap: 2_001), DropRule.Answer.Open);
        // A memory needs no quest list: the table never speaks against it.
        Assert.Equal((byte)LinkRule.TableVerdict.TableUnknown, Pickup(Memory, Matamata).LinkTable);
    }

    [Fact]
    public void AnUnlistedFragmentStraightBehindItsKillIsLinkedAndSaysSo()
    {
        var loot = Pickup(Care, Matamata, proof: HitProof.Hit);
        Assert.Equal(((byte?)DropRule.Answer.Linked, (long?)10, LinkRule.V4, (byte?)LinkRule.TableVerdict.Disagrees),
            (loot.DropAnswer, loot.PktOwnerSeq, loot.LinkRule, loot.LinkTable));
        Assert.Equal(3, JsonSerializer.SerializeToElement(loot, ObservationJson.Options).GetProperty("linkTable").GetInt32());
        AssertNoLink(Pickup(Care, Matamata, Outsider, proof: HitProof.NotOurs), DropRule.Answer.Open);
        // The final check knows it too: the record can't call the list a match.
        AssertNoLink(Pickup(Care, Matamata, proof: HitProof.Hit, change: o => o with { LinkTable = 1 }), null);
    }

    [Fact]
    public void OtherItemsKeepTheOlderRule()
    {
        Assert.Null(Pickup(Lockbox, Matamata).DropAnswer);
        Assert.Null(Pickup(Lockbox, 12932, zone: 975).DropAnswer);
    }

    // The Zadnor clusters of 23 Dec 2026, 00:01:41 to 00:25:04, with the friend away in all but the last.
    [Theory]
    [InlineData(12940u, 480, Local, (byte)0)]
    [InlineData(12937u, 232, Local, (byte)0)]
    [InlineData(12941u, 575, Local, (byte)0)]
    [InlineData(12937u, 495, Local, (byte)0)]
    [InlineData(12940u, 483, Local, (byte)0)]
    [InlineData(12940u, 329, Partner, (byte)1)]
    public void AZadnorClusterStraightBehindItsKillIsLinked(uint enemy, long gap, uint killer, byte near)
    {
        var loot = Pickup(Cluster, enemy, killer, gap, total: 2, near: near, zone: 975, proof: HitProof.Killer);
        Assert.Equal(((byte?)DropRule.Answer.Linked, (long?)10, LinkRule.V4), (loot.DropAnswer, loot.PktOwnerSeq, loot.LinkRule));
    }

    // Two of them came long after an own kill, while the friend fought elsewhere. link-v3 had tied them to that kill.
    [Theory]
    [InlineData(637_485)]
    [InlineData(820_185)]
    public void AZadnorClusterLongAfterAKillIsNotThatKills(long gap) =>
        AssertNoLink(Pickup(Cluster, 12932, gap: gap, total: 2, near: 0, zone: 975, proof: HitProof.Killer), DropRule.Answer.OutOfSight);

    [Fact]
    public void AZadnorFragmentIsAFragment()
    {
        Assert.Equal(10L, Pickup(33768, 12920, total: 2, near: 0, zone: 975, proof: HitProof.Hit).PktOwnerSeq);
        AssertNoLink(Pickup(33768, 12932, zone: 975), DropRule.Answer.OutOfSight);
    }

    [Fact]
    public void TheFinalCheckRemovesAChangedOrUntrustedAnswer()
    {
        AssertNoLink(Pickup(Skill, Matamata, path: PacketPath.Degraded), null);
        AssertNoLink(Pickup(Skill, Matamata, change: o => o with { DropAnswer = null }), null);
        AssertNoLink(Pickup(Skill, Matamata, change: o => o with { DropAnswer = (byte)DropRule.Answer.Likely }), DropRule.Answer.Likely);
        AssertNoLink(Pickup(Skill, Matamata, change: o => o with { LinkRule = LinkRule.V3 }), null);
        AssertNoLink(Pickup(Skill, Matamata, change: o => o with { LinkKind = (byte)LinkRule.Kind.Other }), null);
        AssertNoLink(Pickup(Cluster, Legion, gap: DropRule.DirectUs + 1, total: 3,
            change: o => o with { LootSource = (byte)LootSource.Enemy, LinkRule = LinkRule.V4 }), TooLate(DropRule.DirectUs + 1));
    }
}
