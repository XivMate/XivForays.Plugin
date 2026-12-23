using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The only quest ids that may leave the plugin from the Occult Crescent. Ids are Quest sheet row ids read from the
/// game data on 22 Dec 2026; the table with the source of each is in docs/CAPTURE_SPEC.md. Anything else in the
/// journal is dropped before a record is built.
/// </summary>
internal static class OccultQuests
{
    public static IReadOnlySet<uint> Ids { get; } = new HashSet<uint>
    {
        // Journal category "The Occult Crescent" (genre 111): the story quests of both Horns.
        70845, 70846, 70847, 70848, 70849, 70850, 70851, 70852, 70853, 70854,
        71047, 71048, 71049, 71050, 71051, 71052, 71053, 71054,
        // Phantom weapon quests (genre 92) that need drops from the field (community wiki):
        70855, // Arcane Artistry: Demiatma
        70991, // In Pursuit of Perfection: Crystal Paste
        71039  // Phantoms to Fillet: Phantom Dispellers (North Horn)
    };

    /// <summary>
    /// Sets the open listed quests on an Occult Crescent item receipt, FATE reward or critical engagement end. Empty when
    /// none of them is open, absent when the journal could not be read. Other records and zones are returned unchanged.
    /// </summary>
    public static Observation Stamp(Observation record, Func<QuestStep[]?> readSteps)
    {
        if (!ForayZones.IsOccultCrescent(record.TerritoryId) || record.Kind is not
                (ObservationKind.Loot or ObservationKind.FateReward or ObservationKind.CriticalEncounter))
            return record;

        QuestStep[]? steps;
        try
        {
            steps = readSteps();
        }
        catch (Exception)
        {
            // An unreadable journal must not cost the record.
            return record;
        }

        return record with { ActiveRelicQuests = steps?.Select(step => step.Id).Where(Ids.Contains).ToArray() };
    }
}
