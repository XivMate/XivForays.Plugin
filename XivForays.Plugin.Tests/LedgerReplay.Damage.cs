using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivForays.Plugin.Tests;

internal static partial class LedgerReplay
{
    internal const string DamageHeader = "session\tseq\ttickUs\tnameId\town\tdmgPcOther\tdmgNpcSource\tmaxHp\tcoverage\texpAmount\tchain\tlevelGap";
    internal sealed record DamageRow(string Session, long Seq, long TickUs, long? NameId, DamageTotals? Totals,
        long? ExpAmount, long? Chain, long? LevelGap)
    {
        public string Tsv() => Fields(Session, Seq, TickUs, NameId, Totals?.Own, Totals?.Party, Totals?.Other,
            Totals is { MaxHp: > 0 } t ? t.MaxHp : null, Totals?.Coverage, ExpAmount, Chain, LevelGap);
    }

    // Separate pass: damage evidence never changes the ledger, its links or its settlement statistics.
    private static List<DamageRow> ReplayDamage(string session, List<Dictionary<string, string>> events,
        List<LinkRow> links, long? player)
    {
        var accumulator = new DamageAccumulator();
        var objects = new Dictionary<uint, (uint Hp, long? Name, long? Level)>();
        var pending = new Dictionary<uint, (long Seq, long Tick, DamageTotals? Totals, long? Name, long? Level)>();
        var kills = new Dictionary<long, DamageRow>();
        var packets = events.Where(e => e.GetValueOrDefault("hook") == "ac").ToDictionary(e => Number(e, "seq"));
        var rewards = links.Where(l => l.Kind.StartsWith("pkt_", StringComparison.Ordinal) && l.Link?.OwnerDeathSeq != null)
            .GroupBy(l => l.Link!.OwnerDeathSeq!.Value).ToDictionary(g => g.Key, g => g.ToList());
        var defeatNotices = links.Where(l => l.Kind == "n_defeat" && l.PacketSeq.HasValue)
            .GroupBy(l => l.PacketSeq!.Value).ToDictionary(g => g.Key, g => g.First());
        long? previous = null;
        void Kill(long deathSeq, long seq, long tick, long? name, DamageTotals? totals, long? gap)
        {
            long? exp = null, chain = null;
            if (rewards.TryGetValue(deathSeq, out var owned))
                foreach (var reward in owned)
                    if (reward.PacketSeq is { } packetSeq && packets.TryGetValue(packetSeq, out var packet))
                    {
                        if (reward.Kind == "pkt_exp") exp = OptionalNumber(packet, "a5");
                        if (reward.Kind == "pkt_chain") chain = OptionalNumber(packet, "a1");
                    }
            kills[deathSeq] = new DamageRow(session, seq, tick, name, totals, exp, chain, gap);
        }
        foreach (var e in events)
        {
            var seq = Number(e, "seq");
            var tick = Number(e, "tick");
            var hook = e.GetValueOrDefault("hook");
            if (hook == "gap" || previous is { } before && tick < before)
            {
                accumulator.Reset(); objects.Clear(); pending.Clear();
            }
            previous = tick;
            if (hook == "obj")
            {
                var id = (uint)Number(e, "id");
                if (Number(e, "present") == 0) { objects.Remove(id); accumulator.Drop(id); }
                else objects[id] = ((uint)Number(e, "hp"), OptionalNumber(e, "nameId"), OptionalNumber(e, "level"));
            }
            else if (hook == "fx")
            {
                var source = (uint)Number(e, "src");
                var side = player == source ? DamageSide.Own : (source >> 28) == 1 ? DamageSide.Party :
                    (source >> 28) == 4 ? DamageSide.Other : DamageSide.Unknown;
                for (var i = 0; i < 32; i++)
                {
                    if (OptionalNumber(e, "t" + i) is not { } target) break;
                    var id = (uint)target;
                    var hp = objects.GetValueOrDefault(id).Hp;
                    foreach (var effect in e.GetValueOrDefault("e" + i, "").Split(','))
                    {
                        var parts = effect.Split(':');
                        if (parts.Length < 2 || !byte.TryParse(parts[0], out var type) || !uint.TryParse(parts[1], out var amount) ||
                            type is not (3 or 4 or 5)) continue;
                        accumulator.Hit(id, side, amount, hp, false);
                    }
                }
            }
            else if (hook == "ac" && Number(e, "cat") == 6)
            {
                var id = (uint)Number(e, "ent");
                var obj = objects.GetValueOrDefault(id);
                var totals = accumulator.Find(id);
                pending[id] = (seq, tick, totals, obj.Name, obj.Level);
                accumulator.Drop(id);
                if (defeatNotices.TryGetValue(seq, out var notice))
                    Kill(seq, notice.Seq, notice.TickUs, obj.Name, totals, null);
            }
            else if (hook == "rec" && Number(e, "kind") == 13)
            {
                if (e.GetValueOrDefault("src") == "hp" && OptionalNumber(e, "hpAfter") is > 0) continue;
                if (OptionalNumber(e, "object") is { } target)
                {
                    var id = (uint)target;
                    var obj = objects.GetValueOrDefault(id);
                    var found = pending.TryGetValue(id, out var death) && tick >= death.Tick && tick - death.Tick <= 1_500_000;
                    var totals = found ? death.Totals : accumulator.Find(id);
                    Kill(found ? death.Seq : seq, seq, tick, OptionalNumber(e, "nameId") ?? obj.Name, totals,
                        OptionalNumber(e, "levelGap"));
                    accumulator.Drop(id);
                }
                else
                {
                    var notice = links.LastOrDefault(l => l.Kind == "n_defeat" && l.PacketSeq.HasValue &&
                        l.TickUs <= tick && tick - l.TickUs <= 1_500_000);
                    if (notice?.PacketSeq is { } deathSeq && kills.TryGetValue(deathSeq, out var row))
                        kills[deathSeq] = row with { NameId = OptionalNumber(e, "nameId") ?? row.NameId,
                            Chain = row.Chain ?? OptionalNumber(e, "chain"),
                            LevelGap = OptionalNumber(e, "levelGap") ?? row.LevelGap };
                }
            }
        }
        return kills.Values.OrderBy(k => k.Seq).ToList();
    }
}
