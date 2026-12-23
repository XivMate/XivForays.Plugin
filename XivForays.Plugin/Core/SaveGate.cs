namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Track edits until release, close or the end of a checklist frame.</summary>
internal sealed class SaveGate
{
    // The frame callback can skip the checklist lock when idle. The caller serializes Mark and Take.
    private volatile bool dirty;
    public bool Dirty => dirty;

    public void Mark() => dirty = true;

    public bool FinishEdit(bool dragged, bool released, bool immediate)
    {
        if (dragged || immediate)
            Mark();
        return (released || immediate) && Take();
    }

    public bool Take()
    {
        var save = dirty;
        dirty = false;
        return save;
    }
}
