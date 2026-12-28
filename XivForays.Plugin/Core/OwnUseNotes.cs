using System;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>One action effect entry, as the game hands it on.</summary>
internal readonly record struct UseEffect(byte Type, ushort Value, byte Param3, byte Param4);

/// <summary>The enemy the own action hit, as the client holds it while the result message is handled.</summary>
internal readonly record struct UseEnemy(uint GameId, byte CombatLevel, byte ForayLevel, uint Hp, uint MaxHp, float X, float Y, float Z,
    float Rotation);

/// <summary>The own character at the same moment, with the essence it carries (0: none).</summary>
internal readonly record struct UsePlayer(float X, float Y, float Z, float Rotation, uint EssenceStatusId, ushort EssenceParam);

/// <summary>
/// Kinds 44 and 45: an own use of one of a short list of actions that can kill outright or hit harder on a hurt enemy.
/// Kind 44 is made at once from the result message, so nothing is lost when the zone is left. Kind 45 follows when the
/// enemy dies, leaves view or is still alive <see cref="WatchMs"/> later. Entity ids stay in memory.
/// </summary>
internal sealed class OwnUseNotes(bool on)
{
    public const long WatchMs = 5000;
    public const int MaxTargets = 8, MaxWatched = 8;
    /// <summary>The effect type that kills the target outright.</summary>
    public const byte KillEffect = 57;
    public const byte Killed = 1, NoEffect = 2, Missed = 3, DamageOnly = 4;
    public const byte EndDied = 1, EndAlive = 2, EndLeftView = 3;

    private struct Watched
    {
        public uint Entity, BaseId, ActionId, Sequence, Hp, HpNext;
        public ulong Address;
        public long UsedAt, HpNextMs, DiedMs;
        public bool Dead;
    }

    private readonly Watched[] watched = new Watched[MaxWatched];

    public int Capacity => watched.Length;
    public uint EntityAt(int index) => watched[index].Entity;

    /// <summary>Lost Assassination, Lost Death, Death L, Eagle Eye Shot L.</summary>
    public static bool IsWatched(uint actionId) => actionId is 23914 or 20719 or 12971 or 13007;

    /// <summary>The "Spirit of the ..." statuses an essence gives.</summary>
    public static bool IsEssence(uint statusId) => statusId is >= 2311 and <= 2325 or >= 2434 and <= 2439;

    /// <summary>The record of one enemy hit by one use. Effects marked as applied to the user are left out.</summary>
    public Observation? Use(Observation context, uint actionId, uint sequence, ReadOnlySpan<UseEffect> effects, UseEnemy? enemy, UsePlayer player)
    {
        if (!on || !IsWatched(actionId))
            return null;
        Span<uint> types = stackalloc uint[8];
        var count = 0;
        uint damage = 0;
        var killed = false;
        var none = false;
        var missed = false;
        foreach (var effect in effects)
        {
            if (effect.Type == 0 || FightBook.ComesBack(effect.Param4))
                continue;
            if (count < types.Length)
                types[count++] = effect.Type;
            damage += FightBook.Amount(effect.Type, effect.Value, effect.Param3, effect.Param4);
            killed |= effect.Type == KillEffect;
            none |= effect.Type is 2 or 7;
            missed |= effect.Type == 1;
        }

        var note = context with
        {
            Kind = ObservationKind.OwnUse,
            ActionId = actionId,
            UseSequence = sequence,
            UseResult = killed ? Killed : none ? NoEffect : missed ? Missed : damage > 0 ? DamageOnly : null,
            UseDamage = damage,
            UseEffects = types[..count].ToArray(),
            PlayerX = Finite(player.X), PlayerY = Finite(player.Y), PlayerZ = Finite(player.Z),
            PlayerRotation = Finite(player.Rotation),
            EssenceStatusId = player.EssenceStatusId == 0 ? null : player.EssenceStatusId,
            EssenceParam = player.EssenceStatusId == 0 ? null : player.EssenceParam
        };
        return enemy is not { } foe ? note : note with
        {
            GameId = foe.GameId,
            EnemyCombatLevel = foe.CombatLevel == 0 ? null : foe.CombatLevel,
            EnemyElementalLevel = ForayZones.IsEureka(context.TerritoryId) && foe.ForayLevel > 0 ? foe.ForayLevel : null,
            EnemyKnowledgeLevel = ForayZones.IsOccultCrescent(context.TerritoryId) && foe.ForayLevel > 0 ? foe.ForayLevel : null,
            EnemyHp = foe.Hp,
            EnemyMaxHp = foe.MaxHp,
            X = Finite(foe.X), Y = Finite(foe.Y), Z = Finite(foe.Z),
            EnemyRotation = Finite(foe.Rotation)
        };
    }

    /// <summary>Follows the enemy for <see cref="WatchMs"/>. With no free slot the use has no follow-up.</summary>
    public void Watch(uint entity, ulong address, uint baseId, uint actionId, uint sequence, uint hp, long nowMs)
    {
        if (!on || entity is 0 or 0xE0000000)
            return;
        for (var i = 0; i < watched.Length; i++)
            if (watched[i].Entity == 0)
            {
                watched[i] = new Watched
                {
                    Entity = entity, Address = address, BaseId = baseId, ActionId = actionId, Sequence = sequence, Hp = hp,
                    UsedAt = nowMs
                };
                return;
            }
    }

    /// <summary>The game's death message for an enemy.</summary>
    public void Death(uint entity, long nowMs)
    {
        for (var i = 0; i < watched.Length; i++)
            if (watched[i].Entity == entity && entity != 0 && !watched[i].Dead && nowMs - watched[i].UsedAt <= WatchMs)
            {
                watched[i].Dead = true;
                watched[i].DiedMs = nowMs - watched[i].UsedAt;
            }
    }

    /// <summary>
    /// Once per frame for each used slot. <paramref name="address"/> 0: the enemy is not in view. Returns the follow-up
    /// when it is due and frees the slot.
    /// </summary>
    public Observation? See(int index, ulong address, uint baseId, uint hp, long nowMs, Func<Observation> context)
    {
        ref var use = ref watched[index];
        if (use.Entity == 0)
            return null;
        var age = nowMs - use.UsedAt;
        var inView = address == use.Address && baseId == use.BaseId;
        if (inView && age <= WatchMs)
        {
            if (hp != use.Hp && use.HpNextMs == 0)
            {
                use.HpNext = hp;
                use.HpNextMs = Math.Max(1, age);
            }
            if (hp == 0 && !use.Dead)
            {
                use.Dead = true;
                use.DiedMs = age;
            }
        }

        var end = use.Dead ? EndDied : age >= WatchMs ? EndAlive : !inView ? EndLeftView : (byte)0;
        // A death without the changed health yet: give the health one more second to arrive.
        if (end == 0 || end == EndDied && use.HpNextMs == 0 && inView && age < use.DiedMs + 1000 && age < WatchMs)
            return null;
        var note = context() with
        {
            Kind = ObservationKind.OwnUseEnd,
            ActionId = use.ActionId,
            UseSequence = use.Sequence,
            GameId = use.BaseId,
            UseEnd = end,
            UseEndMs = (uint)(end == EndDied ? use.DiedMs : Math.Min(age, WatchMs)),
            UseHpNext = use.HpNextMs == 0 ? null : use.HpNext,
            UseHpNextMs = use.HpNextMs == 0 ? null : (uint)use.HpNextMs
        };
        use = default;
        return note;
    }

    public void Clear() => Array.Clear(watched);

    private static float? Finite(float value) => float.IsFinite(value) ? value : null;
}
