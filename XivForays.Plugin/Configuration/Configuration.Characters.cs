using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Configuration;

public partial class Configuration
{
    /// <summary>Local only (Core/CharacterNumbers.cs).</summary>
    public CharacterBook Characters { get; set; } = new();
}
