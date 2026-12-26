using System;
using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Whose damage it was. The order is the order of the arrays on the death record.</summary>
internal enum FightSide : byte { Own = 0, Party = 1, Alliance = 2, Other = 3, Npc = 4, Unknown = 5 }

/// <summary>How it reached the enemy: an attack, the enemy's own attack coming back to it, or damage over time.</summary>
internal enum FightBlow : byte { Hit = 0, Back = 1, Tick = 2 }

/// <summary>The whole fight at the moment of death. Numbers only. Arrays run own, party, alliance, other, NPC, unknown.</summary>
internal sealed record FightTotals(long[] Damage, long[] Back, long[] Ticks, uint MaxHp, uint HpFirst, long Healed, int Others,
    bool FromStart, byte Party)
{
    /// <summary>Every hit in order, three numbers each: ms since the first hit, who and how (<see cref="FightBook.Who"/>), amount.</summary>
    public int[] Hits { get; init; } = [];
    /// <summary>Hits after the last one listed. They are in the sums.</summary>
    public int HitsCut { get; init; }
    /// <summary>Healing in the same form, apart from the hits.</summary>
    public int[] Heals { get; init; } = [];
    public int HealsCut { get; init; }
    /// <summary>From the first hit to the death message.</summary>
    public int EndMs { get; init; }
    /// <summary>When it was whole again after giving up, from the first hit: the sums hold only what came later, the lists everything.</summary>
    public int? AgainMs { get; init; }
    /// <summary>The part of a last blow that was more than the health left.</summary>
    public long Over { get; init; }

    /// <summary>Health the enemy lost while being watched that no damage we read explains.</summary>
    public long Missing
    {
        get
        {
            var left = HpFirst + Healed + Over;
            foreach (var amount in Damage) left -= amount;
            return Math.Max(0, left);
        }
    }
}

/// <summary>One action's effects on one target: what hurts or heals the target, and what comes back to the one who acted.</summary>
internal struct EffectSums
{
    public uint Hurt, Healed, BackHurt, BackHealed;

    public void Add(byte type, ushort value, byte param3, byte param4)
    {
        var hurt = FightBook.Amount(type, value, param3, param4);
        var healed = FightBook.Healing(type, value, param3, param4);
        if (FightBook.ComesBack(param4)) { BackHurt += hurt; BackHealed += healed; }
        else { Hurt += hurt; Healed += healed; }
    }
}

/// <summary>
/// Everything that took health from an enemy, by side, for the death record only. It proves and links nothing: that stays with
/// <see cref="DamageAccumulator"/>. Bounded, runtime only; adding allocates nothing. Ids never leave it.
/// </summary>
internal sealed class FightBook(int capacity = 256)
{
    internal const int Sides = 6, MaxOthers = 48;
    /// <summary>Single hits, heals and numbered attackers kept per enemy. The sums go on without a limit.</summary>
    internal const int MaxHits = 600, MaxHeals = 60, MaxPeople = 100;
    /// <summary>Last digit of <see cref="Who"/>: a <see cref="FightBlow"/>, 3 more for a pet or chocobo; healing has its own two.</summary>
    internal const int PetHow = 3, HealHow = 6, RiseHow = 7;
    /// <summary>The control message of one damage-over-time tick: status, amount, source.</summary>
    internal const uint TickCategory = 1541;
    /// <summary>So long after the last damage a whole enemy without a target has given up. A hit just before may not show in its health yet.</summary>
    internal const long QuietUs = 3_000_000;

    private struct Entry
    {
        public uint Entity, BaseId, MaxHp, HpFirst, Hp;
        public ulong Address;
        public long Order, Healed, Over;
        public bool FromStart, Dead, PartyUnread, Below, Again;
        public int PartyVersion, Others, Hits, HitsCut, Heals, HealsCut, People;
        public long FirstUs, LastUs;
        public int AgainMs;
    }

    private readonly Entry[] entries = new Entry[capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity))];
    private readonly long[] sums = new long[capacity * Sides * 3];
    private readonly uint[] others = new uint[capacity * MaxOthers];
    private readonly int[] hits = new int[capacity * MaxHits * 3];
    private readonly int[] heals = new int[capacity * MaxHeals * 3];
    private readonly uint[] people = new uint[capacity * MaxPeople];
    private readonly Dictionary<uint, int> indices = new(capacity);
    private readonly (uint Sequence, uint Entity, uint From)[] recent = new (uint, uint, uint)[8192];
    private readonly HashSet<(uint Sequence, uint Entity, uint From)> seen = new(8200);
    private int nextSeen;
    private long order;

    /// <summary>
    /// The side of the player at the root of the owner chain, and that player. A player who is not on a list that could not be
    /// read whole is unknown, never a stranger. What nobody owns is an NPC, and its own root.
    /// </summary>
    public static FightSide Side<T>(uint source, uint player, ReadOnlySpan<uint> party, bool partyRead, T world, out uint root)
        where T : struct, IFightWorld
    {
        root = 0;
        for (var depth = 0; depth < 8; depth++)
        {
            if (source is 0 or 0xE0000000) return FightSide.Unknown;
            if (source >> 28 == 1)
            {
                root = source;
                if (player == 0) return FightSide.Unknown;
                if (source == player) return FightSide.Own;
                foreach (var member in party)
                    if (member == source) return FightSide.Party;
                if (!partyRead) return FightSide.Unknown;
                return world.InAlliance(source) ? FightSide.Alliance : FightSide.Other;
            }
            root = source;
            if (!world.TryOwner(source, out var owner)) return FightSide.Unknown;
            if (owner is 0 or 0xE0000000) return FightSide.Npc;
            source = owner;
        }
        return FightSide.Unknown;
    }

    /// <summary>Damage of one effect: plain, blocked or parried. Heals (4) are not damage.</summary>
    public static uint Amount(byte type, ushort value, byte param3, byte param4) =>
        type is 3 or 5 or 6 ? Value(value, param3, param4) : 0;

    /// <summary>What a heal gives, by the game's own message.</summary>
    public static uint Healing(byte type, ushort value, byte param3, byte param4) => type == 4 ? Value(value, param3, param4) : 0;

    private static uint Value(ushort value, byte param3, byte param4) => value + ((param4 & 0x40) != 0 ? (uint)param3 << 16 : 0);

    /// <summary>The effect hurts the one who acted, not the target: Reflect, thorns, counters.</summary>
    public static bool ComesBack(byte param4) => (param4 & 0x80) != 0;

    /// <summary>
    /// Damage on an enemy. <paramref name="hp"/> is its health before it. <paramref name="from"/> tells several players apart who
    /// send back one and the same attack.
    /// </summary>
    public void Add(uint entity, ulong address, uint baseId, uint hp, uint maxHp, FightSide side, uint root, FightBlow blow,
        uint amount, int partyVersion, bool partyRead, uint sequence = 0, uint from = 0, long atUs = 0, bool pet = false)
    {
        if (entity is 0 or 0xE0000000 || amount == 0 || Repeated(sequence, entity, from)) return;
        Observe(entity, address, baseId, hp, atUs);
        var index = Slot(entity, address, baseId, hp, maxHp, partyVersion, atUs);
        ref var entry = ref entries[index];
        if (entry.Again) { entry.Again = false; entry.PartyVersion = partyVersion; }
        entry.LastUs = atUs;
        if (amount > hp) entry.Over += amount - hp;
        Note(hits, MaxHits, index, ref entry.Hits, ref entry.HitsCut, Ms(entry.FirstUs, atUs),
            Who(Person(index, root), side, (int)blow + (pet ? PetHow : 0)), amount);
        if (maxHp != 0 && maxHp != entry.MaxHp) { entry.MaxHp = maxHp; entry.FromStart = false; }
        if (!partyRead) entry.PartyUnread = true;
        ref var sum = ref sums[(index * 3 + (int)blow) * Sides + (int)side];
        sum = sum > long.MaxValue - amount ? long.MaxValue : sum + amount;
        if (side is not (FightSide.Alliance or FightSide.Other) || root == 0 || entry.Others == MaxOthers) return;
        var known = others.AsSpan(index * MaxOthers, MaxOthers);
        if (known[..entry.Others].Contains(root)) return;
        known[entry.Others++] = root;
    }

    /// <summary>
    /// A heal on an enemy that was hit before, as the game reports it. What it gave shows as a rise of health. <paramref name="from"/>:
    /// whom the enemy drained, one attack can drain several.
    /// </summary>
    public void Heal(uint entity, ulong address, uint baseId, uint hp, FightSide side, uint root, uint amount, uint sequence, long atUs, uint from = 0)
    {
        if (amount == 0 || !indices.ContainsKey(entity) || Repeated(sequence, entity, ~from)) return;
        Observe(entity, address, baseId, hp, atUs);
        if (!indices.TryGetValue(entity, out var index)) return;
        ref var entry = ref entries[index];
        Note(heals, MaxHeals, index, ref entry.Heals, ref entry.HealsCut, Ms(entry.FirstUs, atUs), Who(Person(index, root), side, HealHow), amount);
    }

    /// <summary>Who and how in one number: attacker * 100 + side * 10 + how.</summary>
    internal static int Who(int person, FightSide side, int how) => person * 100 + (int)side * 10 + how;

    private static int Ms(long firstUs, long atUs) => (int)Math.Clamp((atUs - firstUs) / 1000, 0, int.MaxValue);

    // The number of an attacker, from 1 in the order they came. It holds in this one fight only. 0: nobody named, or the list is full.
    private int Person(int index, uint root)
    {
        if (root is 0 or 0xE0000000) return 0;
        ref var count = ref entries[index].People;
        var known = people.AsSpan(index * MaxPeople, MaxPeople);
        var place = known[..count].IndexOf(root);
        if (place >= 0) return place + 1;
        if (count == MaxPeople) return 0;
        known[count] = root;
        return ++count;
    }

    private static void Note(int[] rows, int max, int index, ref int count, ref int cut, int ms, int who, uint amount)
    {
        if (count == max)
        {
            if (cut < int.MaxValue) cut++;
            return;
        }
        var row = rows.AsSpan((index * max + count++) * 3, 3);
        row[0] = ms;
        row[1] = who;
        row[2] = (int)Math.Min(amount, int.MaxValue);
    }

    /// <summary>Its health now. A rise is healing. Alive again, or another enemy under the same id: a new fight.</summary>
    public void Observe(uint entity, ulong address, uint baseId, uint hp, long atUs = 0)
    {
        if (!indices.TryGetValue(entity, out var index)) return;
        ref var entry = ref entries[index];
        if (entry.Address != address || entry.BaseId != baseId || entry.Dead && hp > 0) { Drop(entity); return; }
        if (hp > entry.Hp)
        {
            entry.Healed += hp - entry.Hp;
            entry.Over = 0;
            Note(heals, MaxHeals, index, ref entry.Heals, ref entry.HealsCut, Ms(entry.FirstUs, atUs), Who(0, FightSide.Unknown, RiseHow), hp - entry.Hp);
        }
        else if (hp > 0 && hp < entry.Hp) entry.Over = 0; // That blow was not the last.
        entry.Hp = hp;
        entry.Dead = hp == 0;
        entry.Below |= hp > 0 && hp < entry.MaxHp;
    }

    /// <summary>
    /// The enemy gave up: it was hurt, is whole again, has no target and nobody hurt it for a while. Its earlier attackers have no part in
    /// a later death, so the sums start again. The single hits stay listed. True once for each time.
    /// </summary>
    public bool GaveUp(uint entity, uint maxHp, bool hasTarget, long atUs)
    {
        if (!indices.TryGetValue(entity, out var index)) return false;
        ref var entry = ref entries[index];
        if (!entry.Below || hasTarget || maxHp == 0 || entry.Hp != maxHp || atUs - entry.LastUs < QuietUs) return false;
        entry.MaxHp = entry.HpFirst = maxHp;
        entry.FromStart = entry.Again = true;
        entry.Below = entry.PartyUnread = false;
        entry.Healed = entry.Over = entry.Others = 0;
        entry.AgainMs = Ms(entry.FirstUs, atUs);
        Array.Clear(sums, index * 3 * Sides, 3 * Sides);
        Array.Clear(others, index * MaxOthers, MaxOthers);
        return true;
    }

    /// <summary>The party could not be read whole while these fights went on.</summary>
    public void PartyUnread()
    {
        for (var i = 0; i < entries.Length; i++)
            if (entries[i].Entity != 0 && !entries[i].Again) entries[i].PartyUnread = true;
    }

    /// <summary>Closes the fight of a dead enemy. Null when no damage on it was seen.</summary>
    public FightTotals? Close(uint entity, ulong address, uint baseId, int partyVersion, bool partyRead, long atUs = 0)
    {
        if (!indices.TryGetValue(entity, out var index)) return null;
        var entry = entries[index];
        // Without its object there is nothing to compare: the id alone still names it, as it was seen until this moment.
        if (address != 0 && (entry.Address != address || entry.BaseId != baseId)) { Drop(entity); return null; }
        long[] damage = new long[Sides], back = new long[Sides], ticks = new long[Sides];
        for (var side = 0; side < Sides; side++)
        {
            back[side] = sums[(index * 3 + (int)FightBlow.Back) * Sides + side];
            ticks[side] = sums[(index * 3 + (int)FightBlow.Tick) * Sides + side];
            damage[side] = sums[(index * 3 + (int)FightBlow.Hit) * Sides + side] + back[side] + ticks[side];
        }
        var party = entry.PartyUnread || !partyRead ? (byte)0 : entry.PartyVersion != partyVersion && !entry.Again ? (byte)2 : (byte)1;
        var totals = new FightTotals(damage, back, ticks, entry.MaxHp, entry.HpFirst, entry.Healed, entry.Others, entry.FromStart, party)
        {
            Hits = hits.AsSpan(index * MaxHits * 3, entry.Hits * 3).ToArray(), HitsCut = entry.HitsCut,
            Heals = heals.AsSpan(index * MaxHeals * 3, entry.Heals * 3).ToArray(), HealsCut = entry.HealsCut,
            EndMs = Ms(entry.FirstUs, atUs), AgainMs = entry.AgainMs == 0 ? null : entry.AgainMs, Over = entry.Over
        };
        Drop(entity);
        return totals;
    }

    private bool Repeated(uint sequence, uint entity, uint from)
    {
        if (sequence == 0) return false;
        var key = (sequence, entity, from);
        if (!seen.Add(key)) return true;
        seen.Remove(recent[nextSeen]);
        recent[nextSeen] = key;
        nextSeen = (nextSeen + 1) % recent.Length;
        return false;
    }

    private int Slot(uint entity, ulong address, uint baseId, uint hp, uint maxHp, int partyVersion, long atUs)
    {
        if (indices.TryGetValue(entity, out var index)) return index;
        index = 0;
        for (var i = 0; i < entries.Length; i++)
        {
            if (entries[i].Entity == 0) { index = i; break; }
            if (entries[i].Order < entries[index].Order) index = i;
        }
        if (entries[index].Entity != 0) Drop(entries[index].Entity);
        indices.Add(entity, index);
        entries[index] = new Entry { Entity = entity, Address = address, BaseId = baseId, MaxHp = maxHp, HpFirst = hp, Hp = hp,
            FromStart = maxHp > 0 && hp == maxHp, PartyVersion = partyVersion, Order = ++order,
            FirstUs = atUs, LastUs = atUs, Below = hp < maxHp };
        return index;
    }

    public int Capacity => entries.Length;
    public int Count => indices.Count;
    public uint EntityAt(int index) => entries[index].Entity;

    public void Drop(uint entity)
    {
        if (!indices.Remove(entity, out var index)) return;
        entries[index] = default;
        Array.Clear(sums, index * 3 * Sides, 3 * Sides);
        Array.Clear(others, index * MaxOthers, MaxOthers);
    }

    public void Reset()
    {
        if (indices.Count > 0) { Array.Clear(entries); Array.Clear(sums); Array.Clear(others); indices.Clear(); }
        if (seen.Count > 0) { seen.Clear(); Array.Clear(recent); }
        nextSeen = 0;
        order = 0;
    }
}

internal interface IFightWorld : IDamageOwners
{
    /// <summary>The game marks this loaded player as a member of the own alliance.</summary>
    bool InAlliance(uint player);
}

/// <summary>The party as last read. The version goes up when somebody comes or goes.</summary>
internal sealed class FightParty
{
    private readonly uint[] ids = new uint[8];
    private int count;
    public int Version { get; private set; }
    public bool Read { get; private set; }
    public ReadOnlySpan<uint> Ids => ids.AsSpan(0, count);

    /// <summary>A member without an id is fine in another zone: they can't hit anything here. In this zone the list is not whole.</summary>
    public static bool Missing(uint id, uint zone, uint here) => id is 0 or 0xE0000000 && (zone == here || zone == 0);

    public bool Same(ReadOnlySpan<uint> members)
    {
        if (members.Length != count) return false;
        // Several members in other zones all have no id, so each has to be there as often as before.
        foreach (var member in members)
            if (Times(Ids, member) != Times(members, member)) return false;
        return true;
    }

    private static int Times(ReadOnlySpan<uint> list, uint id)
    {
        var times = 0;
        foreach (var one in list) if (one == id) times++;
        return times;
    }

    /// <summary>Read the party again: every second, and at once when somebody came or went.</summary>
    public static bool Due(long now, long next, int size, int known) => now >= next || size != known;

    public void Set(ReadOnlySpan<uint> members, bool read)
    {
        members = members[..Math.Min(members.Length, ids.Length)];
        if (!Same(members)) Version++;
        members.CopyTo(ids);
        count = members.Length;
        Read = read;
    }

    public void Reset() { count = 0; Read = false; Version++; }
}
