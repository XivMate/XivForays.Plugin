using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Configuration;

/// <summary>
/// The two big switches over the signs (docs/SIGNS.md). The boxes under them that existed before keep their old names, so going
/// back to an older version finds everything as it was. docs/SIGNS.md lists every old box and where it is now.
/// </summary>
public partial class Configuration
{
    public const int CurrentHudVersion = 1;

    /// <summary>0 in a profile saved before there were two switches.</summary>
    public int HudSettingsVersion { get; set; } = CurrentHudVersion;

    /// <summary>"Help us collect"</summary>
    public bool HudCollect { get; set; } = true;

    public bool HudPlaces { get; set; } = true;
    public bool HudAskRespawn { get; set; } = true;
    public bool HudAskedNew { get; set; } = true;

    /// <summary>"Show me what's known"</summary>
    public bool HudKnown { get; set; }

#if XIVFORAYS_ROUTE
    /// <summary>Reads the list from this PC instead of the server (Services/PackFolder.cs). Not in a published build.</summary>
    public bool HudTestList { get; set; }
#endif

    /// <summary>Once, after <see cref="MigrateOverlay"/>. It only fills the new names and changes none of the old ones.</summary>
    public bool MigrateHud()
    {
        if (HudSettingsVersion >= CurrentHudVersion)
            return false;
        HudSettingsVersion = CurrentHudVersion;
        HudAskRespawn = OverlayRespawn;
        packWatch ??= false;
        // In the owner's build whoever ticked one of the three keeps it; the switch only stands above them.
        HudKnown = OwnBuild.Yes && (OverlayRespawn || weaknessKnown == true || resetLine == true);
        return true;
    }

    internal HudSettings Hud => new(
        HudCollect && HudPlaces,
        HudCollect && OverlayDropRolls,
        HudCollect && OverlayWeaknessMissing,
        HudCollect && HudAskRespawn,
        HudCollect && HudAskedNew,
        HudKnown && OverlayRespawn,
        HudKnown && OverlayWeaknessKnown);

    /// <summary>For friends the reset line has its own box; in the owner's build it stays under what is known.</summary>
    internal bool HudResetLine => OverlayResetTether && (HudKnown || !OwnBuild.Yes);
}
