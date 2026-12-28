using System;
using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum DamageSide : byte { Own = 1, Party = 2, Other = 3, Unknown = 4, Npc = 5 }

internal interface IDamageOwners
{
    bool TryOwner(uint entity, out uint owner);
}

/// <summary>
/// OutsiderActions counts actions by a player (or a player's pet or chocobo) outside the party that targeted the enemy,
/// including zero-damage ones. FirstTouch is the side of the first action seen: 1 own, 2 party, 3 outsider, 0 unknown.
/// ClaimOutsider is set at death when an outsider holds the combat claim. Numbers only.
/// </summary>
internal readonly record struct DamageTotals(long Own, long Party, long Other, long Unknown, uint MaxHp, bool FirstHit,
    DamageSide? Killer = null, int OutsiderActions = 0, byte FirstTouch = 0, bool ClaimOutsider = false, int Touches = 0,
    bool UnresolvedTouch = false, bool UnresolvedClaim = false, bool OurTouch = false)
{
    /// <summary>Set at death: [job, level, damage] for each other party member (<see cref="DamageRecords.MemberDamage"/>).</summary>
    public int[][]? Members { get; init; }

    public bool OutsiderPlayerTouched => Killer == DamageSide.Other || OutsiderActions > 0 || ClaimOutsider;
    public bool OutsiderTouched => Other > 0 || Killer == DamageSide.Npc || OutsiderPlayerTouched;

    public DamageTotals AtDeath(DamageSide killer, DamageSide? claim) => this with
    {
        Killer = killer,
        ClaimOutsider = claim == DamageSide.Other,
        UnresolvedTouch = UnresolvedTouch || killer == DamageSide.Unknown,
        UnresolvedClaim = claim == DamageSide.Unknown
    };

    public double? Coverage => MaxHp == 0 ? null : Math.Round(((double)Own + Party + Other + Unknown) / MaxHp, 3);
    public static int Clamp(long value) => (int)Math.Clamp(value, 0, int.MaxValue);
}

/// <summary>Bounded runtime-only storage. All hit operations are allocation free.</summary>
internal sealed class DamageAccumulator(int capacity = 256)
{
    private struct Entry
    {
        public uint Entity;
        public long Order;
        public ulong Address;
        public uint BaseId;
        public bool Dead;
        public DamageTotals Totals;
    }
    private readonly Entry[] entries = new Entry[capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity))];
    private readonly Dictionary<uint, int> indices = new(capacity);
    // Beside each entry: the party side's damage by the member who dealt it. The totals are not made from this.
    private const int MemberSlots = 8;
    private readonly (uint Id, long Amount)[] shares = new (uint, long)[capacity * MemberSlots];
    // Retain target-level keys, since one action can arrive in separate target groups.
    private readonly (uint Sequence, uint Entity)[] recent = new (uint, uint)[8192];
    private readonly HashSet<(uint Sequence, uint Entity)> sequences = new(8192);
    // Separate retention for touch counting: a zero-damage group of an action must not hide a later group with damage.
    private readonly (uint Sequence, uint Entity)[] recentTouch = new (uint, uint)[8192];
    private readonly HashSet<(uint Sequence, uint Entity)> touchSequences = new(8192);
    private int nextTouch;
    private int nextSequence;
    private long order;

    public static DamageSide Classify(uint source, uint owner, bool resolved, uint player, ReadOnlySpan<uint> party)
    {
        if (!resolved || source is 0 or 0xE0000000) return DamageSide.Unknown;
        var actor = owner is not (0 or 0xE0000000) ? owner : source;
        if (player != 0 && actor == player) return DamageSide.Own;
        foreach (var member in party)
            if (member != 0 && member == actor) return DamageSide.Party;
        return DamageSide.Other;
    }

    public static DamageSide ResolveSide<T>(uint source, uint player, ReadOnlySpan<uint> party, T owners)
        where T : struct, IDamageOwners => ResolveSide(source, player, party, owners, out _);

    /// <param name="actor">For <see cref="DamageSide.Own"/> and <see cref="DamageSide.Party"/>: the player behind the source.</param>
    public static DamageSide ResolveSide<T>(uint source, uint player, ReadOnlySpan<uint> party, T owners, out uint actor)
        where T : struct, IDamageOwners
    {
        actor = 0;
        // Bound ownership traversal, including cycles. A known party owner need not be loaded.
        for (var depth = 0; depth < 8; depth++)
        {
            if (!owners.TryOwner(source, out var owner)) return DamageSide.Unknown;
            var side = Classify(source, owner, true, player, party);
            if (side is DamageSide.Own or DamageSide.Party)
            {
                actor = owner is 0 or 0xE0000000 ? source : owner;
                return side;
            }
            if (owner is 0 or 0xE0000000) return side;
            source = owner;
        }
        return DamageSide.Unknown;
    }

    // Param4 bit 6 marks the extra high byte in Param3. Other effect types are not damage; 4 is a heal (counted up to revision 84).
    public static uint Decode(byte type, ushort value, byte param3 = 0, byte param4 = 0) =>
        type is 3 or 5 ? (uint)value + ((param4 & 0x40) != 0 ? (uint)param3 << 16 : 0) : 0;

    /// <summary>
    /// One action effect group on an enemy. Damage adds to the side totals; every action (zero damage too) also counts once
    /// as a touch. <paramref name="touch"/> is the side for touch counting when it differs from the damage side (an NPC
    /// source is damage "other" but never an outsider touch).
    /// </summary>
    public void Hit(uint entity, DamageSide side, uint amount, uint maxHp, bool firstHit,
        uint sequence = 0, ulong address = 0, uint baseId = 0, DamageSide? touch = null, uint member = 0)
    {
        if (entity is 0 or 0xE0000000) return;
        if (amount != 0 && !Seen(sequences, recent, ref nextSequence, sequence, entity))
        {
            var index = Slot(entity, maxHp, firstHit, address, baseId);
            ref var entry = ref entries[index];
            var t = entry.Totals;
            // Saturate storage too, so an arbitrarily long replay cannot wrap totals negative.
            static long Add(long before, uint value) => before > long.MaxValue - value ? long.MaxValue : before + value;
            entry.Totals = side switch
            {
                DamageSide.Own => t with { Own = Add(t.Own, amount) },
                DamageSide.Party => t with { Party = Add(t.Party, amount) },
                DamageSide.Other or DamageSide.Npc => t with { Other = Add(t.Other, amount) },
                _ => t with { Unknown = Add(t.Unknown, amount) }
            };
            if (side == DamageSide.Party && member != 0)
                foreach (ref var share in shares.AsSpan(index * MemberSlots, MemberSlots))
                {
                    if (share.Id != member && share.Id != 0) continue;
                    share = (member, Add(share.Amount, amount));
                    break;
                }
        }
        if (Seen(touchSequences, recentTouch, ref nextTouch, sequence, entity)) return;
        var slot = Slot(entity, maxHp, firstHit, address, baseId);
        ref var touched = ref entries[slot];
        var counted = touch ?? side;
        var totals = touched.Totals;
        if (totals.Touches == 0)
            totals = totals with { FirstTouch = counted switch { DamageSide.Own => (byte)1, DamageSide.Party => (byte)2,
                DamageSide.Other => (byte)3, _ => (byte)0 } };
        touched.Totals = totals with { Touches = totals.Touches == int.MaxValue ? int.MaxValue : totals.Touches + 1,
            UnresolvedTouch = totals.UnresolvedTouch || counted == DamageSide.Unknown,
            OurTouch = totals.OurTouch || counted is DamageSide.Own or DamageSide.Party,
            OutsiderActions = counted == DamageSide.Other && totals.OutsiderActions < int.MaxValue
                ? totals.OutsiderActions + 1 : totals.OutsiderActions };
    }

    // True when this (sequence, entity) was already counted in this ring; otherwise remembers it. Sequence 0 is never deduplicated.
    private static bool Seen(HashSet<(uint Sequence, uint Entity)> set, (uint Sequence, uint Entity)[] ring, ref int next,
        uint sequence, uint entity)
    {
        if (sequence == 0) return false;
        var key = (sequence, entity);
        if (set.Contains(key)) return true;
        set.Remove(ring[next]);
        set.Add(key);
        ring[next] = key;
        next = (next + 1) % ring.Length;
        return false;
    }

    private int Slot(uint entity, uint maxHp, bool firstHit, ulong address, uint baseId)
    {
        if (!indices.TryGetValue(entity, out var index))
        {
            index = -1;
            var oldest = 0;
            for (var i = 0; i < entries.Length; i++)
            {
                if (entries[i].Entity == 0) { index = i; break; }
                if (entries[i].Order < entries[oldest].Order) oldest = i;
            }
            if (index < 0) { index = oldest; indices.Remove(entries[index].Entity); }
            indices.Add(entity, index);
        }
        ref var entry = ref entries[index];
        if (entry.Entity != entity || entry.Address != address || entry.BaseId != baseId)
        {
            entry = new Entry { Entity = entity, Address = address, BaseId = baseId, Order = ++order,
                Totals = new DamageTotals(0, 0, 0, 0, maxHp, firstHit) };
            Array.Clear(shares, index * MemberSlots, MemberSlots);
        }
        else if (maxHp != 0 && maxHp != entry.Totals.MaxHp)
            entry.Totals = entry.Totals with { MaxHp = maxHp, FirstHit = false };
        return index;
    }

    // Enemies whose own attack on the player or the party came back to them. Kept beside the totals, which stay hits only.
    private readonly Dictionary<uint, (ulong Address, uint BaseId)> reflected = new(capacity);

    public void Reflect(uint entity, ulong address, uint baseId)
    {
        if (entity is 0 or 0xE0000000) return;
        if (reflected.Count >= entries.Length && !reflected.ContainsKey(entity)) reflected.Clear();
        reflected[entity] = (address, baseId);
    }

    /// <summary>Whether damage came back to this very enemy. A reused id with another object is another enemy.</summary>
    public bool Reflected(uint entity, ulong address, uint baseId) =>
        reflected.TryGetValue(entity, out var seen) && seen == (address, baseId);

    /// <summary>The part of an enemy's action that hurts the enemy itself: damage effects marked as applied to the source.</summary>
    public static bool Returns(byte type, ushort value, byte param3, byte param4) =>
        (param4 & 0x80) != 0 && Decode(type, value, param3, param4) > 0;

    public DamageTotals? Find(uint entity) => indices.TryGetValue(entity, out var index) ? entries[index].Totals : null;

    /// <summary>The party side's damage on an enemy by member; unused places have id 0. Ids never leave the PC.</summary>
    public ReadOnlySpan<(uint Id, long Amount)> Shares(uint entity) =>
        indices.TryGetValue(entity, out var index) ? shares.AsSpan(index * MemberSlots, MemberSlots) : [];

    public bool Matches(uint entity, ulong address, uint baseId) => indices.TryGetValue(entity, out var index) &&
        entries[index].Address == address && entries[index].BaseId == baseId;

    public void Observe(uint entity, ulong address, uint baseId, uint hp)
    {
        if (!indices.TryGetValue(entity, out var index)) return;
        ref var entry = ref entries[index];
        if (!Matches(entity, address, baseId) || entry.Dead && hp > 0) { Drop(entity); return; }
        entry.Dead = hp == 0;
    }

    public uint EntityAt(int index) => entries[index].Entity;
    public int Capacity => entries.Length;
    public void Drop(uint entity)
    {
        reflected.Remove(entity);
        if (indices.Remove(entity, out var index)) entries[index] = default;
    }
    public void Reset()
    {
        reflected.Clear();
        Array.Clear(entries); indices.Clear(); sequences.Clear(); Array.Clear(recent);
        touchSequences.Clear(); Array.Clear(recentTouch);
        order = 0; nextSequence = 0; nextTouch = 0;
    }
}
