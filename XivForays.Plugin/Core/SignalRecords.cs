using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static class SignalRecords
{
    public static int[][] Group<T>(IEnumerable<T> members, uint self, Func<T, uint> entity, Func<T, int[]> row)
    {
        var group = new List<int[]>();
        foreach (var member in members)
            if (entity(member) != self)
                group.Add(row(member));
        return ContextRules.SortRows(group);
    }

    public static bool Own(uint home, string name, uint ownHome, string ownName) => home == ownHome && name == ownName;

    public static Observation Context(Observation context, PlayerContext current, byte reason, int changed) => context with
    {
        Kind = ObservationKind.PlayerContext, Situation = current with { Reason = reason, Changed = changed }
    };

    public static Observation Notice(Observation context, uint row, int[]? parameters) => context with
    {
        Kind = ObservationKind.Notice, NoticeRow = row, NoticeParams = parameters
    };

    public static Observation Chain(Observation context, uint number, uint? secondsLeft) => context with
    {
        Kind = ObservationKind.Chain, NoticeRow = LogNotices.ChainRow, ChainNumber = number,
        ChainSecondsLeft = secondsLeft, ChainEvent = ChainEvents.Notice
    };

    public static Observation Encounter(Observation context, ushort id, int start, byte state, byte progress,
        uint secondsLeft, Vector3 position, float radius) => context with
    {
        Kind = ObservationKind.CriticalEncounter, GameId = id, StartedAt = start > 0 ? start : null,
        State = state, Progress = progress, SecondsLeft = secondsLeft,
        X = position == Vector3.Zero ? null : position.X, Y = position == Vector3.Zero ? null : position.Y,
        Z = position == Vector3.Zero ? null : position.Z, Radius = radius > 0 ? radius : null
    };

    public static Observation End(Observation context, ushort id, Observation previous, byte inactive) => context with
    {
        Kind = ObservationKind.CriticalEncounter, GameId = id, StartedAt = previous.StartedAt, State = inactive,
        X = previous.X, Y = previous.Y, Z = previous.Z, Radius = previous.Radius
    };

    public static Observation Loot(Observation context, uint item, uint? quantity, uint? row) => context with
    {
        Kind = ObservationKind.Loot, GameId = item, Quantity = quantity, NoticeRow = row
    };

    public static byte? By(uint row, (uint World, string Name)? source, (uint World, string Name) own,
        IEnumerable<(uint World, string Name)> party, bool playerTarget)
    {
        var self = source == own;
        var member = !self && source is { } who && party.Contains(who);
        return LogNotices.DefeatBy(row, self, member, source != null, playerTarget);
    }

    public static Observation Defeat(Observation context, byte by, uint? enemyNameId,
        (uint? Number, uint? AgeMs) chain) => context with
    {
        Kind = ObservationKind.SelfDefeat, DefeatBy = by, NoticeRow = LogNotices.DefeatRow, NoticeDefeatBy = by,
#if XIVFORAYS_DEV
        ObserverNameId = enemyNameId,
#endif
        ChainNumber = chain.Number, ChainAgeMs = chain.AgeMs
    };

    internal readonly record struct Actor(uint Entity, uint World, string Name);

    public static byte FieldBy(string name, uint home, Actor player, Func<int> count, IEnumerable<Actor> party,
        Func<bool> loading, IEnumerable<Actor> visible)
    {
        if (home == 0 || player.World == 0 || string.IsNullOrWhiteSpace(player.Name) ||
            string.IsNullOrWhiteSpace(name))
            return 0;
        if (home == player.World && name == player.Name)
            return BozjaDefeats.Category(true, true, false, false);

        var size = count();
        var members = new HashSet<uint>();
        var inParty = false;
        foreach (var member in party)
        {
            if (member.Entity is 0 or 0xE0000000 || member.World == 0 ||
                string.IsNullOrWhiteSpace(member.Name) || !members.Add(member.Entity))
                return 0;
            inParty |= member.World == home && member.Name == name;
        }
        var complete = size == count() && size == members.Count && (size == 0 || members.Contains(player.Entity));
        var other = false;
        if (complete && !inParty && !loading())
            foreach (var seen in visible)
                if (seen.Entity is not (0 or 0xE0000000) &&
                    seen.Entity != player.Entity && !members.Contains(seen.Entity) &&
                    seen.World == home && seen.Name == name)
                {
                    other = true;
                    break;
                }
        return BozjaDefeats.Category(false, complete, inParty, other);
    }
}
