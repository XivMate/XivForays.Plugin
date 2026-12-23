namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Tells the owner of a history once that a Record in toggle moved since it last looked. The settings window's frame looks
/// right after the click and every tick looks again, so what was seen before an untick is forgotten at the untick and
/// what is recorded after a retick is kept.
/// </summary>
internal sealed class RecordingWatch
{
    private int? seen;

    public bool Moved(int version)
    {
        var moved = seen.HasValue && seen != version;
        seen = version;
        return moved;
    }
}
