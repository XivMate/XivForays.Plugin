#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Occult Libra (capture revision 90): the weakness an enemy carries, read from its status list, noted once per visit for
/// each enemy type, knowledge level and element. Who cast it is never read.
/// </summary>
internal sealed class WeaknessNotes
{
    private readonly HashSet<(uint GameId, byte Level, int Element)> noted = new();

    /// <summary>The game's statuses 5322 to 5325: fire 1, ice 2, lightning 4, wind 8. Any other status is 0.</summary>
    internal static byte Bit(uint statusId) => statusId is >= 5322 and <= 5325 ? (byte)(1 << (int)(statusId - 5322)) : (byte)0;

    /// <summary>All the bits the enemy carries when one of them is new in this visit, else null.</summary>
    internal byte? Note(uint gameId, byte level, byte carried)
    {
        var fresh = false;
        for (var bit = 1; bit <= 8; bit <<= 1)
            if ((carried & bit) != 0)
                fresh |= noted.Add((gameId, level, bit));
        return fresh ? carried : null;
    }

    internal void Clear() => noted.Clear();
}
#endif
