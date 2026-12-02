using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Bounded observed-stack baselines. An unseen stack never invents an inventory delta.</summary>
internal sealed class InventoryPacketState
{
    private readonly Dictionary<(uint Context, ushort Container, ushort Slot), (uint Item, uint Quantity)> slots = [];

    // Last seen stack per container slot. Recordings show the context changes between updates of the same stack,
    // so the metadata-only test ignores it (an item or quantity change is never metadata-only).
    private readonly Dictionary<(ushort Container, ushort Slot), (uint Item, uint Quantity)> lastBySlot = [];

    public void Clear() { slots.Clear(); lastBySlot.Clear(); }

    public bool IsMetadataOnly(uint context, ushort container, ushort slot, uint item, uint quantity) =>
        lastBySlot.TryGetValue((container, slot), out var before) && before.Item == item && before.Quantity == quantity;

    public (int Item, int Delta)[] Observe(uint context, ushort container, ushort slot, uint item, uint quantity, bool update)
    {
        var key = (context, container, slot);
        if (lastBySlot.Count >= PacketLedger.Capacity && !lastBySlot.ContainsKey((container, slot))) lastBySlot.Clear();
        lastBySlot[(container, slot)] = (item, quantity);
        var known = slots.TryGetValue(key, out var before);
        if (slots.Count >= PacketLedger.Capacity && !slots.ContainsKey(key)) slots.Clear();
        slots[key] = (item, quantity);
        if (!update || !known) return [];
        var result = new List<(int, int)>();
        if (before.Item == item)
        {
            var delta = checked((int)quantity - (int)before.Quantity);
            if (item != 0 && delta != 0) result.Add((checked((int)item), delta));
        }
        else
        {
            if (before.Item != 0 && before.Quantity != 0) result.Add((checked((int)before.Item), -checked((int)before.Quantity)));
            if (item != 0 && quantity != 0) result.Add((checked((int)item), checked((int)quantity)));
        }
        return result.ToArray();
    }
}
