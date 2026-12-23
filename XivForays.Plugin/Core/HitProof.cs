namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Why a dead enemy can or cannot have paid the player. An enemy that neither the player nor the party hit pays them
/// nothing, so a reward names it only with <see cref="Hit"/>, <see cref="Reflected"/> or <see cref="Killer"/>.
/// </summary>
internal enum HitProof : byte
{
    /// <summary>The death came without this evidence (a replay of an older recording). Never set by the live hook.</summary>
    NotAsked = 0,
    /// <summary>Damage by the player, a party member or a pet of theirs was seen on this very enemy.</summary>
    Hit = 1,
    /// <summary>No such hit, but its own attack on one of them came back to it as damage.</summary>
    Reflected = 2,
    /// <summary>Neither was seen, but the death packet, or the defeat line where no packet is read, names one of them as the killer.</summary>
    Killer = 3,
    /// <summary>The whole fight was seen and only others hit it.</summary>
    NotOurs = 4,
    /// <summary>The enemy was first seen hit after its fight had begun, or no hit on it was seen at all.</summary>
    SeenLate = 5,
    /// <summary>The party list or the maker of a hit could not be read, or one of them acted on it without visible damage.</summary>
    Unreadable = 6,
    /// <summary>Hits were not being read.</summary>
    NoCapture = 7
}

internal static class HitRule
{
    public static bool Links(HitProof proof) => proof <= HitProof.Killer;

    /// <summary>One sure hit or the killer is enough. Without either, an incomplete memory is told apart from a stranger's kill.</summary>
    public static HitProof At(DamageTotals? totals, bool reflected, DamageSide killer, bool partyRead, bool capturing)
    {
        if (totals is { Own: > 0 } or { Party: > 0 }) return HitProof.Hit;
        if (reflected) return HitProof.Reflected;
        if (killer is DamageSide.Own or DamageSide.Party) return HitProof.Killer;
        if (!capturing) return HitProof.NoCapture;
        if (!partyRead) return HitProof.Unreadable;
        if (totals is not { FirstHit: true } t) return HitProof.SeenLate;
        return t.OurTouch || t.Unknown > 0 || t.UnresolvedTouch || killer == DamageSide.Unknown ? HitProof.Unreadable : HitProof.NotOurs;
    }

    /// <summary>The killer the packet names, or its second field when the first is empty (a damage-over-time kill).</summary>
    public static uint Named(uint first, uint second) => first is 0 or 0xE0000000 ? second : first;

    /// <summary>
    /// A party member far away is not in the object table, so the packet's id is compared with the list first. Only a pet
    /// needs its owner looked up.
    /// </summary>
    public static DamageSide KillerSide<T>(uint killer, uint player, System.ReadOnlySpan<uint> party, T owners)
        where T : struct, IDamageOwners
    {
        if (killer is 0 or 0xE0000000) return DamageSide.Unknown;
        if (player != 0 && killer == player) return DamageSide.Own;
        foreach (var member in party)
            if (member == killer) return DamageSide.Party;
        // A player who is neither is a stranger, loaded or not.
        return killer >> 28 == 1 ? DamageSide.Other : DamageAccumulator.ResolveSide(killer, player, party, owners);
    }
}
