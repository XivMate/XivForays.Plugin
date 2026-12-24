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
/// unchanged. They are on only where appraisals are recorded.
/// </summary>
internal sealed unsafe class AppraisalHook : IDisposable
{
    // The first thing both hooks look at. False outside the ticked zones: straight on to the game.
    private volatile bool intercept;
    private Hook<PacketDispatcher.Delegates.HandleInventoryItemUpdatePacket>? slotHook;
    private Hook<PacketDispatcher.Delegates.HandleEventPlayPacket>? sceneHook;
    private PacketDispatcher.Delegates.HandleInventoryItemUpdatePacket slotOriginal = null!;
    private PacketDispatcher.Delegates.HandleEventPlayPacket sceneOriginal = null!;
    private readonly IGameInteropProvider interop;
    private readonly ActorDeathHookGuard guard = new();
    private readonly Action takeOut;
    private readonly IPluginLog log;
    private readonly IFramework framework;
    private readonly ForayService forays;
    private readonly Func<bool> sharing;
    private readonly Appraisals appraisals;
    private readonly Func<Observation> basis;
    private readonly Func<bool> readsDiscards;
    private bool warned;

    public AppraisalHook(IGameInteropProvider interop, IFramework framework, ForayService forays, Func<bool> sharing, IPluginLog log,
        Appraisals appraisals, Func<Observation> basis, Func<bool> readsDiscards, ZoneSwitch zones)
    {
        (this.interop, this.log, this.framework, this.forays, this.sharing, this.appraisals, this.basis, this.readsDiscards) =
            (interop, log, framework, forays, sharing, appraisals, basis, readsDiscards);
        zones.Count(() => ((slotHook is { IsDisposed: false, IsEnabled: true } ? 1 : 0) +
            (sceneHook is { IsDisposed: false, IsEnabled: true } ? 1 : 0), 0));
        takeOut = zones.Add(ZonePart.AppraisalMessages, TurnOn, TurnOff);
    }

    // Both or none: with one of them every record would be half a record.
    private void TurnOn()
    {
        guard.Install(() => PacketDispatcher.Addresses.HandleEventPlayPacket.Value, scene =>
        {
            var slot = PacketDispatcher.Addresses.HandleInventoryItemUpdatePacket.Value;
            if (slot == 0)
                throw new InvalidOperationException();
            slotHook = interop.HookFromAddress<PacketDispatcher.Delegates.HandleInventoryItemUpdatePacket>(slot, Slot);
            slotOriginal = slotHook.Original;
            sceneHook = interop.HookFromAddress<PacketDispatcher.Delegates.HandleEventPlayPacket>(scene, Scene);
            sceneOriginal = sceneHook.Original;
        }, () =>
        {
            PluginLifetime.TryStop(() => slotHook?.Dispose(), m => log.Warning(m));
            (slotHook, sceneHook) = (null, null);
            log.Warning("XivForays: appraisal hooks not available.");
        });
        intercept = sceneHook != null;
        slotHook?.Enable();
        sceneHook?.Enable();
    }

    private void TurnOff()
    {
        intercept = false;
        try { sceneHook?.Disable(); }
        finally { slotHook?.Disable(); }
    }

    private bool Reads => framework.IsInFrameworkUpdateThread && sharing() && forays.RecordsAppraisals;

    private void Slot(uint target, InventoryItemPacket* packet)
    {
        if (!intercept)
        {
            slotOriginal(target, packet);
            return;
        }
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
        if (!intercept)
        {
            sceneOriginal(actor, eventId, scene, flags, data, count);
            return;
        }
        try
        {
            if (data != null && Appraisals.IsResultScene(eventId.Id, scene, count) && Reads)
                appraisals.Shown(basis, data[0], data[1], readsDiscards(), Environment.TickCount64);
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
        takeOut();
        PluginLifetime.TryStop(() => sceneHook?.Dispose(), m => log.Warning(m));
        PluginLifetime.TryStop(() => slotHook?.Dispose(), m => log.Warning(m));
    }
}
