using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal sealed record ExpEventLevels(int? From, int? To);

internal sealed partial class PacketLedger
{
    /// <summary>Level notices following this EXP notice, before the next defeat or EXP notice in the pairing window.</summary>
    public ExpEventLevels? ExpLevelsOf(long packetSeq)
    {
        ExpEventLevels? result = null;
        Guard(() =>
        {
            var notice = entries.FirstOrDefault(e => e.NoticeRow == 9051 &&
                noticePairs.TryGetValue(e, out var pair) && pair?.PacketSeq == packetSeq);
            if (notice == null) return;
            foreach (var entry in entries.SkipWhile(e => !ReferenceEquals(e, notice)).Skip(1))
            {
                if (entry.Gap || entry.NoticeRow is 557 or 9051 || !Within(notice.TickUs, entry.TickUs, PairUs)) break;
                if (entry.NoticeRow is not (9053 or 9054)) continue;
                var (_, _, from, to) = ElementalExpRows.Parse(entry.NoticeRow.Value, entry.Parameters);
                result = new ExpEventLevels(result?.From ?? from, to);
            }
        });
        return result;
    }
}
