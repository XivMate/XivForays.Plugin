#if XIVFORAYS_ROUTE
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>One drops-&lt;zone&gt;.json of the maintainer's PC (docs/DROP_ROLLS.md): the loot rolls of everybody, and the target.</summary>
internal sealed record DropRollsFile(uint Territory, long ThroughMs, IReadOnlyDictionary<uint, (int Rolls, int Target)> Enemies,
    IReadOnlySet<ulong> Settled)
{
    public const int MaxBytes = 4 * 1024 * 1024;

    /// <summary>Null for anything that is not a whole, sound file of this zone.</summary>
    public static DropRollsFile? Read(byte[] bytes, uint territory)
    {
        try
        {
            using var json = JsonDocument.Parse(bytes);
            var root = json.RootElement;
            if (root.GetProperty("schema").GetInt32() != 1 || root.GetProperty("territoryId").GetUInt32() != territory)
                return null;
            var enemies = new Dictionary<uint, (int, int)>();
            foreach (var row in root.GetProperty("enemies").EnumerateArray())
            {
                var (rolls, target) = (row.GetProperty("rolls").GetInt32(), row.GetProperty("target").GetInt32());
                if (rolls < 0 || target < 0)
                    return null;
                enemies[row.GetProperty("bnpcId").GetUInt32()] = (rolls, target);
            }

            var settled = new HashSet<ulong>();
            foreach (var id in root.GetProperty("settled").EnumerateArray())
                settled.Add(ulong.Parse(id.GetString()!, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
            return new DropRollsFile(territory, root.GetProperty("through").GetInt64(), enemies, settled);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The first 16 hex digits of an enemy's track id, as tools/coverage/drop_rolls.py writes them.</summary>
    public static ulong IdOf(Guid track) =>
        ulong.Parse(track.ToString("N").AsSpan(0, 16), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
}

/// <summary>
/// "212/300" per enemy, or that it is full: the file's count plus this player's roll for each own and party kill the file does not
/// hold yet. A kill has the id its uploaded record carries, so it leaves this list as soon as the file has settled it,
/// counted or not. Main thread.
/// </summary>
internal sealed class DropRolls
{
    /// <summary>An older file shows nothing.</summary>
    public const long MaxAgeMs = 60 * 60_000;

    /// <summary>A kill the file still doesn't know this long after it happened was never sent, so it doesn't count.</summary>
    public const long LateMs = 15 * 60_000;

    private readonly Dictionary<ulong, (uint Enemy, long AtMs)> own = new();
    private readonly List<ulong> gone = new();
    private readonly Dictionary<uint, string> texts = new();
    private readonly HashSet<uint> full = new();
    private DropRollsFile? file;
    private bool changed;
    private bool usable;

    /// <summary>The newest file of the zone the player is in, or null.</summary>
    public void Use(DropRollsFile? next)
    {
        if (ReferenceEquals(next, file))
            return;
        file = next;
        changed = true;
    }

    public void Own(Guid track, uint enemy, long atMs)
    {
        if (enemy != 0 && own.TryAdd(DropRollsFile.IdOf(track), (enemy, atMs)))
            changed = true;
    }

    /// <summary>On the overlay's tick: rebuilds the texts when the file, an own kill or the file's age changed something.</summary>
    public void Refresh(long nowMs, bool on)
    {
        gone.Clear();
        foreach (var (id, kill) in own)
            if (file != null && (file.Settled.Contains(id) || file.ThroughMs - kill.AtMs > LateMs) || nowMs - kill.AtMs > MaxAgeMs + LateMs)
                gone.Add(id);
        foreach (var id in gone)
            own.Remove(id);
        var nowUsable = on && file != null && Signs.Counted(file.Territory) && Fresh(file, nowMs);
        if (!changed && gone.Count == 0 && nowUsable == usable)
            return;
        changed = false;
        usable = nowUsable;
        texts.Clear();
        full.Clear();
        if (!usable)
            return;
        var extra = new Dictionary<uint, int>();
        foreach (var kill in own.Values)
            extra[kill.Enemy] = extra.GetValueOrDefault(kill.Enemy) + 1;
        foreach (var (enemy, (rolls, target)) in file!.Enemies)
            if (rolls + extra.GetValueOrDefault(enemy) is var sum && sum < target)
                texts[enemy] = string.Create(CultureInfo.InvariantCulture, $"{sum}/{target}");
            else
                full.Add(enemy);
    }

    private static bool Fresh(DropRollsFile file, long nowMs) => nowMs - file.ThroughMs is >= -LateMs and <= MaxAgeMs;

    /// <summary>"212/300", or "" when it is enough or nothing sure can be said.</summary>
    public string Text(uint enemy) => texts.GetValueOrDefault(enemy, "");

    /// <summary>A fresh count has this enemy and it is enough. Never true without a count or with an old one.</summary>
    public bool Full(uint enemy) => full.Contains(enemy);

    /// <summary>The line under the switch in the settings.</summary>
    public string Age(long nowMs, uint territory)
    {
        if (territory == 0 || CoverageFeed.ZoneName(territory) == null)
            return "In a zone, this says how old the count is.";
        if (file == null || file.Territory != territory || !Signs.Counted(territory))
            return "No count for this zone.";
        var at = DateTimeOffset.FromUnixTimeMilliseconds(file.ThroughMs).ToLocalTime().ToString("HH:mm, d MMM", CultureInfo.InvariantCulture);
        var minutes = Math.Max(0, nowMs - file.ThroughMs) / 60_000;
        var age = minutes < 1 ? "just now" : minutes < 120 ? $"{minutes} min ago" : $"{minutes / 60} hours ago";
        return Fresh(file, nowMs) ? $"Counted up to {at} ({age}). Your kills since then are added."
            : $"The count is too old, so none is shown: {at} ({age}).";
    }
}
#endif
