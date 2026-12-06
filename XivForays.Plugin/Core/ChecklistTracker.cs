using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal sealed class ChecklistTracker
{
    public const int PendingLimit = 32;
    public const long PendingAgeMs = 120_000;
    public const int CountedLimit = 256;

    private readonly Dictionary<(Guid Visit, Guid Track), (long At, int Level)> defeats = new();
    private readonly Dictionary<(Guid Visit, Guid Track), (long At, ExpEvidence Evidence)> exp = new();
    private readonly Dictionary<Guid, long> countedTracks = new();
    private long latestAt = long.MinValue;

    private readonly record struct ExpEvidence(int Level, int GroupSize);

    public int PendingDefeats => defeats.Count;
    public int PendingExp => exp.Count;

    public (int Level, int TaskId)? Note(Observation observation)
    {
        var at = observation.ObservedAtMs;
        if (at > latestAt)
        {
            latestAt = at;
            Expire(defeats);
            Expire(exp);
        }

        // While the packet path is on, an EXP record is tied to its kill by the packet verdict (the uploaded expLinkMethod
        // stays open by design). The own-kill check then comes from the paired self defeat record.
        var packetExp = observation.Kind == ObservationKind.ElementalExp && observation.PacketPath == 1;
        if (TooOld(at) || !packetExp && observation.DefeatBy != 1)
            return null;

        if (observation.Kind == ObservationKind.SelfDefeat &&
            observation.EnemyMatch is (byte)EnemyMatch.NameUnique or (byte)EnemyMatch.ActorDeath &&
            observation.EnemyTrackId is { } defeatTrack &&
            observation.EnemyElementalLevel is { } enemyLevel && !countedTracks.ContainsKey(defeatTrack))
        {
            var key = (observation.VisitId, defeatTrack);
            if (exp.Remove(key, out var gain))
                return Match(defeatTrack, enemyLevel, gain.Evidence);

            Remember(defeats, key, (at, enemyLevel));
        }
        else if (observation.Kind == ObservationKind.ElementalExp &&
                 (packetExp ? observation.HasPacketDefeatLink : observation.HasCleanDefeatLink) &&
                 (packetExp ? observation.PacketOwnerTrackId : observation.DefeatTrackId) is { } expTrack && !countedTracks.ContainsKey(expTrack) &&
                 observation.GroupSize is { } groupSize &&
                 (observation.ExpLevelBefore ?? observation.PlayerElementalLevel) is { } level &&
                 level is >= ChecklistTasks.MinLevel and <= ChecklistTasks.MaxLevel)
        {
            var evidence = new ExpEvidence((int)level, groupSize);
            var key = (observation.VisitId, expTrack);
            if (defeats.Remove(key, out var defeat))
                return Match(expTrack, defeat.Level, evidence);

            Remember(exp, key, (at, evidence));
        }

        return null;
    }

    private (int Level, int TaskId)? Match(Guid track, int defeatLevel, ExpEvidence gain)
    {
        var gap = defeatLevel - gain.Level;
        if (ChecklistTasks.KillTask(gain.GroupSize, gap) is not { } taskId)
            return null;

        if (countedTracks.Count >= CountedLimit && !countedTracks.ContainsKey(track))
            countedTracks.Remove(countedTracks.MinBy(pair => pair.Value).Key);
        countedTracks[track] = latestAt;
        return (gain.Level, taskId);
    }

    private bool TooOld(long at) => unchecked((ulong)(latestAt - at)) > PendingAgeMs;

    private void Expire<T>(Dictionary<(Guid Visit, Guid Track), (long At, T Value)> entries)
    {
        foreach (var (key, entry) in entries)
        {
            if (TooOld(entry.At))
                entries.Remove(key);
        }
    }

    private static void Remember<T>(Dictionary<(Guid Visit, Guid Track), (long At, T Value)> entries,
        (Guid Visit, Guid Track) key, (long At, T Value) entry)
    {
        if (entries.ContainsKey(key))
            return;
        if (entries.Count == PendingLimit)
        {
            var oldest = entries.MinBy(pair => pair.Value.At);
            if (entry.At < oldest.Value.At)
                return;
            entries.Remove(oldest.Key);
        }
        entries.Add(key, entry);
    }
}
