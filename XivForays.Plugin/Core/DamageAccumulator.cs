using System;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum DamageSide : byte { Own = 1, Party = 2, Other = 3, Unknown = 4 }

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
        public DamageTotals Totals;
    }
    private readonly Entry[] entries = new Entry[capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity))];
    private long order;

    public static DamageSide Classify(uint source, uint owner, bool resolved, uint player, ReadOnlySpan<uint> party)
    {
        if (source is 0 or 0xE0000000) return DamageSide.Unknown;
        var actor = owner is not (0 or 0xE0000000) ? owner : source;
        if (player != 0 && actor == player) return DamageSide.Own;
        foreach (var member in party)
            if (member != 0 && member == actor) return DamageSide.Party;
        return resolved ? DamageSide.Other : DamageSide.Unknown;
    }

    // Param4 bit 6 marks the extra high byte in Param3. Other effect types are not damage.
    public static uint Decode(byte type, ushort value, byte param3 = 0, byte param4 = 0) =>
        type is 3 or 4 or 5 ? (uint)value + ((param4 & 0x40) != 0 ? (uint)param3 << 16 : 0) : 0;

    public void Hit(uint entity, DamageSide side, uint amount, uint maxHp, bool firstHit)
    {
        if (entity is 0 or 0xE0000000 || amount == 0) return;
        var index = -1;
        var oldest = 0;
        for (var i = 0; i < entries.Length; i++)
        {
            if (entries[i].Entity == entity) { index = i; break; }
            if (index < 0 && entries[i].Entity == 0) index = i;
            if (entries[i].Order < entries[oldest].Order) oldest = i;
        }
        if (index < 0) index = oldest;
        ref var entry = ref entries[index];
        if (entry.Entity != entity)
            entry = new Entry { Entity = entity, Order = ++order, Totals = new DamageTotals(0, 0, 0, 0, maxHp, firstHit) };
        var t = entry.Totals;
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

    public DamageTotals? Find(uint entity)
    {
        foreach (ref var entry in entries.AsSpan())
            if (entity != 0 && entry.Entity == entity) return entry.Totals;
        return null;
    }

    public uint EntityAt(int index) => entries[index].Entity;
    public int Capacity => entries.Length;
    public void Drop(uint entity)
    {
        foreach (ref var entry in entries.AsSpan()) if (entry.Entity == entity) entry = default;
    }
    public void Reset() { Array.Clear(entries); order = 0; }
}
