using System;
using System.Numerics;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>One read-only action-effect hook shared by release capture and the development observer.</summary>
internal sealed unsafe class ActionDamageHook : IDisposable
{
    private readonly IFramework framework;
    private readonly IPartyList party;
    private readonly IObjectTable objects;
    private readonly ForayService forays;
    private readonly Func<bool> sharing;
    private readonly IPluginLog log;
    private readonly DamageAccumulator damage = new();
    private readonly uint[] partyIds = new uint[8];
    private readonly (long Seq, DamageTotals? Totals)[] deaths = new (long, DamageTotals?)[256];
    private int nextDeath, partyCount, failures;
    private uint player;
    private long nextParty;
    private Guid visit;
    private int version;
    private volatile bool active, autoOff;
    private int resetPending;
#if XIVFORAYS_DEV
    private int observerWarned;
#endif
    private Hook<ActionEffectHandler.Delegates.Receive>? hook;
    private ActionEffectHandler.Delegates.Receive original = null!;
    // The first thing the hook looks at. False outside the ticked zones: straight on to the game.
    private volatile bool intercept;
    private readonly IGameInteropProvider interop;
    private readonly ActorDeathHookGuard guard = new();
    private readonly Action takeOut;
    public bool Installed { get; private set; }
    internal bool Missing => guard is { Attempted: true, Installed: false };
    public byte Why => autoOff ? (byte)2 : !Installed ? (byte)1 : !active ? (byte)4 : (byte)0;
#if XIVFORAYS_DEV
    public delegate void ActionEffectObserver(long seq, long tick, uint source, Character* caster, Vector3* position,
        ActionEffectHandler.Header* header, ActionEffectHandler.TargetEffects* effects, GameObjectId* targets);
    public event ActionEffectObserver? Observed;
#endif

    public ActionDamageHook(IGameInteropProvider interop, IFramework framework, IPartyList party, IObjectTable objects,
        ForayService forays, Func<bool> sharing, IPluginLog log, ZoneSwitch zones)
    {
        this.framework = framework;
        this.party = party;
        this.objects = objects;
        this.forays = forays;
        this.sharing = sharing;
        this.log = log;
        this.interop = interop;
        recount = zones.Recount;
        zones.Count(() => (hook is { IsDisposed: false, IsEnabled: true } ? 1 : 0, frameJob ? 1 : 0));
        takeOut = zones.Add(ZonePart.ActionHits, TurnOn, TurnOff);
    }

    private bool frameJob;
    private readonly Action recount;

    private void TurnOn()
    {
        guard.Install(() => ActionEffectHandler.Addresses.Receive.Value, address =>
        {
            hook = interop.HookFromAddress<ActionEffectHandler.Delegates.Receive>(address, Detour);
            original = hook.Original;
            Installed = true;
        }, () =>
        {
            try { hook?.Dispose(); } catch (Exception) { }
            hook = null;
            Installed = false;
            Warn("Action damage hook unavailable.");
        });
        if (!Installed) return;
#if !XIVFORAYS_DEV
        if (autoOff) return; // Its own faults keep it off until the plugin loads again.
#endif
        framework.Update += Update;
        frameJob = true;
        intercept = true;
        hook?.Enable();
    }

    private void TurnOff()
    {
        intercept = false;
        framework.Update -= Update;
        frameJob = false;
        try { hook?.Disable(); }
        finally
        {
            Reset();
            active = false;
        }
    }

    public void Reset()
    {
        damage.Reset();
        Array.Clear(deaths);
        Array.Clear(partyIds);
        nextDeath = partyCount = 0;
        player = 0;
        nextParty = 0;
    }

    private bool Scope()
    {
        var enabled = sharing() && forays.IsInRecordableTerritory();
        if ((!enabled && active) || visit != forays.VisitId || version != forays.RecordingVersion)
        {
            Reset();
            visit = forays.VisitId;
            version = forays.RecordingVersion;
        }
        active = enabled;
        return enabled;
    }

    private void Update(IFramework _)
    {
        if (System.Threading.Interlocked.Exchange(ref resetPending, 0) != 0)
        {
            Reset();
#if !XIVFORAYS_DEV
            intercept = false;
            try { hook?.Disable(); } catch (Exception) { Warn("Action damage hook disable failed."); }
            recount();
#endif
        }
        if (!Installed || autoOff) return;
        try
        {
            if (!Scope()) return;
            var currentPlayer = objects.LocalPlayer?.EntityId ?? 0;
            if (currentPlayer != player) { Reset(); player = currentPlayer; }
            if (player == 0) { active = false; return; }
            var now = Environment.TickCount64;
            if (now >= nextParty)
            {
                nextParty = now + 1000;
                partyCount = Math.Min(party.Length, partyIds.Length);
                for (var i = 0; i < partyCount; i++) partyIds[i] = party[i]?.EntityId ?? 0;
            }
            for (var i = 0; i < damage.Capacity; i++)
            {
                var entity = damage.EntityAt(i);
                if (entity == 0) continue;
                var obj = Find(entity);
                if (obj == null || obj->ObjectKind != ObjectKind.BattleNpc || obj->BattleNpcSubKind != BattleNpcSubKind.Combatant ||
                    obj->OwnerId is not (0 or 0xE0000000)) damage.Drop(entity);
                else damage.Observe(entity, (ulong)obj, obj->BaseId, ((BattleChara*)obj)->Health);
            }
        }
        catch (Exception) { Fault(); }
    }

    // Binary search the current native table, creating no managed wrappers or retained dereferenceable pointers.
    private static GameObject* Find(uint entity)
    {
        if (entity is 0 or 0xE0000000) return null;
        var manager = GameObjectManager.Instance();
        if (manager == null) return null;
        var table = manager->Objects.EntityIdSorted;
        var count = Math.Clamp(manager->Objects.EntityIdSortedCount, 0, table.Length);
        var lo = 0;
        var hi = count - 1;
        while (lo <= hi)
        {
            var mid = lo + (hi - lo) / 2;
            var obj = table[mid].Value;
            if (obj == null) return null;
            if (obj->EntityId == entity) return obj;
            if (obj->EntityId < entity) lo = mid + 1;
            else hi = mid - 1;
        }
        return null;
    }

    private readonly struct NativeOwners : IDamageOwners
    {
        public bool TryOwner(uint entity, out uint owner)
        {
            var obj = Find(entity);
            owner = obj == null ? 0 : obj->OwnerId;
            return obj != null;
        }
    }

    private DamageSide Side(uint source) =>
        DamageAccumulator.ResolveSide(source, player, partyIds.AsSpan(0, partyCount), new NativeOwners());

    private bool Ours(uint target) =>
        target != 0 && (target == player || partyIds.AsSpan(0, partyCount).Contains(target));

    // An outsider action needs a player at the root of the owner chain (the player, or a pet or chocobo that player owns).
    // An enemy acting on another enemy has no player root and is never an outsider touch.
    private static DamageSide TouchSide(uint source, DamageSide side)
    {
        if (side != DamageSide.Other) return side;
        for (var depth = 0; depth < 4; depth++)
        {
            var obj = Find(source);
            if (obj == null) return DamageSide.Unknown;
            if (obj->ObjectKind == ObjectKind.Pc) return DamageSide.Other;
            source = obj->OwnerId;
            if (source is 0 or 0xE0000000) return DamageSide.Npc;
        }
        return DamageSide.Unknown;
    }

    private void Detour(uint source, Character* caster, Vector3* position, ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        original(source, caster, position, header, effects, targets);
        if (!intercept)
            return;
#if XIVFORAYS_DEV
        long seq = 0, tick = 0;
        try { seq = ObserverSeq.Next(); tick = CaptureKey.TickUs(); }
        catch (Exception) { }
        var meter = HookMeter.Start();
#endif
        try
        {
            if (!autoOff && framework.IsInFrameworkUpdateThread && Scope() && player != 0 && header != null && effects != null && targets != null)
            {
                // The message starts 16 bytes before what the game hands on. Read only in the memory page the game itself just read.
                if (ServerNumber.InSamePage((nuint)header) && ServerNumber.Wanted(visit))
                    ServerNumber.Note(visit, new ReadOnlySpan<byte>((byte*)header - ServerNumber.HeaderBytes, ServerNumber.HeaderBytes),
                        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                var side = caster == null || caster->EntityId != source ? DamageSide.Unknown : Side(source);
                var touchSide = TouchSide(source, side);
                // Only a player's side takes the damage back to an enemy: the enemy is the caster, the player or party member its target.
                var attacker = caster != null && caster->EntityId == source && source >> 28 == 4 ? Find(source) : null;
                var count = Math.Min((int)header->NumTargets, 32);
                for (var i = 0; i < count; i++)
                {
                    if (targets[i].Type != 0) continue;
                    if (attacker != null && Ours(targets[i].ObjectId))
                        foreach (ref var effect in effects[i].Effects)
                            if (DamageAccumulator.Returns(effect.Type, effect.Value, effect.Param3, effect.Param4))
                                damage.Reflect(source, (ulong)attacker, attacker->BaseId);
                    var obj = Find(targets[i].ObjectId);
                    if (obj == null || obj->ObjectKind != ObjectKind.BattleNpc || obj->BattleNpcSubKind != BattleNpcSubKind.Combatant ||
                        obj->OwnerId is not (0 or 0xE0000000)) continue;
                    var enemy = (BattleChara*)obj;
                    damage.Observe(obj->EntityId, (ulong)obj, obj->BaseId, enemy->Health);
                    var first = enemy->MaxHealth > 0 && enemy->Health == enemy->MaxHealth;
                    var group = effects[i].Effects;
                    uint amount = 0;
                    foreach (ref var effect in group)
                    {
                        // Effects applied to the source (retaliation) are not damage to this target.
                        if ((effect.Param4 & 0x80) != 0) continue;
                        amount += DamageAccumulator.Decode(effect.Type, effect.Value, effect.Param3, effect.Param4);
                    }
                    damage.Hit(obj->EntityId, side, amount, enemy->MaxHealth, first, header->GlobalSequence,
                        (ulong)obj, obj->BaseId, touchSide);
                }
            }
            else if (!framework.IsInFrameworkUpdateThread && active) Fault();
        }
        catch (Exception) { Fault(); }
#if XIVFORAYS_DEV
        HookMeter.Stop("action", meter);
        try { Observed?.Invoke(seq, tick, source, caster, position, header, effects, targets); }
        catch (Exception)
        {
            if (System.Threading.Interlocked.Exchange(ref observerWarned, 1) == 0)
                Warn("Action effect observer callback failed.");
        }
#endif
    }

    /// <summary>
    /// Settles the hits on a dead enemy and says whether it can have paid the player. Call it before the death enters any
    /// evidence. The killer counts also when hits are not being read.
    /// </summary>
    internal HitProof Death(long seq, uint entity, uint killer, uint second)
    {
        var named = Named(HitRule.Named(killer, second), out var partyRead);
        try
        {
            if (!framework.IsInFrameworkUpdateThread || !Scope() || autoOff || !Installed || player == 0 || seq == 0)
                return HitRule.At(null, false, named, partyRead, false);
            var obj = Find(entity);
            var reflected = obj != null && damage.Reflected(entity, (ulong)obj, obj->BaseId);
            if (obj != null && !damage.Matches(entity, (ulong)obj, obj->BaseId)) damage.Drop(entity);
            var totals = damage.Find(entity);
            if (totals is { } t)
            {
                // The claim at death (CombatTagger): an outsider holding it flags the kill, the same as an outsider killer.
                DamageSide? claim = null;
                if (obj != null)
                {
                    var raw = (ulong)((Character*)obj)->CombatTaggerId;
                    var tagger = (uint)raw;
                    // Only a normal object id (type byte 0, bits 32 to 39) has the entity id in its low 32 bits.
                    if (((raw >> 32) & 0xFF) == 0 && tagger is not (0 or 0xE0000000))
                        claim = TouchSide(tagger, Side(tagger));
                }
                var killerSide = Side(killer);
                if (ForayZones.IsBozjaField(forays.TerritoryId)) killerSide = TouchSide(killer, killerSide);
                totals = t.AtDeath(killerSide, claim);
            }
            deaths[nextDeath] = (seq, totals);
            nextDeath = (nextDeath + 1) % deaths.Length;
            damage.Drop(entity);
            return HitRule.At(totals, reflected, named, partyRead, true);
        }
        catch (Exception)
        {
            Fault();
            return HitRule.At(null, false, named, partyRead, false);
        }
    }

    // The game's own lists at this moment: a member who joined a moment ago counts.
    private DamageSide Named(uint killer, out bool partyRead)
    {
        partyRead = false;
        try
        {
            if (!framework.IsInFrameworkUpdateThread || objects.LocalPlayer?.EntityId is not (> 0 and { } local)) return DamageSide.Unknown;
            Span<uint> members = stackalloc uint[8];
            var count = Math.Min(party.Length, members.Length);
            partyRead = true;
            for (var i = 0; i < count; i++)
            {
                members[i] = party[i]?.EntityId ?? 0;
                if (members[i] is 0 or 0xE0000000) partyRead = false;
            }
            return HitRule.KillerSide(killer, local, members[..count], new NativeOwners());
        }
        catch (Exception)
        {
            partyRead = false;
            return DamageSide.Unknown;
        }
    }

    internal DamageTotals? AtDeath(long seq)
    {
        foreach (var death in deaths) if (death.Seq == seq) return death.Totals;
        return null;
    }

    internal void MarkOutsider(long seq)
    {
        for (var i = 0; i < deaths.Length; i++)
            if (deaths[i].Seq == seq && deaths[i].Totals is { } t)
                deaths[i].Totals = t with { Killer = DamageSide.Other };
    }

    private void Fault()
    {
        if (System.Threading.Interlocked.Increment(ref failures) < 3 || autoOff) return;
        autoOff = true;
        System.Threading.Interlocked.Exchange(ref resetPending, 1);
        // Keep the shared trampoline available to development diagnostics; damage capture stays off until reload.
        Warn("Action damage capture disabled after repeated read failures.");
    }
    private void Warn(string message) { try { log.Warning(message); } catch (Exception) { } }
    public void Dispose()
    {
        takeOut();
        try { hook?.Dispose(); } catch (Exception) { Warn("Action damage hook disposal failed."); }
        Reset();
    }
}
