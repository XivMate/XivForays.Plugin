using System.Diagnostics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using Xunit.Abstractions;

namespace XivForays.Plugin.Tests;

/// <summary>
/// A whole pull dies from one hit (job 1420-B, 26 Dec 2026): 18 or 36 deaths in one moment, 8 players with the plugin, every
/// one with an own roll. Runs the real evidence, link and upload classes. The game's side is made up: which order it really
/// sends is not known from here, so every order that could be is tried.
/// </summary>
public sealed class BigPullTests(ITestOutputHelper output)
{
    private const uint Zone = 920, Killer = 0x10000010, Violence = 30891, Compassion = 30893;
    private const uint Gravekeeper = 11865, Monitor = 11861;
    private static readonly uint[] Two = [Gravekeeper, Monitor];
    // Three of the four pay the same fragment.
    private static readonly uint[] Four = [11870, 11871, 11872, 11874];
    private static readonly Guid Visit = new(1, 0, 0, new byte[8]);
    private const long Start = 3_000_000, Step = 100;

    public enum Order { Pairs, DeathsFirst, TwoAndTwo, OneBehind, Mixed }

    private static uint Pays(uint enemy) => enemy is Gravekeeper or 11874 ? Violence : Compassion;
    private static uint Entity(int i) => 0x40000100u + (uint)i;
    private static Guid Track(int i) => new(1000 + i, 0, 0, new byte[8]);

    /// <summary>Kinds standing mixed, as pulled together. (death, number) in the order of arrival.</summary>
    private static List<(bool Death, int Enemy)> Arrival(int count, Order order, int seed)
    {
        var list = new List<(bool, int)>();
        switch (order)
        {
            case Order.Pairs:
                for (var i = 0; i < count; i++) list.AddRange([(true, i), (false, i)]);
                break;
            case Order.DeathsFirst:
                for (var i = 0; i < count; i++) list.Add((true, i));
                for (var i = 0; i < count; i++) list.Add((false, i));
                break;
            case Order.TwoAndTwo:
                for (var i = 0; i < count; i += 2) list.AddRange([(true, i), (true, i + 1), (false, i), (false, i + 1)]);
                break;
            case Order.OneBehind:
                list.Add((true, 0));
                for (var i = 1; i < count; i++) list.AddRange([(true, i), (false, i - 1)]);
                list.Add((false, count - 1));
                break;
            default:
                var random = new Random(seed);
                var alive = Enumerable.Range(0, count).ToList();
                var owed = new List<int>();
                while (alive.Count + owed.Count > 0)
                {
                    var from = alive.Count > 0 && (owed.Count == 0 || random.Next(2) == 0) ? alive : owed;
                    var i = from[random.Next(from.Count)];
                    from.Remove(i);
                    list.Add((from == alive, i));
                    if (from == alive) owed.Add(i);
                }
                break;
        }
        return list;
    }

    private sealed record Player(uint Me)
    {
        public bool SeesEnemies = true;
        /// <summary>An award without its pickup line, and one line for two awards.</summary>
        public int? NoLineFor, StackedWith;
        public (long From, long To)? Loading, Stall;
        public bool AMemberIsAway;
        public int Rows = -1;
    }

    private sealed class Outcome
    {
        public readonly List<Observation> Sent = [];
        public int Right, Wrong, Open, Awards;
        public double WorstTickMs, TotalMs;
        public string Text => $"right {Right}, wrong {Wrong}, open {Open}, awards {Awards}, records {Sent.Count}, worst tick {WorstTickMs:0.0} ms";
    }

    private static Outcome Play(Player player, uint[] kinds, List<(bool Death, int Enemy)> arrival, Func<int, long>? at = null,
        Func<int, uint>? killerOf = null)
    {
        uint KillerOf(int enemy) => killerOf?.Invoke(enemy) ?? Killer;
        var result = new Outcome();
        var party = new BozjaParty(player.Me, 8, Enumerable.Range(0, 8).Select(i => Killer + (uint)i));
        uint[] members = [.. Enumerable.Range(0, 8).Select(i => Killer + (uint)i)];
        var ledger = new PacketLedger();
        ledger.EnsureScope(Visit, Zone, 1);
        var cache = new SeenEnemyCache();
        cache.Reset(Visit);
        var damage = new DamageAccumulator();
        var batcher = new ObservationBatcher();
        var facts = new GameFacts(row => row is 1232 or 1233 or 4576);
        void Send(Observation o)
        {
            var stamped = PacketStamp.AtEnqueue(o, ledger.PathState, ledger.Why);
            result.Sent.Add(stamped);
            batcher.Enqueue(stamped);
        }
        var route = new BozjaPickups(Send, fieldParty: () => party, seenActor: cache.SeenActor, ownerOf: _ => null);
        route.Follow(Visit, 1, 1_000_000);
        long seq = 0;
        var owner = new Dictionary<long, int>();
        var count = arrival.Max(x => x.Enemy) + 1;
        for (var i = 0; i < count; i++)
        {
            if (player.SeesEnemies) cache.Remember(Entity(i), kinds[i % kinds.Length], kinds[i % kinds.Length], Track(i));
            damage.Hit(Entity(i), DamageAccumulator.Classify(KillerOf(i), 0, true, player.Me, members), 5000, 5000, true, 77, (ulong)i + 1, kinds[i % kinds.Length]);
        }
        var events = new List<(long Us, int Rank, Action Do)>();
        long lineAt = 0;
        for (var n = 0; n < arrival.Count; n++)
        {
            var (death, i) = arrival[n];
            var us = at?.Invoke(n) ?? Start + n * Step;
            var item = Pays(kinds[i % kinds.Length]);
            var away = player.Loading is { } l && us >= l.From && us < l.To;
            if (death)
                events.Add((us, 0, () =>
                {
                    if (away) { route.Gap(); return; }
                    var proof = HitRule.At(damage.Find(Entity(i)), false, HitRule.KillerSide(KillerOf(i), player.Me, members, new NoOwners()), true, true);
                    ledger.Add(++seq, us, Entity(i), 6, KillerOf(i), KillerOf(i), 0, 0, 0, 0, proof);
                    owner[seq] = i;
                    var seen = cache.SeenActor(Visit, Entity(i));
                    var packet = DeathPackets.Create(Visit, Zone, 1, us / 1000, seq, us, seen?.GameId,
                        player.Me == KillerOf(i) ? ObjectCategory.Self : ObjectCategory.Party, default, default, null, proof, seen?.Track);
                    Send(packet);
                    route.Packet(Visit, Zone, 1, seq, us, Entity(i), 6, KillerOf(i), KillerOf(i), 0, packet, proof);
                    damage.Drop(Entity(i));
                }));
            else
            {
                result.Awards++;
                events.Add((us, 0, () =>
                {
                    if (away) { route.Gap(); return; }
                    ledger.Add(++seq, us, player.Me, 517, 1232, item, 0, 0, 0, 0);
                    route.Packet(Visit, Zone, 1, seq, us, player.Me, 517, 1232, item, 0);
                    uint[] numbers = [1232, item, 0, 0, 0, 0];
                    if (facts.Control(() => new Observation { VisitId = Visit, TerritoryId = Zone, CaptureSession = 1, CaptureSeq = seq, CaptureTickUs = us },
                            Visit, Zone, player.Me, player.Me, 517, numbers, 0, us / 1000) is { } fact)
                        Send(fact);
                }));
                if (player.NoLineFor == i || player.StackedWith == i) continue;
                // The lines come about 5 ms behind their messages, in the same order.
                lineAt = Math.Max(lineAt + 20, us + 5_000);
                var row = lineAt;
                events.Add((row, 1, () => route.TakeRow(new Observation
                {
                    Kind = ObservationKind.Loot, VisitId = Visit, TerritoryId = Zone, PartyTotal = 8,
                    PartyWithin30 = (byte)(player.AMemberIsAway ? 6 : 7), NoticeOrdinal = i, CaptureSession = 1, CaptureSeq = 100_000 + i, CaptureTickUs = row
                }, 1232, item, 1, row, party: party)));
            }
        }
        var next = 1_016_000L;
        void Tick(long us)
        {
            if (player.Stall is { } stall && us >= stall.From && us < stall.To) return;
            var clock = Stopwatch.GetTimestamp();
            route.Follow(Visit, 1, us);
            route.Drain(us);
            var ms = Stopwatch.GetElapsedTime(clock).TotalMilliseconds;
            result.WorstTickMs = Math.Max(result.WorstTickMs, ms);
            result.TotalMs += ms;
        }
        foreach (var (us, _, act) in events.OrderBy(e => e.Us).ThenBy(e => e.Rank))
        {
            for (; next <= us; next += 16_000) Tick(next);
            act();
        }
        for (; next <= events.Max(e => e.Us) + 3_000_000; next += 16_000) Tick(next);

        foreach (var loot in result.Sent.Where(o => o.Kind == ObservationKind.Loot))
            if (loot.PktOwnerSeq is not { } seqOf) result.Open++;
            else if (owner[seqOf] == loot.NoticeOrdinal && loot.DefeatTrackId == Track(owner[seqOf])) result.Right++;
            else result.Wrong++;

        // On the way to the server: nothing lost, in the size the server takes.
        var arrived = 0;
        while (batcher.Next() is { } batch)
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(batch, ObservationJson.Options);
            Assert.True(body.Length < 512 * 1024);
            arrived += batch.Observations.Length;
            batcher.Taken(batch);
        }
        Assert.Equal(result.Sent.Count, arrived);
        return result;
    }

    private readonly struct NoOwners : IDamageOwners
    {
        public bool TryOwner(uint entity, out uint owner) { owner = 0; return true; }
    }

    private static uint[] Kinds(int count) => count == 18 ? Two : Four;

    // What must hold whatever the order: every death and every pickup is recorded once.
    private static void NothingLostOrDoubled(Outcome o, int count)
    {
        Assert.Equal(count, o.Sent.Count(r => r.Kind == ObservationKind.DeathPacket));
        Assert.Equal(count, o.Sent.Where(r => r.Kind == ObservationKind.DeathPacket).Select(r => r.PktSeq).Distinct().Count());
        Assert.Equal(count, o.Sent.Where(r => r.Kind == ObservationKind.Loot).Select(r => r.NoticeOrdinal).Distinct().Count());
        Assert.Equal(count, o.Sent.Count(r => r.Kind == ObservationKind.Loot));
        var owners = o.Sent.Where(r => r.PktOwnerSeq != null).Select(r => r.PktOwnerSeq).ToArray();
        Assert.Equal(owners.Length, owners.Distinct().Count());
    }

    /// <summary>Every player gets an own order. What the plugin links must be right, or it must leave it open.</summary>
    [Theory]
    [InlineData(18, Order.Pairs)]
    [InlineData(18, Order.DeathsFirst)]
    [InlineData(18, Order.TwoAndTwo)]
    [InlineData(36, Order.Pairs)]
    [InlineData(36, Order.DeathsFirst)]
    [InlineData(36, Order.TwoAndTwo)]
    public void EveryPlayerKeepsEveryDeathAndDropAndNoneGoesToAWrongKill(int count, Order order)
    {
        for (var p = 0; p < 8; p++)
        {
            var o = Play(new Player(Killer + (uint)p), Kinds(count), Shuffled(Arrival(count, order, p), p));
            output.WriteLine($"{count} {order} player {(char)('A' + p)}: {o.Text}");
            NothingLostOrDoubled(o, count);
            Assert.Equal(order == Order.Pairs ? (count, 0, 0) : (0, 0, count), (o.Right, o.Wrong, o.Open));
        }
    }

    private static uint TwoKillers(int enemy) => Killer + (uint)(enemy % 2);

    /// <summary>
    /// With two killers at once a drop behind the death after its own is never linked, and neither is any other drop of the
    /// pile: the plugin cannot tell that order from clean pairs, so every kill there is 'mixed' (job 1450-C).
    /// </summary>
    [Theory]
    [InlineData(18, Order.Pairs)]
    [InlineData(36, Order.Pairs)]
    [InlineData(18, Order.OneBehind)]
    [InlineData(36, Order.OneBehind)]
    [InlineData(18, Order.Mixed)]
    [InlineData(36, Order.Mixed)]
    public void WithTwoKillersAtOnceNothingIsLinkedAndNothingIsSure(int count, Order order)
    {
        for (var p = 0; p < 8; p++)
        {
            var o = Play(new Player(Killer + (uint)p), Kinds(count), Arrival(count, order, p), killerOf: TwoKillers);
            output.WriteLine($"{count} {order} player {(char)('A' + p)}: {o.Text}");
            NothingLostOrDoubled(o, count);
            Assert.Equal((0, 0, count), (o.Right, o.Wrong, o.Open));
            var loot = o.Sent.Where(r => r.Kind == ObservationKind.Loot).ToArray();
            Assert.DoesNotContain(loot, r => r.DropAnswer is (byte)DropRule.Answer.Linked or (byte)DropRule.Answer.Likely);
            Assert.DoesNotContain(loot, r => r.LinkRule != null || r.DefeatTrackId != null);
            // What would have been linked says why it is not.
            if (order == Order.Pairs)
                Assert.All(loot, r => Assert.Equal((byte)1, r.DropMixed));
        }
    }

    /// <summary>
    /// STILL OPEN: with ONE killer the deaths cannot give it away. If each drop stood behind the death after its own, most
    /// would be linked to a wrong enemy and called sure. No recorded kill came like that.
    /// </summary>
    [Theory]
    [InlineData(18, 15)]
    [InlineData(36, 33)]
    public void WithOneKillerDropsBehindTheNextDeathStillFoolIt(int count, int wrong)
    {
        var o = Play(new Player(Killer), Kinds(count), Arrival(count, Order.OneBehind, 0));
        Assert.Equal(wrong, o.Wrong);
        Assert.All(o.Sent, r => Assert.Null(r.DropMixed));
    }

    /// <summary>Another killer's kill 20 ms away mixes, 21 ms away does not. Before or behind the same, and so does a kill
    /// whose killer the game does not name.</summary>
    [Theory]
    [InlineData(20_000, Killer + 1, true)]
    [InlineData(21_000, Killer + 1, false)]
    [InlineData(100, Killer, false)]
    [InlineData(100, 0u, true)]
    public void TheEdgeIsTwentyMillisecondsAndAnUnknownKillerIsAnotherOne(int apart, uint second, bool mixed)
    {
        // Death, its drop, then the second death: it comes behind the award and still counts.
        var o = Play(new Player(Killer), Two, Arrival(2, Order.Pairs, 0), n => Start + n / 2 * apart + n % 2 * 50,
            i => i == 0 ? Killer : second);
        var first = o.Sent.Single(r => r.Kind == ObservationKind.Loot && r.NoticeOrdinal == 0);
        Assert.Equal(mixed ? (byte?)1 : null, first.DropMixed);
        Assert.Equal(!mixed, first.PktOwnerSeq != null);
        if (mixed) Assert.NotNull(first.PktOrderDeathSeq);
    }

    /// <summary>Whatever becomes of the ties, the raw order goes out: with it the ties can be worked out again later.</summary>
    [Theory]
    [InlineData(Order.Pairs)]
    [InlineData(Order.DeathsFirst)]
    [InlineData(Order.OneBehind)]
    [InlineData(Order.Mixed)]
    public void TheOrderItselfCanBeReadBackFromTheRecords(Order order)
    {
        var arrival = Arrival(36, order, 5);
        var o = Play(new Player(Killer), Four, arrival);
        var back = o.Sent.Where(r => r.Kind == ObservationKind.DeathPacket).Select(r => (Seq: r.PktSeq!.Value, Death: true))
            .Concat(o.Sent.Where(r => r.Kind == ObservationKind.GameFact && r.Fact == (byte)GameFact.OwnAward)
                .Select(r => (Seq: r.CaptureSeq!.Value, Death: false)))
            .OrderBy(x => x.Seq).Select(x => x.Death);
        Assert.Equal(arrival.Select(x => x.Death), back);
    }

    private static Outcome One(Player player, Func<int, long>? at = null) => Play(player, Four, Arrival(36, Order.Pairs, 0), at);

    [Fact]
    public void ASpreadPullAndAMemberFarAwayChangeNothing()
    {
        Assert.Equal(36, One(new(Killer), n => Start + n / 2 * 27_000 + n % 2 * 300).Right);
        Assert.Equal(36, One(new(Killer) { AMemberIsAway = true }).Right);
        Assert.Equal(36, One(new(Killer) { Stall = (Start, Start + 200_000) }).Right);
        Assert.Equal(36, One(new(Killer), n => Start + n / 2 * 27_000 + n % 2 * 5_000).Right);
    }

    [Fact]
    public void AnEnemyNeverSeenLeavesTheDropOpenButRecorded()
    {
        var o = One(new(Killer + 1) { SeesEnemies = false });
        output.WriteLine(o.Text);
        NothingLostOrDoubled(o, 36);
        Assert.Equal((0, 0, 36), (o.Right, o.Wrong, o.Open));
    }

    /// <summary>One missing line opens all drops of the same kind around it. None is wrong.</summary>
    [Fact]
    public void AMissingLineOpensThePileButTiesNothingWrong()
    {
        foreach (var o in new[] { One(new(Killer) { NoLineFor = 9 }), One(new(Killer) { StackedWith = 9 }) })
        {
            output.WriteLine(o.Text);
            Assert.Equal((9, 0, 26), (o.Right, o.Wrong, o.Open));
            Assert.Equal(35, o.Sent.Count(r => r.Kind == ObservationKind.Loot));
        }
    }

    [Fact]
    public void ALongFreezeOrALoadingScreenOpensAllAndTiesNothingWrong()
    {
        var freeze = One(new(Killer) { Stall = (Start, Start + 400_000) });
        output.WriteLine(freeze.Text);
        NothingLostOrDoubled(freeze, 36);
        Assert.Equal((0, 0, 36), (freeze.Right, freeze.Wrong, freeze.Open));
        var loading = One(new(Killer) { Loading = (Start + 36 * Step, Start + 90 * Step) });
        output.WriteLine(loading.Text);
        Assert.Equal((0, 0), (loading.Right, loading.Wrong));
        Assert.Equal(18, loading.Sent.Count(r => r.Kind == ObservationKind.DeathPacket));
    }

    /// <summary>STILL OPEN, the same by time, one killer: each drop later than the next death.</summary>
    [Fact]
    public void DropsLaterThanTheNextDeathAreTiedWrongToday()
    {
        var o = One(new(Killer), n => Start + n / 2 * 27_000 + n % 2 * 30_000);
        output.WriteLine(o.Text);
        NothingLostOrDoubled(o, 36);
        Assert.Equal(18, o.Wrong);
    }

    /// <summary>The seconds before the death: 8 players, 36 enemies, every player's action hits as many as the game allows.</summary>
    [Fact]
    public void TheHitsOfEightPlayersOnThirtySixEnemiesStaySmall()
    {
        uint[] members = [.. Enumerable.Range(0, 8).Select(i => Killer + (uint)i)];
        var damage = new DamageAccumulator();
        double worst = 0;
        ulong sequence = 0;
        for (var round = 0; round < 40; round++)
        {
            var clock = Stopwatch.GetTimestamp();
            foreach (var who in members)
            {
                sequence++;
                for (var i = 0; i < 32; i++)
                    damage.Hit(Entity((i + round) % 36), DamageAccumulator.Classify(who, 0, true, Killer, members), 100, 100, true, 77, sequence, Four[(i + round) % 36 % 4]);
            }
            if (round > 0) worst = Math.Max(worst, Stopwatch.GetElapsedTime(clock).TotalMilliseconds);
        }
        output.WriteLine($"8 actions on 32 enemies each: worst {worst:0.000} ms");
        for (var i = 0; i < 36; i++) Assert.NotNull(damage.Find(Entity(i)));
        // Far above what is measured; a busy test machine must not fail it.
        Assert.True(worst < 100);
    }

    // Several nukers at one moment (the owner's word of 26 Dec 2026): each one's kills come as death, drop, death, drop, but
    // two such rows may run into each other.

    /// <summary>Every way two rows of three kills can run into each other: 924.</summary>
    private static IEnumerable<List<(bool Death, int Enemy)>> EveryWay()
    {
        for (var bits = 0; bits < 1 << 12; bits++)
        {
            if (System.Numerics.BitOperations.PopCount((uint)bits) != 6) continue;
            int[] at = [0, 0];
            var list = new List<(bool, int)>();
            for (var n = 0; n < 12; n++)
            {
                var who = bits >> n & 1;
                var step = at[who]++;
                list.Add((step % 2 == 0, step / 2 * 2 + who));
            }
            yield return list;
        }
    }

    /// <summary>Two nukers at one moment, every way their rows can mix: nothing lost, and no drop is linked to any kill.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TwoNukersInEveryOrderLoseNothingAndNothingIsLinked(bool otherItem)
    {
        uint[] kinds = otherItem ? Two : [11870, 11871];
        int ways = 0, clean = 0, withWrong = 0, right = 0, wrong = 0, open = 0;
        foreach (var arrival in EveryWay())
        {
            var o = Play(new Player(Killer + 2), kinds, arrival, killerOf: i => Killer + (uint)(i % 2));
            NothingLostOrDoubled(o, 6);
            var pairs = Enumerable.Range(0, 6).All(n => arrival[2 * n].Death && arrival[2 * n + 1] == (false, arrival[2 * n].Enemy));
            ways++;
            clean += pairs ? 1 : 0;
            withWrong += o.Wrong > 0 ? 1 : 0;
            right += o.Right;
            wrong += o.Wrong;
            open += o.Open;
        }
        output.WriteLine($"other item {otherItem}: {ways} ways, {clean} clean, {withWrong} with a wrong tie; right {right}, wrong {wrong}, open {open}");
        Assert.Equal(924, ways);
        Assert.Equal((0, 0), (right, wrong));
    }

    /// <summary>Made-up pulls as records, for the counter on the PC (counter-trial.py of the job). Does nothing without the variable.</summary>
    [Fact]
    public void WritesPullsForTheCounter()
    {
        if (Environment.GetEnvironmentVariable("XIVFORAYS_BIG_PULL_OUT") is not { Length: > 0 } folder) return;
        foreach (var (mix, kinds) in new[] { ("two", Two), ("four", Four) })
        foreach (var chance in new[] { 1.0, 0.5 })
        foreach (var nukers in new[] { 1, 2, 3 })
        foreach (var how in new[] { "pairs", "swapped", "late" })
        {
            using var file = new StreamWriter(Path.Combine(folder, $"{mix}-{chance * 100:0}-{nukers}-{how}.jsonl"));
            for (var pull = 0; pull < 150; pull++)
            {
                var random = new Random(pull);
                var events = new List<(long Us, bool Death, int Enemy)>();
                var enemies = Enumerable.Range(0, 18).ToArray();
                random.Shuffle(enemies);
                for (var who = 0; who < nukers; who++)
                {
                    var us = Start + random.Next(1000);
                    var row = new List<(bool Death, int Enemy)>();
                    foreach (var enemy in enemies.Where((_, n) => n % nukers == who))
                    {
                        row.Add((true, enemy));
                        if (random.NextDouble() < chance) row.Add((false, enemy));
                    }
                    if (how == "late") // each drop behind the next death
                        for (var n = 0; n + 1 < row.Count; n++)
                            if (!row[n].Death && row[n + 1].Death) { (row[n], row[n + 1]) = (row[n + 1], row[n]); n++; }
                    if (how == "swapped") // two neighbouring drops change places now and then
                    {
                        var drops = Enumerable.Range(0, row.Count).Where(n => !row[n].Death).ToArray();
                        for (var n = 0; n + 1 < drops.Length; n += 2)
                            if (random.Next(5) == 0) (row[drops[n]], row[drops[n + 1]]) = (row[drops[n + 1]], row[drops[n]]);
                    }
                    foreach (var (death, enemy) in row)
                        events.Add((us += 70 + random.Next(430), death, enemy));
                }
                events = [.. events.OrderBy(e => e.Us)];
                var o = Play(new Player(Killer + 7), kinds, events.ConvertAll(e => (e.Death, e.Enemy)), n => events[n].Us,
                    i => Killer + (uint)(Array.IndexOf(enemies, i) % nukers));
                foreach (var r in o.Sent)
                    if (r.Kind == ObservationKind.DeathPacket)
                        file.WriteLine(JsonSerializer.Serialize(new { pull, death = true, seq = r.PktSeq, us = r.PktTickUs, enemy = r.GameId,
                            killer = Array.IndexOf(enemies, r.EnemyTrackId!.Value.ToByteArray()[0] + 256 * r.EnemyTrackId!.Value.ToByteArray()[1] - 1000) % nukers }));
                    else if (r.Kind == ObservationKind.Loot)
                        file.WriteLine(JsonSerializer.Serialize(new { pull, death = false, seq = r.PktSeq, us = r.PktTickUs, item = r.GameId,
                            answer = r.DropAnswer, owner = r.PktOwnerSeq, of = kinds[r.NoticeOrdinal!.Value % kinds.Length] }));
            }
        }
    }

    /// <summary>The enemies die in another order at every player.</summary>
    private static List<(bool Death, int Enemy)> Shuffled(List<(bool Death, int Enemy)> arrival, int seed)
    {
        var to = Enumerable.Range(0, arrival.Count / 2).ToArray();
        new Random(seed).Shuffle(to);
        return arrival.ConvertAll(x => (x.Death, to[x.Enemy]));
    }
}
