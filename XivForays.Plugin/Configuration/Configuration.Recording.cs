using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Configuration;

/// <summary>
/// Per-content recording toggles (0.0.0.15). Dependency-free so the default-true load can be unit tested.
/// A saved config from 0.0.0.14 or older has no such keys, so the initializers below apply and every content stays on.
/// </summary>
public partial class Configuration
{
    private bool recordEureka = true, recordBozja = true, recordOccultCrescent = true;

    /// <summary>Record in Eureka (Anemos, Pagos, Pyros, Hydatos incl. the Baldesion Arsenal). On by default.</summary>
    public bool RecordEureka { get => recordEureka; set => Set(ref recordEureka, value); }

    /// <summary>Record in Bozja (Southern Front, Zadnor, Delubrum Reginae and Savage). On by default.</summary>
    public bool RecordBozja { get => recordBozja; set => Set(ref recordBozja, value); }

    /// <summary>Record in the Occult Crescent (South Horn, North Horn). On by default.</summary>
    public bool RecordOccultCrescent { get => recordOccultCrescent; set => Set(ref recordOccultCrescent, value); }

    /// <summary>
    /// Counts changes of the three toggles (in memory only, never saved), so the field work capture can drop state
    /// that spans an untick even when it is ticked again before the next signal tick (job 2356P).
    /// </summary>
    [Newtonsoft.Json.JsonIgnore]
    public int RecordingVersion { get; private set; }

    private void Set(ref bool field, bool value)
    {
        if (field == value)
            return;
        field = value;
        RecordingVersion++;
    }

    /// <summary>True when the content this territory belongs to is ticked. False for non-foray territories.</summary>
    public bool RecordsTerritory(uint territory) =>
        ForayZones.IsContentEnabled(territory, RecordEureka, RecordBozja, RecordOccultCrescent);

    /// <summary>True when all three contents are unticked, so nothing is recorded anywhere.</summary>
    public bool RecordsNothing => !RecordEureka && !RecordBozja && !RecordOccultCrescent;
}
