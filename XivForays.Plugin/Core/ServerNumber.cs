using System;
using System.Buffers.Binary;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The number of the game server a visit runs on, from the 16 bytes in front of an action message. Two visits with different
/// numbers are different instances. The same number is no proof of the same one: a server runs many, one after another.
/// Used on the game's thread only.
/// </summary>
internal static class ServerNumber
{
    public const int HeaderBytes = 16;
    private const ushort Message = 0x14;
    private const long DayMs = 86_400_000;

    private static (Guid Visit, ushort Number, bool Twice) read;

    /// <summary>The bytes in front lie in the same memory page as the place itself, so they can be read whatever was handed in.</summary>
    public static bool InSamePage(nuint place) => (place & 0xFFF) >= HeaderBytes;

    public static bool Wanted(Guid visit) => read.Visit != visit || !read.Twice;

    /// <summary>
    /// The game also makes action hits of its own, with something else in front. So the kind and the time have to fit, and two
    /// messages have to agree. After a game update that moves the header the number is missing, not wrong.
    /// </summary>
    public static void Note(Guid visit, ReadOnlySpan<byte> header, long unixMs)
    {
        if (header.Length < HeaderBytes || BinaryPrimitives.ReadUInt16LittleEndian(header) != Message ||
            Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(header[12..]) * 1000L - unixMs) > DayMs)
            return;
        var number = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
        if (number != 0)
            read = (visit, number, read.Visit == visit && read.Number == number);
    }

    public static ushort? For(Guid visit) => Wanted(visit) ? null : read.Number;
}
