using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class BozjaDefeatGameIdTests
{
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);
    private const uint Entity = 0x40000001;
    private const long NoticeUs = 1_000_000;
    private static readonly LedgerDeath First = new(1, NoticeUs - 1000) { Entity = Entity };
    private static readonly LedgerDeath Second = new(2, NoticeUs) { Entity = Entity + 1 };

    private static Observation Open(byte by = 1) =>
        BozjaDefeats.Notice(new Observation { VisitId = Visit, TerritoryId = 920 }, by, 0, () => []);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void LastLiveRowsNameADepartedEnemyWithoutLinking(byte by)
    {
        var cache = new SeenEnemyCache();
        cache.Reset(Visit);
        cache.Remember(Entity, 11, 12);
        var notice = Open(by);
        var result = BozjaDefeats.NameFromDeaths(notice, 12, [First], id => cache.SeenEntity(Visit, id));
        Assert.Equal(11u, result.GameId);
        Assert.Equal((byte)EnemyMatch.ActorDeathOpen, result.EnemyMatch);
        Assert.Equal(by, result.DefeatBy);
        Assert.Null(result.EnemyTrackId);
        Assert.Null(result.PktSeq);
#if XIVFORAYS_DEV
        Assert.Equal(11u, result.ObserverBaseId);
        Assert.Equal(12u, result.ObserverNameId);
#endif
    }

    [Fact]
    public void CacheReplacesLiveRowsAndClearsOnVisitChange()
    {
        var cache = new SeenEnemyCache();
        cache.Reset(Visit);
        cache.Remember(Entity, 11, 12);
        cache.Remember(Entity, 21, 22);
        Assert.Equal((21u, 22u), cache.SeenEntity(Visit, Entity));
        Assert.Null(cache.SeenEntity(Guid.Empty, Entity));
        cache.Reset(Guid.Empty);
        Assert.Null(cache.SeenEntity(Guid.Empty, Entity));
        Assert.Null(cache.SeenEntity(Visit, Entity));
    }

    [Fact]
    public void CacheDropsOldRowsAtCapacity()
    {
        var cache = new SeenEnemyCache();
        cache.Reset(Visit);
        for (uint i = 0; i <= 1024; i++)
            cache.Remember(Entity + i, 11, 12);
        Assert.Null(cache.SeenEntity(Visit, Entity));
        Assert.NotNull(cache.SeenEntity(Visit, Entity + 1024));
    }

    [Fact]
    public void AllDeathsMustBeKnownAndAgreeOnBothRowsAndTheNoticeName()
    {
        var notice = Open();
        var cache = new SeenEnemyCache();
        cache.Reset(Visit);
        (uint GameId, uint NameId)? Seen(uint entity) => cache.SeenEntity(Visit, entity);
        Assert.Same(notice, BozjaDefeats.NameFromDeaths(notice, null, [], Seen));
        Assert.Same(notice, BozjaDefeats.NameFromDeaths(notice, 12, [First], Seen));
        cache.Remember(Entity, 11, 12);
        Assert.Same(notice, BozjaDefeats.NameFromDeaths(notice, 13, [First], Seen));
        Assert.Same(notice, BozjaDefeats.NameFromDeaths(notice, 12, [First, Second], Seen));
        cache.Remember(Second.Entity, 21, 12);
        Assert.Same(notice, BozjaDefeats.NameFromDeaths(notice, 12, [First, Second], Seen));
        cache.Remember(Second.Entity, 11, 22);
        Assert.Same(notice, BozjaDefeats.NameFromDeaths(notice, null, [First, Second], Seen));
        cache.Remember(Second.Entity, 11, 12);
        Assert.Equal(11u, BozjaDefeats.NameFromDeaths(notice, null, [First, Second], Seen).GameId);
    }

    [Fact]
    public void ExistingGameIdSkipsLookup()
    {
        var notice = Open() with { GameId = 31 };
        Assert.Same(notice, BozjaDefeats.NameFromDeaths(notice, 12, [First], _ => throw new InvalidOperationException()));
    }

    [Fact]
    public void FieldWindowIncludesBothEndpointsAndOnlyNpcDeathsInScope()
    {
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, 975, 1);
        var start = NoticeUs - PacketLedger.DefeatPairUs;
        ledger.Add(1, start - 1, Entity, 6, 0, 0, 0, 0, 0, 0);
        Assert.Empty(ledger.FieldDeathsNear(Visit, 975, 1, NoticeUs)!);
        ledger.Add(2, start, Entity, 6, 0, 0, 0, 0, 0, 0);
        ledger.Add(3, start + 1, 16, 6, 0, 0, 0, 0, 0, 0);
        ledger.Add(4, start + 2, Entity, 12, 0, 0, 0, 0, 0, 0);
        ledger.Add(5, NoticeUs, Second.Entity, 6, 0, 0, 0, 0, 0, 0);
        var deaths = ledger.FieldDeathsNear(Visit, 975, 1, NoticeUs);
        Assert.NotNull(deaths);
        Assert.Equal(new[] { Entity, Second.Entity }, deaths.Select(d => d.Entity));
        Assert.Null(ledger.SoleFieldDeath(Visit, 975, 1, NoticeUs));
        Assert.Null(ledger.FieldDeathsNear(Guid.Empty, 975, 1, NoticeUs));
        Assert.Null(ledger.FieldDeathsNear(Visit, 920, 1, NoticeUs));
        Assert.Null(ledger.FieldDeathsNear(Visit, 975, 2, NoticeUs));
        Assert.Null(ledger.FieldDeathsNear(Visit, 975, 1, NoticeUs - 1));
        ledger.MarkGap("gap");
        Assert.Null(ledger.FieldDeathsNear(Visit, 975, 1, NoticeUs));
    }

    [Fact]
    public void ReplayNamesEveryNoticeAndPreservesMatches()
    {
        int lines = 0, before = 0, after = 0;
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "BozjaDefeatReplay.txt")))
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            var fields = line.Split(';');
            var match = byte.Parse(fields[0]);
            uint? name = fields[1] == "-" ? null : uint.Parse(fields[1]);
            var deaths = new List<LedgerDeath>();
            var cache = new SeenEnemyCache();
            cache.Reset(Visit);
            foreach (var packet in fields[2].Split(','))
            {
                var rows = packet.Split(':');
                var gap = long.Parse(rows[0]);
                Assert.InRange(gap, 0, PacketLedger.DefeatPairUs);
                var entity = Entity + (uint)deaths.Count;
                deaths.Add(new LedgerDeath(deaths.Count + 1, NoticeUs - gap) { Entity = entity });
                if (rows[1] != "-" && rows[2] != "-")
                    cache.Remember(entity, uint.Parse(rows[1]), uint.Parse(rows[2]));
            }

            var notice = Open() with
            {
                EnemyMatch = match,
                GameId = match == (byte)EnemyMatch.ActorDeathOpen ? null : cache.SeenEntity(Visit, Entity)?.GameId
            };
            var result = BozjaDefeats.NameFromDeaths(notice, name, deaths, id => cache.SeenEntity(Visit, id));
            Assert.Equal(match, result.EnemyMatch);
            Assert.Equal(cache.SeenEntity(Visit, Entity)?.GameId, result.GameId);
            lines++;
            if (notice.GameId.HasValue) before++;
            if (result.GameId.HasValue) after++;
        }
        Assert.Equal(49, lines);
        Assert.Equal(7, before);
        Assert.Equal(49, after);
    }
}
