namespace XivMate.DataGathering.Forays.Dalamud.Configuration;

/// <summary>Where the live tracker is (docs/LIVE_TRACKER.md). Both empty by default: then nothing can be sent or opened.</summary>
public partial class Configuration
{
    /// <summary>Our tracker service, for example http://localhost:5188.</summary>
    public string LiveTrackerService { get; set; } = "";

    /// <summary>The page that shows it.</summary>
    public string LiveTrackerSite { get; set; } = "";
}
