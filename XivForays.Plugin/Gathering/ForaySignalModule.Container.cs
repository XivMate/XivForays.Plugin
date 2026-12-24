using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Dalamud.Game.Chat;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
#if XIVFORAYS_DEV
using Dalamud.Game.Text;
#endif
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Lumina.Excel.Sheets;
using Lumina.Text.Expressions;
using Lumina.Text.Payloads;
using Lumina.Text.ReadOnly;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using LogMessageRow = Lumina.Excel.Sheets.LogMessage;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

// Kind 26 container opened: Eureka and Bozja lockboxes. Dalamud's IGameInventory raw change event
// (Dalamud's own per-frame comparison of the inventory; the plugin reads the event only, calls no game function and
// writes nothing), subscribed only while an opening can be recorded (a recorded Eureka or Bozja zone, or Kugane with the opt-in
// on). The matching is Core.ContainerMatcher. Every matcher call and every subscription change happens on the framework
// thread; windows and expiry use Environment.TickCount64.
// Bunny coffers use a separate notice and object-table matcher (kind 29).
internal sealed partial class ForaySignalModule
{
    private readonly ContainerMatcher containers = new();
    private readonly List<SlotChange> slotChanges = [];
    private bool inventorySubscribed;
    private bool inventoryOffThreadWarned;
    private Dictionary<string, uint>? englishItemNames;

    /// <summary>
    /// Each signal tick (framework thread), before the zone gate so it also runs in Kugane: the place now, the inventory
    /// subscription, and the settled openings out.
    /// </summary>
    private void ContainerTick()
    {
        try
        {
            var place = Enabled ? forayService.LockboxPlace() : (byte)0;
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
            SetInventorySubscription(false);
            EndBunnyScope(Environment.TickCount64, false);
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

    /// <summary>Diagnostic only (job 1508P): bag gains (containers 0 to 3) for the loot row check. Changes nothing else.</summary>
    private static void NoteLootGains(IReadOnlyCollection<InventoryEventArgs> events)
    {
        var now = Environment.TickCount64;
        foreach (var e in events)
        {
            switch (e)
            {
                case InventoryItemAddedArgs a when LockboxChanges.IsBag((uint)a.Item.ContainerType):
                    LootCounters.InventoryGain(a.Item.BaseItemId, now);
                    break;
                case InventoryItemChangedArgs c when InBag(c) &&
                                                      c.Item.BaseItemId == c.OldItemState.BaseItemId &&
                                                      c.Item.Quantity > c.OldItemState.Quantity:
                    LootCounters.InventoryGain(c.Item.BaseItemId, now);
                    break;
            }
        }
    }

    /// <summary>A packet loot row's item, for the inventory check (diagnostic only).</summary>
    private static void NoteLootRowForInventory(uint item, long now) => LootCounters.InventoryRow(item, now);

    /// <summary>
    /// One frame's raw slot changes. A lockbox whose net count over the batch drops by exactly one is an opening; the
    /// exchange notices are matched to it later by <see cref="ContainerTick"/>.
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

            if (ForayZones.IsBozja(forayService.TerritoryId) && !forayService.IsLoading && events.All(InBag))
                actorDeath.Appraisals.Gone(forayService.VisitId, events.Select(Change));
            LockboxChanges.ReadBatch(forayService.LockboxPlace(), events, InBag, NoteLootGains, ReadBoxChanges);
        }
        catch (Exception ex)
        {
            log.Warning($"Foray inventory change reading failed ({ex.GetType().Name}).");
        }
    }

    private static bool InBag(InventoryEventArgs change) => change switch
    {
        InventoryItemAddedArgs a => LockboxChanges.IsBag((uint)a.Item.ContainerType),
        InventoryItemRemovedArgs r => LockboxChanges.IsBag((uint)r.Item.ContainerType),
        InventoryItemChangedArgs c => LockboxChanges.IsBag((uint)c.Item.ContainerType) &&
                                      LockboxChanges.IsBag((uint)c.OldItemState.ContainerType),
        _ => false
    };

    private static SlotChange Change(InventoryEventArgs change) => change switch
    {
        InventoryItemAddedArgs a => new SlotChange(0, 0, a.Item.BaseItemId, (int)a.Item.Quantity),
        InventoryItemRemovedArgs r => new SlotChange(r.Item.BaseItemId, (int)r.Item.Quantity, 0, 0),
        InventoryItemChangedArgs c => new SlotChange(c.OldItemState.BaseItemId, (int)c.OldItemState.Quantity,
            c.Item.BaseItemId, (int)c.Item.Quantity),
        _ => default
    };

    /// <summary>Kind 38: the appraisals that are finished, straight to the upload queue, which checks the shape of those in Gangos.</summary>
    private void EmitAppraisals(bool all)
    {
        try
        {
            var appraisals = actorDeath.Appraisals;
            foreach (var record in appraisals.Due(forayService.VisitId, lootListening || actorDeath.Installed, Environment.TickCount64, all))
                appraisals.Sent(record.VisitId, observations.TryRecord(record));
        }
        catch (Exception ex)
        {
            log.Warning($"Foray appraisal recording failed ({ex.GetType().Name}).");
        }
    }

    private void ReadBoxChanges(IReadOnlyCollection<InventoryEventArgs> events, byte place)
    {
        try
        {
            foreach (var e in events)
            {
                var change = Change(e);
                if (LockboxChanges.Touches(change))
                    slotChanges.Add(change);
            }

            if (slotChanges.Count == 0)
                return;
#if XIVFORAYS_DEV
            if (ObserverLog.Recording)
                foreach (var change in slotChanges)
                    ObserverLog.Note((int)ObservationKind.ContainerOpened, "inventory", gameId: change.ItemAfter,
                        quantity: change.QuantityAfter, parameters: [unchecked((int)change.ItemBefore), change.QuantityBefore]);
#endif
            var mono = Environment.TickCount64;
            Observation? basis = null;
            foreach (var (itemId, net) in LockboxChanges.Net(slotChanges))
            {
#if XIVFORAYS_DEV
                log.Information(ContainerMatcher.DevCountLine(itemId, slotChanges, place));
#endif
                if (!LockboxChanges.IsOpening(net))
                    continue;
                // Eureka and Bozja use shared context. Kugane uses time, visit, territory and map only (no native call).
                basis ??= place == FieldworkRows.PlaceKugane
                    ? KuganeRecords.Basis(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), forayService.VisitId, forayService.CurrentMapId)
                    : observations.GetContext();
                containers.Opened(new ContainerOpening(basis, itemId, place, mono));
            }
        }
        finally
        {
            slotChanges.Clear();
        }
    }

    /// <summary>Reads item and quantity parameters from the English template, independently of the client language.</summary>
    // False only for a line that this route should have read and could not: the caller keeps it raw.
    private bool NoteContainerExchange(ILogMessage message)
    {
        if (forayService.LockboxPlace() == 0 ||
            !data.GetExcelSheet<LogMessageRow>(ClientLanguage.English).TryGetRow(message.LogMessageId, out var row))
            return true;

        uint Number(ReadOnlySeExpression expression, bool itemLink = false)
        {
            if (expression.TryGetUInt(out var literal))
                return literal;
            if (!expression.TryGetParameterExpression(out var type, out var index) ||
                !index.TryGetUInt(out var slot) || slot == 0 || slot > message.ParameterCount)
                return 0;

            if (type == (byte)ExpressionType.LocalNumber &&
                message.TryGetIntParameter((int)slot - 1, out var value) && value > 0)
                return (uint)value;
            if (itemLink && type == (byte)ExpressionType.LocalString &&
                message.TryGetStringParameter((int)slot - 1, out var link))
                return SeString.Parse(link.Data.Span).Payloads.OfType<ItemPayload>().FirstOrDefault()?.ItemId ?? 0;
            return 0;
        }

        uint source = 0, printedAmount = 0;
        foreach (var payload in row.Text)
        {
            if (payload.MacroCode == MacroCode.Num && payload.TryGetExpression(out var number))
            {
                printedAmount = Number(number);
                continue;
            }

            uint item, quantity;
            if (payload.MacroCode == MacroCode.EnNoun &&
                payload.TryGetExpression(out var sheet, out _, out var itemExpression, out var amount) &&
                sheet.TryGetString(out var name) && name.ExtractText() == "Item")
            {
                item = Number(itemExpression, itemLink: true);
                quantity = printedAmount != 0 ? printedAmount : Number(amount);
            }
            else if (payload.MacroCode == MacroCode.String && payload.TryGetExpression(out var itemLink) &&
                     (item = Number(itemLink, itemLink: true)) != 0)
            {
                quantity = printedAmount;
            }
            else
            {
                continue;
            }

            if (source != 0)
            {
                if (item != 0 && quantity > 0 && !FieldworkRows.IsLockbox(item))
                {
#if XIVFORAYS_DEV
                    ObserverLog.Note((int)ObservationKind.ContainerOpened, "logmessage", message.LogMessageId, item, quantity);
#endif
                    RecordContainerExchange(LootPairing.Route.Structured, source, item, quantity,
                        message.LogMessageId == LogNotices.ExchangeDiscardedRow);
                    return true;
                }
                return false;
            }

            if (!FieldworkRows.IsLockbox(item) || quantity != 1)
                return false;
            source = item;
            printedAmount = 0;
        }
        return false;
    }

    private void NoteContainerFallback(ReadOnlySeString message)
    {
        if (forayService.LockboxPlace() == 0)
            return;
        var text = message.ExtractText().Trim();
        var discarded = EnglishNotices.InventoryDiscardedItem(text);
        if (discarded == null && !text.StartsWith("1 ", StringComparison.Ordinal))
            return;

        var links = SeString.Parse(message.Data.Span).Payloads.OfType<ItemPayload>().Select(p => p.ItemId).Distinct().ToArray();
        if (discarded != null)
        {
            if (containers.NoticeCount > 0)
            {
                var item = links.Length > 0 ? links[^1] : EnglishItemId(discarded);
                if (item != 0)
                {
#if XIVFORAYS_DEV
                    ObserverLog.Note((int)ObservationKind.ContainerOpened, "chat", gameId: item);
                    if (forayService.IsInKuganeOptIn())
                        ObserverLog.Write(ObserverLine.Chat(ObserverSeq.Event(), (int)XivChatType.SystemMessage, "<redacted>", item, 2));
#endif
                    containers.Discard(forayService.VisitId, item, Environment.TickCount64);
                }
            }
        }
        else if (EnglishNotices.LockboxExchange(text, links, EnglishLockboxId, EnglishItemId) is { } exchange)
        {
#if XIVFORAYS_DEV
            ObserverLog.Note((int)ObservationKind.ContainerOpened, "chat", gameId: exchange.Item, quantity: exchange.Quantity);
            if (forayService.IsInKuganeOptIn())
                ObserverLog.Write(ObserverLine.Chat(ObserverSeq.Event(), (int)XivChatType.SystemMessage, "<redacted>", exchange.Item, 2));
#endif
            RecordContainerExchange(LootPairing.Route.Fallback, exchange.SourceItem, exchange.Item, exchange.Quantity,
                exchange.Discarded);
        }
    }

    private void RecordContainerExchange(LootPairing.Route route, uint source, uint item, uint quantity, bool discarded)
    {
        var visit = forayService.VisitId;
        var now = Environment.TickCount64;
        FollowLootPairing();
        if (lootPairing.Records(route, visit, item, quantity, now, source))
            containers.Exchange(visit, source, item, quantity, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), now,
                discarded);
        else if (discarded)
            containers.Discard(visit, item, now, source);
    }

    private uint EnglishLockboxId(string name)
    {
        var sheet = data.GetExcelSheet<Item>(ClientLanguage.English);
        foreach (var id in FieldworkRows.Lockboxes)
            if (sheet.TryGetRow(id, out var item) && string.Equals(item.Singular.ExtractText(), name, StringComparison.OrdinalIgnoreCase))
                return id;
        return 0;
    }

    private uint EnglishItemId(string name)
    {
        if (englishItemNames == null)
        {
            var names = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            void Add(string key, uint id)
            {
                if (key.Length != 0 && !names.TryAdd(key, id) && names[key] != id)
                    names[key] = 0;
            }

            foreach (var item in data.GetExcelSheet<Item>(ClientLanguage.English))
            {
                Add(item.Singular.ExtractText(), item.RowId);
                Add(item.Plural.ExtractText(), item.RowId);
            }

            englishItemNames = names;
        }

        return englishItemNames.GetValueOrDefault(name);
    }

    /// <summary>A defeat notice in Eureka (flags 2 and 4 only).</summary>
    private void NoteContainerDefeat(Observation defeat)
    {
        if (ForayZones.IsEureka(defeat.TerritoryId))
            containers.Defeat(defeat.VisitId, Environment.TickCount64);
    }

    /// <summary>
    /// Finished openings: places 1 and 3 through <see cref="Emit"/>, place 2 straight to the upload queue while the Kugane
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
                {
#if XIVFORAYS_DEV
                    record = ObserverLog.NoteObservation(record);
#endif
                    observations.Record(record);
                }
            }
            else
            {
                Emit(record);
            }
        }
    }
}
