using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Runtime-only snapshots of the fallback fields replaced by each packet operation.</summary>
internal sealed record PacketFallback(Observation? Gain = null, Observation? Kettle = null,
    Observation? Identity = null, Observation? Exp = null, Observation? Loot = null)
{
    internal static Observation Snapshot(Observation record) => record with { PacketFallback = null };

    internal static Observation Restore(Observation record)
    {
        record = PacketChainRecords.Restore(record);
        if (record.PacketFallback is not { } fallback) return record;
        if (fallback.Gain is { } gain)
            record = record with { GainAmount = gain.GainAmount, GainAtLeast = gain.GainAtLeast };
        if (fallback.Kettle is { } kettle)
            record = record with
            {
                LightYieldBefore = kettle.LightYieldBefore, LightBarBefore = kettle.LightBarBefore,
                LightYieldAfter = kettle.LightYieldAfter, LightBarAfter = kettle.LightBarAfter,
                LightDelta = kettle.LightDelta, ForgeEmptied = kettle.ForgeEmptied, LightSource = kettle.LightSource
            };
        if (fallback.Identity is { } identity)
            record = record with
            {
                GameId = identity.GameId, DefeatTrackId = identity.DefeatTrackId, Form = identity.Form,
                IsMutated = identity.IsMutated, IsAdapted = identity.IsAdapted,
                EnemyCombatLevel = identity.EnemyCombatLevel, EnemyElementalLevel = identity.EnemyElementalLevel,
                EnemyKnowledgeLevel = identity.EnemyKnowledgeLevel, LightCandidateTracks = identity.LightCandidateTracks
            };
        if (fallback.Loot is { } loot)
            record = record with { DefeatTrackId = loot.DefeatTrackId, FateRewardId = loot.FateRewardId,
                LootSource = loot.LootSource, EncounterId = loot.EncounterId, EncounterNumber = loot.EncounterNumber,
                EncounterGapUs = loot.EncounterGapUs };
        if (fallback.Exp is { } exp)
            record = record with
            {
                ExpBefore = exp.ExpBefore, ExpAfter = exp.ExpAfter,
                ExpNeededBefore = exp.ExpNeededBefore, ExpNeededAfter = exp.ExpNeededAfter,
                ExpLevelFrom = exp.ExpLevelFrom, ExpLevelTo = exp.ExpLevelTo,
                ExpLevelBefore = exp.ExpLevelBefore, ExpLevelAfter = exp.ExpLevelAfter, ExpFlags = exp.ExpFlags
            };
        return record with { PacketFallback = null };
    }
}
