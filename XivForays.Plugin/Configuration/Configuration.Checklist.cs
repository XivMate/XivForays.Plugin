using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Configuration;

public partial class Configuration
{
    public Dictionary<string, int> ChecklistCounts { get; set; } = new();
}
