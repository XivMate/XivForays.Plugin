using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Apply packet values only at emission, leaving the sampled record available for local comparison.</summary>
internal static class PacketExpRecords
{
    public static Observation Apply(Observation sampled, PacketLedger ledger)
    {
        if (sampled.Kind != ObservationKind.ElementalExp || sampled.NoticeRow != 9051) return sampled;
        // Job 0022L-2: a level notice is the player's only when the gain wrapped the EXP bar (total after below the amount)
        // or the memory level read after is above the level read before. A party member at the same level looks the same.
        var wrapped = sampled.PktExpTotalAfter is { } t && sampled.PktExpAmount is { } a && t < a;
        var memoryUp = sampled.ExpLevelAfter is { } la && sampled.ExpLevelBefore is { } lb && la > lb;
        var levels = (wrapped || memoryUp) && sampled.PktSeq is { } seq
            ? ledger.ExpLevelsOf(seq, sampled.PlayerElementalLevel ?? sampled.ExpLevelBefore) : null;
        if (ledger.PathState != PacketPath.On || sampled.PacketPath != 1 || sampled.PktSeq == null ||
            sampled.PktExpTotalAfter is not { } total || sampled.PktExpAmount is not { } amount)
            return sampled with { PktExpBeforeWhy = 3 };

        uint? before = levels == null && total >= amount ? total - amount : null;
        static uint? Level(int? value) => value is >= 0 ? (uint)value.Value : null;
        var levelBefore = levels == null ? sampled.PlayerElementalLevel ?? sampled.ExpLevelBefore : Level(levels.From);
        var levelAfter = levels == null ? levelBefore : Level(levels.To);
        var flags = sampled.ExpFlags.GetValueOrDefault() & ~(FieldworkRows.ExpFlagSharedWindow |
            FieldworkRows.ExpFlagReadMissing | FieldworkRows.ExpFlagLevelChanged | FieldworkRows.ExpFlagCapped);
        if (levels != null) flags |= FieldworkRows.ExpFlagLevelChanged;
        if (before == null || levelBefore == null || levelAfter == null) flags |= FieldworkRows.ExpFlagReadMissing;
        if (amount > 0 && before == total && levelBefore != null && levelBefore == levelAfter)
            flags |= FieldworkRows.ExpFlagCapped;
        return sampled with
        {
            PacketFallback = (sampled.PacketFallback ?? new PacketFallback()) with
                { Exp = sampled.PacketFallback?.Exp ?? PacketFallback.Snapshot(sampled) },
            ExpBefore = before, ExpAfter = total, ExpNeededBefore = null, ExpNeededAfter = sampled.PktExpToNext,
            ExpLevelFrom = levels?.From, ExpLevelTo = levels?.To,
            ExpLevelBefore = levelBefore, ExpLevelAfter = levelAfter, ExpFlags = flags,
            PktExpBeforeWhy = levels != null ? (byte)1 : total < amount ? (byte)2 : null
        };
    }
}
