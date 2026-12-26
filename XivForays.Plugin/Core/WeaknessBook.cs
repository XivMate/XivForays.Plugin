#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Which enemies (base id: one for each knowledge level of a name) have a known Occult Libra weakness: the list shipped
/// with the plugin, plus every weakness status seen on an enemy, whoever cast it, kept in the settings. Base ids and
/// elements only, with the name id of each. What one level showed is not known of another level of the same name: there
/// it is only probable (<see cref="Elsewhere"/>).
/// </summary>
internal sealed class WeaknessBook
{
    public const string Resource = "weakness-known.csv";
    private static readonly (byte Bit, string Name)[] Elements = [(1, "fire"), (2, "ice"), (4, "lightning"), (8, "wind")];

    private readonly Dictionary<uint, byte> shipped;
    private readonly Dictionary<uint, byte> seen;
    private readonly Action? save;
    private readonly Dictionary<uint, uint> seenNames;
    private readonly IReadOnlyDictionary<uint, byte> byName;

    /// <summary>The enemies known or seen, by name id.</summary>
    private readonly Dictionary<uint, HashSet<uint>> levels = new();

    /// <summary>Two sources that disagree: nothing is probable.</summary>
    public const int Disagree = HudRules.Disagree;

    /// <param name="seen">What has been seen on this PC, a part of the settings.</param>
    /// <param name="save">Saves the settings.</param>
    /// <param name="seenNames">The name id of each enemy in <paramref name="seen"/>, a part of the settings too.</param>
    /// <param name="byName">Notes of older versions, by name id: which level is not known, so only ever probable.</param>
    public WeaknessBook(IEnumerable<string> shippedLines, Dictionary<uint, byte> seen, Action? save = null,
        Dictionary<uint, uint>? seenNames = null, IReadOnlyDictionary<uint, byte>? byName = null)
    {
        var names = new Dictionary<uint, uint>();
        shipped = Read(shippedLines, names);
        this.seen = seen;
        this.save = save;
        this.seenNames = seenNames ?? new();
        this.byName = byName ?? new Dictionary<uint, byte>();
        foreach (var (enemy, name) in names.Concat(this.seenNames))
            Level(name, enemy);
    }

    private void Level(uint nameId, uint enemyId)
    {
        if (nameId == 0)
            return;
        if (!levels.TryGetValue(nameId, out var ids))
            levels[nameId] = ids = new();
        ids.Add(enemyId);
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

    /// <summary>"19425,lightning,14505" or "19809,lightning+wind,14783" (the name id); any other line is left out.</summary>
    private static Dictionary<uint, byte> Read(IEnumerable<string> lines, Dictionary<uint, uint> names)
    {
        var read = new Dictionary<uint, byte>();
        foreach (var line in lines)
        {
            var parts = line.Split(',');
            if (parts.Length is not (2 or 3) || !uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0)
                continue;
            byte bits = 0;
            foreach (var word in parts[1].Trim().Split('+'))
                bits |= Elements.FirstOrDefault(e => e.Name == word).Bit;
            if (bits == 0)
                continue;
            read[id] = (byte)(read.GetValueOrDefault(id) | bits);
            if (parts.Length == 3 && uint.TryParse(parts[2].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var name))
                names[id] = name;
        }

        return read;
    }

    /// <summary>Bits 1 fire, 2 ice, 4 lightning, 8 wind; 0 is not known.</summary>
    public byte Known(uint enemyId) => (byte)(shipped.GetValueOrDefault(enemyId) | seen.GetValueOrDefault(enemyId));

    /// <summary>What the other enemies of a name showed: 0 nothing, the bits when they agree, else <see cref="Disagree"/>.</summary>
    public int Elsewhere(uint nameId, uint enemyId)
    {
        if (nameId == 0)
            return 0;
        var found = (int)byName.GetValueOrDefault(nameId);
        if (levels.TryGetValue(nameId, out var ids))
            foreach (var id in ids)
                if (id != enemyId)
                    found = HudRules.Agree(found, Known(id));
        return found;
    }

    /// <summary>A weakness read from an enemy's statuses. The settings are saved only when it says something new.</summary>
    public void Note(uint enemyId, byte bits, uint nameId = 0)
    {
        if (enemyId == 0 || (bits & ~Known(enemyId)) == 0)
            return;
        seen[enemyId] = (byte)(seen.GetValueOrDefault(enemyId) | bits);
        if (nameId != 0)
            seenNames[enemyId] = nameId;
        Level(nameId, enemyId);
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
    public (bool Missing, byte Show) SignOf(uint enemyId, bool foe, bool missingOn, bool knownOn)
    {
        if (!foe || enemyId == 0)
            return (false, 0);
        var bits = Known(enemyId);
        return (missingOn && bits == 0, knownOn ? bits : (byte)0);
    }
}
#endif
