using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// What the settings file of this PC holds to know a character again: a random salt and one salted hash for each character, in
/// the order first seen. Nothing of this is sent, logged or shown. Only the place in the list (1, 2, 3...) leaves.
/// </summary>
public sealed class CharacterBook
{
    /// <summary>A random number made with the salt, to tell two lists apart: another PC under the same key, or a lost file.</summary>
    public int Numbering { get; set; }

    public string Salt { get; set; } = "";

    public List<string> Marks { get; set; } = new();

    /// <summary>The number of this character, a new one at its first sight. Null when the game gives no id.</summary>
    public int? Number(ulong contentId, out bool added)
    {
        added = false;
        if (contentId == 0)
            return null;
        if (Salt.Length == 0)
        {
            Salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            Numbering = RandomNumberGenerator.GetInt32(1, 1_000_000);
            Marks.Clear();
        }
        var salt = Convert.FromHexString(Salt);
        var input = new byte[salt.Length + 8];
        salt.CopyTo(input, 0);
        BinaryPrimitives.WriteUInt64LittleEndian(input.AsSpan(salt.Length), contentId);
        var mark = Convert.ToHexString(SHA256.HashData(input));
        var index = Marks.IndexOf(mark);
        if (index < 0)
        {
            index = Marks.Count;
            Marks.Add(mark);
            added = true;
        }
        return index + 1;
    }
}

/// <summary>Puts the number on the first kind 14 of a visit that can have it, and again if the character changes within it.</summary>
internal sealed class CharacterStamp
{
    private (Guid Visit, int Number) told;

    public void Reset() => told = default;

    public Observation Apply(Observation beat, CharacterBook book, ulong contentId, Action save)
    {
        var number = book.Number(contentId, out var added);
        if (added)
            save();
        if (number is not { } n || told == (beat.VisitId, n))
            return beat;
        told = (beat.VisitId, n);
        return beat with { CharacterNumber = n, CharacterNumbering = book.Numbering };
    }
}
