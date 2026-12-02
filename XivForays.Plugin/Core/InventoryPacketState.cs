using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Bounded observed-stack baselines. An unseen stack never invents an inventory delta.</summary>
internal sealed class InventoryPacketState
{
    private readonly Dictionary<(uint Context, ushort Container, ushort Slot), (uint Item, uint Quantity)> slots = [];

    public void Clear() => slots.Clear();

    public (int Item, int Delta)[] Observe(uint context, ushort container, ushort slot, uint item, uint quantity, bool update)
    {
        var key = (context, container, slot);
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
