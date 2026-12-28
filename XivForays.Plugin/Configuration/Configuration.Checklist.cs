using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Configuration;

public partial class Configuration
{
    public Dictionary<string, int> ChecklistCounts { get; set; } = new();

    /// <summary>Off: the Eureka checklist window does not open. Its counts stay and go on counting.</summary>
    public bool ShowChecklist { get; set; } = true;
}
