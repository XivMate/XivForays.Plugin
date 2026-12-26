#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Which enemy kinds (enemy name id) have a known Occult Libra weakness: the list shipped with the plugin, plus every
/// weakness status seen on an enemy, whoever cast it, kept in the settings. Name ids and elements only.
/// </summary>
internal sealed class WeaknessBook
{
    public const string Resource = "weakness-known.csv";
    private static readonly (byte Bit, string Name)[] Elements = [(1, "fire"), (2, "ice"), (4, "lightning"), (8, "wind")];

    private readonly Dictionary<uint, byte> shipped;
    private readonly Dictionary<uint, byte> seen;
    private readonly Action? save;

    /// <param name="seen">What has been seen on this PC, a part of the settings.</param>
    /// <param name="save">Saves the settings.</param>
    public WeaknessBook(IEnumerable<string> shippedLines, Dictionary<uint, byte> seen, Action? save = null)
    {
        shipped = Read(shippedLines);
        this.seen = seen;
        this.save = save;
    }

    public static IEnumerable<string> ShippedLines()
    {
        using var stream = typeof(WeaknessBook).Assembly.GetManifestResourceStream(Resource);
        if (stream == null)
            yield break;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        foreach (var line in Encoding.UTF8.GetString(copy.ToArray()).Split('\n'))
            yield return line.Trim();
    }

    /// <summary>"14505,lightning" or "14717,fire+wind"; any other line is left out.</summary>
    private static Dictionary<uint, byte> Read(IEnumerable<string> lines)
    {
        var read = new Dictionary<uint, byte>();
        foreach (var line in lines)
        {
            var parts = line.Split(',');
            if (parts.Length != 2 || !uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0)
                continue;
            byte bits = 0;
            foreach (var word in parts[1].Trim().Split('+'))
                bits |= Elements.FirstOrDefault(e => e.Name == word).Bit;
            if (bits != 0)
                read[id] = (byte)(read.GetValueOrDefault(id) | bits);
        }

        return read;
    }

    /// <summary>Bits 1 fire, 2 ice, 4 lightning, 8 wind; 0 is not known.</summary>
    public byte Known(uint nameId) => (byte)(shipped.GetValueOrDefault(nameId) | seen.GetValueOrDefault(nameId));

    /// <summary>A weakness read from an enemy's statuses. The settings are saved only when it says something new.</summary>
    public void Note(uint nameId, byte bits)
    {
        if (nameId == 0 || (bits & ~Known(nameId)) == 0)
            return;
        seen[nameId] = (byte)(seen.GetValueOrDefault(nameId) | bits);
        try
        {
            save?.Invoke();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Kept for this session; the next save writes it.
        }
    }

    /// <summary>What goes over a live enemy: the "missing" sign, the element bits, or nothing (false, 0).</summary>
    public (bool Missing, byte Show) SignOf(uint nameId, bool foe, bool missingOn, bool knownOn)
    {
        if (!foe || nameId == 0)
            return (false, 0);
        var bits = Known(nameId);
        return (missingOn && bits == 0, knownOn ? bits : (byte)0);
    }
}
#endif
