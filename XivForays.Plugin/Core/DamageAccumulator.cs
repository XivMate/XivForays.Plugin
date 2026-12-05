using System;
using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum DamageSide : byte { Own = 1, Party = 2, Other = 3, Unknown = 4 }

internal interface IDamageOwners
{
    bool TryOwner(uint entity, out uint owner);
}

internal readonly record struct DamageTotals(long Own, long Party, long Other, long Unknown, uint MaxHp, bool FirstHit,
    bool OutsiderKill = false)
{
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
    // Retain target-level keys, since one action can arrive in separate target groups.
    private readonly (uint Sequence, uint Entity)[] recent = new (uint, uint)[8192];
    private readonly HashSet<(uint Sequence, uint Entity)> sequences = new(8192);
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
        where T : struct, IDamageOwners
    {
        // Bound ownership traversal, including cycles. A known party owner need not be loaded.
        for (var depth = 0; depth < 8; depth++)
        {
            if (!owners.TryOwner(source, out var owner)) return DamageSide.Unknown;
            var side = Classify(source, owner, true, player, party);
            if (side is DamageSide.Own or DamageSide.Party || owner is 0 or 0xE0000000) return side;
            source = owner;
        }
        return DamageSide.Unknown;
    }

    // Param4 bit 6 marks the extra high byte in Param3. Other effect types are not damage.
    public static uint Decode(byte type, ushort value, byte param3 = 0, byte param4 = 0) =>
        type is 3 or 4 or 5 ? (uint)value + ((param4 & 0x40) != 0 ? (uint)param3 << 16 : 0) : 0;

    public void Hit(uint entity, DamageSide side, uint amount, uint maxHp, bool firstHit,
        uint sequence = 0, ulong address = 0, uint baseId = 0)
    {
        if (entity is 0 or 0xE0000000 || amount == 0) return;
        if (sequence != 0)
        {
            var key = (sequence, entity);
            if (sequences.Contains(key)) return;
            sequences.Remove(recent[nextSequence]);
            sequences.Add(key);
            recent[nextSequence] = key;
            nextSequence = (nextSequence + 1) % recent.Length;
        }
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
            entry = new Entry { Entity = entity, Address = address, BaseId = baseId, Order = ++order,
                Totals = new DamageTotals(0, 0, 0, 0, maxHp, firstHit) };
        var t = entry.Totals;
        if (maxHp != 0 && maxHp != t.MaxHp) t = t with { MaxHp = maxHp, FirstHit = false };
        // Saturate storage too, so an arbitrarily long replay cannot wrap totals negative.
        static long Add(long before, uint value) => before > long.MaxValue - value ? long.MaxValue : before + value;
        entry.Totals = side switch
        {
            DamageSide.Own => t with { Own = Add(t.Own, amount) },
            DamageSide.Party => t with { Party = Add(t.Party, amount) },
            DamageSide.Other => t with { Other = Add(t.Other, amount) },
            _ => t with { Unknown = Add(t.Unknown, amount) }
        };
    }

    public DamageTotals? Find(uint entity) => indices.TryGetValue(entity, out var index) ? entries[index].Totals : null;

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
        if (indices.Remove(entity, out var index)) entries[index] = default;
    }
    public void Reset()
    {
        Array.Clear(entries); indices.Clear(); sequences.Clear(); Array.Clear(recent);
        order = 0; nextSequence = 0;
    }
}
