using System.Linq;
using System.Reflection;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Configuration;

/// <summary>Where the live tracker is (docs/LIVE_TRACKER.md). Empty means ours, so nothing has to be typed.</summary>
public partial class Configuration
{
    public const string OurTracker = "https://tracker.xivforays.com";
    /// <summary>The page this build was given (-p:TrackerPage), empty without one. Never written in the source.</summary>
    public static readonly string OurPage = typeof(Configuration).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "TrackerPage")?.Value ?? "";

    /// <summary>A tracker service instead of ours, for example http://localhost:5188. Saved as typed.</summary>
    public string LiveTrackerService { get; set; } = "";

    /// <summary>A page instead of ours.</summary>
    public string LiveTrackerSite { get; set; } = "";

    /// <summary>False after the player pressed Stop, until Start is pressed: over visits and restarts. Null: never pressed.</summary>
    public bool? TrackerOnEnter { get; set; }

    /// <summary>The tracker's own switch. Null: never touched, which is off, and on in the owner's build.</summary>
    public bool? LiveTrackerSwitch { get; set; }

    public bool TrackerOn() => LiveTrackerSwitch ?? OwnBuild.Yes;

    /// <summary>Switched on and "Share what I see" ticked, it starts by itself in each visit, unless the player stopped it.</summary>
    public bool TrackerStartsOnEnter(bool sharing) => TrackerOn() && sharing && TrackerOnEnter != false;

    // Methods, so that ours is never written into the saved file and can change with the plugin.
    public string TrackerAddress() => string.IsNullOrWhiteSpace(LiveTrackerService) ? OurTracker : LiveTrackerService;
    /// <summary>The typed one, else the one the build was given, else the one our site names (Core/TrackerPage.cs).</summary>
    public string PageAddress(string fromSite = "") => !string.IsNullOrWhiteSpace(LiveTrackerSite) ? LiveTrackerSite
        : OurPage.Length > 0 ? OurPage : fromSite;
}
