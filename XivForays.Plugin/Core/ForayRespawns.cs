using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// How long an enemy of the Southern Front, Zadnor, South Horn or North Horn takes to come back, in seconds from the scan that
/// saw it die. Measured from records up to 24 December 2026: the same place, seen coming back, night or weather held all along.
/// </summary>
internal static class ForayRespawns
{
    public static bool IsStar(uint bnpcId) => Stars.Contains(bnpcId);

    /// <summary>The 18 stars of the two Bozja fields, each seen once or more: 30:09 to 30:12.</summary>
    private const int Star = 1810;

    // Enemies with at least 5 samples, 9 of 10 of them within 3 s of the median. Keyed by bnpc id.
    private static readonly Dictionary<uint, RespawnSample> Own = new()
    {
        // Southern Front
        [11862] = new(41, 27), // 4th Legion Armored Weapon
        [11835] = new(41, 28), // 4th Legion Avenger
        [11804] = new(41, 19), // 4th Legion Death Claw
        [11854] = new(41, 35), // 4th Legion Hexadrone
        [11801] = new(41, 31), // 4th Legion Nimrod
        [11805] = new(41, 27), // 4th Legion Roader
        [11859] = new(41, 20), // 4th Legion Scorpion
        [11799] = new(41, 27), // 4th Legion Slasher
        [11830] = new(41, 29), // 4th Legion Vanguard
        [11837] = new(41, 23), // Bozjan Antlion
        [11843] = new(41, 18), // Bozjan Bandersnatch
        [11831] = new(40, 9), // Bozjan Doblyn
        [11850] = new(101, 7), // Bozjan Dullahan
        [11855] = new(41, 13), // Bozjan Elbst
        [11816] = new(100, 8), // Bozjan Geshunpest
        [11797] = new(41, 7), // Bozjan Korrigan
        [11803] = new(40, 49), // Bozjan Matamata
        [11861] = new(41, 20), // Bozjan Monitor
        [11800] = new(41, 15), // Bozjan Mudpuppy
        [11802] = new(40, 10), // Bozjan Nepenthes
        [11863] = new(41, 12), // Bozjan Ochu
        [11798] = new(40, 8), // Bozjan Orobon
        [11858] = new(41, 15), // Bozjan Phobosuchus
        [11857] = new(41, 10), // Bozjan Ranunculus
        [11874] = new(101, 19), // Bozjan Rider
        [11856] = new(40, 18), // Bozjan Screamer
        [11833] = new(41, 68), // Bozjan Tormentor
        [11841] = new(101, 21), // Bozjan Wight
        [11838] = new(41, 10), // Bozjan Worm
        [11817] = new(101, 23), // Bozjan Wraith
        [11849] = new(131, 207), // Earth Sprite
        [11869] = new(131, 213), // Earth Sprite
        [11826] = new(130, 12), // Lightning Sprite
        [11840] = new(131, 9), // Lightning Sprite
        [11834] = new(41, 52), // Red Chocobo
        [11815] = new(131, 48), // Water Sprite
        [11836] = new(130, 9), // Water Sprite
        [11864] = new(131, 9), // Water Sprite
        [11845] = new(131, 56), // Wind Sprite
        // Zadnor
        [12937] = new(41, 51), // 4th Legion Armored Weapon
        [12961] = new(41, 30), // 4th Legion Cavalry
        [12941] = new(41, 44), // 4th Legion Colossus
        [12932] = new(41, 57), // 4th Legion Death Machine
        [12923] = new(41, 48), // 4th Legion Gunship
        [12962] = new(41, 29), // 4th Legion Helldiver
        [12922] = new(41, 53), // 4th Legion Hexadrone
        [12918] = new(41, 55), // 4th Legion Infantry
        [12916] = new(41, 54), // 4th Legion Nimrod
        [12958] = new(41, 43), // 4th Legion Rearguard
        [12953] = new(41, 27), // 4th Legion Roader
        [12940] = new(41, 44), // 4th Legion Satellite
        [12926] = new(131, 7), // Ice Sprite
        [12942] = new(131, 9), // Ice Sprite
        [12972] = new(131, 15), // Ice Sprite
        [12964] = new(101, 5), // Imperial Dead
        [12920] = new(131, 5), // Lightning Sprite
        [12927] = new(130, 9), // Wind Sprite
        [12938] = new(131, 9), // Wind Sprite
        [12968] = new(130, 8), // Wind Sprite
        [12936] = new(41, 17), // Zadnor Abaddon
        [12943] = new(101, 18), // Zadnor Banshee
        [12914] = new(41, 35), // Zadnor Beetle
        [12925] = new(100, 10), // Zadnor Bhoot
        [12954] = new(41, 11), // Zadnor Cliffmole
        [12946] = new(41, 18), // Zadnor Coeurl
        [12934] = new(41, 9), // Zadnor Crawler
        [12965] = new(41, 18), // Zadnor Decotitus
        [12921] = new(41, 18), // Zadnor Dhalmel
        [12935] = new(40, 18), // Zadnor Exoray
        [12971] = new(41, 13), // Zadnor Gagana
        [12917] = new(41, 44), // Zadnor Gaur
        [12970] = new(41, 18), // Zadnor Golem
        [12949] = new(101, 7), // Zadnor Gourmand
        [12939] = new(40, 9), // Zadnor Grizzly
        [12967] = new(41, 18), // Zadnor Harpy
        [12973] = new(101, 13), // Zadnor Haunt
        [12915] = new(41, 27), // Zadnor Hippogryph
        [12944] = new(41, 13), // Zadnor Leshy
        [12966] = new(40, 17), // Zadnor Lycanthrope
        [12957] = new(41, 9), // Zadnor Raptor
        [12945] = new(41, 18), // Zadnor Sasquatch
        [12933] = new(41, 18), // Zadnor Stoneshell
        [12960] = new(40, 9), // Zadnor Wamoura
        [12955] = new(41, 14), // Zadnor Wamouracampa
        [12969] = new(41, 18), // Zadnor Wivre
        [12956] = new(40, 9), // Zadnor Yamaa
        [12919] = new(41, 19), // Zadnor Ziz
        // South Horn
        [17866] = new(72, 39), // Crescent Aetherscab
        [17908] = new(131, 5), // Crescent Geshunpest
        [17855] = new(71, 63), // Crescent Inkstain
        [17860] = new(71, 12), // Crescent Taurus
        [17899] = new(71, 12), // Crescent Zaghnal
    };

    private static readonly HashSet<uint> Stars =
    [
        11812, 11813, 11814, 11851, 11852, 11853, 11875, 11876, 11877, // Southern Front
        12929, 12930, 12931, 12950, 12951, 12952, 12974, 12975, 12976 // Zadnor
    ];

    public static IReadOnlyDictionary<uint, RespawnSample> Table => Own;

    /// <summary>
    /// The enemy's own time, else about the time of its kind in this zone, else unknown. Without a known condition there is no
    /// kind and so no guess. Nobody has seen a weather enemy of the Horns come back, and night in North Horn only three times.
    /// </summary>
    public static RespawnEstimate For(uint bnpcId, string condition, uint territory)
    {
        var known = SpawnCondition.TryParse(condition, out var parsed);
        if (known && parsed.Fate)
            return default;
        if (Stars.Contains(bnpcId))
            return new RespawnEstimate(Star, 1, true);
        if (Own.TryGetValue(bnpcId, out var own))
            return new RespawnEstimate(own.MedianSeconds, own.Count, true);
        if (!known || parsed.Night == false || parsed is { Night: true, Weathers: not null })
            return default;
        // Every measured enemy of a kind lies within 1.5 s of these, in the Horns within 3 s. Count: how many enemies that were.
        var (seconds, enemies) = territory switch
        {
            ForayZones.BozjanSouthernFront => parsed.AnyTime ? (41, 31) : parsed.Night == true ? (101, 5) : (131, 9),
            ForayZones.Zadnor => parsed.AnyTime ? (41, 36) : parsed.Night == true ? (101, 6) : (131, 7),
            ForayZones.SouthHorn => parsed.AnyTime ? (71, 12) : parsed.Night == true ? (131, 7) : (0, 0),
            ForayZones.NorthHorn => parsed.AnyTime ? (71, 3) : (0, 0),
            _ => (0, 0)
        };
        return seconds == 0 ? default : new RespawnEstimate(seconds, -enemies, true) { About = true };
    }
}
