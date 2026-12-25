using System;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Network;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Network;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

internal sealed unsafe class ActorDeathHook : IDisposable
{
    private readonly ForayService forays;
    private readonly IFramework framework;
    private readonly Func<bool> sharing;
    private readonly IPluginLog log;
    private readonly PacketLedger ledger;
    private readonly ActionDamageHook damage;
    private readonly Func<long, long, uint, uint, uint, HitProof, Observation> recordDeath;
    private bool deathUploadWarned;
    private readonly ActorDeathHookGuard guard = new();
    private Hook<PacketDispatcher.Delegates.HandleActorControlPacket>? hook;
    private PacketDispatcher.Delegates.HandleActorControlPacket original = null!;
    // The first thing the hook looks at. False outside the ticked zones: straight on to the game.
    private volatile bool intercept;
    private readonly IGameInteropProvider interop;
    private readonly Action takeOut;
    private bool warned;
    private bool captureWarned;
    private readonly EnemyStateCapture snapshots = new();

    public ActorDeathEvidence Evidence { get; } = new();

    /// <summary>The pickup route of the Bozjan Southern Front and Zadnor: its own evidence, apart from the ledger.</summary>
    internal BozjaPickups? Bozja { get; set; }
    /// <summary>What the game said, kept as it came (kind 37). Set while recording is on.</summary>
    internal GameFacts? Facts { get; set; }
    internal Action<Observation>? RecordFact { get; init; }
    private bool factsWarned;
    private Func<Observation>? factBasis;
    internal Func<uint, EnemyStateSnapshot?>? SnapshotProvider { get; set; }
    public bool Installed => guard.Installed;
    /// <summary>The game's function was not found, as opposed to not looked for yet.</summary>
    internal bool Missing => guard is { Attempted: true, Installed: false };
    private readonly DeathCount deaths = new();
    internal RaidFights Fights { get; } = new();
    internal AwardCheck Awards { get; } = new();
    internal AwardCheck Gains { get; } = new();
    internal RewardBundles Bundles { get; } = new();
    internal Appraisals Appraisals { get; } = new();
    private long discardFaultAtMs = long.MinValue / 2;
    /// <summary>A result thrown away now would be seen. Not with the hook missing or off, or while the own character is not known.</summary>
    internal bool ReadsDiscards => intercept && OwnEntity() > 0 && Environment.TickCount64 - discardFaultAtMs > Appraisals.PairMs;
    /// <summary>Enemy death packets seen in this visit. Null when the hook is missing.</summary>
    public int? DeathsSeen(Guid visit) => Installed ? deaths.For(visit) : null;
#if XIVFORAYS_DEV
    private long offThreadDrops;
    private int observerWarning;
    public long OffThreadDrops => System.Threading.Interlocked.Read(ref offThreadDrops);
    public delegate void ActorControlObserver(long seq, long tick, uint entity, uint category, uint a1, uint a2, uint a3,
        uint a4, uint a5, uint a6, uint a7, uint a8, GameObjectId target, bool recorded);
    public event ActorControlObserver? Observed;
    private readonly InventoryPacketState inventory = new();
    private (Guid Visit, uint Territory, int Version)? inventoryScope;

    internal void ClearInventoryPackets() => ledger.Guard(() => { inventory.Clear(); inventoryScope = null; });
    internal void DisablePacketPath() => ledger.Disable("guard");

    internal void NoteItemUse(long seq, long tick, uint action) => ledger.Guard(() =>
    {
        if (!framework.IsInFrameworkUpdateThread) { ledger.MarkGap("thread"); return; }
        if (!sharing() || !forays.IsInRecordableTerritory()) { ClearInventoryPackets(); return; }
        var scope = (forays.VisitId, forays.TerritoryId, forays.RecordingVersion);
        if (inventoryScope != scope) { inventory.Clear(); inventoryScope = scope; }
        ledger.EnsureScope(scope.VisitId, scope.TerritoryId, scope.RecordingVersion);
        if (ledger.PathState != PacketPath.On) { inventory.Clear(); return; }
        ledger.NoteItemUse(seq, tick, action);
    });

    /// <summary>Called only by the existing development inventory probes, with the normal packet gates.</summary>
    internal void NoteInventory(long seq, long tick, uint context, ushort container, ushort slot, uint item, uint quantity, bool update) =>
        ledger.Guard(() =>
    {
            if (!framework.IsInFrameworkUpdateThread) { ledger.MarkGap("thread"); return; }
            if (!sharing() || !forays.IsInRecordableTerritory()) { ClearInventoryPackets(); return; }
            var scope = (forays.VisitId, forays.TerritoryId, forays.RecordingVersion);
            if (inventoryScope != scope) { inventory.Clear(); inventoryScope = scope; }
            ledger.EnsureScope(scope.VisitId, scope.TerritoryId, scope.RecordingVersion);
            if (ledger.PathState != PacketPath.On) { inventory.Clear(); return; }
            var metadataOnly = inventory.IsMetadataOnly(context, container, slot, item, quantity);
            if (update) ledger.NoteInventoryPacket(seq, tick, item, quantity, container, metadataOnly, slot);
            foreach (var delta in inventory.Observe(context, container, slot, item, quantity, update))
                ledger.NoteInventoryDelta(delta.Item, delta.Delta, tick);
    });
#endif

    public ActorDeathHook(IGameInteropProvider interop, IFramework framework, ForayService forays,
        Func<bool> sharing, IPluginLog log, PacketLedger ledger, ActionDamageHook damage,
        Func<long, long, uint, uint, uint, HitProof, Observation> recordDeath, ZoneSwitch zones)
    {
        this.framework = framework;
        this.forays = forays;
        this.sharing = sharing;
        this.log = log;
        this.ledger = ledger;
        this.damage = damage;
        this.recordDeath = recordDeath;
        this.interop = interop;
        zones.Count(() => (hook is { IsDisposed: false, IsEnabled: true } ? 1 : 0, 0));
        takeOut = zones.Add(ZonePart.ActorMessages, TurnOn, TurnOff);
    }

    // Made on the first visit, not when the plugin loads. "Installed" stays true outside: off is not missing.
    private void TurnOn()
    {
        guard.Install(() => PacketDispatcher.Addresses.HandleActorControlPacket.Value, address =>
        {
            hook = interop.HookFromAddress<PacketDispatcher.Delegates.HandleActorControlPacket>(address, Detour);
            original = hook.Original;
        }, () =>
        {
            try { hook?.Dispose(); }
            catch (Exception) { }
            hook = null;
            ledger.Disable("hook");
            Warn("ActorControl death hook unavailable. Defeat notices use visible-enemy matching.");
        });
        intercept = hook != null;
        hook?.Enable();
    }

    private void TurnOff()
    {
        intercept = false;
        hook?.Disable();
    }

    private void Detour(uint entity, uint category, uint a1, uint a2, uint a3, uint a4, uint a5, uint a6,
        uint a7, uint a8, GameObjectId target, bool recorded)
    {
        if (!intercept)
        {
            original(entity, category, a1, a2, a3, a4, a5, a6, a7, a8, target, recorded);
            return;
        }
#if XIVFORAYS_DEV
        var meter = HookMeter.Start();
#endif
        long seq = 0, tick = 0;
        Observation? deathPacket = null;
        var proof = HitProof.NoCapture;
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
        try
        {
            if (seq > 0)
                Bundles.Note(seq, tick, category, RewardBundles.IsPayout(category) && entity == OwnEntity(), a1, a2, a3, a4);
        }
        catch (Exception)
        { } // Without it the record has no bundle numbers.
        try
        {
            // From another thread a payout counts as any message: it ends the run and can't start one.
            if (Facts is { } order && seq > 0 && sharing() && forays.IsReceiving())
                order.Payouts.Note(forays.VisitId, seq, tick, category, a2, a5,
                    RewardBundles.IsPayout(category) && framework.IsInFrameworkUpdateThread && OwnEntity() is > 0 and var payee && payee == entity
                        ? factBasis ??= () => FactBasis() : null);
        }
        catch (Exception)
        { } // Without it the run has no record. The payouts have theirs.
        try
        {
            if (AwardCheck.Counts(forays.TerritoryId, category, a1) && sharing() && forays.WantsAwards && OwnEntity() is > 0 and var me && me == entity)
                Awards.Came(forays.VisitId, forays.RecordingVersion, a1, Environment.TickCount64);
            if (AwardCheck.IsGain(forays.TerritoryId, category, a1, a2, a5) && sharing() && forays.WantsAwards)
                Gains.Came(forays.VisitId, forays.RecordingVersion, 0, Environment.TickCount64);
            if (category == 517 && a1 == LogNotices.ExchangeDiscardedRow && sharing() && forays.RecordsAppraisals && OwnEntity() is > 0 and var self && self == entity)
                Appraisals.Discarded(FactBasis, a2, a4, true, Environment.TickCount64);
            if (category == 6 && DeathPackets.IsBattleNpc(entity) && sharing() && forays.IsReceiving())
                deaths.Seen(forays.VisitId);
            if (RaidFights.IsWin(category, a1, a2, a4) && ForayZones.IsRaid(forays.TerritoryId, forays.CurrentMapId) && sharing() &&
                forays.IsReceiving())
                Fights.Won(forays.VisitId, tick);
        }
        catch (Exception) // The count is only ever compared, and an unseen win leaves its items open.
        {
            discardFaultAtMs = Environment.TickCount64;
        }
        if (category == FightBook.TickCategory)
            damage.Tick(entity, a2, a3);
        // Who hit it, before the death enters any evidence.
        if (ActorDeath.Parse(category, entity, a1) != null)
            proof = damage.Death(seq, entity, a1, a2);
        // Feed packets before the handler, which can raise a notice synchronously.
        try
        {
            if (PacketLedger.IsOpening(category, a1, a2) && framework.IsInFrameworkUpdateThread && seq > 0 && sharing() &&
                ForayZones.IsOccultCrescent(forays.TerritoryId) && forays.IsReceiving())
            {
                ledger.EnsureScope(forays.VisitId, forays.TerritoryId, forays.RecordingVersion);
                ledger.NoteOpening(seq, tick, entity);
            }
            if (PacketLedger.IsUse(category, a1, a2) && framework.IsInFrameworkUpdateThread && seq > 0 && sharing() &&
                ForayZones.IsOccultCrescent(forays.TerritoryId) && forays.IsReceiving())
            {
                ledger.EnsureScope(forays.VisitId, forays.TerritoryId, forays.RecordingVersion);
                ledger.NoteUse(tick, target.ObjectId, Plugin.ObjectTable.LocalPlayer?.EntityId == entity);
            }
            if (PacketLedger.IsJobExp(category, a1, a2) && framework.IsInFrameworkUpdateThread && seq > 0 && sharing() &&
                ForayZones.IsOccultCrescent(forays.TerritoryId) && forays.IsReceiving())
            {
                ledger.EnsureScope(forays.VisitId, forays.TerritoryId, forays.RecordingVersion);
                ledger.NoteJobExp(seq, tick, a3, a4, a5);
            }
            if (PacketLedger.IsChallenge(category, forays.TerritoryId) && framework.IsInFrameworkUpdateThread && seq > 0 && sharing() &&
                forays.IsReceiving())
            {
                ledger.EnsureScope(forays.VisitId, forays.TerritoryId, forays.RecordingVersion);
                ledger.NoteChallenge(seq, tick, a1, a3);
            }
            // Use the same victim gate for reward candidates and their wire join targets.
            if (PacketLedger.AcceptsPacket(category, a1, a2) && (category != 6 || DeathPackets.IsBattleNpc(entity)))
            {
                if (!framework.IsInFrameworkUpdateThread)
                    ledger.MarkGap("thread");
                else if (sharing() && forays.IsReceiving())
                {
                    ledger.EnsureScope(forays.VisitId, forays.TerritoryId, forays.RecordingVersion);
                    ledger.Add(seq, tick, entity, category, a1, a2, a3, a4, a5, a6, proof);
                    if (category == 6 && seq > 0)
                    {
                        try { deathPacket = recordDeath(seq, tick, entity, a1, a2, proof); }
                        catch (Exception)
                        {
                            if (!deathUploadWarned)
                            {
                                deathUploadWarned = true;
                                Warn("Death packet could not be queued.");
                            }
                        }
                    }
                    if (category is 6 or 517)
                    {
                        try
                        {
                            if (Plugin.ObjectTable.LocalPlayer is { } player)
                                forays.ChatFilters.Packet(category, entity, a1, player.EntityId, Environment.TickCount64,
                                    forays.IsLoading);
                        }
                        catch (Exception)
                        {
                            // An unavailable local player must not disable the packet ledger.
                        }
                    }
                }
            }
        }
        catch (Exception) { ledger.Disable("hook"); }
        try
        {
            if (Bozja is { } bozja && sharing() && BozjaPickups.Reads(forays.TerritoryId, category))
            {
                if (!framework.IsInFrameworkUpdateThread || seq == 0 || !forays.IsReceiving())
                    bozja.Gap();
                else
                    bozja.Packet(forays.VisitId, forays.TerritoryId, forays.RecordingVersion, seq, tick, entity, category, a1, a2, a3,
                        deathPacket, proof);
            }
        }
        catch (Exception) { Bozja?.Gap(); }
        try
        {
            if (Facts is { } facts && seq > 0 && framework.IsInFrameworkUpdateThread && sharing() && forays.IsReceiving())
            {
                ReadOnlySpan<uint> values = [a1, a2, a3, a4, a5, a6];
                if (facts.Control(factBasis ??= () => FactBasis(), forays.VisitId, forays.TerritoryId, entity, GameFacts.NeedsOwn(category) ? OwnEntity() : 0,
                        category, values,
                        target.ObjectId, Environment.TickCount64) is { } fact)
                    RecordFact?.Invoke(fact with { CaptureSeq = seq, CaptureTickUs = tick });
            }
        }
        catch (Exception ex)
        {
            if (!factsWarned)
            {
                factsWarned = true;
                Warn($"A game message could not be kept ({ex.GetType().Name}).");
            }
        }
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
                {
                    var deathMonoMs = Environment.TickCount64;
                    var snapshot = snapshots.Capture(death.Entity, seq, tick, SnapshotProvider,
                        () => Warn("Enemy death snapshot disabled."));
                    Evidence.Add(forays.VisitId, forays.RecordingVersion, deathMonoMs, death, snapshot, tick);
                }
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
#if XIVFORAYS_DEV
        HookMeter.Stop("control", meter);
#endif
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

    private uint OwnEntity() => forays.OwnEntity(framework.IsInFrameworkUpdateThread);

    internal Observation FactBasis() => new()
    {
        ObservedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), VisitId = forays.VisitId, TerritoryId = forays.TerritoryId,
        MapId = forays.CurrentMapId, CaptureSession = CaptureKey.SessionId, CaptureSeq = CaptureKey.Next(),
        CaptureTickUs = CaptureKey.TickUs(), ServerOffsetMs = GameClock.ServerOffsetMs()
    };

    private void Warn(string message)
    {
        try { log.Warning(message); }
        catch (Exception) { }
    }

    public void Dispose()
    {
        takeOut();
        try { hook?.Dispose(); }
        catch (Exception) { Warn("ActorControl death hook disposal failed."); }
    }
}
