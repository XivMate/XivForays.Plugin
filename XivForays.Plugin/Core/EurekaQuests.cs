using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The only quests that quest activity may name (job 1832R). Every other quest in the journal is dropped before a record
/// is queued, wherever its id could appear. The Bozja fields have their own list, <see cref="BozjaJournal.RelicQuests"/>.
/// </summary>
internal static class EurekaQuests
{
    /// <summary>
    /// Quest sheet row ids, read from game version 2026.11.25.0000.0000. A search of the whole sheet by name, journal
    /// genre, script, issuer, target and objective zone found these four and no others. The zone stories run on NPC
    /// events and have no journal quest. GameSheetEurekaQuestsTests repeats the derivation against a local game install.
    /// </summary>
    public static IReadOnlySet<uint> Ids { get; } = new HashSet<uint>
    {
        68614, // And We Shall Call It Eureka: journal genre 90 "The Forbidden Land, Eureka", script StmBdy401_03078 (Anemos)
        68478, // And We Shall Call It Pagos: script StmBdy402_02942, no journal genre
        68148, // And We Shall Call It Pyros: script StmBdy403_02612, no journal genre
        68149  // And We Shall Call It Hydatos: script StmBdy404_02613, no journal genre
    };

    /// <summary>
    /// LogMessage rows whose text prints a quest or New Game+ chapter, so a parameter is its id (accepted, complete,
    /// objective fulfilled, abandoned and so on). Same rows in all four client languages. The notice net skips them.
    /// </summary>
    public static IReadOnlySet<uint> NoticeRows { get; } = new HashSet<uint>
    {
        1601, 1602, 1603, 1604, 1635, 1637, 1961, 3723, 3724, 5409, 5501, 9041, 9151, 10441, 10442, 10480, 10812, 10813, 10814
    };

    private const uint QuestEventType = 1; // the high 16 bits of an event id; the whole value is then the Quest row id

    public static QuestStep[]? Filter(QuestStep[]? accepted) =>
        accepted == null ? null : Array.FindAll(accepted, step => Ids.Contains(step.Id));

    /// <summary>True for a quest event of a quest that is not on the list.</summary>
    public static bool IsOtherQuestEvent(uint? eventId) =>
        eventId is { } id && id >> 16 == QuestEventType && !Ids.Contains(id);

    /// <summary>The last check before a record is queued: null drops the record, otherwise only listed quests remain.</summary>
    public static Observation? Keep(Observation record)
    {
        if (record.QuestId is { } quest && !Ids.Contains(quest) || record.NoticeRow is { } row && NoticeRows.Contains(row))
            return null;
        if (record.ActiveQuests is { } active && active.Any(pair => !Ids.Contains(pair[0])))
            record = record with { ActiveQuests = active.Where(pair => Ids.Contains(pair[0])).ToArray() };
        if (ForayZones.IsOccultCrescent(record.TerritoryId) && record.ActiveRelicQuests is { } occult &&
            !occult.All(OccultQuests.Ids.Contains))
            record = record with { ActiveRelicQuests = Array.FindAll(occult, OccultQuests.Ids.Contains) };
        if (IsOtherQuestEvent(record.EventId))
            record = record with { EventId = null, EventScene = null };
        if (IsOtherQuestEvent(record.Pose?.EventId))
            record = record with { Pose = Clean(record.Pose!) };
        if (record.FormChange is { } change &&
            (IsOtherQuestEvent(change.Before?.EventId) || IsOtherQuestEvent(change.After.EventId)))
            record = record with
            {
                FormChange = change with { Before = change.Before == null ? null : Clean(change.Before), After = Clean(change.After) }
            };
        return record;
    }

    private static EnemyPose Clean(EnemyPose pose) => IsOtherQuestEvent(pose.EventId) ? pose with { EventId = null } : pose;
}
