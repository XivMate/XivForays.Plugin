using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum GameFact : byte
{
    /// <summary>The game's own award message to the player: [LogMessage row, numbers...].</summary>
    OwnAward = 1,
    /// <summary>A FATE message as it came: [2353 or 2357, FATE, state, number].</summary>
    FateMessage = 2,
    /// <summary>A step of the zone's or duty's director: [content, step code, numbers...].</summary>
    DirectorStep = 3,
    /// <summary>A coffer opened, by whomever: objectId is the coffer.</summary>
    CofferOpened = 4,
    /// <summary>The player used an object: objectId is that object, absent for anything else than an object of the zone.</summary>
    ObjectUsed = 5,
    /// <summary>The packet path changed: [packetPath, packetPathWhy]. While it is off, "nothing seen" proves nothing.</summary>
    PathChanged = 6,
    /// <summary>How often messages came that no record holds: their numbers and counts, none of their values.</summary>
    Unread = 7
}

/// <summary>
/// Kind 37: what the game said, written when it came. Nothing here waits for a link and nothing names a cause. A value that
/// could be somebody's number is not kept, and a message about another player is not kept at all.
/// </summary>
internal sealed class GameFacts(Func<uint, bool> isAward)
{
    /// <summary>The game's numbers for players, objects and items of others start here. Kept as <see cref="Large"/>.</summary>
    public const long FirstActorId = 0x10000000;
    public const long Large = -1;
    public const long CountMs = 60_000;
    /// <summary>Different message numbers counted a minute. Any further ones share number 0.</summary>
    public const int MaxCounted = 64;

    /// <summary>The message kinds that are kept only for the player.</summary>
    public static bool NeedsOwn(uint category) => category is 517 or 3;

    private readonly Dictionary<uint, int> controls = [];
    private readonly Dictionary<uint, int> lines = [];
    private Observation? counted;
    private long countedSinceMs;
    private (Guid Visit, PacketPath Path, PacketPathWhy Why)? path;

    /// <summary>
    /// The fact in one control message, put on the given basis, or null. Then it is counted, unless it has a record elsewhere.
    /// The basis is asked for only when something is kept, so a message costs nothing else.
    /// </summary>
    public Observation? Control(Func<Observation> basis, uint territory, uint entity, uint own, uint category, ReadOnlySpan<uint> a, uint target,
        long nowMs)
    {
        switch (category)
        {
            case 517 when own != 0 && entity == own && !EurekaQuests.NoticeRows.Contains(a[0]) && isAward(a[0]):
                return Fact(basis, GameFact.OwnAward, a);
            case 2353 or 2357:
                return Fact(basis, GameFact.FateMessage, [category, a[0], a[1], a[2]]);
            case 109 when a[0] >> 16 == 0x8004 && !(a[1] == 4 && ForayZones.IsEureka(territory)):
                return Fact(basis, GameFact.DirectorStep, [a[0] & 0xFFFF, a[1], a[2], a[3], a[4], a[5]]);
            case 413 when PacketLedger.IsOpening(category, a[0], a[1]):
                return Fact(basis, GameFact.CofferOpened, []) with { ObjectId = Thing(entity) };
            case 3 when own != 0 && entity == own && PacketLedger.IsUse(category, a[0], a[1]):
                return Fact(basis, GameFact.ObjectUsed, []) with { ObjectId = Thing(target) };
            case 6 when DeathPackets.IsBattleNpc(entity): // kind 36
                return null;
        }
        Count(controls, category, basis, nowMs);
        return null;
    }

    /// <summary>A system line that no record holds.</summary>
    public void Line(Func<Observation> basis, uint row, long nowMs)
    {
        if (!EurekaQuests.NoticeRows.Contains(row)) Count(lines, row, basis, nowMs);
    }

    /// <summary>The counts of the last minute, and a change of the packet path. Of the visit they belong to.</summary>
    public List<Observation> Tick(Func<Observation> basis, Guid visit, PacketPath state, PacketPathWhy why, long nowMs)
    {
        var due = new List<Observation>();
        if (counted is { } first && (nowMs - countedSinceMs >= CountMs || first.VisitId != visit))
        {
            due.Add(first with
            {
                Fact = (byte)GameFact.Unread, UnreadForMs = Math.Max(0, nowMs - countedSinceMs),
                UnreadControls = Pairs(controls), UnreadLines = Pairs(lines)
            });
            Clear();
        }
        var now = (visit, state, why);
        if (path == now) return due;
        var begins = path?.Visit != visit;
        path = now;
        if (!begins || state != PacketPath.On)
            due.Add(Fact(basis, GameFact.PathChanged, [(uint)state, (uint)why]));
        return due;
    }

    public void Clear()
    {
        controls.Clear();
        lines.Clear();
        counted = null;
    }

    private void Count(Dictionary<uint, int> counts, uint number, Func<Observation> basis, long nowMs)
    {
        if (counted is null)
            (counted, countedSinceMs) = (basis() with { Kind = ObservationKind.GameFact }, nowMs);
        if (counts.Count >= MaxCounted && !counts.ContainsKey(number)) number = 0;
        counts[number] = counts.GetValueOrDefault(number) + 1;
    }

    private static int[][]? Pairs(Dictionary<uint, int> counts) =>
        counts.Count == 0 ? null : counts.OrderBy(c => c.Key).Select(c => new[] { (int)c.Key, c.Value }).ToArray();

    private static ulong? Thing(uint entity) => DeathPackets.IsBattleNpc(entity) ? entity : null; // 4 is any object of the zone's server

    private static Observation Fact(Func<Observation> basis, GameFact fact, ReadOnlySpan<uint> values)
    {
        while (values.Length > 0 && values[^1] == 0) values = values[..^1];
        long[]? kept = values.Length == 0 ? null : new long[values.Length];
        for (var i = 0; i < values.Length; i++)
            // Step codes of a director are 0x80000000 and a little.
            kept![i] = values[i] < FirstActorId || fact == GameFact.DirectorStep && i == 1 && (values[i] & 0x3FFFFF00) == 0 ? values[i] : Large;
        return basis() with { Kind = ObservationKind.GameFact, Fact = (byte)fact, FactValues = kept };
    }
}
