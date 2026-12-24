using System;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// One number for the own party, the same on every member's PC, so that the records of two players in one party can be
/// matched. It is made from the number the game gives the party, the number of members and the server's day (UTC), and from
/// nothing about the player: no member, name, world or join moment is read for it. The raw party number is not sent. Around
/// midnight UTC one party can have two numbers (docs/DATA_DICTIONARY.md).
/// </summary>
internal static class PartyKey
{
    private const int Max = 8;
    // Any JSON reader keeps a whole number of this size exactly.
    private const ulong Mask = (1UL << 53) - 1;

    /// <summary>Null when solo or when the game gives no party number.</summary>
    public static long? Of(long partyId, int members, long unixSeconds)
    {
        if (partyId == 0 || members is < 2 or > Max)
            return null;
        Span<byte> input = stackalloc byte[32];
        "party id v1"u8.CopyTo(input);
        BinaryPrimitives.WriteInt64LittleEndian(input[12..], unixSeconds / 86_400);
        BinaryPrimitives.WriteInt64LittleEndian(input[20..], partyId);
        BinaryPrimitives.WriteInt32LittleEndian(input[28..], members);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(input, hash);
        return (long)(BinaryPrimitives.ReadUInt64LittleEndian(hash) & Mask);
    }
}
