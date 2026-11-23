using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

// Kind 26 container opened (field work P4, job 0056C). Lockboxes: Dalamud's IGameInventory raw change event (Dalamud's
// own per-frame comparison of the inventory; the plugin reads the event only, calls no game function and writes
// nothing), subscribed only while an opening can be recorded (a recorded Eureka zone, or Kugane with the opt-in on).
// Coffers: the player's target (ITargetManager, read only) and the object table. The matching is Core.ContainerMatcher.
internal sealed partial class ForaySignalModule
{
    private readonly ContainerMatcher containers = new();
    private readonly CofferWatch cofferWatch = new();
    private readonly List<SlotChange> slotChanges = [];
    private bool inventorySubscribed;
    private bool inventoryOffThreadWarned;
    private byte lockboxPlace;

    /// <summary>
    /// Each signal tick, before the zone gate (so it also runs in Kugane): the place now, the inventory subscription, and
    /// the settled openings out.
    /// </summary>
    private void ContainerTick()
    {
        try
        {
            var place = Enabled ? forayService.LockboxPlace() : (byte)0;
            if (place != lockboxPlace)
            {
                lockboxPlace = place;
                cofferWatch.Clear();
            }

            SetInventorySubscription(place != 0);
            if (containers.PendingCount > 0 || place != 0)
                EmitContainers(containers.Tick(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        }
        catch (Exception ex)
        {
            log.Warning($"Foray container matching failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Drops every pending opening and notice (sharing off, a Record in toggle or the Kugane opt-in changed).</summary>
    private void ClearContainers()
    {
        containers.Clear();
        cofferWatch.Clear();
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
                // ASSUMPTION, verify in game: Dalamud raises this event on the framework thread (game reads need it).
                if (!inventoryOffThreadWarned)
                {
                    inventoryOffThreadWarned = true;
                    log.Warning("Inventory change event came off the framework thread; lockbox openings are not recorded.");
                }

                return;
            }

            // Checked live: the cached place is refreshed only once a second (a zone change in between must not count).
            var place = forayService.LockboxPlace();
            if (place == 0)
                return;
            slotChanges.Clear();
            var touched = false;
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
                if (!LockboxChanges.Touches(change))
                    continue;
                touched = true;
                slotChanges.Add(change);
            }

            if (!touched)
                return;
            var context = observations.GetContext();
            foreach (var (itemId, net) in LockboxChanges.Net(slotChanges))
            {
#if XIVFORAYS_DEV
                log.Information(ContainerMatcher.DevCountLine(itemId, slotChanges, place));
#endif
                if (LockboxChanges.IsOpening(net))
                    containers.Opened(new ContainerOpening(context, FieldworkRows.ContainerLockbox, itemId, place));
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
            containers.Loot(loot.VisitId, item, loot.Quantity ?? 1, loot.ObservedAtMs);
    }

    /// <summary>A loot notice in Kugane with the opt-in on: it feeds the matcher only; nothing else is recorded there.</summary>
    private void NoteKuganeLoot(uint itemId, uint? quantity)
    {
        if (lockboxPlace == FieldworkRows.PlaceKugane && forayService.IsInKuganeOptIn())
            containers.Loot(forayService.VisitId, itemId, quantity ?? 1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    /// <summary>A defeat notice in Eureka (flag 2 only).</summary>
    private void NoteContainerDefeat(Observation defeat)
    {
        if (ForayZones.IsEureka(defeat.TerritoryId))
            containers.Defeat(defeat.VisitId, defeat.ObservedAtMs);
    }

    /// <summary>Before the treasure sample: the player's target, when it is a tracked coffer (treasure kind 1), is remembered.</summary>
    private void NoteCofferTarget(long nowMs)
    {
        if (lockboxPlace != FieldworkRows.PlaceEureka)
            return;
        var target = targets.Target;
        if (target == null || !treasures.TryGetValue(target.GameObjectId, out var tracked) || ClassifyTreasure(target).Kind != 1)
            return;
        cofferWatch.Targeted(target.GameObjectId, tracked.BaseId, target.Position, nowMs);
    }

    /// <summary>After the treasure sample: a remembered coffer that left the object table in time and in range is an opening.</summary>
    private void SampleCofferOpened(Observation context, Vector3 playerPosition)
    {
        if (lockboxPlace != FieldworkRows.PlaceEureka)
            return;
        if (cofferWatch.Sample(treasures.ContainsKey, playerPosition, context.ObservedAtMs) is { } opened)
            containers.Opened(new ContainerOpening(context, FieldworkRows.ContainerCoffer, opened.BaseId,
                FieldworkRows.PlaceEureka, opened.Position));
    }

    /// <summary>
    /// Finished openings: place 1 through <see cref="Emit"/> (the Eureka tick), place 2 straight to the upload queue while
    /// the Kugane opt-in is on (Emit's gate is for the foray zones only).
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
                if (forayService.RecordsLockboxesInKugane && record.TerritoryId == FieldworkRows.Kugane)
                    observations.Record(record);
            }
            else
            {
                Emit(record);
            }
        }
    }
}
