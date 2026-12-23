using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Level sync windows for EXP data (job 1930T). A kill is in a sync window when the player was level synced at that moment
/// (LogMessage row 618 starts it and row 619 ends it, or the live level-sync state reads synced) or when it fell within 60 s of
/// the FATE prompt "use the level sync function" (row 2070) shown while in a party. Row ids only, no text. A flag only:
/// nothing is excluded in the plugin. Bounded: at most 64 events.
/// </summary>
internal sealed class SyncWindow
{
    public const uint PromptRow = 2070, SyncedRow = 618, UnsyncedRow = 619;
    public const long PromptWindowMs = 60_000;
    private const int Capacity = 64;
    private enum Event : byte { Prompt, Synced, Unsynced }
    private readonly List<(long At, Event Kind)> events = [];

    public static bool IsSyncRow(uint row) => row is PromptRow or SyncedRow or UnsyncedRow;

    private uint zone;

    public void Reset() { events.Clear(); zone = 0; }

    /// <summary>A zone change ends every window (job 2345S).</summary>
    public void Zone(uint territory)
    {
        if (territory != zone) { events.Clear(); zone = territory; }
    }

    /// <summary>A LogMessage row at a wall-clock time. The prompt only counts while in a party.</summary>
    public void Note(uint row, long atMs, bool inParty)
    {
        Event kind;
        if (row == PromptRow) { if (!inParty) return; kind = Event.Prompt; }
        else if (row == SyncedRow) kind = Event.Synced;
        else if (row == UnsyncedRow) kind = Event.Unsynced;
        else return;
        events.Add((atMs, kind));
        if (events.Count > Capacity) events.RemoveAt(0);
    }

    /// <summary>
    /// 1 when the kill at <paramref name="atMs"/> is inside a sync window. <paramref name="liveSynced"/> is the sampled level sync state.
    /// In Eureka (<paramref name="inEureka"/>) the live state is ignored: it reads true all the time there because it reports the zone's own
    /// job level sync, not the FATE sync (job 0022L-2). Rows 618 and 619 and the 2070 prompt window decide, so kind 13 and kind 25 agree.
    /// </summary>
    public byte At(long atMs, bool? liveSynced, bool inEureka = false)
    {
        if (inEureka) liveSynced = null;
        if (liveSynced == true) return 1;
        // A live state that reads not synced outranks row 618: a missed row 619 must not leave every later kill flagged (job 2345S).
        var rowSync = liveSynced != false;
        var synced = false;
        foreach (var (at, kind) in events)
        {
            if (at > atMs) continue;
            if (kind == Event.Prompt && atMs - at <= PromptWindowMs) return 1;
            if (kind == Event.Synced) synced = true;
            else if (kind == Event.Unsynced) synced = false;
        }
        return rowSync && synced ? (byte)1 : (byte)0;
    }

    // No observed prompt does not rule out a filtered one.
    public byte? FieldAt(long atMs, bool? liveSynced) => At(atMs, liveSynced) == 1 ? (byte)1 : null;
}
