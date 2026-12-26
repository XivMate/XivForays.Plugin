using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal readonly record struct ChestPlace(uint Territory, uint Map, ushort Number, float X, float Z);

/// <summary>
/// Kind 42: the player stayed <see cref="DwellMs"/> within <see cref="NearYalms"/> of a known chest place and no chest was
/// there all along. Once per place and visit. The record names the place by number and holds no position of the player.
/// </summary>
internal sealed class ChestPlaceNotes(bool on, IReadOnlyList<ChestPlace> places)
{
    public const float NearYalms = 30f, LeftYalms = 45f, ChestYalms = 6f;
    public const long DwellMs = 3000, GapMs = 2000;
    private readonly Dictionary<int, Pass> passes = new();
    private readonly HashSet<int> noted = new();
    private Guid visit;

    public static IReadOnlyList<ChestPlace> Shipped()
    {
        using var stream = typeof(ChestPlaceNotes).Assembly.GetManifestResourceStream("occult-chest-places.csv");
        if (stream == null)
            return [];
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var list = new List<ChestPlace>();
        var culture = CultureInfo.InvariantCulture;
        foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var cell = line.Trim().Split(',');
            if (cell.Length == 5 && uint.TryParse(cell[0], NumberStyles.None, culture, out var territory))
                list.Add(new(territory, uint.Parse(cell[1], culture), ushort.Parse(cell[2], culture),
                    float.Parse(cell[3], culture), float.Parse(cell[4], culture)));
        }

        return list;
    }

    /// <param name="chests">Where the coffers in view are.</param>
    public void See(Observation context, Vector3 player, IReadOnlyList<Vector3> chests, Action<Observation> record)
    {
        if (!on)
            return;
        if (visit != context.VisitId)
        {
            visit = context.VisitId;
            passes.Clear();
            noted.Clear();
        }

        var now = context.ObservedAtMs;
        for (var i = 0; i < places.Count; i++)
        {
            var place = places[i];
            if (place.Territory != context.TerritoryId || place.Map != context.MapId || noted.Contains(i))
                continue;
            var distance = Flat(player.X, player.Z, place);
            if (distance > LeftYalms)
            {
                passes.Remove(i);
                continue;
            }

            var chest = false;
            for (var c = 0; c < chests.Count && !chest; c++)
                chest = Flat(chests[c].X, chests[c].Z, place) <= ChestYalms;
            var known = passes.TryGetValue(i, out var pass);
            // A chest seen on this approach: nothing to say until the player has left the place.
            if (chest || known && pass.Chest)
            {
                passes[i] = new Pass(0, 0, true);
                continue;
            }

            if (distance > NearYalms)
            {
                passes.Remove(i);
                continue;
            }

            if (!known || now - pass.LastMs > GapMs)
            {
                passes[i] = new Pass(now, now, false);
                continue;
            }

            if (now - pass.SinceMs < DwellMs)
            {
                passes[i] = pass with { LastMs = now };
                continue;
            }

            noted.Add(i);
            passes.Remove(i);
            record(context with { Kind = ObservationKind.ChestPlaceEmpty, ChestPlace = place.Number });
        }
    }

    private static float Flat(float x, float z, ChestPlace place) => Vector2.Distance(new(x, z), new(place.X, place.Z));

    private readonly record struct Pass(long SinceMs, long LastMs, bool Chest);
}
