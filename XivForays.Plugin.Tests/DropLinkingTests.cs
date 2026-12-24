using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Drop linking (capture revision 4): defeat notices name their enemy (own and party kills), loot and chain notices
/// carry the latest defeat's track id, the player's chain and the notice row, and FATE rewards are never linked to a
/// kill.
/// </summary>
public class DropLinkingTests
{
    private static readonly Guid Visit = Guid.Parse("4463f91b-5bd4-4d59-8830-261375699a11");
    private static readonly Guid Track = Guid.Parse("0f8e0000-0000-0000-0000-000000000001");
    private const long T0 = 1793940205000;

    private static Observation Context(long at, Guid? visit = null) => new()
    {
        ObservedAtMs = at, VisitId = visit ?? Visit, TerritoryId = 1 // The linker alone, without any zone's own rules.
    };

    private static Observation Defeat(long at, byte by = 1, Guid? visit = null) =>
        Context(at, visit) with { Kind = ObservationKind.SelfDefeat, DefeatBy = by };

    private static Observation Loot(long at, Guid? visit = null) =>
        Context(at, visit) with { Kind = ObservationKind.Loot, GameId = 21801, Quantity = 1, NoticeRow = 657 };

    private static Observation Chain(long at) =>
        Context(at) with { Kind = ObservationKind.Chain, ChainNumber = 1, ChainSecondsLeft = 0 };

    private static Observation Named(Observation defeat) => defeat with
    {
        EnemyTrackId = Track, GameId = 7213, LayoutId = 4211, Form = 1, IsMutated = true, IsAdapted = false,
        EnemyElementalLevel = 52, EnemyCombatLevel = 70, X = 1, Y = 2, Z = 3,
        EnemyMatch = (byte)EnemyMatch.NameUnique, EnemyCandidates = 1
    };

    private static DropLinker.Resolver Finds => (defeat, _, _, _) => Named(defeat);
    private static DropLinker.Resolver NeverFinds =>
        (defeat, _, final, _) => final ? defeat with { EnemyMatch = (byte)EnemyMatch.None } : null;

    // ---- who made the kill ----

    [Theory]
    [InlineData(true, false, true, false, (byte)1)]
    [InlineData(false, true, true, false, (byte)2)]
    [InlineData(false, false, true, false, (byte)3)] // another player's kill: category only (field work P3)
    [InlineData(false, false, false, false, null)] // a non-player source (NPC ally, pet) is not recorded
    [InlineData(true, false, true, true, null)] // a player target (PvP) is not a kill
    [InlineData(false, true, true, true, null)]
    [InlineData(false, false, true, true, null)]
    public void DefeatByIsSelfPartyOrOtherPlayer(bool self, bool party, bool sourceIsPlayer, bool targetIsPlayer, byte? expected) =>
        Assert.Equal(expected, LogNotices.DefeatBy(LogNotices.DefeatRow, self, party, sourceIsPlayer, targetIsPlayer));

    [Fact]
    public void DefeatByNeedsTheDefeatRow() => Assert.Null(LogNotices.DefeatBy(558, true, false, true, false));

    [Theory]
    [InlineData((byte)1, true)]
    [InlineData((byte)2, true)]
    [InlineData((byte)3, false)] // a non-party kill never feeds kettle light or the light gain kill link
    [InlineData((byte)0, false)]
    [InlineData(null, false)]
    public void OnlyOwnAndPartyKillsFeedLight(byte? by, bool expected) => Assert.Equal(expected, LogNotices.IsOwnOrParty(by));

    private static readonly Guid OwnTrack = Guid.Parse("0f8e0000-0000-0000-0000-000000000002");

    private static DropLinker.Resolver FindsOwn => (d, _, _, _) => d with { EnemyTrackId = OwnTrack };

    [Fact]
    public void CofferCanCheckForAStillUnresolvedKind9DefeatLink()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        linker.Defeat(Defeat(T0), 11, NeverFinds, sent.Add);

        Assert.True(linker.HasDefeatCandidate(Loot(T0 + 5000)));
        Assert.False(linker.HasDefeatCandidate(Loot(T0 + 5001)));
        Assert.False(linker.HasDefeatCandidate(Loot(T0 + 1000, Guid.Empty)));
        Assert.Empty(sent);
    }

    [Fact]
    public void LootAfterANonPartyKillStaysOpenWithThatKillAsItsCandidate()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        linker.Defeat(Defeat(T0, by: 1), 7213, FindsOwn, sent.Add);
        linker.Defeat(Defeat(T0 + DropLinker.MaxDefeatAgeMs + 500, by: 3), 7213, Finds, sent.Add);
        linker.Loot(Loot(T0 + DropLinker.MaxDefeatAgeMs + 700), null, sent.Add);

        Assert.Equal((byte)3, sent[1].DefeatBy);
        Assert.Equal(Track, sent[1].EnemyTrackId); // the enemy is looked up exactly as for party kills
        var loot = sent[2];
        Assert.Null(loot.DefeatTrackId);
        Assert.Null(loot.DefeatBy);
        Assert.Equal((1, (byte?)HitProof.NoCapture), (loot.ExpLinkCandidates!.Value, loot.HitProof));
    }

    [Theory]
    [InlineData((byte)1)]
    [InlineData((byte)2)]
    public void OwnOrPartyAndOtherNearbyCandidatesLeaveTheLinkOpen(byte by)
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        linker.Defeat(Defeat(T0, by), 7213, FindsOwn, sent.Add);
        linker.Defeat(Defeat(T0 + 800, by: 3), 7213, Finds, sent.Add);
        linker.Loot(Loot(T0 + 1000), null, sent.Add);
        linker.Chain(Chain(T0 + 1100), sent.Add);

        Assert.All(sent.Skip(2), row =>
        {
            Assert.Null(row.DefeatTrackId);
            Assert.Equal((byte)ExpLinkMethod.Open, row.ExpLinkMethod);
            Assert.Equal(2, row.ExpLinkCandidates);
        });
    }

    [Fact]
    public void LootWithAnUnresolvedCompetingDefeatEmitsOpenImmediately()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        linker.Defeat(Defeat(T0, by: 1), 7213, FindsOwn, sent.Add);
        linker.Defeat(Defeat(T0 + 300, by: 3), 7213, NeverFinds, sent.Add);
        linker.Loot(Loot(T0 + 400), null, sent.Add);
        Assert.Equal(2, sent.Count);
        Assert.Null(sent[1].DefeatTrackId);
        Assert.Equal((byte)ExpLinkMethod.Open, sent[1].ExpLinkMethod);
        linker.Tick(T0 + 300 + DropLinker.ResolveMs, NeverFinds, sent.Add);
        Assert.Equal((byte)3, sent[2].DefeatBy);
    }

    [Fact]
    public void AnOwnKillAfterANonPartyKillStillLeavesTheLootOpen()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        linker.Defeat(Defeat(T0, by: 3), 7213, Finds, sent.Add);
        linker.Defeat(Defeat(T0 + 200, by: 2), 7213, FindsOwn, sent.Add);
        linker.Loot(Loot(T0 + 300), null, sent.Add);
        Assert.Null(sent[2].DefeatTrackId);
        Assert.Equal((byte)ExpLinkMethod.Open, sent[2].ExpLinkMethod);
    }

    [Theory]
    [InlineData((byte)1, (byte)EnemyMatch.FreshNearest, false)]
    [InlineData((byte)2, (byte)EnemyMatch.NameNearest, false)]
    [InlineData((byte)3, (byte)EnemyMatch.ActorDeath, true)]
    [InlineData((byte)3, (byte)EnemyMatch.WeakNameOnly, false)]
    [InlineData((byte)3, (byte)EnemyMatch.NameNearest, false)]
    [InlineData((byte)3, (byte)EnemyMatch.FreshUnique, false)]
    [InlineData((byte)3, (byte)EnemyMatch.FreshNearest, false)]
    public void ANonPartyKillClaimsACorpseOnlyOnAnExactMatch(byte by, byte match, bool claims) =>
        Assert.Equal(claims, DefeatMatch.Claims(by, (EnemyMatch)match));

    [Theory]
    [InlineData((byte)3, (byte)EnemyMatch.ActorDeath, true)]
    [InlineData((byte)3, (byte)EnemyMatch.WeakNameOnly, false)]
    [InlineData((byte)3, (byte)EnemyMatch.NameNearest, false)]
    [InlineData((byte)3, (byte)EnemyMatch.FreshUnique, false)]
    [InlineData((byte)3, (byte)EnemyMatch.FreshNearest, false)]
    [InlineData((byte)1, (byte)EnemyMatch.FreshNearest, false)]
    [InlineData((byte)2, (byte)EnemyMatch.NameNearest, false)]
    public void AmbiguousMatchesKeepTheCategoryAndMatchKindOnly(byte by, byte match, bool enemyFields)
    {
        var defeat = Defeat(T0, by);
        var record = DefeatMatch.Fill(defeat, (EnemyMatch)match, 2, () => Named(defeat) with
        {
            EnemyMatch = match, EnemyCandidates = 2
        });
        Assert.Equal(by, record.DefeatBy);
        Assert.Equal(match, record.EnemyMatch);
        Assert.Equal((byte)2, record.EnemyCandidates);
        if (enemyFields)
        {
            Assert.Equal(Track, record.EnemyTrackId);
            Assert.Equal(7213u, record.GameId);
            return;
        }

        Assert.Null(record.EnemyTrackId);
        Assert.Null(record.GameId);
        Assert.Null(record.LayoutId);
        Assert.Null(record.Form);
        Assert.Null(record.IsMutated);
        Assert.Null(record.EnemyElementalLevel);
        Assert.Null(record.EnemyCombatLevel);
        Assert.Null(record.X);
    }

    [Fact]
    public void UnresolvedDefeatsAreBoundedTheOldestFinalisedWithoutAnEnemy()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        DropLinker.Resolver never = (_, _, _, _) => null;
        for (var i = 0; i < DropLinker.MaxPending + 3; i++)
            linker.Defeat(Defeat(T0 + i), 7213, never, sent.Add);
        Assert.Equal(DropLinker.MaxPending, linker.PendingCount);
        Assert.Equal(3, sent.Count);
        Assert.Equal([T0, T0 + 1, T0 + 2], sent.Select(o => o.ObservedAtMs));
        Assert.All(sent, o => Assert.Equal((byte)EnemyMatch.None, o.EnemyMatch));
    }

    [Fact]
    public void NoticesHeldOnOneDefeatAreBoundedTheOldestSentUnlinked()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        var found = false;
        DropLinker.Resolver later = (d, _, _, _) => found ? Named(d) : null;
        linker.Defeat(Defeat(T0), 7213, later, sent.Add);
        for (var i = 0; i < DropLinker.MaxHeld + 2; i++)
            linker.Loot(Loot(T0 + 10 + i), null, sent.Add);
        Assert.Equal(2, sent.Count);
        Assert.All(sent, o => Assert.Null(o.DefeatAgeMs));
        Assert.Equal(T0 + 10, sent[0].ObservedAtMs);
        found = true;
        linker.Tick(T0 + 500, later, sent.Add);
        Assert.Equal(2 + 1 + DropLinker.MaxHeld, sent.Count);
        Assert.All(sent.Skip(3), o => Assert.Equal(Track, o.DefeatTrackId));
    }

    [Theory]
    [InlineData(7213u, 7213u)]
    [InlineData(0u, null)]
    [InlineData(1_000_001u, null)] // event npc range, not a BNpcName row
    public void EnemyNameIdIsTheBNpcNameRow(uint objStrId, uint? expected) =>
        Assert.Equal(expected, LogNotices.EnemyNameId(objStrId));

    // ---- which enemy ----

    private static (int Index, EnemyMatch Match, byte Candidates)? CompareScans(DefeatCandidate[] candidates, bool hasName)
    {
        var old = DefeatMatch.Choose(candidates, hasName, T0);
        using var scan = new DefeatScan<int>(() => candidates.Select(c => new VisibleDeath<int>(
            c.Index, Track, c.NameMatches ? 1u : 2u, c.DiedSinceLastScan, c.DiedAtMs, c.Distance)), _ => false);
        var current = scan.Choose(hasName ? 1u : null, T0);
        Assert.Equal(old, current);
        return current;
    }

    [Fact]
    public void ResolveTick_EnumeratesOnceAndNeverReusesClaims()
    {
        var old = Run(shared: false);
        var current = Run(shared: true);
        Assert.Equal(8000, old.Visits);
        Assert.Equal(400, current.Visits);
        Assert.Equal(old.Records.ToArray(), current.Records.ToArray());
        Assert.Equal(20, current.Records.Count);
        Assert.Equal((byte)EnemyMatch.NameNearest, current.Records[0].EnemyMatch);
        Assert.Equal((byte)2, current.Records[0].EnemyCandidates);
        Assert.Single(current.Records, d => d.EnemyTrackId == Track);
        Assert.Equal(18, current.Records.Count(d => d.EnemyMatch == (byte)EnemyMatch.None));

        static (int Visits, List<Observation> Records) Run(bool shared)
        {
            var visits = 0;
            var claimed = new HashSet<Guid>();
            var records = new List<Observation>();
            var linker = new DropLinker();
            IEnumerable<VisibleDeath<Guid>> Read()
            {
                for (var i = 0; i < 400; i++)
                {
                    visits++;
                    if (i < 3)
                    {
                        var track = i == 2 ? Track : new Guid(i + 1, 0, 0, new byte[8]);
                        yield return new VisibleDeath<Guid>(track, track, i == 2 ? 2u : 1u, true, null, 10 - i);
                    }
                }
            }

            void Tick(long now)
            {
                using var scan = new DefeatScan<Guid>(Read, claimed.Contains);
                linker.Tick(now, (d, name, final, at) =>
                {
                    (Guid Target, EnemyMatch Match, byte Candidates)? choice;
                    if (shared)
                        choice = scan.Choose(name, at);
                    else
                    {
                        var found = Read().Where(c => !claimed.Contains(c.Track)).ToList();
                        var candidates = found.Select((c, i) => new DefeatCandidate(i, c.Name == name,
                            c.NewlyDead, c.DiedAtMs, c.Distance)).ToArray();
                        choice = DefeatMatch.Choose(candidates, name.HasValue, at) is { } best
                            ? (found[best.Index].Target, best.Match, best.Candidates) : null;
                    }
                    if (choice is not { } hit)
                        return NeverFinds(d, name, final, at);
                    var match = d with { EnemyMatch = (byte)hit.Match, EnemyCandidates = hit.Candidates };
                    if (!DefeatMatch.Claims(d.DefeatBy, hit.Match))
                        return match;
                    Assert.True(claimed.Add(hit.Target));
                    return match with { EnemyTrackId = hit.Target };
                }, records.Add);
            }

            for (var i = 0; i < 20; i++)
                linker.Defeat(Defeat(T0) with { NoticeOrdinal = i + 1 }, i == 0 ? 1u : 2u, NeverFinds, records.Add);
            Tick(T0 + 100);
            var first = visits;
            Assert.Equal(18, linker.PendingCount);
            Tick(T0 + DropLinker.ResolveMs);
            Assert.Equal(0, linker.PendingCount);
            Assert.Equal(first + (shared ? 400 : 7200), visits);
            visits = 0;
            Tick(T0 + 2000);
            Assert.Equal(0, visits);
            return (first, records);
        }
    }

    [Fact]
    public void ANameMatchWins()
    {
        var candidates = new[]
        {
            new DefeatCandidate(0, false, true, null, 1),
            new DefeatCandidate(1, true, true, null, 20)
        };
        var choice = CompareScans(candidates, hasName: true);
        Assert.Equal((1, EnemyMatch.WeakNameOnly, (byte)1), choice);
    }

    [Fact]
    public void SeveralNameMatchesTakeTheFreshestDeathThenTheNearest()
    {
        var candidates = new[]
        {
            new DefeatCandidate(0, true, false, T0 - 2000, 1), // seen dead two seconds ago
            new DefeatCandidate(1, true, true, null, 30), // died since the last scan, far
            new DefeatCandidate(2, true, true, null, 10) // died since the last scan, near
        };
        Assert.Equal((2, EnemyMatch.NameNearest, (byte)3),
            CompareScans(candidates, true));

        var seenDead = new[]
        {
            new DefeatCandidate(0, true, false, T0 - 2000, 1),
            new DefeatCandidate(1, true, false, T0 - 500, 50)
        };
        Assert.Equal(1, CompareScans(seenDead, true)!.Value.Index);
    }

    [Fact]
    public void StaleDeathsAreNotCandidates()
    {
        var candidates = new[] { new DefeatCandidate(0, true, false, T0 - DefeatMatch.FreshMs - 1, 1) };
        Assert.Null(CompareScans(candidates, true));
    }

    [Fact]
    public void NamedNoticeNeverTakesAnUnrelatedFreshDeath()
    {
        var candidates = new[] { new DefeatCandidate(0, false, true, null, 5) };
        Assert.Null(CompareScans(candidates, hasName: true));

        // The English chat fallback has no name row: any fresh death on any attempt.
        var two = new[] { new DefeatCandidate(0, false, true, null, 9), new DefeatCandidate(1, false, true, null, 3) };
        Assert.Equal((1, EnemyMatch.FreshNearest, (byte)2), CompareScans(two, hasName: false));
        Assert.Null(CompareScans([], false));
    }

    // ---- linking ----

    [Fact]
    public void LootAfterAFoundDefeatCarriesItsTrackIdAgeAndCategory()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        linker.Defeat(Defeat(T0, by: 2), 7213, Finds, sent.Add);
        linker.Loot(Loot(T0 + 400), null, sent.Add);
        linker.Chain(Chain(T0 + 300), sent.Add);

        Assert.Equal(3, sent.Count);
        var defeat = sent[0];
        Assert.Equal(ObservationKind.SelfDefeat, defeat.Kind);
        Assert.Equal(Track, defeat.EnemyTrackId);
        Assert.Equal((byte)2, defeat.DefeatBy);
        var loot = sent[1];
        Assert.Equal(Track, loot.DefeatTrackId);
        Assert.Equal(400u, loot.DefeatAgeMs);
        Assert.Equal((byte)2, loot.DefeatBy);
        Assert.Null(loot.FateRewardId);
        Assert.Equal(Track, sent[2].DefeatTrackId);
        Assert.Equal(300u, sent[2].DefeatAgeMs);
    }

    [Fact]
    public void ChainSkipsExpiredDefeatsAndKeepsCompetingCategoriesOpen()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        var at = T0 + FieldworkRows.ExpDefeatWindowMs + 1;
        linker.Defeat(Defeat(T0), 21, Finds, sent.Add);
        linker.Defeat(Defeat(at - 200, by: 2), 22, FindsOwn, sent.Add);
        linker.Defeat(Defeat(at - 100, by: 3), 23, Finds, sent.Add);
        linker.Chain(Chain(at), sent.Add);
        linker.Chain(Chain(at + 1), sent.Add);
        linker.Chain(Chain(at + FieldworkRows.ExpDefeatWindowMs), sent.Add);

        Assert.Collection(sent.Skip(3), party =>
        {
            Assert.Null(party.DefeatTrackId);
            Assert.Equal((byte)ExpLinkMethod.Open, party.ExpLinkMethod);
            Assert.Equal(2, party.ExpLinkCandidates);
            Assert.False(party.HasCleanDefeatLink);
        }, fallback =>
        {
            Assert.Null(fallback.DefeatTrackId);
            Assert.Null(fallback.DefeatBy);
            Assert.Equal((byte)ExpLinkMethod.Open, fallback.ExpLinkMethod);
            Assert.Equal(2, fallback.ExpLinkCandidates);
            Assert.False(fallback.HasCleanDefeatLink);
        }, unlinked =>
        {
            Assert.Null(unlinked.DefeatAgeMs);
            Assert.Null(unlinked.ExpLinkMethod);
            Assert.Null(unlinked.ExpLinkCandidates);
            Assert.False(unlinked.HasCleanDefeatLink);
        });
    }

    [Fact]
    public void ChainNoticeCannotTakeALaterOrAlreadyConsumedDefeat()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        linker.Chain(Chain(T0 - 2), sent.Add);
        linker.Defeat(Defeat(T0), 21, Finds, sent.Add);
        linker.Chain(Chain(T0 - 1), sent.Add);
        linker.Chain(Chain(T0), sent.Add);
        linker.Chain(Chain(T0 + 1), sent.Add);

        var chains = sent.Where(o => o.Kind == ObservationKind.Chain).ToArray();
        Assert.Equal(new Guid?[] { null, null, Track, null }, chains.Select(o => o.DefeatTrackId));
        Assert.Equal((byte)ExpLinkMethod.SoleCandidate, chains[2].ExpLinkMethod);
    }

    [Fact]
    public void RecordingChangeDropsPendingDefeatLootAndChainLinks()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        linker.Defeat(Defeat(T0), 21, NeverFinds, sent.Add);
        linker.Chain(Chain(T0 + 100), sent.Add);
        linker.Loot(Loot(T0 + 100), null, sent.Add);
        linker.Clear();
        linker.Tick(T0 + 200, Finds, sent.Add);
        linker.Chain(Chain(T0 + 250), sent.Add);

        linker.Loot(Loot(T0 + 300), null, sent.Add);
        Assert.Equal([ObservationKind.Chain, ObservationKind.Loot], sent.Select(o => o.Kind));
        Assert.All(sent, o => Assert.Null(o.ExpLinkMethod));
    }

    [Fact]
    public void LootAfterAnUnresolvedDefeatIsHeldUntilTheEnemyIsFound()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        var found = false;
        DropLinker.Resolver later = (defeat, _, _, _) => found ? Named(defeat) : null;
        linker.Defeat(Defeat(T0), 7213, later, sent.Add);
        linker.Loot(Loot(T0 + 200), null, sent.Add);
        linker.Chain(Chain(T0 + 250), sent.Add);
        Assert.Empty(sent);
        Assert.Equal(1, linker.PendingCount);

        linker.Tick(T0 + 300, later, sent.Add);
        Assert.Empty(sent);
        found = true;
        linker.Tick(T0 + 600, later, sent.Add);

        Assert.Equal(0, linker.PendingCount);
        Assert.Equal([ObservationKind.SelfDefeat, ObservationKind.Loot, ObservationKind.Chain], sent.Select(o => o.Kind));
        Assert.Equal(T0 + 200, sent[1].ObservedAtMs); // original time kept
        Assert.Equal(Track, sent[1].DefeatTrackId);
        Assert.Equal(200u, sent[1].DefeatAgeMs);
        Assert.Equal(Track, sent[2].DefeatTrackId);
    }

    [Fact]
    public void ADefeatWhoseEnemyIsNeverFoundIsSentAfterTheResolveTimeWithoutAnEnemy()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        linker.Defeat(Defeat(T0), 7213, NeverFinds, sent.Add);
        linker.Loot(Loot(T0 + 100), null, sent.Add);
        linker.Tick(T0 + DropLinker.ResolveMs - 1, NeverFinds, sent.Add);
        Assert.Empty(sent);
        linker.Tick(T0 + DropLinker.ResolveMs, NeverFinds, sent.Add);

        Assert.Equal(2, sent.Count);
        Assert.Equal((byte)EnemyMatch.None, sent[0].EnemyMatch);
        Assert.Null(sent[0].EnemyTrackId);
        Assert.Null(sent[1].DefeatTrackId); // a defeat is linked, its enemy is unknown
        Assert.Equal(100u, sent[1].DefeatAgeMs);
        Assert.Equal((byte)1, sent[1].DefeatBy);
    }

    [Fact]
    public void LootLongAfterTheDefeatOrWithoutOneIsNotLinked()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        linker.Loot(Loot(T0), null, sent.Add);
        linker.Defeat(Defeat(T0 + 1000), 7213, Finds, sent.Add);
        linker.Loot(Loot(T0 + 1000 + DropLinker.MaxDefeatAgeMs + 1), null, sent.Add);

        Assert.Null(sent[0].DefeatAgeMs);
        Assert.Null(sent[2].DefeatTrackId);
        Assert.Null(sent[2].DefeatAgeMs);
    }

    [Fact]
    public void FateRewardGuardNeverLinksAFateRewardToAKill()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        linker.Defeat(Defeat(T0), 7213, Finds, sent.Add);
        linker.Loot(Loot(T0 + 300), fateCandidate: 1367, sent.Add);
        Assert.Equal(1367u, sent[1].FateRewardCandidateId);
        Assert.Null(sent[1].FateRewardId);
        Assert.Null(sent[1].DefeatTrackId);
        Assert.Null(sent[1].DefeatAgeMs);
        Assert.Null(sent[1].DefeatBy);

        // Also while the defeat is still unresolved: the FATE reward is sent at once, not held.
        linker.Defeat(Defeat(T0 + 1000), 7213, NeverFinds, sent.Add);
        linker.Loot(Loot(T0 + 1100), 1367, sent.Add);
        Assert.Equal(1367u, sent[^1].FateRewardCandidateId);
        Assert.Null(sent[^1].FateRewardId);
        Assert.Null(sent[^1].DefeatAgeMs);
        Assert.Equal(1, linker.PendingCount);
    }

    [Fact]
    public void LootIsLinkedOnlyWithinItsVisitAndAVisitChangeFlushesHeldRecords()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        linker.Defeat(Defeat(T0), 7213, NeverFinds, sent.Add);
        linker.Loot(Loot(T0 + 100), null, sent.Add);
        linker.Flush(sent.Add);
        Assert.Equal(2, sent.Count);
        Assert.Equal(0, linker.PendingCount);

        var other = Guid.NewGuid();
        linker.Defeat(Defeat(T0 + 200), 7213, Finds, sent.Add);
        linker.Loot(Loot(T0 + 300, other), null, sent.Add);
        Assert.Null(sent[^1].DefeatAgeMs);
    }

    [Fact]
    public void TwoQuickKillsLeaveLootAttributionOpen()
    {
        var linker = new DropLinker();
        var sent = new List<Observation>();
        var second = Guid.NewGuid();
        linker.Defeat(Defeat(T0), 1, Finds, sent.Add);
        linker.Defeat(Defeat(T0 + 500), 2, (d, _, _, _) => d with { EnemyTrackId = second }, sent.Add);
        linker.Loot(Loot(T0 + 700), null, sent.Add);
        Assert.Null(sent[^1].DefeatTrackId);
        Assert.Equal((byte)ExpLinkMethod.Open, sent[^1].ExpLinkMethod);
        Assert.Equal(2, sent[^1].ExpLinkCandidates);
    }

    // ---- chain ----

    [Fact]
    public void ChainNowIsTheLastNoticeWhileTheTimerRuns()
    {
        Assert.Equal((29u, 1500u), ChainNow.At(29, T0, true, T0 + 1500));
        Assert.Equal((0u, (uint?)null), ChainNow.At(29, T0, false, T0 + 1500)); // the chain ran out
        Assert.Equal(((uint?)null, (uint?)null), ChainNow.At(null, null, true, T0)); // running, no notice seen
    }

    [Fact]
    public void AChainEndClearsTheNumberUntilTheNextNoticeEvenIfTheTimerIsRunning()
    {
        var chain = new ChainNow();
        chain.Note(Visit, 12, T0);
        chain.End(Visit, Visit);

        Assert.Equal((0u, (uint?)null), chain.At(Visit, true, T0 + 1000));
        Assert.Equal((0u, (uint?)null), chain.At(Visit, null, T0 + 1000));
        Assert.Null(chain.LastNumber);
        Assert.Null(chain.LastAtMs);

        chain.Note(Visit, 1, T0 + 1000);
        Assert.Equal((1u, 500u), chain.At(Visit, true, T0 + 1500));
    }

    [Fact]
    public void APreviousVisitEndCannotClearTheNewVisitsNotice()
    {
        var chain = new ChainNow();
        var nextVisit = Guid.NewGuid();
        chain.Note(Visit, 12, T0);
        Assert.Equal(((uint?)null, (uint?)null), chain.At(nextVisit, true, T0 + 1000));

        chain.Note(nextVisit, 1, T0 + 1000);
        chain.End(nextVisit, Visit);
        chain.Follow(nextVisit);
        Assert.Equal((1u, 500u), chain.At(nextVisit, true, T0 + 1500));
    }

    // ---- FATE reward window ----

    [Theory]
    [InlineData(FateLifecycle.Running, (byte)99, false)]
    [InlineData(FateLifecycle.Running, (byte)100, true)]
    [InlineData(FateLifecycle.Ending, (byte)100, true)]
    [InlineData(FateLifecycle.Ended, (byte)0, true)]
    [InlineData(FateLifecycle.Failed, (byte)100, false)]
    public void AFateIsFinishingAtOneHundredPercentOrEnded(byte state, byte progress, bool expected) =>
        Assert.Equal(expected, FateRewardWindow.IsFinishing(state, progress));

    private static FateSnapshot Fate(uint id, byte state, byte progress, float x = 0, float z = 0) =>
        new(id, state, progress, 1, x, 0, z, 20);

    [Fact]
    public void TheRewardWindowIsOpenForFiveSecondsAfterTheLastFinishingSighting()
    {
        var window = new FateRewardWindow();
        window.Observe(Visit, [Fate(1367, FateLifecycle.Running, 80)], T0);
        Assert.Null(window.Open(Visit, T0, 0, 0));

        window.Observe(Visit, [Fate(1367, FateLifecycle.Running, 100)], T0 + 1000);
        Assert.Equal(1367u, window.Open(Visit, T0 + 1000, 0, 0));
        window.Observe(Visit, [Fate(1367, FateLifecycle.Ended, 100)], T0 + 2000);
        Assert.Equal(1367u, window.Open(Visit, T0 + 2000 + FateRewardWindow.HoldMs, 0, 0));
        Assert.Null(window.Open(Visit, T0 + 2001 + FateRewardWindow.HoldMs, 0, 0));
        Assert.Null(window.Open(Guid.NewGuid(), T0 + 2000, 0, 0));
    }

    [Fact]
    public void TheNearestFinishingFateOwnsTheWindowAndFailedFatesNeverOpenIt()
    {
        var window = new FateRewardWindow();
        window.Observe(Visit, [Fate(1, FateLifecycle.Ended, 100, 500, 500), Fate(2, FateLifecycle.Ended, 100, 10, 10),
            Fate(3, FateLifecycle.Failed, 40, 0, 0)], T0);
        Assert.Equal(2u, window.Open(Visit, T0, 0, 0));

        window.Clear();
        Assert.Null(window.Open(Visit, T0, 0, 0));
        window.Observe(Visit, [Fate(3, FateLifecycle.Failed, 100)], T0);
        Assert.Null(window.Open(Visit, T0, 0, 0));
    }

    // ---- wire format ----

    private static JsonElement Json(Observation observation) =>
        JsonDocument.Parse(JsonSerializer.Serialize(observation, ObservationJson.Options)).RootElement;

    [Fact]
    public void DefeatRecordsCarryTheEnemyFields()
    {
        var json = Json(Named(Defeat(T0, by: 2)) with { FateId = 1412 });
        Assert.Equal(13, json.GetProperty("kind").GetInt32());
        Assert.Equal(2, json.GetProperty("defeatBy").GetInt32());
        Assert.Equal(Track, json.GetProperty("enemyTrackId").GetGuid());
        Assert.Equal(7213u, json.GetProperty("gameId").GetUInt32());
        Assert.Equal(4211u, json.GetProperty("layoutId").GetUInt32());
        Assert.Equal(1, json.GetProperty("form").GetInt32());
        Assert.True(json.GetProperty("isMutated").GetBoolean());
        Assert.Equal(52, json.GetProperty("enemyElementalLevel").GetInt32());
        Assert.Equal(70, json.GetProperty("enemyCombatLevel").GetInt32());
        Assert.Equal(3f, json.GetProperty("z").GetSingle());
        Assert.Equal(1412, json.GetProperty("fateId").GetInt32());
        Assert.Equal(1, json.GetProperty("enemyMatch").GetInt32());
        Assert.Equal(1, json.GetProperty("enemyCandidates").GetInt32());
        // No names and no player ids: the property set is numbers, a random track id and categories only.
        foreach (var property in json.EnumerateObject())
            Assert.DoesNotContain("name", property.Name, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LootRecordsCarryTheLinkTheChainTheRowAndTheFate()
    {
        var linked = Json(Loot(T0) with
        {
            DefeatTrackId = Track, DefeatAgeMs = 400, DefeatBy = 1, ChainNumber = 30, ChainAgeMs = 250
        });
        Assert.Equal(9, linked.GetProperty("kind").GetInt32());
        Assert.Equal(657u, linked.GetProperty("noticeRow").GetUInt32());
        Assert.Equal(Track, linked.GetProperty("defeatTrackId").GetGuid());
        Assert.Equal(400u, linked.GetProperty("defeatAgeMs").GetUInt32());
        Assert.Equal(1, linked.GetProperty("defeatBy").GetInt32());
        Assert.Equal(30u, linked.GetProperty("chainNumber").GetUInt32());
        Assert.Equal(250u, linked.GetProperty("chainAgeMs").GetUInt32());
        Assert.False(linked.TryGetProperty("fateRewardId", out _));

        var fate = Json(Loot(T0) with { FateRewardId = 1367 });
        Assert.Equal(1367u, fate.GetProperty("fateRewardId").GetUInt32());
        Assert.False(fate.TryGetProperty("defeatTrackId", out _));
    }

    [Fact]
    public void DeathRecordsCarryTheChainAndTheHeartbeatSaysLootIsListening()
    {
        var died = Json(Context(T0) with
        {
            Kind = ObservationKind.EnemyDied, EnemyTrackId = Track, ChainNumber = 12, ChainAgeMs = 900
        });
        Assert.Equal(12u, died.GetProperty("chainNumber").GetUInt32());
        Assert.Equal(900u, died.GetProperty("chainAgeMs").GetUInt32());

        Assert.True(Json(Heartbeat.Create(Context(T0), Vector3.One, null, true)).GetProperty("lootListening").GetBoolean());
        Assert.False(Json(Heartbeat.Create(Context(T0), Vector3.One, null, false)).GetProperty("lootListening").GetBoolean());
        Assert.False(Json(Heartbeat.Create(Context(T0), Vector3.One)).TryGetProperty("lootListening", out _));
    }

    [Fact]
    public void CaptureRevisionIncludesBozjaDefeatAndClusterLinks() => Assert.Equal(74, ContextRules.CaptureRevision);
}
