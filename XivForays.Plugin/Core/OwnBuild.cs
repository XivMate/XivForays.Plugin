namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Whether this is the owner's own build, where some switches start on (docs/OWN_BUILD.md).</summary>
internal static class OwnBuild
{
#if XIVFORAYS_OWN
    public static readonly bool Yes = true;
#else
    public static readonly bool Yes = false;
#endif
}
