using System.Globalization;
using System.Text.RegularExpressions;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivForays.Plugin.Tests;

internal static class LedgerReplay
{
    internal const string Header = "session\tseq\ttick_us\tkind\tpkt_seq\tamount_kind\tamount\twhy\tbase_yield\tbase_bar\tyield\tbar\ta5";
    internal sealed record Row(string Session, long Seq, long TickUs, string Kind, long? PacketSeq, KettleAmount? Amount)
    {
        public string Tsv() => string.Join("\t", new object?[] { Session, Seq, TickUs, Kind, PacketSeq,
            Amount?.Kind, Amount?.Amount, Amount?.Why, Amount?.BaseYield, Amount?.BaseBar, Amount?.Yield, Amount?.Bar, Amount?.A5 }
            .Select(x => Convert.ToString(x, CultureInfo.InvariantCulture) ?? ""));
    }

    internal static List<Row> Replay(string session, IEnumerable<string> lines)
    {
        var events = lines.Select(line => Regex.Matches(line, @"(?:^|\s)([a-zA-Z0-9_]+)=([^\s]+)")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value))
            .Where(e => e.ContainsKey("seq") && e.ContainsKey("tick"))
            .OrderBy(e => Number(e, "seq")).ToList();
        var ledger = new PacketLedger();
        var visit = new Guid(1, 0, 0, new byte[8]);
        ledger.EnsureScope(visit, 0, 0);
        var result = new List<Row>();
        foreach (var e in events)
        {
            var seq = Number(e, "seq");
            var tick = Number(e, "tick");
            if (e.GetValueOrDefault("hook") == "ac")
            {
                ledger.Add(seq, tick, (uint)Number(e, "ent"), (uint)Number(e, "cat"),
                    (uint)Number(e, "a1"), (uint)Number(e, "a2"), (uint)Number(e, "a3"),
                    (uint)Number(e, "a4"), (uint)Number(e, "a5"), (uint)Number(e, "a6"));
                var entry = ledger.Entries.LastOrDefault(p => p.Seq == seq);
                if (entry?.Kettle is { } amount) result.Add(new Row(session, seq, tick, "pkt_kettle", seq, amount));
            }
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
                if (LightGainRows.Type(row) != null)
                {
                    var pair = ledger.PairLight(row == 3743, tick);
                    result.Add(new Row(session, seq, tick, row == 3743 ? "forge" : "light", pair?.PacketSeq, pair?.Amount));
                }
            }
            else if (e.GetValueOrDefault("hook") == "rec" && Number(e, "kind") == 20 &&
                     e.GetValueOrDefault("src") == "memory" &&
                     int.TryParse(e.GetValueOrDefault("yield"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) &&
                     int.TryParse(e.GetValueOrDefault("bar"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var b))
                ledger.NoteMemoryBaseline(visit, y, b, tick);
        }
        return result;
    }

    private static long Number(Dictionary<string, string> e, string key)
    {
        var value = e.GetValueOrDefault(key, "0");
        return value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? long.Parse(value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }
}
