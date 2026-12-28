using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Coverage heartbeat ("recording active"). Every <see cref="IntervalMs"/> while recording, one record with the
/// local player's own position plus the shared context (zone, map, weather, EL/KL). A person's visits are
/// grouped by the existing VisitId (one per zone entry) and, server-side, the API key on the batch.
/// It has no name, content ID, job or world, and of the party only its size and the number all members share (<see cref="PartyKey"/>).
/// </summary>
internal static class Heartbeat
{
    public const long IntervalMs = 30_000;

    public static bool IsDue(long nowMs, long lastSentMs) => lastSentMs == 0 || nowMs - lastSentMs >= IntervalMs;

    public static Observation Create(Observation context, Vector3 position, long? gameVersion = null,
        bool? lootListening = null, ChatFilterCheck.Status filters = default, int? deathPackets = null, int[]? awards = null,
        int[]? gains = null, int[]? appraisals = null, long? partyKey = null, byte? partyTotal = null,
        int? serverOffsetMs = null, int[]? recordsLost = null, (long? AsOfMs, ListNone? None) list = default) => new()
    {
        Kind = ObservationKind.RecordingActive,
        ObservedAtMs = context.ObservedAtMs,
        VisitId = context.VisitId,
        TerritoryId = context.TerritoryId,
        MapId = context.MapId,
        WeatherId = context.WeatherId,
        ShownWeatherId = context.ShownWeatherId,
        PlayerElementalLevel = context.PlayerElementalLevel,
        PlayerEffectiveElementalLevel = context.PlayerEffectiveElementalLevel,
        PlayerElementalSynced = context.PlayerElementalSynced,
        PlayerKnowledgeLevel = context.PlayerKnowledgeLevel,
        PlayerEffectiveKnowledgeLevel = context.PlayerEffectiveKnowledgeLevel,
        PlayerResistanceRank = context.PlayerResistanceRank,
        X = position.X,
        Y = position.Y,
        Z = position.Z,
        CaptureRevision = ForayZones.IsBozjaField(context.TerritoryId) ? ContextRules.CaptureRevision : null,
        BozjaLootRows = lootListening == true && ForayZones.IsBozjaField(context.TerritoryId) ? true : null,
        GameVersion = gameVersion,
        LootListening = lootListening,
        LootSilent = filters.LootHidden is { } loot ? (loot ? 1 : 0) : null,
        DefeatSilent = filters.DefeatHidden is { } defeat ? (defeat ? 1 : 0) : null,
        DeathPackets = deathPackets,
        Awards = awards,
        Gains = gains,
        Appraisals = appraisals,
        PartyKey = partyKey,
        PartyTotal = partyTotal,
        ServerOffsetMs = serverOffsetMs,
        RecordsLost = recordsLost,
        ListAsOfMs = list.AsOfMs,
        ListNone = list.None,
        ZoneServerId = ServerNumber.For(context.VisitId)
    };

    /// <summary>
    /// The extra one of a visit that is over. It comes off the regular step, so it says how long after the regular one before it:
    /// that one already stands for this time.
    /// </summary>
    public static Observation AsLast(this Observation beat, ushort? server, long sinceHeartbeatMs) => beat with
    {
        ZoneServerId = server, SinceHeartbeatMs = sinceHeartbeatMs,
        ObservedAtMs = beat.ObservedAtMs + 1 // The regular one can be of the same moment.
    };
}
