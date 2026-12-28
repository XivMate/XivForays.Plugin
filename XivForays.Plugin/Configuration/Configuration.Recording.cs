using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Configuration;

/// <summary>
/// Per-content recording toggles (0.0.0.15). Dependency-free so the default-true load can be unit tested.
/// A saved config from 0.0.0.14 or older has no such keys, so the initializers below apply and every content stays on.
/// </summary>
public partial class Configuration
{
    /// <summary>"Full notes in the log": every capture note goes into dalamud.log again. Off unless ticked.</summary>
    public bool FullLogNotes { get; set; }

    internal UploadScope Consent(bool sharing) => new(sharing, RecordEureka, RecordBozja, RecordOccultCrescent,
        RecordLockboxesInKugane, RecordQuestNpcsOutsideEureka);

    private bool recordEureka = true, recordBozja = true, recordOccultCrescent = true;

    /// <summary>Record in Eureka (Anemos, Pagos, Pyros, Hydatos incl. the Baldesion Arsenal). On by default.</summary>
    public bool RecordEureka { get => recordEureka; set => Set(ref recordEureka, value); }

    /// <summary>Record in Bozja (Southern Front, Zadnor, Delubrum Reginae; not its Savage version). On by default.</summary>
    public bool RecordBozja
    {
        get => recordBozja;
        set
        {
            if (recordBozja && !value)
                BozjaOptOuts++;
            Set(ref recordBozja, value);
        }
    }

    /// <summary>
    /// Counts the times Bozja was unticked (in memory only, never saved), so pickups held at that moment are dropped even when it
    /// is ticked again at once.
    /// </summary>
    [Newtonsoft.Json.JsonIgnore]
    public int BozjaOptOuts { get; private set; }

    /// <summary>Record in the Occult Crescent (South Horn, North Horn). On by default.</summary>
    public bool RecordOccultCrescent { get => recordOccultCrescent; set => Set(ref recordOccultCrescent, value); }

    private bool recordLockboxesInKugane;

    /// <summary>
    /// Record lockbox openings in Kugane (field work P4, job 0056C). OFF by default. When on, kind 26 (container opened)
    /// records are made in Kugane (TerritoryType 628) with the time, visit, territory and map.
    /// A saved config without the key loads it off.
    /// </summary>
    public bool RecordLockboxesInKugane { get => recordLockboxesInKugane; set => Set(ref recordLockboxesInKugane, value); }

    private bool recordQuestNpcsOutsideEureka;

    /// <summary>Record quest signals in the quest zones outside Eureka. Off on a fresh or older configuration.</summary>
    public bool RecordQuestNpcsOutsideEureka
    {
        get => recordQuestNpcsOutsideEureka;
        set => Set(ref recordQuestNpcsOutsideEureka, value);
    }

    /// <summary>
    /// Counts changes of the recording toggles (in memory only, never saved), so the field
    /// work capture can drop state that spans an untick even when it is ticked again before the next signal tick (job
    /// 2356P; the Kugane opt-in since job 0056C).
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

    /// <summary>
    /// True when this copy would record in this territory once data sharing is on: the content is ticked, or it is a quest
    /// territory with its opt-in, or it is Kugane with the lockbox opt-in, or Gangos with Bozja ticked (appraisals only). Same scopes the capture gates use. The recorder
    /// lease (job 1508G) is only contended for, and only held, by a copy for which this is true in the current territory.
    /// </summary>
    public bool RecordsIn(uint territory) =>
        RecordsTerritory(territory) ||
        ForayZones.IsQuestRecordingEnabled(territory, RecordEureka, RecordQuestNpcsOutsideEureka) ||
        (territory == FieldworkRows.Kugane && RecordLockboxesInKugane) ||
        (territory == ForayZones.Gangos && RecordBozja);

    /// <summary>True when all three foray content toggles are off.</summary>
    public bool RecordsNothing => !RecordEureka && !RecordBozja && !RecordOccultCrescent;
}
