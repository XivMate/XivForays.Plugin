using System.Globalization;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>One frame's pass counters. Only the two UI consumers request formatted text.</summary>
internal sealed class OverlayDiagnostics
{
    private long nextFormat;
    private bool supported;
    private bool player;
    public int Candidates;
    public int Drawn;
    public bool Open;
    public bool OwnMap;
    public int Points;
    public int InView;
    public string WorldReason = "starting";
    public string MapReason = "starting";
    public string WorldLine { get; private set; } = "";
    public string MapLine { get; private set; } = "";

    public void Begin(bool zoneSupported, bool hasPlayer, bool game, bool map)
    {
        supported = zoneSupported;
        player = hasPlayer;
        Candidates = Drawn = Points = InView = 0;
        Open = OwnMap = false;
        WorldReason = game ? "no candidates" : "game off";
        MapReason = map ? "closed" : "map off";
        if (!supported || !player)
            Stop(!supported ? "unsupported zone" : "no player");
    }

    public void Stop(string reason) => WorldReason = MapReason = reason;

    // Once a marker reached projection, its failure is more informative than a later distance rejection.
    public void Filtered(string reason)
    {
        if (Candidates == 0)
            WorldReason = reason;
    }

    public void FinishMap(int drawn, string emptyReason)
    {
        InView = drawn;
        MapReason = Points > 0 ? "outside view" : emptyReason;
    }

    public static string? Visibility(bool enabled, bool ticking, bool inZone, bool combat, bool pose, bool cutscene) =>
        !enabled ? "displays off" : !ticking ? "stopped" : !inZone ? "outside field" :
        combat ? "combat" : OverlayVisibility.Suppressed(pose, cutscene) ? (pose ? "GPose" : "cutscene") : null;

    public static string? EmptyGate(bool inRange, bool heightKnown, bool available) =>
        !inRange ? "out of range" : !heightKnown ? "unknown height" : !available ? "spawn filter" : null;

    public static bool IsOwnMap(uint territory, uint selected, uint current, uint client)
    {
        if (selected == 0 || selected != client || !OverlayZones.IsSupportedFieldMap(territory, selected))
            return false;

        // These territories each have exactly one Map row. The selected map and client already
        // identify it even if the agent still reports the previous field as current.
        return territory switch
        {
            ForayZones.EurekaAnemos => selected == 414,
            ForayZones.EurekaPagos => selected == 467,
            ForayZones.EurekaPyros => selected == 484,
            _ => current == 0 || selected == current
        };
    }

    public static string? MapGate(bool agent, bool component, bool image, bool own, bool shown) =>
        !agent ? "no map agent" : !component ? "no map component" : !image ? "no map image" :
        !own ? "another map" : !shown ? "image hidden" : null;

    public static string? Projection(bool sheet, bool valid) =>
        !sheet ? "map sheet unavailable" : !valid ? "invalid view" : null;

    public bool TryLabel(bool front, bool inView, bool claimed)
    {
        Candidates++;
        if (front && inView && claimed)
            return true;
        WorldReason = !front ? "behind camera" : !inView ? "off screen" : "duplicate label";
        return false;
    }

    public void Format(long now)
    {
        if (now < nextFormat)
            return;
        nextFormat = now + 500;
        WorldLine = string.Create(CultureInfo.InvariantCulture,
            $"World: zone supported {Yes(supported)}, player {Yes(player)}, candidates {Candidates}, drawn {Drawn}{Reason(Drawn, WorldReason)}");
        MapLine = string.Create(CultureInfo.InvariantCulture,
            $"Map: open {Yes(Open)}, own map {Yes(OwnMap)}, points {Points}, in view {InView}{Reason(InView, MapReason)}");
    }

    private static string Yes(bool value) => value ? "yes" : "no";
    private static string Reason(int count, string reason) => count == 0 ? " (" + reason + ")" : "";
}
