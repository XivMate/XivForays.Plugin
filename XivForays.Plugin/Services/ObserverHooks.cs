#if XIVFORAYS_DEV
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.Network;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Network;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

internal sealed unsafe class ObserverHooks : IDisposable
{
    private const string CofferUnavailable =
        "the treasure and event-play bindings do not identify a coffer route; treasure recorded zero calls and event play recorded no coffer calls, so coffer visibility uses object-table edges";

    private readonly ObserverLog output;
    private readonly ActorDeathHook actorDeath;
    private long actorControlCalls;
    private int actorControlWarned;
    private readonly ActionDamageHook fx;
    private long fxCalls;
    private int fxWarned;
    private readonly Probe<PacketDispatcher.Delegates.HandleInventoryItemPacket> inv = new("inv");
    private readonly Probe<PacketDispatcher.Delegates.HandleInventoryItemUpdatePacket> invu = new("invu");
    private readonly Probe<PacketDispatcher.Delegates.HandleSpawnNpcPacket> npc = new("npc");
    private readonly Probe<PacketDispatcher.Delegates.HandleEventPlayPacket> evp = new("evp");
    private readonly IPluginLog log;
    private volatile bool inScope;
    private bool reportedGaps;

    /// <summary>Job 2044C: the raw message, currency and window recorder.</summary>
    internal ObserverMessageHook? Messages { get; set; }

    public ObserverHooks(IGameInteropProvider interop, IPluginLog log, ObserverLog output, ActorDeathHook actorDeath, ActionDamageHook damage, ZoneSwitch zones)
    {
        this.log = log;
        this.output = output;
        this.actorDeath = actorDeath;
        actorDeath.Observed += ActorControl;
        // Generated addresses resolve the relative call patterns to the callee.
        fx = damage;
        fx.Observed += ActionEffect;
        zones.Count(() => (inv.On + invu.On + npc.On + evp.On, 0));
        takeOut = zones.Add(ZonePart.Diagnostics, () => TurnOn(interop), () =>
        {
            intercept = false;
            evp.Disable();
            npc.Disable();
            invu.Disable();
            inv.Disable();
        });
    }

    // The first thing these hooks look at. False outside the ticked zones: straight on to the game.
    private volatile bool intercept;
    private readonly Action takeOut;

    private void TurnOn(IGameInteropProvider interop)
    {
        intercept = true;
        inv.Install(interop, log, () => PacketDispatcher.Addresses.HandleInventoryItemPacket.Value, InventoryItem);
        invu.Install(interop, log, () => PacketDispatcher.Addresses.HandleInventoryItemUpdatePacket.Value, InventoryUpdate);
        npc.Install(interop, log, () => PacketDispatcher.Addresses.HandleSpawnNpcPacket.Value, SpawnNpc);
        evp.Install(interop, log, () => PacketDispatcher.Addresses.HandleEventPlayPacket.Value, EventPlay);
    }

    public bool InScope
    {
        get => inScope;
        set
        {
            inScope = value;
            if (!value) actorDeath.ClearInventoryPackets();
            if (!value || reportedGaps)
                return;
            reportedGaps = true;
            ReportGap("trs,evp", CofferUnavailable);
        }
    }

    private void ReportGap(string probe, string reason)
    {
        output.Enqueue(ObserverLine.Gap(ObserverSeq.Event(), probe, reason));
        Warn(log, $"[dev observer] {probe}: {reason}");
    }

    public string StatusLine =>
        $"Observer: {(output.Enabled ? "on" : "off")}, " +
        $"{(actorDeath.Installed ? $"ac {Interlocked.Read(ref actorControlCalls)}, death callbacks off thread {actorDeath.OffThreadDrops}" : "ac not available (hook unavailable)")}, " +
        $"fx {(fx.Installed ? Interlocked.Read(ref fxCalls).ToString() : "not available")}, {inv.Status}, {invu.Status}, " +
        $"{npc.Status}, trs off (coffers use object table), {evp.Status}, " +
        $"rec {output.Records}, dropped {output.Dropped}, file {output.FileName ?? "-"}{(Messages is { } messages ? "\n" + messages.Status : "")}";

    internal IReadOnlyList<string> UnattachedHooks
    {
        get
        {
            var unattached = new List<string>();
            if (actorDeath.Missing)
                unattached.Add("actor control");
            if (fx.Missing)
                unattached.Add("action effect");
            if (inv.Missing)
                unattached.Add("inventory item");
            if (invu.Missing)
                unattached.Add("inventory update");
            if (npc.Missing)
                unattached.Add("NPC spawn");
            if (evp.Missing)
                unattached.Add("event play");
            return unattached;
        }
    }

    private bool ShouldObserve => output.Enabled && inScope;

    private void ActorControl(long seq, long tick, uint entity, uint category, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6,
        uint a7, uint a8, GameObjectId target, bool recorded)
    {
        if (!ShouldObserve)
            return;
        try
        {
            Interlocked.Increment(ref actorControlCalls);
            // Death is category 6. Every category keeps the same raw arguments and makes no killer assignment.
            var entry = new ObserverEvent(seq, tick, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Environment.CurrentManagedThreadId);
            output.Enqueue(ObserverLine.ActorControl(entry, entity, category, a1, a2, a3, a4, a5,
                a6, a7, a8, target.Id, recorded));
            Messages?.Control(entity, category, a1);
        }
        catch (Exception)
        {
            if (Interlocked.Exchange(ref actorControlWarned, 1) == 0)
                Warn(log, "[dev observer] ac read failed");
        }
    }

    private void ActionEffect(long seq, long tick, uint source, Character* caster, Vector3* targetPosition, ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        if (!ShouldObserve)
            return;
        try
        {
            Interlocked.Increment(ref fxCalls);
            var entry = new ObserverEvent(seq, tick, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Environment.CurrentManagedThreadId);
            if (header == null)
            {
                output.Enqueue(ObserverLine.Action(entry, source, null, null, null, null, default, default, 0));
                return;
            }

            if (Plugin.ObjectTable.LocalPlayer is { } player && source == player.EntityId && header->ActionId != 0 &&
                header->ActionType == (byte)FFXIVClientStructs.FFXIV.Client.Game.ActionType.Item)
                actorDeath.NoteItemUse(seq, entry.TickUs, header->ActionId);

            var count = (int)header->NumTargets;
            var loggedCount = targets == null ? 0 : Math.Min(count, ObserverLine.TargetCap);
            var effectsPerTarget = effects == null ? 0 : ObserverLine.EffectCap;
            Span<ulong> ids = stackalloc ulong[loggedCount];
            Span<ObserverEffect> values = stackalloc ObserverEffect[loggedCount * effectsPerTarget];
            for (var i = 0; i < loggedCount; i++)
            {
                ids[i] = targets[i].Id;
                if (effects == null)
                    continue;
                var group = effects[i].Effects;
                for (var j = 0; j < effectsPerTarget; j++)
                {
                    var effect = group[j];
                    var amount = effect.Type is 3 or 4 or 5
                        ? DamageAccumulator.Decode(effect.Type, effect.Value, effect.Param3, effect.Param4) : effect.Value;
                    values[i * effectsPerTarget + j] = (effect.Param4 & 0x80) != 0 && effect.Type is 3 or 4 or 5
                        ? new ObserverEffect(0, 0) : new ObserverEffect(effect.Type, amount);
                }
            }
            output.Enqueue(ObserverLine.Action(entry, source, header->ActionId, count, header->GlobalSequence,
                header->SourceSequence, ids, values, effectsPerTarget));
        }
        catch (Exception)
        {
            if (Interlocked.Exchange(ref fxWarned, 1) == 0) Warn(log, "[dev observer] fx read failed");
        }
    }

    private void InventoryItem(uint target, InventoryItemPacket* packet)
    {
        if (!intercept) { inv.Original(target, packet); return; }
        var seq = ObserverSeq.Next();
        var snapshot = InventorySnapshot(packet);
        var old = OldSlot(packet);
        inv.Original(target, packet);
        if (!ShouldObserve)
            return;
        try
        {
            inv.Count();
            NoteInventory(seq, packet, false, snapshot, old);
        }
        catch (Exception)
        {
            inv.WarnRead(log);
        }
    }

    private void InventoryUpdate(uint target, InventoryItemPacket* packet)
    {
        if (!intercept) { invu.Original(target, packet); return; }
        var seq = ObserverSeq.Next();
        var snapshot = InventorySnapshot(packet);
        var old = OldSlot(packet);
        invu.Original(target, packet);
        if (!ShouldObserve)
            return;
        try
        {
            invu.Count();
            NoteInventory(seq, packet, true, snapshot, old);
        }
        catch (Exception)
        {
            invu.WarnRead(log);
        }
    }

    private (long Tick, ObserverInventory Item)? InventorySnapshot(InventoryItemPacket* packet)
    {
        try
        {
            var tick = CaptureKey.TickUs();
            if (!ShouldObserve || packet == null || !LockboxChanges.IsBag(packet->InventoryType)) return null;
            return (tick, new ObserverInventory(packet->ContextId, packet->InventoryType, packet->Slot, packet->ItemId,
                packet->Quantity, packet->ItemFlags, packet->Condition, packet->SpiritbondOrCollectability, packet->GlamourId));
        }
        catch (Exception) { actorDeath.DisablePacketPath(); return null; }
    }

    private void NoteInventory(long seq, InventoryItemPacket* packet, bool update, (long Tick, ObserverInventory Item)? snapshot, string old)
    {
        var entry = ObserverEvent.Now(seq);
        if (packet == null)
        {
            output.Enqueue(ObserverLine.Inventory(entry, update, null, default, default, default));
            return;
        }

        var bag = LockboxChanges.IsBag(packet->InventoryType);
        if (bag ? snapshot == null : packet->InventoryType is < 2000 or > 2999)
            return;
        var item = new ObserverInventory(packet->ContextId, packet->InventoryType, packet->Slot, packet->ItemId,
            packet->Quantity, packet->ItemFlags, packet->Condition, packet->SpiritbondOrCollectability, packet->GlamourId);
        // Currency, crystals and key items (2000 on) are only written to the file. The ledger gets the bags, as before.
        if (bag && snapshot is { } raw)
            actorDeath.NoteInventory(seq, raw.Tick, raw.Item.Context, raw.Item.Container, raw.Item.Slot, raw.Item.Item, raw.Item.Quantity, update);
        output.Enqueue(ObserverLine.Inventory(entry, update, item, packet->Materia, packet->MateriaGrades, packet->Stains) + old);
    }

    private string OldSlot(InventoryItemPacket* packet)
    {
        try
        {
            return ShouldObserve && packet != null ? ObserverMessageHook.Old(packet->InventoryType, packet->Slot) : "";
        }
        catch (Exception) { return ""; }
    }

    private void SpawnNpc(uint target, SpawnNpcPacket* packet)
    {
        if (!intercept) { npc.Original(target, packet); return; }
        var seq = ObserverSeq.Next();
        npc.Original(target, packet);
        if (!ShouldObserve)
            return;
        try
        {
            npc.Count();
            var entry = ObserverEvent.Now(seq);
            if (packet == null)
            {
                output.Enqueue(ObserverLine.Npc(entry, target, null, null, null, null, null, null, null, null));
                return;
            }

            ref var spawn = ref packet->Common;
            output.Enqueue(ObserverLine.Npc(entry, target, spawn.BaseId, spawn.NameId, spawn.OwnerId, spawn.Level,
                spawn.HealthPoints, spawn.MaxHealthPoints, spawn.FateId, spawn.LayoutId));
        }
        catch (Exception)
        {
            npc.WarnRead(log);
        }
    }

    private void EventPlay(GameObjectId actor, EventId eventId, short scene, ulong flags, uint* data, byte count)
    {
        if (!intercept) { evp.Original(actor, eventId, scene, flags, data, count); return; }
        var seq = ObserverSeq.Next();
        evp.Original(actor, eventId, scene, flags, data, count);
        if (!ShouldObserve)
            return;
        try
        {
            evp.Count();
            var parameters = data == null ? default : new ReadOnlySpan<uint>(data, Math.Min((int)count, ObserverLine.SceneDataCap));
            output.Enqueue(ObserverLine.EventPlay(ObserverEvent.Now(seq), actor.Id, eventId.Id, scene, flags, count, parameters));
        }
        catch (Exception)
        {
            evp.WarnRead(log);
        }
    }

    public void Dispose()
    {
        inScope = false;
        takeOut();
        evp.Dispose(log);
        npc.Dispose(log);
        invu.Dispose(log);
        inv.Dispose(log);
        fx.Observed -= ActionEffect;
        actorDeath.Observed -= ActorControl;
    }

    private static void Warn(IPluginLog log, string message)
    {
        try
        {
            log.Warning(message);
        }
        catch (Exception)
        {
            // A diagnostics failure must never escape the detour.
        }
    }

    private sealed class Probe<T>(string name) where T : Delegate
    {
        private Hook<T>? hook;
        private long count;
        private int warned;
        private bool tried;

        public bool Missing => tried && !Installed;
        public void Disable() => hook?.Disable();
        public int On => hook is { IsDisposed: false, IsEnabled: true } ? 1 : 0;
        public T Original { get; private set; } = null!;
        public bool Installed { get; private set; }
        public string Reason { get; private set; } = "not in a recorded zone yet";
        public long Calls => Interlocked.Read(ref count);
        public string Status => Installed ? $"{name} {Calls}" : $"{name} not available ({Reason})";

        public void Count() => Interlocked.Increment(ref count);

        public void Install(IGameInteropProvider interop, IPluginLog log, Func<nint> resolve, T detour)
        {
            if (tried)
            {
                hook?.Enable();
                return;
            }
            tried = true;
            try
            {
                var address = resolve();
                if (address != 0)
                {
                    hook = interop.HookFromAddress(address, detour);
                    Original = hook.Original;
                    hook.Enable();
                    Installed = true;
                    Reason = "installed";
                    return;
                }
                Reason = "address unresolved";
            }
            catch (Exception ex)
            {
                Reason = ex.GetType().Name;
                Dispose(log, warn: false);
            }
            Warn(log, $"[dev observer] {name} not available ({Reason})");
        }

        public void WarnRead(IPluginLog log)
        {
            if (Interlocked.Exchange(ref warned, 1) == 0)
                Warn(log, $"[dev observer] {name} read failed");
        }

        public void Dispose(IPluginLog log, bool warn = true)
        {
            try
            {
                hook?.Dispose();
            }
            catch (Exception)
            {
                if (warn)
                    Warn(log, $"[dev observer] {name} disposal failed");
            }
            hook = null;
            Installed = false;
        }
    }
}
#endif
