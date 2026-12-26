using System;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static class DeathPackets
{
    // Same battle NPC range used by the Bozja pickup route. Never upload a player KO here.
    public static bool IsBattleNpc(uint entity) => entity >> 28 == 4;

    /// <summary>A tick kill leaves the first killer field empty and names a player in the second. Null in every other case.</summary>
    public static uint? SecondKiller(uint first, uint second) =>
        first is 0 or 0xE0000000 && second >> 28 == 1 ? second : null;

    // Construct a fresh row so neither an actor identifier nor a notice link can be copied.
    public static Observation Create(Guid visit, uint territory, uint map, long observedAtMs, long seq, long tickUs,
        uint? gameId, ObjectCategory killer, Vector3? player, Vector3? enemy, ObjectCategory? second = null,
        HitProof proof = HitProof.NotAsked, Guid? track = null)
    {
        var distance = player is { } origin && enemy is { } target ? Vector3.Distance(origin, target) : float.NaN;
        return new Observation
        {
            Kind = ObservationKind.DeathPacket, VisitId = visit, TerritoryId = territory, MapId = map,
            ObservedAtMs = observedAtMs, CaptureSession = CaptureKey.SessionId, CaptureSeq = seq, CaptureTickUs = tickUs,
            PktSeq = seq, PktTickUs = tickUs, GameId = gameId is > 0 ? gameId : null,
            DeathPacketDefeatBy = killer is ObjectCategory.Self or ObjectCategory.Party or ObjectCategory.OtherPlayer
                ? (byte)killer : (byte)ObjectCategory.None,
            DeathPacketSecondBy = second switch
            {
                null => null,
                ObjectCategory.Self or ObjectCategory.Party or ObjectCategory.OtherPlayer => (byte)second,
                _ => (byte)ObjectCategory.None
            },
            HitProof = proof == HitProof.NotAsked ? null : (byte)proof, EnemyTrackId = track,
            DeathDistance = float.IsFinite(distance) ? distance : null,
            PlayerX = player?.X, PlayerY = player?.Y, PlayerZ = player?.Z
        };
    }
}
