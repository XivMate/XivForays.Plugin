using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Where enemies give up, as the zone's list from our server says it ("leash" in pack-&lt;zone&gt;.json), so that a measured
/// figure needs no release. The first rule that fits an enemy counts; an enemy no rule fits, and a block that can't be
/// read, fall back to the table in Core/Tether.cs.
/// <code>{"v":1,"rules":[{"ids":[1,2],"from":3,"to":9,"yalms":150,"close":105,"about":120},{"yalms":"none"}],
/// "areas":[{"x1":0,"z1":0,"x2":1,"z2":1},{"x":0,"z":0,"r":40,"id":1}]}</code>
/// </summary>
internal sealed class LeashRules
{
    public const float LeastYalms = 20, MostYalms = 300;
    private const int MostRules = 64, MostIds = 2000, MostAreas = 64;

    private sealed record Rule(HashSet<uint>? Ids, int? From, int? To, TetherRule Value);

    private sealed record Area(float X1, float Z1, float X2, float Z2, float Radius, uint Id);

    private Rule[] rules = [];
    private Area[]? areas;

    /// <summary>The rule for this enemy, or null when the list names none. "none" is a rule that draws no line.</summary>
    public TetherRule? Of(uint bnpcId, byte level)
    {
        foreach (var rule in rules)
        {
            if (rule.Ids != null && !rule.Ids.Contains(bnpcId))
                continue;
            if ((rule.From != null || rule.To != null) && (level == 0 || level < rule.From || level > rule.To))
                continue;
            return rule.Value;
        }

        return null;
    }

    /// <summary>Whether an enemy at home here gives up sooner than any figure says. Null: the list has no word on areas.</summary>
    public bool? TurnsBackSooner(uint bnpcId, float x, float z) => areas?.Any(a =>
        (a.Id == 0 || a.Id == bnpcId) && (a.Radius > 0
            ? CoverageMatcher.DistanceXz(x, z, a.X1, a.Z1) <= a.Radius
            : x >= a.X1 && x <= a.X2 && z >= a.Z1 && z <= a.Z2));

    /// <summary>Null for anything this version doesn't understand. Never throws.</summary>
    public static LeashRules? Read(JsonElement block)
    {
        try
        {
            if (block.ValueKind != JsonValueKind.Object || block.GetProperty("v").GetInt32() != 1)
                return null;
            var rules = block.GetProperty("rules").EnumerateArray().Take(MostRules + 1).Select(RuleOf).ToArray();
            var areas = block.TryGetProperty("areas", out var spots)
                ? spots.EnumerateArray().Take(MostAreas + 1).Select(AreaOf).ToArray() : null;
            return rules.Length > MostRules || areas?.Length > MostAreas ? null : new LeashRules { rules = rules, areas = areas };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Rule RuleOf(JsonElement of)
    {
        HashSet<uint>? ids = null;
        if (of.TryGetProperty("ids", out var named))
        {
            if (named.GetArrayLength() is 0 or > MostIds)
                throw new FormatException("ids");
            ids = named.EnumerateArray().Select(id => id.GetUInt32()).ToHashSet();
        }

        int? from = of.TryGetProperty("from", out var low) ? low.GetInt32() : null;
        int? to = of.TryGetProperty("to", out var high) ? high.GetInt32() : null;
        var yalms = of.GetProperty("yalms");
        if (yalms.ValueKind == JsonValueKind.String && yalms.GetString() == "none")
            return new Rule(ids, from, to, default);
        var limit = Math.Clamp(yalms.GetSingle(), LeastYalms, MostYalms);
        return new Rule(ids, from, to, new TetherRule(limit, Step(of, "close", limit, 0.7f), Step(of, "about", limit, 0.8f), true));
    }

    private static float Step(JsonElement of, string name, float limit, float part) =>
        of.TryGetProperty(name, out var value) ? Math.Clamp(value.GetSingle(), 1, limit) : limit * part;

    private static Area AreaOf(JsonElement of)
    {
        float Number(string name) => of.GetProperty(name).GetSingle() is var n && float.IsFinite(n) ? n : throw new FormatException(name);
        var id = of.TryGetProperty("id", out var named) ? named.GetUInt32() : 0;
        return of.TryGetProperty("r", out _)
            ? new Area(Number("x"), Number("z"), 0, 0, Math.Clamp(Number("r"), 1, 500), id)
            : new Area(Number("x1"), Number("z1"), Number("x2"), Number("z2"), 0, id);
    }
}
