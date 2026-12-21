using System;
using System.Collections.Generic;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static class BozjaJournal
{
    public const uint ResistanceWeaponsGenre = 91;

    // The genre also contains the field story and weekly quests. Each weapon chapter has its own
    // group of ten sort keys, starting at 50, 150, 250 or 350. Only the sheet supplies quest IDs.
    public static IReadOnlySet<uint>? RelicQuests(IEnumerable<(uint RowId, uint Genre, ushort SortKey)> rows)
    {
        var ids = rows.Where(row => row.Genre == ResistanceWeaponsGenre && row.SortKey / 10 is 5 or 15 or 25 or 35)
            .Select(row => row.RowId).ToHashSet();
        return ids.Count == 0 ? null : ids;
    }

    public static QuestStep[]? Filter(QuestStep[]? accepted, bool fullJournal, IReadOnlySet<uint>? relicQuests)
    {
        if (fullJournal || accepted == null)
            return accepted;
        if (relicQuests == null)
            return null;
        return Array.FindAll(accepted, step => relicQuests.Contains(step.Id));
    }
}
