using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>When an enemy can be up. Hours are Eorzea hours, the first one included, the last one not. Both given: both must hold.</summary>
/// <param name="From">-1: no hours.</param>
/// <param name="WeatherIds">Rows of the game's Weather sheet, any of them. Empty: see <paramref name="WeatherNames"/>.</param>
/// <param name="WeatherNames">The same by English name (<see cref="ConditionCheck.Normalize"/>), as the coverage file has it.</param>
internal sealed record HudWhen(int From, int To, byte[] WeatherIds, string[] WeatherNames)
{
    public static readonly HudWhen AnyTime = new(-1, -1, [], []);

    public bool HasHours => From >= 0;
    public bool HasWeather => WeatherIds.Length + WeatherNames.Length > 0;
    public bool Always => !HasHours && !HasWeather;

    /// <summary>The hours run over midnight.</summary>
    public bool Night => HasHours && From > To;

    /// <summary>From the coverage file's condition text. Null: not known, or it hangs on a FATE.</summary>
    public static HudWhen? Parse(string condition, uint territory)
    {
        if (!SpawnCondition.TryParse(condition, out var parsed) || parsed.Fate)
            return null;
        if (parsed.AnyTime)
            return AnyTime;
        var (from, to) = parsed.Night switch
        {
            true => ForayZones.IsOccultCrescent(territory) ? (22, 4) : (18, 6),
            false => (6, 18),
            _ => (-1, -1)
        };
        foreach (var part in condition.Split(" + "))
            if (ConditionCheck.TryNightHours(part.Trim(), out var first, out var last))
                (from, to) = (first, last);
        return new HudWhen(from, to, [], parsed.Weathers?.Select(ConditionCheck.Normalize).ToArray() ?? []);
    }
}

/// <summary>Something that is asked for. A kind this version doesn't know has <see cref="HudSign.Asked"/> and its word.</summary>
internal sealed record HudKind(string Name, HudSign Sign, bool WhenDead, int Order, string Word, bool AddsKills);

/// <param name="Have">-1: no count.</param>
internal readonly record struct HudWant(HudKind Kind, int Have, int Need);

internal sealed record HudEnemy(uint Id, uint NameId, int Respawn, HudWhen? When, byte? Weak, HudWant[] Wants)
{
    public bool Asks(HudSign sign, out HudWant want)
    {
        foreach (var one in Wants)
            if (one.Kind.Sign == sign)
            {
                want = one;
                return true;
            }

        want = default;
        return false;
    }
}

/// <summary>
/// pack-&lt;zone&gt;.json, format 1 (docs/SIGNS.md): what we know about each enemy of a zone and what we still ask for. It only
/// changes what is shown. A file with one broken entry is no file at all: an enemy that is left out would look finished.
/// </summary>
internal sealed class HudPack
{
    public const int MaxBytes = 256 * 1024;
    public const int MaxEnemies = 1000, MaxKinds = 16, MaxWants = 4, MaxPlaces = 500, MaxWeathers = 8;
    public const int MaxWord = 16;

    public const string Place = "place", Weakness = "weakness", Drops = "drops", Respawn = "respawn";

    public required uint Territory { get; init; }

    public const int LeastPollSeconds = 30, MostPollSeconds = 600;

    /// <summary>"pollSeconds": the wait between two checks of this list and the coverage file. Missing or no number: a minute.</summary>
    public long PollMs { get; init; } = CoverageFeed.PollMs;

    /// <summary>"leash": where enemies of this zone give up. Null: the table in the plugin (Core/Tether.cs).</summary>
    public LeashRules? Leash { get; init; }

    /// <summary>Counted up to here, Unix ms.</summary>
    public required long AsOfMs { get; init; }

    public required IReadOnlyDictionary<string, HudKind> Kinds { get; init; }
    public required IReadOnlyDictionary<uint, HudEnemy> Enemies { get; init; }
    public required IReadOnlyList<(Vector3 At, HudKind Kind)> Places { get; init; }

    /// <summary>What to ask of an enemy that isn't in the file.</summary>
    public required HudWant[] Unlisted { get; init; }

    public static HudPack? Read(ReadOnlyMemory<byte> json, uint territory, out string error)
    {
        error = "";
        try
        {
            if (json.Length is 0 or > MaxBytes)
                throw new FormatException(json.Length == 0 ? "empty" : "too large");
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            Check(root.ValueKind == JsonValueKind.Object, "not an object");
            Check(root.GetProperty("format").GetInt32() == 1, "format");
            Check(root.GetProperty("territoryId").GetUInt32() == territory, "wrong zone");
            var asOf = DateTimeOffset.Parse(root.GetProperty("asOf").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal)
                .ToUnixTimeMilliseconds();

            var kinds = new Dictionary<string, HudKind>(StringComparer.Ordinal);
            foreach (var kind in root.GetProperty("kinds").EnumerateObject())
                kinds.Add(kind.Name, KindOf(kind.Name, kind.Value));
            Check(kinds.Count <= MaxKinds, "too many kinds");

            var enemies = new Dictionary<uint, HudEnemy>();
            foreach (var row in root.GetProperty("enemies").EnumerateArray())
            {
                Check(enemies.Count < MaxEnemies, "too many enemies");
                var enemy = EnemyOf(row, kinds);
                enemies.Add(enemy.Id, enemy);
            }

            var places = new List<(Vector3, HudKind)>();
            if (root.TryGetProperty("places", out var spots))
                foreach (var spot in spots.EnumerateArray())
                {
                    Check(places.Count < MaxPlaces, "too many places");
                    places.Add((new Vector3(Coordinate(spot, "x"), Coordinate(spot, "y"), Coordinate(spot, "z")),
                        kinds[spot.GetProperty("kind").GetString()!]));
                }

            return new HudPack
            {
                Territory = territory, AsOfMs = asOf, Kinds = kinds, Enemies = enemies, Places = places,
                Unlisted = root.TryGetProperty("unlisted", out var unlisted) ? WantsOf(unlisted, kinds) : [],
                PollMs = root.TryGetProperty("pollSeconds", out var poll) && poll.ValueKind == JsonValueKind.Number &&
                         poll.TryGetDouble(out var seconds) && double.IsFinite(seconds)
                    ? (long)(Math.Clamp(seconds, LeastPollSeconds, MostPollSeconds) * 1000) : CoverageFeed.PollMs,
                Leash = root.TryGetProperty("leash", out var leash) ? LeashRules.Read(leash) : null
            };
        }
        catch (Exception e) when (e is FormatException or JsonException or KeyNotFoundException or InvalidOperationException or
                                      ArgumentException or OverflowException)
        {
            error = e is FormatException { Message.Length: < 40 } ? e.Message : "broken";
            return null;
        }
    }

    /// <summary>1 to 16 letters, digits, spaces and / : + -. Anything else is no word, and a new kind without a word has no sign.</summary>
    internal static string WordOf(string? text) =>
        text?.Trim() is { Length: >= 1 and <= MaxWord } word && word.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '/' or ':' or '+' or '-')
            ? word : "";

    private static HudKind KindOf(string name, JsonElement kind)
    {
        var at = kind.GetProperty("at").GetString();
        Check(at is "alive" or "dead", "kind");
        var word = kind.TryGetProperty("word", out var text) && text.ValueKind == JsonValueKind.String ? WordOf(text.GetString()) : "";
        var adds = kind.TryGetProperty("add", out var add) && add.ValueKind == JsonValueKind.String && add.GetString() == "kill";
        var sign = name switch
        {
            Place => HudSign.Place,
            Weakness => HudSign.Weakness,
            Drops => HudSign.Drops,
            Respawn => HudSign.Respawn,
            _ => HudSign.Asked
        };
        return new HudKind(name, sign, at == "dead", Int(kind, "order", 0, 999), word, adds);
    }

    private static HudEnemy EnemyOf(JsonElement row, Dictionary<string, HudKind> kinds)
    {
        var id = row.GetProperty("id").GetUInt32();
        Check(id != 0, "enemy");
        var nameId = row.TryGetProperty("nameId", out var named) ? named.GetUInt32() : 0;
        var respawn = 0;
        HudWhen? when = null;
        byte? weak = null;
        if (row.TryGetProperty("known", out var known))
        {
            Check(known.ValueKind == JsonValueKind.Object, "known");
            if (known.TryGetProperty("respawn", out _))
                respawn = Int(known, "respawn", 1, 7200);
            if (known.TryGetProperty("reset", out _))
                Int(known, "reset", 1, 1000);
            if (known.TryGetProperty("when", out var time))
                when = WhenOf(time);
            if (known.TryGetProperty("weak", out var elements))
            {
                byte bits = 0;
                foreach (var element in elements.EnumerateArray())
                    bits |= element.GetString() switch { "fire" => (byte)1, "ice" => (byte)2, "lightning" => (byte)4, "wind" => (byte)8, _ => throw new FormatException("weak") };
                weak = bits;
            }
        }

        return new HudEnemy(id, nameId, respawn, when, weak, row.TryGetProperty("want", out var wants) ? WantsOf(wants, kinds) : []);
    }

    private static HudWhen? WhenOf(JsonElement time)
    {
        Check(time.ValueKind == JsonValueKind.Object, "when");
        int from = -1, to = -1;
        byte[] weathers = [];
        var known = true;
        foreach (var part in time.EnumerateObject())
            switch (part.Name)
            {
                case "hours":
                    Check(part.Value.GetArrayLength() == 2, "hours");
                    (from, to) = (part.Value[0].GetInt32(), part.Value[1].GetInt32());
                    Check(from is >= 0 and <= 23 && to is >= 0 and <= 23 && from != to, "hours");
                    break;
                case "weather":
                    Check(part.Value.GetArrayLength() is >= 1 and <= MaxWeathers, "weather");
                    weathers = part.Value.EnumerateArray().Select(w => w.GetByte()).ToArray();
                    Check(!weathers.Contains((byte)0), "weather");
                    break;
                default:
                    known = false; // A condition this version doesn't know: then it can't say when.
                    break;
            }
        return known ? new HudWhen(from, to, weathers, []) : null;
    }

    private static HudWant[] WantsOf(JsonElement wants, Dictionary<string, HudKind> kinds)
    {
        Check(wants.GetArrayLength() <= MaxWants, "too many wants");
        return wants.EnumerateArray().Select(want =>
        {
            var have = want.TryGetProperty("have", out _) ? Int(want, "have", 0, 100_000) : -1;
            var need = want.TryGetProperty("need", out _) ? Int(want, "need", 1, 100_000) : 0;
            return new HudWant(kinds[want.GetProperty("kind").GetString()!], have, need);
        }).ToArray();
    }

    private static int Int(JsonElement of, string name, int min, int max)
    {
        var value = of.GetProperty(name).GetInt32();
        Check(value >= min && value <= max, name);
        return value;
    }

    private static float Coordinate(JsonElement of, string name)
    {
        var value = of.GetProperty(name).GetSingle();
        Check(float.IsFinite(value) && MathF.Abs(value) <= 100_000, name);
        return value;
    }

    private static void Check(bool good, string what)
    {
        if (!good)
            throw new FormatException(what);
    }
}
