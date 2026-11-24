#if XIVFORAYS_DEV
using System;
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
    internal const string PacketUnavailable = "the installed binding has no verified opcode, size and sequence header";

    private readonly ObserverLog output;
    private readonly Probe<PacketDispatcher.Delegates.HandleActorControlPacket> ac = new("ac");
    private readonly Probe<ActionEffectHandler.Delegates.Receive> fx = new("fx");
    private readonly Probe<PacketDispatcher.Delegates.HandleInventoryItemPacket> inv = new("inv");
    private readonly Probe<PacketDispatcher.Delegates.HandleInventoryItemUpdatePacket> invu = new("invu");
    private readonly Probe<PacketDispatcher.Delegates.HandleSpawnNpcPacket> npc = new("npc");
    private readonly Probe<PacketDispatcher.Delegates.HandleSpawnTreasurePacket> trs = new("trs");
    private readonly Probe<PacketDispatcher.Delegates.HandleEventPlayPacket> evp = new("evp");
    private readonly IPluginLog log;
    private volatile bool inScope;

    public ObserverHooks(IGameInteropProvider interop, IPluginLog log, ObserverLog output)
    {
        this.log = log;
        this.output = output;
        ac.Install(interop, log, () => PacketDispatcher.Addresses.HandleActorControlPacket.Value, ActorControl);
        // Generated addresses resolve the relative call patterns to the callee.
        fx.Install(interop, log, () => ActionEffectHandler.Addresses.Receive.Value, ActionEffect);
        inv.Install(interop, log, () => PacketDispatcher.Addresses.HandleInventoryItemPacket.Value, InventoryItem);
        invu.Install(interop, log, () => PacketDispatcher.Addresses.HandleInventoryItemUpdatePacket.Value, InventoryUpdate);
        npc.Install(interop, log, () => PacketDispatcher.Addresses.HandleSpawnNpcPacket.Value, SpawnNpc);
        trs.Install(interop, log, () => PacketDispatcher.Addresses.HandleSpawnTreasurePacket.Value, SpawnTreasure);
        evp.Install(interop, log, () => PacketDispatcher.Addresses.HandleEventPlayPacket.Value, EventPlay);
        Warn(log, $"[dev observer] pkt not available ({PacketUnavailable})");
    }

    public bool InScope { set => inScope = value; }

    public string StatusLine =>
        $"Observer: {(output.Enabled ? "on" : "off")}, {ac.Status}, {fx.Status}, {inv.Status}, {invu.Status}, " +
        $"{npc.Status}, {trs.Status}, {evp.Status}, pkt not available ({PacketUnavailable}), " +
        $"rec {output.Records}, dropped {output.Dropped}, file {output.FileName ?? "-"}";

    private bool ShouldObserve => output.Enabled && inScope;

    private void ActorControl(uint entity, uint category, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6,
        uint a7, uint a8, GameObjectId target, bool recorded)
    {
        var seq = ObserverSeq.Next();
        ac.Original(entity, category, a1, a2, a3, a4, a5, a6, a7, a8, target, recorded);
        if (!ShouldObserve)
            return;
        try
        {
            ac.Count();
            // Death is category 6. Every category keeps the same raw arguments and makes no killer assignment.
            output.Enqueue(ObserverLine.ActorControl(ObserverEvent.Now(seq), entity, category, a1, a2, a3, a4, a5,
                a6, a7, a8, target.Id, recorded));
        }
        catch (Exception)
        {
            ac.WarnRead(log);
        }
    }

    private void ActionEffect(uint source, Character* caster, Vector3* targetPosition, ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        var seq = ObserverSeq.Next();
        fx.Original(source, caster, targetPosition, header, effects, targets);
        if (!ShouldObserve)
            return;
        try
        {
            fx.Count();
            var entry = ObserverEvent.Now(seq);
            if (header == null)
            {
                output.Enqueue(ObserverLine.Action(entry, source, null, null, null, null, default, default, 0));
                return;
            }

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
                    values[i * effectsPerTarget + j] = new ObserverEffect(group[j].Type, group[j].Value);
            }
            output.Enqueue(ObserverLine.Action(entry, source, header->ActionId, count, header->GlobalSequence,
                header->SourceSequence, ids, values, effectsPerTarget));
        }
        catch (Exception)
        {
            fx.WarnRead(log);
        }
    }

    private void InventoryItem(uint target, InventoryItemPacket* packet)
    {
        var seq = ObserverSeq.Next();
        inv.Original(target, packet);
        if (!ShouldObserve)
            return;
        try
        {
            inv.Count();
            NoteInventory(seq, packet, false);
        }
        catch (Exception)
        {
            inv.WarnRead(log);
        }
    }

    private void InventoryUpdate(uint target, InventoryItemPacket* packet)
    {
        var seq = ObserverSeq.Next();
        invu.Original(target, packet);
        if (!ShouldObserve)
            return;
        try
        {
            invu.Count();
            NoteInventory(seq, packet, true);
        }
        catch (Exception)
        {
            invu.WarnRead(log);
        }
    }

    private void NoteInventory(long seq, InventoryItemPacket* packet, bool update)
    {
        var entry = ObserverEvent.Now(seq);
        if (packet == null)
        {
            output.Enqueue(ObserverLine.Inventory(entry, update, null, default, default, default));
            return;
        }

        var item = new ObserverInventory(packet->ContextId, packet->InventoryType, packet->Slot, packet->ItemId,
            packet->Quantity, packet->ItemFlags, packet->Condition, packet->SpiritbondOrCollectability, packet->GlamourId);
        output.Enqueue(ObserverLine.Inventory(entry, update, item, packet->Materia, packet->MateriaGrades, packet->Stains));
    }

    private void SpawnNpc(uint target, SpawnNpcPacket* packet)
    {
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

    private void SpawnTreasure(uint target, SpawnTreasurePacket* packet)
    {
        var seq = ObserverSeq.Next();
        trs.Original(target, packet);
        if (!ShouldObserve)
            return;
        try
        {
            trs.Count();
            var entry = ObserverEvent.Now(seq);
            if (packet == null)
            {
                output.Enqueue(ObserverLine.Treasure(entry, target, null, null, null, null, null, null, null, null, default));
                return;
            }

            var items = packet->LootableItemIds;
            var count = Math.Min(Math.Min((int)packet->ItemCount, ObserverLine.TreasureItemCap), items.Length);
            output.Enqueue(ObserverLine.Treasure(entry, packet->EntityId, packet->BaseId, packet->EventId.Id,
                packet->LayoutId, packet->CofferKind, packet->EventState, packet->Visibility, packet->TargetableStatus,
                packet->ItemCount, items[..count]));
        }
        catch (Exception)
        {
            trs.WarnRead(log);
        }
    }

    private void EventPlay(GameObjectId actor, EventId eventId, short scene, ulong flags, uint* data, byte count)
    {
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
        evp.Dispose(log);
        trs.Dispose(log);
        npc.Dispose(log);
        invu.Dispose(log);
        inv.Dispose(log);
        fx.Dispose(log);
        ac.Dispose(log);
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

        public T Original { get; private set; } = null!;
        public bool Installed { get; private set; }
        public string Reason { get; private set; } = "address unresolved";
        public long Calls => Interlocked.Read(ref count);
        public string Status => Installed ? $"{name} {Calls}" : $"{name} not available ({Reason})";

        public void Count() => Interlocked.Increment(ref count);

        public void Install(IGameInteropProvider interop, IPluginLog log, Func<nint> resolve, T detour)
        {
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
