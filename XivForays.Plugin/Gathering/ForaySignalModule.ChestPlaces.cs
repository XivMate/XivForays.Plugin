using System.Collections.Generic;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

internal sealed partial class ForaySignalModule
{
    private readonly ChestPlaceNotes chestPlaces = new(ExtraRecording.EmptyChestPlaces, ChestPlaceNotes.Shipped());
    private readonly List<Vector3> chestsInView = new();

    private void NoteEmptyChestPlaces(Observation context, Vector3 playerPosition, Dictionary<ulong, TreasureSample> inView)
    {
        if (!ExtraRecording.EmptyChestPlaces || !ForayZones.IsOccultCrescent(context.TerritoryId))
            return;
        chestsInView.Clear();
        foreach (var sample in inView.Values)
            if (sample.Kind == 1)
                chestsInView.Add(sample.Position);
        chestPlaces.See(context, playerPosition, chestsInView, observations.Record);
    }
}
