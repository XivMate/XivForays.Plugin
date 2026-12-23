using System.Text.Json;
using System.Text.Json.Serialization;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
};
while (Console.ReadLine() is { } line)
{
    var tape = JsonSerializer.Deserialize<Tape>(line, options)!;
    Console.WriteLine(JsonSerializer.Serialize(tape.Eureka ? Eureka(tape) : Play(tape), options));
}

static List<object> Play(Tape tape)
{
    const uint zone = 920, local = 16, partner = 17;
    var visit = new Guid(1, 0, 0, new byte[8]);
    var party = new BozjaParty(local, tape.Total, Enumerable.Range(16, tape.Total).Select(i => (uint)i));
    var cache = new SeenEnemyCache();
    cache.Reset(visit);
    var ledger = new PacketLedger();
    ledger.EnsureScope(visit, zone, 1);
    var sent = new List<object>();
    var bound = new HashSet<long>();
    var claimed = new HashSet<Guid>();
    BozjaPickups route = null!;
    void Emit(Observation o)
    {
        if (o.Kind == ObservationKind.Loot) o = BozjaPickups.AtEnqueue(o);
        if (o.Kind == ObservationKind.SelfDefeat) route.NoteDefeat(o);
        // Project only the evidence used by processing. No capture keys or visit identifiers.
        sent.Add(new {
            o.Kind, o.CaptureSeq, o.CaptureTickUs, o.GameId, o.Quantity, o.NoticeRow, o.PacketPath,
            o.PktSeq, o.PktTickUs, o.PktCandidates, o.PktCandidateTicksUs, o.PktOrderDeathSeq,
            o.PktOwnerSeq, o.PktVerdict, o.PktAmbiguous, o.KillerInParty, o.DeathPacketDefeatBy,
            o.DefeatBy, o.NoticeDefeatBy, o.EnemyMatch, o.EnemyTrackId, o.DefeatTrackId,
            o.LinkRule, o.LinkKind, o.LinkTable, o.LootSource, o.EncounterId, o.FateRewardId,
            o.PktFateIds, o.ActiveRelicQuests, o.State
        });
    }
    route = new BozjaPickups(Emit, reserveDeath: bound.Add, fieldParty: () => party, seenActor: cache.SeenActor);
    long now = (tape.Events.FirstOrDefault()?[0] ?? 0) - 2_000_000;
    route.Follow(visit, 1, now);
    void Until(long us)
    {
        while (now + 100_000 < us)
        {
            now += 100_000;
            route.Follow(visit, 1, now);
            route.Drain(now);
        }
    }
    // Numeric receipts arrive after their packets. Keep the input slot for scoring
    // but run callbacks in time order, including other packets in between.
    var receipts = new PriorityQueue<Action, (long Tick, long Slot)>();
    void Flush(long through)
    {
        while (receipts.TryPeek(out _, out var key) && key.Tick <= through)
        {
            Until(key.Tick);
            receipts.Dequeue()();
        }
    }
    long seq = 0;
    foreach (var e in tape.Events)
    {
        ++seq;
        var t = e[0];
        Flush(t);
        Until(t);
        var ctx = new Observation { VisitId = visit, TerritoryId = zone, MapId = 606,
            CaptureSeq = seq, CaptureTickUs = t, PartyTotal = tape.Total, PartyWithin30 = tape.Near };
        switch (e[1])
        {
            case 1:
                uint entity = 0x40000000 + (uint)e[2], enemy = (uint)e[3], name = (uint)e[4];
                var by = (ObjectCategory)(e[5] > 3 ? e[5] - 3 : e[5]);
                uint killer = e[5] switch { 0 => 0, 1 => local, 2 => partner, 3 => 24, _ => 0x400f0000 + (uint)e[5] };
                var track = new Guid((int)seq, 0, 0, new byte[8]);
                if (cache.SeenActor(visit, entity) is { } old && old.GameId == enemy && e.Length > 6 && e[6] == 1)
                    track = old.Track;
                cache.Remember(entity, enemy, name, track);
                var d = DeathPackets.Create(visit, zone, 606, t / 1000, seq, t, enemy, by, null, null);
                Emit(d);
                ledger.Add(seq, t, entity, 6, killer, 0, 0, 0, 0, 0);
                route.Packet(visit, zone, 1, seq, t, entity, 6, killer, 0, 0, d);
                break;
            case 2:
                uint target = (uint)e[2];
                var n = BozjaDefeats.Notice(ctx, (byte)e[3], null, () => null);
                var deaths = ledger.FieldDeathsNear(visit, zone, 1, t);
                if (deaths is { Count: > 0 })
                {
                    n = BozjaDefeats.NameFromDeaths(n, target, deaths, id => cache.SeenEntity(visit, id));
                    n = BozjaDefeats.LinkByPacket(n, deaths, target, false, route.ActorAtDeath, bound, claimed.Add);
                }
                n = party.Stamp(n, deaths);
                if (deaths != null && BozjaDefeats.AwaitPickup(n, deaths, local, false, party,
                        id => cache.SeenActor(visit, id), target) is { } pending)
                    route.HoldDefeat(pending, t);
                else Emit(n);
                break;
            case 3:
                uint row = (uint)e[2], item = (uint)e[3], qty = (uint)e[4];
                route.Packet(visit, zone, 1, seq, t, local, 517, row, row == 4576 ? qty : item,
                    row == 4576 ? item : row == 1232 ? 0 : qty);
                var at = t + (e.Length > 5 ? e[5] : 200);
                receipts.Enqueue(() => route.TakeRow(ctx with
                    { Kind = ObservationKind.Loot, ActiveRelicQuests = [69506], CaptureTickUs = at },
                    row, item, qty, at, party: party), (at, seq));
                break;
            case 4:
                route.Gap();
                ledger.MarkGap("replay");
                ledger.EnsureScope(visit, zone, 1);
                break;
            case 5:
                var end = ctx with { Kind = ObservationKind.CriticalEncounter, State = 0, GameId = 1 };
                route.NoteEncounterEnd(end, end with { State = 3 }, 1, t);
                Emit(end);
                break;
            case 6:
                route.Packet(visit, zone, 1, seq, t, 0, 2357, 1, 7, 0);
                break;
            default: throw new InvalidDataException("Unknown packet");
        }
    }
    Flush(long.MaxValue);
    Until(now + 4_000_000);
    if (route.PendingCount != 0 || ledger.Disabled) throw new InvalidOperationException("Incomplete replay");
    return sent;
}

// Counterfactual Eureka tape. Each award slot expands into three independent reward kinds.
// Sequence numbers reserve room for the triple. Return the original slot of the chosen death.
static List<object> Eureka(Tape tape)
{
    var ledger = new PacketLedger();
    var visit = new Guid(1, 0, 0, new byte[8]);
    ledger.EnsureScope(visit, 763, 1);
    var sent = new List<object>();
    long q = 0;
    foreach (var e in tape.Events)
    {
        long t = e[0], seq = ++q * 3;
        switch (e[1])
        {
            case 1:
                ledger.Add(seq, t, 0x40000000 + (uint)e[2], 6, 0, 0, 0, 0, 0, 0);
                break;
            case 3:
                ledger.Add(seq, t, 16, 109, 0x80040001, 0x80000010, 500, 1000, 50, 0);
                ledger.Add(seq+1, t, 16, 12, 1, 1000, 0, 0, 0, 0);
                ledger.Add(seq+2, t, 16, 517, 1232, (uint)e[3], 0, 0, 0, 0);
                for (int i = 0; i < 3; i++)
                {
                    var link = ledger.LinkOf(seq+i);
                    sent.Add(new { q, i, death = link?.OwnerDeathSeq / 3,
                        verdict = link?.Verdict.ToString(), candidates = link?.CandidateDeathSeqs.Select(s => s/3) });
                }
                break;
            case 4:
                ledger.MarkGap("replay");
                break;
            case 5:
            case 6:
                ledger.Add(seq, t, 0, 2357, 1, 7, 0, 0, 0, 0);
                break;
        }
    }
    if (ledger.Disabled) throw new InvalidOperationException("Ledger disabled");
    return sent;
}

record Tape(byte Total, byte Near, long[][] Events, bool Eureka = false);
