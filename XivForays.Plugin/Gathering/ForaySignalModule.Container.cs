using System;
using System.Collections.Generic;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

// Kind 26 container opened (field work P4, job 0056C): Eureka lockboxes only. Dalamud's IGameInventory raw change event
// (Dalamud's own per-frame comparison of the inventory; the plugin reads the event only, calls no game function and
// writes nothing), subscribed only while an opening can be recorded (a recorded Eureka zone, or Kugane with the opt-in
// on). The matching is Core.ContainerMatcher. Every matcher call and every subscription change happens on the framework
// thread; windows and expiry use Environment.TickCount64.
// Coffers are not recorded (next: needs evidence of the player's own interaction).
internal sealed partial class ForaySignalModule
{
    private readonly ContainerMatcher containers = new();
    private readonly List<SlotChange> slotChanges = [];
    private bool inventorySubscribed;
    private bool inventoryOffThreadWarned;
    private byte lockboxPlace;

    /// <summary>
    /// Each signal tick (framework thread), before the zone gate so it also runs in Kugane: the place now, the inventory
    /// subscription, and the settled openings out.
    /// </summary>
    private void ContainerTick()
    {
        try
        {
            var place = Enabled ? forayService.LockboxPlace() : (byte)0;
            lockboxPlace = place;
            SetInventorySubscription(place != 0);
            if (containers.PendingCount > 0 || place != 0)
                EmitContainers(containers.Tick(Environment.TickCount64));
        }
        catch (Exception ex)
        {
            log.Warning($"Foray container matching failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Drops every pending opening and notice (a Record in toggle or the Kugane opt-in changed). Framework thread.</summary>
    private void ClearContainers() => containers.Clear();

    /// <summary>
    /// Sharing turned off or the plugin unloading: the matcher is cleared and the inventory event let go on the
    /// framework thread (inline when already on it).
    /// </summary>
    private void StopContainersOnFrameworkThread()
    {
        void Stop()
        {
            containers.Clear();
            lockboxPlace = 0;
            SetInventorySubscription(false);
        }

        try
        {
            if (framework.IsInFrameworkUpdateThread)
                Stop();
            else
                framework.RunOnFrameworkThread(Stop).Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            log.Warning($"Foray container stop failed ({ex.GetType().Name}).");
        }
    }

    private void SetInventorySubscription(bool on)
    {
        if (on == inventorySubscribed)
            return;
        inventorySubscribed = on;
        if (on)
            gameInventory.InventoryChangedRaw += OnInventoryChangedRaw;
        else
            gameInventory.InventoryChangedRaw -= OnInventoryChangedRaw;
    }

    /// <summary>
    /// One frame's raw slot changes. A lockbox whose net count over the batch drops by exactly one is an opening; the
    /// loot notices are matched to it later by <see cref="ContainerTick"/>.
    /// </summary>
    private void OnInventoryChangedRaw(IReadOnlyCollection<InventoryEventArgs> events)
    {
        try
        {
            if (!Enabled)
                return;
            if (!framework.IsInFrameworkUpdateThread)
            {
                // ASSUMPTION, verify in game: Dalamud raises this event on the framework thread.
                if (!inventoryOffThreadWarned)
                {
                    inventoryOffThreadWarned = true;
                    log.Warning("Inventory change event came off the framework thread; lockbox openings are not recorded.");
                }

                return;
            }

            slotChanges.Clear();
            foreach (var e in events)
            {
                var change = e switch
                {
                    InventoryItemAddedArgs a => new SlotChange(0, 0, a.Item.BaseItemId, (int)a.Item.Quantity),
                    InventoryItemRemovedArgs r => new SlotChange(r.Item.BaseItemId, (int)r.Item.Quantity, 0, 0),
                    InventoryItemChangedArgs c => new SlotChange(c.OldItemState.BaseItemId, (int)c.OldItemState.Quantity,
                        c.Item.BaseItemId, (int)c.Item.Quantity),
                    _ => default
                };
                if (LockboxChanges.Touches(change))
                    slotChanges.Add(change);
            }

            if (slotChanges.Count == 0)
                return;
            // Checked live: the cached place is refreshed only once a second (a zone change in between must not count).
            var place = forayService.LockboxPlace();
            if (place == 0)
                return;
            var mono = Environment.TickCount64;
            Observation? basis = null;
            foreach (var (itemId, net) in LockboxChanges.Net(slotChanges))
            {
#if XIVFORAYS_DEV
                log.Information(ContainerMatcher.DevCountLine(itemId, slotChanges, place));
#endif
                if (!LockboxChanges.IsOpening(net))
                    continue;
                // Eureka: the shared context of this visit. Kugane: time, visit, territory and map only (no native call).
                basis ??= place == FieldworkRows.PlaceKugane
                    ? KuganeRecords.Basis(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), forayService.VisitId, forayService.CurrentMapId)
                    : observations.GetContext();
                containers.Opened(new ContainerOpening(basis, itemId, place, mono));
            }
        }
        catch (Exception ex)
        {
            log.Warning($"Foray inventory change reading failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>A loot notice in a Eureka zone (the kind 9 record's own time and visit, so a reader can line them up exactly).</summary>
    private void NoteContainerLoot(Observation loot)
    {
        if (lockboxPlace == FieldworkRows.PlaceEureka && ForayZones.IsEureka(loot.TerritoryId) && loot.GameId is { } item)
            containers.Loot(loot.VisitId, item, loot.Quantity ?? 1, loot.ObservedAtMs, Environment.TickCount64);
    }

    /// <summary>A loot notice in Kugane with the opt-in on: it feeds the matcher only; nothing else is recorded there.</summary>
    private void NoteKuganeLoot(uint itemId, uint? quantity)
    {
        if (lockboxPlace == FieldworkRows.PlaceKugane && forayService.IsInKuganeOptIn())
            containers.Loot(forayService.VisitId, itemId, quantity ?? 1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Environment.TickCount64);
    }

    /// <summary>A defeat notice in Eureka (flags 2 and 4 only).</summary>
    private void NoteContainerDefeat(Observation defeat)
    {
        if (ForayZones.IsEureka(defeat.TerritoryId))
            containers.Defeat(defeat.VisitId, Environment.TickCount64);
    }

    /// <summary>
    /// Finished openings: place 1 through <see cref="Emit"/>, place 2 straight to the upload queue while the Kugane
    /// opt-in is on (Emit's gate is for the foray zones only; ObservationService.Record checks the Kugane shape again).
    /// </summary>
    private void EmitContainers(List<ContainerResult> results)
    {
        foreach (var result in results)
        {
#if XIVFORAYS_DEV
            log.Information(ContainerMatcher.DevResultLine(result));
#endif
            if (result.Record is not { } record)
                continue;
            if (record.Place == FieldworkRows.PlaceKugane)
            {
                if (forayService.RecordsLockboxesInKugane && KuganeRecords.IsAllowed(record))
                    observations.Record(record);
            }
            else
            {
                Emit(record);
            }
        }
    }
}
