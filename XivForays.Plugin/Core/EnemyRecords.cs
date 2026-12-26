using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal sealed record TrackedEnemy(Guid Id, EnemyPosition Position, bool IsDead, byte CombatLevel,
    byte? ForayLevel, byte ElementId, int? ModelCharaId, float? ModelScale, uint LayoutId, ushort FateId,
    Vector3? Home, Vector3 FirstPosition, uint EntityId, uint NameId)
{
    /// <summary>Monotonic tick of the cached state read, independent of the coarse position timestamp.</summary>
    public long ReadTickUs { get; init; }
    /// <summary>The scan time (Unix ms) at which the tracker first saw this enemy dead.</summary>
    public long? DiedAtMs { get; init; }
    public byte? DeathClaim { get; init; }
    public byte? DeathClaimType { get; init; }
#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
    /// <summary>The weakness statuses the enemy carries at this read, as Core.WeaknessNotes.Bit.</summary>
    public byte Weakness { get; init; }
    public bool Foe { get; init; }
#endif
}

internal static class EnemyRecords
{
    public static string Name(string sheet, string display) =>
        sheet.Equals(display, StringComparison.OrdinalIgnoreCase) ? display : sheet;

    public static EnemyPosition Position(uint gameId, string name, byte? level, Vector3 position, bool adapted,
        bool mutated, long now, byte element, bool inCombat, bool fought, uint territory, uint map, Guid visit) => new()
    {
        MobIngameId = gameId,
        MobName = name,
        Level = level ?? 0,
        X = position.X,
        Y = position.Y,
        Z = position.Z,
        IsAdapted = adapted,
        IsMutated = mutated,
        TimeStamp = now,
        Element = element.ToString(CultureInfo.InvariantCulture),
        IsInCombat = inCombat,
        HasBeenInCombat = inCombat || fought,
        TerritoryId = (int)territory,
        MapId = (int)map,
        InstanceId = visit
    };

    public static Observation ToObservation(TrackedEnemy enemy, Observation context, ObservationKind kind) =>
        context with
        {
            Kind = kind,
            GameId = enemy.Position.MobIngameId,
            EnemyTrackId = enemy.Id,
            X = enemy.Position.X,
            Y = enemy.Position.Y,
            Z = enemy.Position.Z,
            EnemyElementalLevel = ForayZones.IsEureka(context.TerritoryId) ? enemy.ForayLevel : null,
            EnemyKnowledgeLevel = ForayZones.IsOccultCrescent(context.TerritoryId) ? enemy.ForayLevel : null,
            EnemyCombatLevel = enemy.CombatLevel,
            ElementId = ForayZones.IsEureka(context.TerritoryId) ? enemy.ElementId : null,
            IsAdapted = enemy.Position.IsAdapted,
            IsMutated = enemy.Position.IsMutated,
            IsInCombat = enemy.Position.IsInCombat,
            ModelCharaId = enemy.ModelCharaId,
            ModelScale = enemy.ModelScale,
            LayoutId = enemy.LayoutId == 0 ? null : enemy.LayoutId,
            FateId = enemy.FateId == 0 ? null : enemy.FateId,
            HomePosition = enemy.Home is { } home ? PoseMath.Vec(home) : null
        };

    public static Observation Appeared(TrackedEnemy enemy, Observation context, EnemyRespawn? respawn, EnemyArrival arrival,
        (bool PresentAtStart, bool SeenSpawning, float FirstSeenDistance)? flags) =>
        ToObservation(enemy, context, ObservationKind.EnemyAppeared) with
        {
            Respawn = respawn, Arrival = arrival, SeenSpawning = flags?.SeenSpawning,
            PresentAtStart = flags?.PresentAtStart, FirstSeenDistance = flags?.FirstSeenDistance
        };

    public static Observation Died(TrackedEnemy enemy, Observation context, byte claim, byte claimType, byte lastTarget,
        (uint? Number, uint? AgeMs) chain) => ToObservation(enemy, context, ObservationKind.EnemyDied) with
    {
        Claim = claim, ClaimType = claimType, LastTargetCategory = lastTarget,
        ChainNumber = chain.Number, ChainAgeMs = chain.AgeMs
    };

    public static ObjectCategory Killer(uint entity, Func<uint> own, IEnumerable<uint> party, Func<uint, bool> player)
    {
        if (entity is 0 or 0xE0000000)
            return ObjectCategory.None;
        if (own() == entity)
            return ObjectCategory.Self;
        foreach (var member in party)
            if (member == entity)
                return ObjectCategory.Party;
        return player(entity) ? ObjectCategory.OtherPlayer : ObjectCategory.None;
    }

    public static bool HasTarget(ulong target) => target is not (0 or 0xE0000000);

    public static int[] Status(uint id, int param, int timeLeft, ObjectCategory source) =>
        [(int)id, param, timeLeft, (byte)source];

    public static Observation Spawn(Observation enemy, EnemyPose pose, bool retake, int index) => enemy with
    {
        Kind = ObservationKind.EnemySpawnPose, Pose = pose with { Retake = retake, PoseIndex = index }, FateId = pose.FateId
    };

    public static Observation Change(Observation enemy, EnemyFormChange change, Guid? before) => enemy with
    {
        Kind = ObservationKind.EnemyFormChange, FormChange = change, BeforeTrackId = before
    };

    public static Observation Idle(Observation context, uint gameId, Guid trackId, uint layout, Vector3 start,
        EnemyIdleTrack idle) => context with
    {
        Kind = ObservationKind.EnemyIdleTrack, GameId = gameId, EnemyTrackId = trackId,
        LayoutId = layout == 0 ? null : layout, X = start.X, Y = start.Y, Z = start.Z, Idle = idle
    };

    public static Observation Aggro(Observation enemy, EnemyAggro data, ushort fate) => enemy with
    {
        Kind = ObservationKind.EnemyAggro, Aggro = data, FateId = fate == 0 ? null : fate, IsInCombat = true
    };
}
