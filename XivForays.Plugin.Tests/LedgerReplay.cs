using System.Globalization;
using System.Text.RegularExpressions;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivForays.Plugin.Tests;

internal static partial class LedgerReplay
{
    internal const string Header = "session\tseq\ttick_us\tkind\tpkt_seq\tamount_kind\tamount\twhy\tbase_yield\tbase_bar\tyield\tbar\ta5";
    internal const string LinksHeader = "session\tseq\ttick_us\tkind\tpkt_seq\tverdict\towner_death_seq\tcandidates\tfate_seqs\tambiguous\tbalance";
    internal const string StatsHeader = "session\tunmatched_notices\tunmatched_packets\timbalanced\tgrouped\tfate_associated\topen\tlate_entries\tsettle_lag_ms_last\tsettle_lag_ms_max\tledger_size\tforced_settles\toverflow\tdeaths_without_notice\tpath\twhy\tunmatched_light_notices\tunmatched_kettle_packets\tquiet_packets";
    internal sealed record LinkRow(string Session, long Seq, long TickUs, string Kind, long? PacketSeq,
        PacketLink? Link, bool Ambiguous, Balance? Balance)
    {
        public string Tsv() => Fields(Session, Seq, TickUs, Kind, PacketSeq,
            Link?.Verdict.ToString() ?? (PacketSeq == null ? "Open" : "None"), Link?.OwnerDeathSeq,
            string.Join(",", Link?.CandidateDeathSeqs ?? []), string.Join(",", Link?.FateSeqs ?? []), Ambiguous ? 1 : 0,
            Balance == null ? null : (byte)Balance.Value);
    }
    internal sealed record SessionResult(List<Row> Light, List<LinkRow> Links, LedgerStats Stats)
    {
        public List<DamageRow> Damage { get; init; } = [];
        public string StatsTsv(string session) => Fields(session, Stats.UnmatchedNotices, Stats.UnmatchedPackets,
            Stats.Imbalanced, Stats.Grouped, Stats.FateAssociated, Stats.Open, Stats.LateEntries,
            Stats.SettleLagMsLast, Stats.SettleLagMsMax, Stats.LedgerSize, Stats.ForcedSettles, Stats.Overflow,
            Stats.DeathsWithoutNotice, (byte)Stats.Path, (byte)Stats.Why, Stats.UnmatchedLightNotices, Stats.UnmatchedKettlePackets, Stats.QuietPackets);
    }
    private static string Fields(params object?[] values) => string.Join("\t", values.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""));
    internal sealed record Row(string Session, long Seq, long TickUs, string Kind, long? PacketSeq, KettleAmount? Amount)
    {
        public string Tsv() => string.Join("\t", new object?[] { Session, Seq, TickUs, Kind, PacketSeq,
            Amount?.Kind, Amount?.Amount, Amount?.Why, Amount?.BaseYield, Amount?.BaseBar, Amount?.Yield, Amount?.Bar, Amount?.A5 }
            .Select(x => Convert.ToString(x, CultureInfo.InvariantCulture) ?? ""));
    }

    internal static List<Row> Replay(string session, IEnumerable<string> lines) => ReplaySession(session, lines).Light;

    internal static SessionResult ReplaySession(string session, IEnumerable<string> lines, long? player = null)
    {
        if (player == null && long.TryParse(Environment.GetEnvironmentVariable("XIVFORAYS_REPLAY_PLAYER"),
                NumberStyles.None, CultureInfo.InvariantCulture, out var replayPlayer))
            player = replayPlayer;
        var events = lines.Select(line => Regex.Matches(line, @"(?:^|\s)([a-zA-Z0-9_]+)=([^\s]+)")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value))
            .Where(e => e.ContainsKey("seq") && e.ContainsKey("tick"))
            .OrderBy(e => Number(e, "seq")).ToList();
        var ledger = new PacketLedger();
        var scopeNumber = 1;
        var visit = new Guid(scopeNumber, 0, 0, new byte[8]);
        ledger.EnsureScope(visit, 0, 0);
        var result = new List<Row>();
        var linkRows = new List<LinkRow>();
        var balances = new Dictionary<long, Balance>();
        var ambiguities = new Dictionary<long, bool>();
        long? nextSettle = null;
        long lastTick = 0;
        void Settle(long tick, bool force = false)
        {
            var report = ledger.Settle(tick, force, force ? "replay_end" : null);
            foreach (var group in report.Groups)
                foreach (var seq in group.PacketSeqs) balances[seq] = group.Balance;
        }
        var inventoryState = new InventoryPacketState();
        long? previousTick = null;
        foreach (var e in events)
        {
            var seq = Number(e, "seq");
            var tick = Number(e, "tick");
            // Recordings lack visit/territory fields. Baselines are conservative only within one
            // recording scope: a gap or backward tick makes all observed inventory stacks unknown.
            if (e.GetValueOrDefault("hook") == "gap" || previousTick is { } prior && tick < prior)
            {
                inventoryState.Clear();
                // A boundary also ends the ledger scope: earlier carriers, notices and packets
                // must not explain anything after it. Settle first so their balances are kept.
                if (previousTick is { } before) Settle(Math.Max(lastTick, before), true);
                visit = new Guid(++scopeNumber, 0, 0, new byte[8]);
                ledger.EnsureScope(visit, 0, 0);
                nextSettle = null;
            }
            previousTick = tick;
            nextSettle ??= tick + 1_000_000;
            while (tick >= nextSettle.Value)
            {
                Settle(nextSettle.Value);
                nextSettle += 1_000_000;
            }
            lastTick = Math.Max(lastTick, tick);
            if (e.GetValueOrDefault("hook") == "ac")
            {
                ledger.Add(seq, tick, (uint)Number(e, "ent"), (uint)Number(e, "cat"),
                    (uint)Number(e, "a1"), (uint)Number(e, "a2"), (uint)Number(e, "a3"),
                    (uint)Number(e, "a4"), (uint)Number(e, "a5"), (uint)Number(e, "a6"));
                var entry = ledger.Entries.LastOrDefault(p => p.Seq == seq);
                if (entry?.Kettle is { } amount) result.Add(new Row(session, seq, tick, "pkt_kettle", seq, amount));
                if (ledger.LinkOf(seq) is { } link)
                {
                    var kind = entry!.Category == 12 ? "pkt_chain" : entry.Kettle != null ? "pkt_kettle" : "pkt_exp";
                    linkRows.Add(new LinkRow(session, seq, tick, kind, seq, link, false, null));
                }
            }
            else if (e.GetValueOrDefault("hook") == "fx" && player != null &&
                     OptionalNumber(e, "src") == player && OptionalNumber(e, "action") is >= 0 and <= uint.MaxValue)
                ledger.NoteItemUse(seq, tick, (uint)Number(e, "action"));
            else if (e.GetValueOrDefault("hook") is "invu" or "inv")
            {
                var update = e.GetValueOrDefault("hook") == "invu";
                var container = OptionalNumber(e, "container") is { } c && c is >= 0 and <= ushort.MaxValue ? (ushort?)c : null;
                var slot = OptionalNumber(e, "slot") is { } s && s is >= 0 and <= ushort.MaxValue ? (ushort?)s : null;
                var context = OptionalNumber(e, "context") is { } x && x is >= 0 and <= uint.MaxValue ? (uint?)x : null;
                var item = (uint)Number(e, "item");
                var quantity = (uint)Number(e, "qty");
                var metadataOnly = container is { } mc && slot is { } ms && context is { } mx &&
                    inventoryState.IsMetadataOnly(mx, mc, ms, item, quantity);
                if (update) ledger.NoteInventoryPacket(seq, tick, item, quantity, container, metadataOnly, slot);
                if (container is { } ic && slot is { } ins && context is { } ix)
                    foreach (var delta in inventoryState.Observe(ix, ic, ins, item, quantity, update))
                        ledger.NoteInventoryDelta(delta.Item, delta.Delta, tick);
            }
            else if (e.GetValueOrDefault("hook") == "rec" && Number(e, "kind") == 9 && e.ContainsKey("game") &&
                     e.GetValueOrDefault("src") is "chat" or "logmessage")
                ledger.NoteLoot((int)Number(e, "game"), (int)Math.Max(1, Number(e, "qty")), tick);
            else if (e.GetValueOrDefault("hook") == "lm")
            {
                var row = (uint)Number(e, "row");
                var parameters = new List<int>();
                foreach (var p in e.GetValueOrDefault("p", "").Split(','))
                {
                    if (!int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) break;
                    parameters.Add(n);
                }
                ledger.AddNotice(seq, row, tick, parameters.ToArray());
                PacketLedger.NoticePairing? pairing = row switch
                {
                    557 => ledger.PairDefeat(tick),
                    549 when parameters.Count > 0 => ledger.PairChain(parameters[0], tick),
                    9051 when parameters.Count > 1 => ledger.PairExp(parameters[1], tick),
                    >= 9020 and <= 9027 or 3743 => ledger.PairLight(row == 3743, tick),
                    _ => null
                };
                if (LightGainRows.Type(row) != null)
                {
                    var pair = pairing as LightPairing;
                    result.Add(new Row(session, seq, tick, row == 3743 ? "forge" : "light", pair?.PacketSeq, pair?.Amount));
                }
                if (PacketLedger.AcceptsNotice(row))
                {
                    var kind = row switch { 557 => "n_defeat", 549 => "n_chain", 9051 => "n_exp", 3743 => "n_forge",
                        9053 => "n_level_up", 9054 => "n_level_down", _ => "n_light" };
                    linkRows.Add(new LinkRow(session, seq, tick, kind, pairing?.PacketSeq, pairing?.Link,
                        pairing?.PairingAmbiguous ?? false, null));
                    if (pairing != null) ambiguities[pairing.PacketSeq] = pairing.PairingAmbiguous;
                }
            }
            else if (e.GetValueOrDefault("hook") == "rec" && Number(e, "kind") == 20 &&
                     e.GetValueOrDefault("src") == "memory" &&
                     int.TryParse(e.GetValueOrDefault("yield"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) &&
                     int.TryParse(e.GetValueOrDefault("bar"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var b))
                ledger.NoteMemoryBaseline(visit, y, b, tick);
        }
        Settle(lastTick, true);
        if (Environment.GetEnvironmentVariable("XIVFORAYS_REPLAY_OUTDIR") is { Length: > 0 } alarmDir)
        {
            Directory.CreateDirectory(alarmDir);
            File.WriteAllText(Path.Combine(alarmDir, "alarm-" + session + ".txt"), string.Join(",", ledger.UnmatchedPackets));
        }
        linkRows = linkRows.Select(r => r with
        {
            Balance = r.PacketSeq is { } s && balances.TryGetValue(s, out var b) ? b : null,
            Ambiguous = r.Kind.StartsWith("pkt_", StringComparison.Ordinal) && r.PacketSeq is { } p
                ? ambiguities.GetValueOrDefault(p) : r.Ambiguous
        }).ToList();
        return new SessionResult(result, linkRows, ledger.Stats) { Damage = ReplayDamage(session, events, linkRows, player) };
    }

    private static long? OptionalNumber(Dictionary<string, string> e, string key)
    {
        if (!e.TryGetValue(key, out var value)) return null;
        return value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? long.TryParse(value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) ? hex : null
            : long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    private static long Number(Dictionary<string, string> e, string key)
    {
        var value = e.GetValueOrDefault(key, "0");
        return value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? long.Parse(value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }
}
