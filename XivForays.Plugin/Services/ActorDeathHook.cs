using System;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Network;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Network;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

internal sealed unsafe class ActorDeathHook : IDisposable
{
    private readonly ForayService forays;
    private readonly IFramework framework;
    private readonly Func<bool> sharing;
    private readonly IPluginLog log;
    private readonly PacketLedger ledger;
    private readonly ActorDeathHookGuard guard = new();
    private Hook<PacketDispatcher.Delegates.HandleActorControlPacket>? hook;
    private PacketDispatcher.Delegates.HandleActorControlPacket original = null!;
    private bool warned;
    private bool captureWarned;

    public ActorDeathEvidence Evidence { get; } = new();
    public bool Installed => guard.Installed;
#if XIVFORAYS_DEV
    private long offThreadDrops;
    private int observerWarning;
    public long OffThreadDrops => System.Threading.Interlocked.Read(ref offThreadDrops);
    public delegate void ActorControlObserver(long seq, long tick, uint entity, uint category, uint a1, uint a2, uint a3,
        uint a4, uint a5, uint a6, uint a7, uint a8, GameObjectId target, bool recorded);
    public event ActorControlObserver? Observed;
#endif

    public ActorDeathHook(IGameInteropProvider interop, IFramework framework, ForayService forays,
        Func<bool> sharing, IPluginLog log, PacketLedger ledger)
    {
        this.framework = framework;
        this.forays = forays;
        this.sharing = sharing;
        this.log = log;
        this.ledger = ledger;
        guard.Install(() => PacketDispatcher.Addresses.HandleActorControlPacket.Value, address =>
        {
            hook = interop.HookFromAddress<PacketDispatcher.Delegates.HandleActorControlPacket>(address, Detour);
            original = hook.Original;
            hook.Enable();
        }, () =>
        {
            try { hook?.Dispose(); }
            catch (Exception) { }
            hook = null;
            ledger.Disable("hook");
            Warn("ActorControl death hook unavailable. Defeat notices use visible-enemy matching.");
        });
    }

    private void Detour(uint entity, uint category, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6,
        uint a7, uint a8, GameObjectId target, bool recorded)
    {
        long seq = 0, tick = 0;
        try
        {
            seq = CaptureKey.Next();
            tick = CaptureKey.TickUs();
        }
        catch (Exception)
        {
            ledger.Disable("hook");
            if (!captureWarned)
            {
                captureWarned = true;
                Warn("ActorControl capture key unavailable.");
            }
        }
        // Feed packets before the handler, which can raise a notice synchronously.
        try
        {
            if (PacketLedger.AcceptsPacket(category, a1, a2))
            {
                if (!framework.IsInFrameworkUpdateThread)
                    ledger.MarkGap("thread");
                else if (sharing() && forays.IsInRecordableTerritory())
                {
                    ledger.EnsureScope(forays.VisitId, forays.TerritoryId, forays.RecordingVersion);
                    ledger.Add(seq, tick, entity, category, a1, a2, a3, a4, a5, a6);
                }
            }
        }
        catch (Exception) { ledger.Disable("hook"); }
        // The original handler can trigger a notice synchronously. Make its death evidence available first.
        if (ActorDeath.Parse(category, entity, a1) is { } death)
        {
            try
            {
                if (!framework.IsInFrameworkUpdateThread)
                {
#if XIVFORAYS_DEV
                    System.Threading.Interlocked.Increment(ref offThreadDrops);
#endif
                }
                else if (sharing() && forays.IsInRecordableTerritory())
                    Evidence.Add(forays.VisitId, forays.RecordingVersion, Environment.TickCount64, death);
            }
            catch (Exception)
            {
                if (!warned)
                {
                    warned = true;
                    Warn("ActorControl death evidence could not be read.");
                }
            }
        }
        original(entity, category, a1, a2, a3, a4, a5, a6, a7, a8, target, recorded);
#if XIVFORAYS_DEV
        if (Observed is { } observers)
            foreach (ActorControlObserver observer in observers.GetInvocationList())
            {
                try { observer(seq, tick, entity, category, a1, a2, a3, a4, a5, a6, a7, a8, target, recorded); }
                catch (Exception)
                {
                    if (System.Threading.Interlocked.Exchange(ref observerWarning, 1) == 0)
                        Warn("ActorControl observer callback failed.");
                }
            }
#endif
    }

    private void Warn(string message)
    {
        try { log.Warning(message); }
        catch (Exception) { }
    }

    public void Dispose()
    {
        try { hook?.Dispose(); }
        catch (Exception) { Warn("ActorControl death hook disposal failed."); }
    }
}
