using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

// Collector overlay (0.0.0.16): the public per-zone coverage file (https://beta.xivforays.com/live/coverage-<zone>.json)
// as an immutable snapshot. Dependency-free so the status mapping and validation can be unit tested.

/// <summary>What the overlay says about one spawn point, from the coverage row (spawn, rank, exactBy).</summary>
internal enum CoverageStatus : byte
{
    /// <summary>A combination the overlay does not know. Never guessed into Confirmed.</summary>
    Unknown = 0,

    /// <summary>A known place: rank Confirmed (a plugin player saw it spawn, or an event's enemy stood there while the
    /// event was waiting), or a place worked out from where its enemy idles (<see cref="CoveragePoint.WorkedOut"/>).</summary>
    Confirmed = 1,

    /// <summary>spawn exact, rank Seen nearby (exactBy act-nearby): exact point, the plugin only saw it nearby.</summary>
    ToConfirm = 2,

    /// <summary>spawn approximate: the plugin saw it only walking past, so the position is approximate.</summary>
    WalkPast = 3,

    /// <summary>spawn unseen: an exact point the plugin never saw.</summary>
    NeverSeen = 4
}

/// <summary>Extra row ranks that qualify a status. They are never a confirmation.</summary>
[Flags]
internal enum CoverageQualifier : byte
{
    None = 0,
    Fate = 1,
    Doubtful = 2,
    NotReal = 4
}

/// <summary>One spawn point (one coverage row) of the current zone.</summary>
internal sealed class CoveragePoint
{
    public required string Key { get; init; }
    public uint BnpcId { get; init; }

    /// <summary>0 when the row has no layout id (common for points the plugin never saw).</summary>
    public uint LayoutId { get; init; }

    public float X { get; init; }
    public float Y { get; init; }
    public float Z { get; init; }
    public bool HasPosition { get; init; } = true;
    public bool Area { get; init; }
    public float? AreaSize { get; init; }
    public bool CanGuide => HasPosition && !Area;

    /// <summary>
    /// The level a player knows (see <see cref="PlayerLevel"/>), from the file. 0: the enemy has none. Null: nobody has
    /// recorded it, or the file is an older one that does not say.
    /// </summary>
    public byte? Level { get; init; }

    /// <summary>False when the row's height comes from a home position (unreliable): list only, no marker or ring.</summary>
    public bool HeightKnown { get; init; }

    public CoverageStatus Status { get; init; }

    /// <summary>
    /// From the file's "workedOut" list: nobody has seen this spawn, its position was worked out from where the enemy idles.
    /// Nothing is missing here, but it is never a confirmation: a real spawn recorded here goes first.
    /// </summary>
    public bool WorkedOut { get; init; }

    /// <summary>The row's "mayBeWrong": a place only old logs have, and the server doubts it. The server decides.</summary>
    public bool MayBeWrong { get; init; }

    public CoverageQualifier Qualifier { get; init; }

    /// <summary>From the file's "events" list: it belongs to a FATE, a skirmish or a critical engagement.</summary>
    public bool Event { get; init; }

    /// <summary>The spawn point is known but a photo pose is still wanted (status partial / needs-pose).</summary>
    public bool PhotoNeeded { get; init; }

    /// <summary>English display text of when the enemy can be up ("any time", "night", "weather Snow" ...).</summary>
    public string Condition { get; init; } = "";

    /// <summary>The enemy name from the file's enemy table (game data), or "" when absent.</summary>
    public string Name { get; init; } = "";

    /// <summary>Still needs a spawn confirmation: everything but Confirmed (Duplicate rows are not loaded).</summary>
    public bool Needed => Status != CoverageStatus.Confirmed;
}

/// <summary>A validated coverage file of one zone. Never changed after it is built.</summary>
internal sealed class CoverageSnapshot
{
    private static readonly CoveragePoint[] NoPoints = [];

    public CoverageSnapshot(uint territory, string dataThrough, IReadOnlyList<CoveragePoint> points,
        IReadOnlyDictionary<uint, byte>? levels = null, IReadOnlySet<uint>? notShown = null,
        IReadOnlyDictionary<uint, RespawnEstimate>? backAfter = null)
    {
        this.backAfter = backAfter ?? new Dictionary<uint, RespawnEstimate>();
        this.levels = levels ?? new Dictionary<uint, byte>();
        this.notShown = notShown ?? new HashSet<uint>();
        Territory = territory;
        DataThrough = dataThrough;
        Points = points;
        var byLayout = new Dictionary<uint, List<CoveragePoint>>();
        var byBnpc = new Dictionary<uint, List<CoveragePoint>>();
        var byKey = new Dictionary<string, CoveragePoint>(StringComparer.Ordinal);
        var unplaced = new List<CoveragePoint>();
        var events = new HashSet<uint>();
        var ordinary = new HashSet<uint>();
        foreach (var point in points)
        {
            byKey[point.Key] = point;
            (point.Event ? events : ordinary).Add(point.BnpcId);
            if (!point.Event)
                whens[point.BnpcId] = whens.TryGetValue(point.BnpcId, out var other) && other != point.Condition ? "" : point.Condition;
            knowsWhen |= point.Condition.StartsWith("night", StringComparison.Ordinal) || point.Condition.StartsWith("weather ", StringComparison.Ordinal);
            if (!point.HasPosition)
                unplaced.Add(point);
            if (!point.CanGuide)
                continue;
            if (point.LayoutId != 0)
                Add(byLayout, point.LayoutId, point);
            Add(byBnpc, point.BnpcId, point);
        }

        ByLayout = Freeze(byLayout);
        ByBnpc = Freeze(byBnpc);
        ByKey = byKey;
        Unplaced = unplaced;
        events.ExceptWith(ordinary);
        eventOnly = events;
    }

    private readonly HashSet<uint> eventOnly;
    private readonly Dictionary<uint, string> whens = new();
    private readonly bool knowsWhen;
    private readonly IReadOnlyDictionary<uint, RespawnEstimate> backAfter;
    private readonly IReadOnlyDictionary<uint, byte> levels;
    private readonly IReadOnlySet<uint> notShown;

    /// <summary>The file carries the levels a player knows. An older file does not: then nothing may be called missing.</summary>
    public bool HasLevels => levels.Count > 0;

    /// <summary>The level of an enemy by the file: 0 when it has none, null when nobody has recorded it.</summary>
    public byte? LevelOf(uint bnpcId) => levels.TryGetValue(bnpcId, out var level) ? level : null;

    /// <summary>No enemy of a place: it walks with a player, or it is a training dummy. It gets no mark anywhere.</summary>
    public bool NotShown(uint bnpcId) => notShown.Contains(bnpcId);

    /// <summary>The file lists this enemy in events and nowhere else.</summary>
    public bool OnlyInEvents(uint bnpcId) => bnpcId != 0 && eventOnly.Contains(bnpcId);

    /// <summary>
    /// When an enemy can be up: by its place, else by all its places outside events when they agree, else "" (not known). A
    /// file of the Horns made before 24 December 2026 calls every enemy "any time", the night ones too: that counts as not known.
    /// </summary>
    public string WhenOf(uint bnpcId, CoveragePoint? point = null)
    {
        var when = point?.Condition ?? whens.GetValueOrDefault(bnpcId, "");
        return when == "any time" && !knowsWhen && ForayZones.IsOccultCrescent(Territory) ? "" : when;
    }

    /// <summary>The file's own respawn time of an enemy. It goes before the times built in here. Null when it says nothing.</summary>
    public RespawnEstimate? BackAfter(uint bnpcId) => backAfter.TryGetValue(bnpcId, out var time) ? time : null;

    public uint Territory { get; }

    /// <summary>The file's dataThrough (hour-rounded, newest input across zones), shown as is.</summary>
    public string DataThrough { get; }

    public IReadOnlyList<CoveragePoint> Points { get; }
    public IReadOnlyList<CoveragePoint> Unplaced { get; }
    public IReadOnlyDictionary<uint, CoveragePoint[]> ByLayout { get; }
    public IReadOnlyDictionary<uint, CoveragePoint[]> ByBnpc { get; }
    public IReadOnlyDictionary<string, CoveragePoint> ByKey { get; }

    public CoveragePoint[] WithLayout(uint layoutId) =>
        layoutId != 0 && ByLayout.TryGetValue(layoutId, out var rows) ? rows : NoPoints;

    public CoveragePoint[] WithBnpc(uint bnpcId) => ByBnpc.TryGetValue(bnpcId, out var rows) ? rows : NoPoints;

    private static void Add(Dictionary<uint, List<CoveragePoint>> index, uint id, CoveragePoint point)
    {
        if (!index.TryGetValue(id, out var list))
            index[id] = list = new List<CoveragePoint>(1);
        list.Add(point);
    }

    private static Dictionary<uint, CoveragePoint[]> Freeze(Dictionary<uint, List<CoveragePoint>> index)
    {
        var result = new Dictionary<uint, CoveragePoint[]>(index.Count);
        foreach (var (id, list) in index)
            result[id] = list.ToArray();
        return result;
    }
}

/// <summary>The status mapping of a coverage row (docs/WHAT_WE_COLLECT.md, collector overlay).</summary>
internal static class CoverageStatusMap
{
    /// <summary>
    /// Maps a row's spawn / rank / exactBy. Returns false for Duplicate rows (hidden). FATE, Doubtful and Not real are
    /// qualifiers, not extra confirmations; an unknown combination is <see cref="CoverageStatus.Unknown"/>.
    /// </summary>
    public static bool TryMap(string? spawn, string? rank, string? exactBy, out CoverageStatus status,
        out CoverageQualifier qualifier)
    {
        qualifier = rank switch
        {
            "FATE" => CoverageQualifier.Fate,
            "Doubtful" => CoverageQualifier.Doubtful,
            "Not real" => CoverageQualifier.NotReal,
            _ => CoverageQualifier.None
        };
        status = CoverageStatus.Unknown;
        if (rank == "Duplicate")
            return false;

        if (rank == "Confirmed")
        {
            // A Confirmed row is a known spawn by definition; anything but an exact spawn is not trusted. How it got
            // known (exactBy: plugin-spawn, event-start, a way a newer file may add) does not take that away.
            status = spawn == "exact" ? CoverageStatus.Confirmed : CoverageStatus.Unknown;
            return true;
        }

        status = (spawn, rank) switch
        {
            ("exact", "Seen nearby") => CoverageStatus.ToConfirm,
            ("approximate", _) => CoverageStatus.WalkPast,
            ("unseen", _) => CoverageStatus.NeverSeen,
            _ => CoverageStatus.Unknown
        };
        return true;
    }

    /// <summary>Default colours (ABGR for ImGui): teal, amber, sky blue, lavender, grey.</summary>
    public static uint Colour(CoverageStatus status) => status switch
    {
        CoverageStatus.Confirmed => 0xFFB0D64Du,
        CoverageStatus.ToConfirm => 0xFF66D1FFu,
        CoverageStatus.WalkPast => 0xFFFFB768u,
        CoverageStatus.NeverSeen => 0xFFFFA3C5u,
        _ => 0xFFB0B0B0u
    };

    public static string QualifierText(CoverageQualifier qualifier) => qualifier switch
    {
        CoverageQualifier.Fate => "FATE",
        CoverageQualifier.Doubtful => "Doubtful",
        CoverageQualifier.NotReal => "Not real",
        _ => ""
    };
}

/// <summary>Parses and validates a coverage file off the framework thread.</summary>
internal static class CoverageParser
{
    public const int MaxBytes = 8 * 1024 * 1024;
    public const int MaxRows = 20_000;
    public const int SchemaMajor = 1;

    /// <summary>
    /// Builds a snapshot, or returns null with a reason: too large, not JSON, an incompatible schema major, the wrong
    /// territory, a row without a key or with non-finite coordinates, a repeated key, too many rows.
    /// </summary>
    public static CoverageSnapshot? Parse(ReadOnlySpan<byte> json, uint expectedTerritory, out string error)
    {
        error = "";
        if (json.Length == 0 || json.Length > MaxBytes)
        {
            error = json.Length == 0 ? "empty" : "too large";
            return null;
        }

        try
        {
            var reader = new Utf8JsonReader(json);
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Fail("not an object", out error);
            if (!root.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.String ||
                !MajorIs(schema.GetString(), SchemaMajor))
                return Fail("schema", out error);
            if (!root.TryGetProperty("territoryId", out var territory) || territory.ValueKind != JsonValueKind.Number ||
                !territory.TryGetUInt32(out var territoryId) || territoryId != expectedTerritory)
                return Fail("wrong zone", out error);
            // The Occult Crescent can supply area rows separately. All arrays share the row limit and key set.
            var hasRows = root.TryGetProperty("rows", out var rows);
            JsonElement areas = default;
            if (ForayZones.IsOccultCrescent(territoryId))
                root.TryGetProperty("areas", out areas);
            var hasAreas = areas.ValueKind == JsonValueKind.Array;
            // Enemies of events stand in their own list, so that a version that does not know it shows none of them.
            var hasEvents = root.TryGetProperty("events", out var events) && events.ValueKind == JsonValueKind.Array;
            if ((!hasRows && !hasAreas) || (hasRows && rows.ValueKind != JsonValueKind.Array))
                return Fail("no rows", out error);
            var count = (hasRows ? rows.GetArrayLength() : 0) + (hasAreas ? areas.GetArrayLength() : 0) +
                        (hasEvents ? events.GetArrayLength() : 0);
            if (count > MaxRows)
                return Fail("too many rows", out error);

            var names = new Dictionary<uint, string>();
            var levels = new Dictionary<uint, byte>();
            var backAfter = new Dictionary<uint, RespawnEstimate>();
            if (root.TryGetProperty("enemies", out var enemies) && enemies.ValueKind == JsonValueKind.Array)
                foreach (var enemy in enemies.EnumerateArray())
                    if (enemy.ValueKind == JsonValueKind.Object && UInt(enemy, "bnpcId") is { } id)
                    {
                        if (Str(enemy, "name") is { } name)
                            names[id] = name.Length > 64 ? name[..64] : name;
                        if (LevelIn(enemy, territoryId) is { } level)
                            levels[id] = level;
                        // Seconds from its death. 0: not known, whatever the plugin has built in.
                        if (UInt(enemy, "backAfterSeconds") is <= 7200 and var seconds)
                            backAfter[id] = new RespawnEstimate((int)seconds, 1, seconds > 0)
                            {
                                About = enemy.TryGetProperty("backAfterAbout", out var about) && about.ValueKind == JsonValueKind.True
                            };
                    }

            var notShown = new HashSet<uint>();
            if (root.TryGetProperty("notShown", out var hidden) && hidden.ValueKind == JsonValueKind.Array)
                foreach (var value in hidden.EnumerateArray())
                    if (value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out var id))
                        notShown.Add(id);

            var workedOut = WorkedOutPlaces(root);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var points = new List<CoveragePoint>(count);
            foreach (var (row, fromAreas, fromEvents) in EnumerateRows(rows, areas, events))
            {
                if (row.ValueKind != JsonValueKind.Object || Str(row, "key") is not { Length: > 0 } key)
                    return Fail("row without key", out error);
                if (!keys.Add(key))
                    return Fail("repeated key", out error);
                var x = Num(row, "x");
                var y = Num(row, "y");
                var z = Num(row, "z");
                var areaSize = Num(row, "areaSize");
                var rank = Str(row, "rank");
                var area = fromAreas || row.TryGetProperty("area", out var flag) && flag.ValueKind == JsonValueKind.True;
                if (ForayZones.IsOccultCrescent(territoryId) && areaSize == 64 && rank == "Seen in ACT")
                    area = true;
                var unplaced = ForayZones.IsLiveCatalogueField(territoryId) && !area && Str(row, "spawn") == "unseen" &&
                               Missing(row, "x") && Missing(row, "y") && Missing(row, "z");
                if (!unplaced && (x == null || y == null || z == null))
                    return Fail("bad coordinates", out error);
                if (!CoverageStatusMap.TryMap(Str(row, "spawn"), rank, Str(row, "exactBy"), out var status,
                        out var qualifier))
                    continue; // Duplicate
                var bnpc = UInt(row, "bnpcId") ?? 0;
                if (notShown.Contains(bnpc))
                    continue;
                var rowStatus = Str(row, "status");
                // Only a row that is not known yet takes the worked-out position: a spawn that was seen goes first.
                var worked = false;
                if (!area && !unplaced && status != CoverageStatus.Confirmed && workedOut.TryGetValue(key, out var place) &&
                    place.BnpcId == bnpc)
                    (x, z, status, worked) = (place.X, place.Z, CoverageStatus.Confirmed, true);
                points.Add(new CoveragePoint
                {
                    Key = key,
                    BnpcId = bnpc,
                    LayoutId = UInt(row, "layoutId") ?? 0,
                    X = x ?? 0,
                    Y = y ?? 0,
                    Z = z ?? 0,
                    HasPosition = !unplaced,
                    Area = area,
                    AreaSize = areaSize,
                    HeightKnown = !area && !unplaced && HeightKnown(Str(row, "ySource")),
                    Status = area ? CoverageStatus.WalkPast : status,
                    WorkedOut = worked,
                    // A worked-out position replaces the old mark, so the doubt about that mark does not go with it.
                    MayBeWrong = !worked && row.TryGetProperty("mayBeWrong", out var doubt) && doubt.ValueKind == JsonValueKind.True,
                    Qualifier = qualifier,
                    Event = fromEvents,
                    PhotoNeeded = rowStatus is "partial" or "needs-pose",
                    Condition = Str(row, "condition") is { } condition ? (condition.Length > 80 ? condition[..80] : condition) : "",
                    Name = names.GetValueOrDefault(bnpc, ""),
                    Level = levels.TryGetValue(bnpc, out var known) ? known : null
                });
            }

            return new CoverageSnapshot(territoryId, Str(root, "dataThrough") ?? "", points, levels, notShown, backAfter);
        }
        catch (JsonException)
        {
            return Fail("not JSON", out error);
        }
    }

    // The root's "workedOut" list, by row key. An entry that is not whole is left out, the row then stays as it is.
    private static Dictionary<string, (uint BnpcId, float X, float Z)> WorkedOutPlaces(JsonElement root)
    {
        var places = new Dictionary<string, (uint, float, float)>(StringComparer.Ordinal);
        if (root.TryGetProperty("workedOut", out var list) && list.ValueKind == JsonValueKind.Array &&
            list.GetArrayLength() <= MaxRows)
            foreach (var entry in list.EnumerateArray())
                if (entry.ValueKind == JsonValueKind.Object && Str(entry, "key") is { Length: > 0 } key &&
                    UInt(entry, "bnpcId") is { } bnpc && Num(entry, "x") is { } x && Num(entry, "z") is { } z)
                    places[key] = (bnpc, x, z);
        return places;
    }

    // The file's own "level" is for older versions of the plugin and was the engine's combat level before: not read.
    private static byte? LevelIn(JsonElement enemy, uint territory)
    {
        if (ForayZones.IsBozja(territory))
            return Str(enemy, "rank") == "star" ? PlayerLevel.Star : UInt(enemy, "rank") is >= 1 and <= 5 and var rank ? (byte)rank : null;
        return UInt(enemy, ForayZones.IsOccultCrescent(territory) ? "knowledgeLevel" : "elementalLevel") is <= 99 and var level
            ? (byte)level : null;
    }

    private static IEnumerable<(JsonElement Row, bool Area, bool Event)> EnumerateRows(JsonElement rows, JsonElement areas,
        JsonElement events)
    {
        if (rows.ValueKind == JsonValueKind.Array)
            foreach (var row in rows.EnumerateArray())
                yield return (row, false, false);
        if (areas.ValueKind == JsonValueKind.Array)
            foreach (var area in areas.EnumerateArray())
                yield return (area, true, false);
        if (events.ValueKind == JsonValueKind.Array)
            foreach (var row in events.EnumerateArray())
                yield return (row, false, true);
    }

    /// <summary>Heights from ACT or a seen spawn are trusted; a home position height is not (exporter rule).</summary>
    public static bool HeightKnown(string? ySource) => ySource is "act" or "spawn position";

    private static CoverageSnapshot? Fail(string reason, out string error)
    {
        error = reason;
        return null;
    }

    private static bool MajorIs(string? version, int major)
    {
        if (string.IsNullOrEmpty(version))
            return false;
        var dot = version.IndexOf('.');
        var head = dot < 0 ? version : version[..dot];
        return int.TryParse(head, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value == major;
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static uint? UInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetUInt32(out var result) ? result : null;

    private static bool Missing(JsonElement row, string name) =>
        !row.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null;

    private static float? Num(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetDouble(out var number) || !double.IsFinite(number) || Math.Abs(number) > 100_000)
            return null;
        return (float)number;
    }
}
