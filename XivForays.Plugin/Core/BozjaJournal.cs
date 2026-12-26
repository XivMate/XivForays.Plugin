using System;
using System.Collections.Generic;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static class BozjaJournal
{
    public const uint ResistanceWeaponsGenre = 91;

    /// <summary>Let Me Holster That for You, in the same genre: skirmishes and engagements pay its Garlean Synthetic Fabric (32201).</summary>
    public const uint HolsterQuest = 69565;

    // The genre also contains the field story and weekly quests. Each weapon chapter has its own
    // group of ten sort keys, starting at 50, 150, 250 or 350. Only the sheet supplies quest IDs.
    public static IReadOnlySet<uint>? RelicQuests(IEnumerable<(uint RowId, uint Genre, ushort SortKey)> rows)
    {
        var ids = rows.Where(row => row.Genre == ResistanceWeaponsGenre && row.SortKey / 10 is 5 or 15 or 25 or 35)
            .Select(row => row.RowId).ToHashSet();
        if (ids.Count == 0)
            return null;
        ids.Add(HolsterQuest);
        return ids;
    }

    public static QuestStep[]? Filter(QuestStep[]? accepted, IReadOnlySet<uint>? relicQuests)
    {
        if (accepted == null || relicQuests == null)
            return null;
        return Array.FindAll(accepted, step => relicQuests.Contains(step.Id));
    }
}
