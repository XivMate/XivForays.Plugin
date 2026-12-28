using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Whether a build sends what it reads about the other party members: each one's job, level and distance at a kill
/// (partyNear), each one's damage on the defeated enemy (partyDamage) and whether each has a tank stance on (the seventh
/// column of a group row). This is the one switch; every record passes <see cref="Apply"/> before it is queued.
/// </summary>
internal static class PartyFields
{
#if XIVFORAYS_ROUTE || XIVFORAYS_DEV
    public static readonly bool Send = true;
#else
    public static readonly bool Send = false; // Friends: not until the owner says so.
#endif

    private const int RowWithoutStance = 6;

    public static Observation Apply(Observation record, bool send)
    {
        if (send)
            return record;
        var situation = record.Situation;
        if (situation != null && situation.Group.Any(row => row.Length > RowWithoutStance))
            situation = situation with { Group = situation.Group.Select(row => row.Take(RowWithoutStance).ToArray()).ToArray() };
        return record with { PartyNear = null, PartyDamage = null, Situation = situation };
    }
}
