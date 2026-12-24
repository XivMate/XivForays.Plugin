using System;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.Network;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Network;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// Reads the two messages of an appraisal: a bag slot that changes, and the result the appraiser shows. Both go on to the game
/// unchanged. Nothing is read where no appraisal is recorded.
/// </summary>
internal sealed unsafe class AppraisalHook : IDisposable
{
    private readonly Hook<PacketDispatcher.Delegates.HandleInventoryItemUpdatePacket>? slotHook;
    private readonly Hook<PacketDispatcher.Delegates.HandleEventPlayPacket>? sceneHook;
    private readonly PacketDispatcher.Delegates.HandleInventoryItemUpdatePacket slotOriginal = null!;
    private readonly PacketDispatcher.Delegates.HandleEventPlayPacket sceneOriginal = null!;
    private readonly IPluginLog log;
    private readonly IFramework framework;
    private readonly ForayService forays;
    private readonly Func<bool> sharing;
    private readonly Appraisals appraisals;
    private readonly Func<Observation> basis;
    private bool warned;

    public AppraisalHook(IGameInteropProvider interop, IFramework framework, ForayService forays, Func<bool> sharing, IPluginLog log,
        Appraisals appraisals, Func<Observation> basis)
    {
        (this.log, this.framework, this.forays, this.sharing, this.appraisals, this.basis) =
            (log, framework, forays, sharing, appraisals, basis);
        try
        {
            var slot = PacketDispatcher.Addresses.HandleInventoryItemUpdatePacket.Value;
            var scene = PacketDispatcher.Addresses.HandleEventPlayPacket.Value;
            if (slot == 0 || scene == 0)
                throw new InvalidOperationException();
            slotHook = interop.HookFromAddress<PacketDispatcher.Delegates.HandleInventoryItemUpdatePacket>(slot, Slot);
            slotOriginal = slotHook.Original;
            sceneHook = interop.HookFromAddress<PacketDispatcher.Delegates.HandleEventPlayPacket>(scene, Scene);
            sceneOriginal = sceneHook.Original;
            slotHook.Enable();
            sceneHook.Enable();
            log.Information("XivForays: appraisal hooks on");
        }
        catch (Exception ex)
        {
            Dispose();
            log.Warning($"XivForays: appraisal hooks not available ({ex.GetType().Name}).");
        }
    }

    private bool Reads => framework.IsInFrameworkUpdateThread && sharing() && forays.RecordsAppraisals;

    private void Slot(uint target, InventoryItemPacket* packet)
    {
        (uint Item, uint Quantity)? before = null;
        uint container = 0;
        var index = 0;
        try
        {
            if (packet != null && LockboxChanges.IsBag(packet->InventoryType) && Reads)
            {
                (container, index) = (packet->InventoryType, packet->Slot);
                before = Read(container, index);
            }
        }
        catch (Exception ex) { Warn(ex); }

        slotOriginal(target, packet);

        try
        {
            if (before is { } old && Read(container, index) is { } after)
                appraisals.Slot(basis, old.Item, old.Quantity, after.Item, after.Quantity, Stock, Environment.TickCount64);
        }
        catch (Exception ex) { Warn(ex); }
    }

    private void Scene(GameObjectId actor, EventId eventId, short scene, ulong flags, uint* data, byte count)
    {
        try
        {
            if (data != null && Appraisals.IsResultScene(eventId.Id, scene, count) && Reads)
                appraisals.Shown(basis, data[0], data[1], Environment.TickCount64);
        }
        catch (Exception ex) { Warn(ex); }

        sceneOriginal(actor, eventId, scene, flags, data, count);
    }

    private static (uint Item, uint Quantity)? Read(uint container, int slot)
    {
        var manager = InventoryManager.Instance();
        var item = manager == null ? null : manager->GetInventorySlot((InventoryType)container, slot);
        return item == null ? null : (item->ItemId, (uint)item->Quantity);
    }

    /// <summary>What the four bags hold of it.</summary>
    private static int? Stock(uint item)
    {
        var manager = InventoryManager.Instance();
        if (manager == null) return null;
        var sum = 0;
        for (var bag = InventoryType.Inventory1; bag <= InventoryType.Inventory4; bag++)
        {
            var container = manager->GetInventoryContainer(bag);
            if (container == null) return null;
            for (var i = 0; i < container->Size; i++)
                if (container->GetInventorySlot(i) is var slot && slot != null && slot->ItemId == item)
                    sum += (int)slot->Quantity;
        }
        return sum;
    }

    private void Warn(Exception ex)
    {
        if (warned) return;
        warned = true;
        try { log.Warning($"XivForays: an appraisal could not be read ({ex.GetType().Name})."); }
        catch (Exception) { }
    }

    public void Dispose()
    {
        PluginLifetime.TryStop(() => sceneHook?.Dispose(), m => log.Warning(m));
        PluginLifetime.TryStop(() => slotHook?.Dispose(), m => log.Warning(m));
    }
}
