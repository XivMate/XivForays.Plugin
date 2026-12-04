#if XIVFORAYS_DEV
using System;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// DEV BUILDS ONLY (XIVFORAYS_DEV, job 2318S). A read-only hook on the game's InitZone handler, as EurekaHelper does
/// (snorux, EurekaHelper/System/ZoneManager.cs lines 44 to 52): the detour reads the first two ushorts of the zone-in
/// packet (server id, territory id) into <see cref="ZoneServer"/> and always calls the original. It changes nothing,
/// sends nothing and calls no other game function. If the signature is not found (a patch moved it) the hook stays off
/// and the plugin works as before. Release builds do not contain this class until the two-client test has passed.
/// </summary>
internal sealed unsafe class ZoneServerHook : IDisposable
{
    public const string Signature = "E8 ?? ?? ?? ?? 45 33 C0 48 8D 53 10 8B CE E8 ?? ?? ?? ?? 48 8D 4B 64";

    private delegate nint InitZoneDelegate(nint a1, int a2, nint a3);

    private readonly Hook<InitZoneDelegate>? hook;
    private readonly IPluginLog log;
    private bool warned;

    public bool Active => hook is { IsEnabled: true };

    public ZoneServerHook(IGameInteropProvider interop, IPluginLog log)
    {
        this.log = log;
        try
        {
            hook = interop.HookFromSignature<InitZoneDelegate>(Signature, Detour);
            hook.Enable();
            log.Information("XivForays (dev): zone server hook on");
        }
        catch (Exception ex)
        {
            hook = null;
            log.Warning($"XivForays (dev): zone server hook not available ({ex.GetType().Name}); zoneServerId stays empty.");
        }
    }

    private nint Detour(nint a1, int a2, nint a3)
    {
        try
        {
            if (a3 != 0)
                ZoneServer.Note(*(ushort*)a3, *(ushort*)(a3 + 2));
        }
        catch (Exception ex)
        {
            if (!warned)
            {
                warned = true;
                log.Warning($"XivForays (dev): zone server read failed ({ex.GetType().Name}).");
            }
        }

        return hook!.Original(a1, a2, a3);
    }

    public void Dispose()
    {
        hook?.Dispose();
        ZoneServer.Clear();
    }
}
#endif
