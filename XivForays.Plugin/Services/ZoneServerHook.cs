using System;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Network;
using FFXIVClientStructs.FFXIV.Client.Network;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// Read only the typed zone packet. The dispatcher entity argument is passed through unchanged.
/// </summary>
internal sealed unsafe class ZoneServerHook : IDisposable
{
    private readonly Hook<PacketDispatcher.Delegates.HandleZoneInitPacket>? hook;
    private readonly PacketDispatcher.Delegates.HandleZoneInitPacket original = null!;
    private readonly IPluginLog log;
    private readonly Func<uint, bool> allowed;
    private bool warned;

    public ZoneServerHook(IGameInteropProvider interop, IPluginLog log, Func<uint, bool> allowed)
    {
        this.log = log;
        this.allowed = allowed;
        try
        {
            var address = PacketDispatcher.Addresses.HandleZoneInitPacket.Value;
            if (address == 0)
                throw new InvalidOperationException();
            hook = interop.HookFromAddress<PacketDispatcher.Delegates.HandleZoneInitPacket>(address, Detour);
            original = hook.Original;
            hook.Enable();
            log.Information("XivForays: zone server hook on");
        }
        catch (Exception ex)
        {
            PluginLifetime.TryStop(() => hook?.Dispose(), m => log.Warning(m));
            hook = null;
            log.Warning($"XivForays: zone server hook not available ({ex.GetType().Name}).");
        }
    }

    private void Detour(uint entity, ZoneInitPacket* packet, byte a3)
    {
        try
        {
            ZoneServer.Clear();
            if (packet != null && allowed(packet->TerritoryTypeId))
                ZoneServer.Note(packet->ServerId, packet->TerritoryTypeId);
        }
        catch (Exception ex)
        {
            if (!warned)
            {
                warned = true;
                try { log.Warning($"XivForays: zone server read failed ({ex.GetType().Name})."); }
                catch (Exception) { }
            }
        }

        original(entity, packet, a3);
    }

    public void Dispose()
    {
        try { hook?.Dispose(); }
        finally { ZoneServer.Clear(); }
    }
}
