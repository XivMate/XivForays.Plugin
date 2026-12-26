using System.Numerics;
using System.Text;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>The list file (docs/SIGNS.md): what is read, and that one broken entry makes it no file at all.</summary>
public class HudPackTests
{
    internal const string Kinds = """
        {"place":{"at":"alive","order":30},"weakness":{"sign":"question","at":"alive","order":10},
         "drops":{"sign":"diamond","at":"alive","order":20,"add":"kill"},"respawn":{"sign":"hourglass","at":"dead","order":50},
         "night":{"sign":"square","at":"alive","order":40,"word":"kill at night"},"nameless":{"sign":"square","at":"alive","order":41}}
        """;

    internal static string Json(string enemies, uint zone = 920, string asOf = "2026-12-26T05:41:00Z", string rest = "", string kinds = Kinds) =>
        $$"""{"format":1,"zone":"x","territoryId":{{zone}},"asOf":"{{asOf}}","kinds":{{kinds}},"enemies":[{{enemies}}]{{rest}}}""";

    internal static HudPack? Read(string json, out string error, uint zone = 920) => HudPack.Read(Encoding.UTF8.GetBytes(json), zone, out error);

    internal static HudPack Good(string enemies, uint zone = 920, string rest = "", string asOf = "2026-12-26T05:41:00Z")
    {
        var pack = Read(Json(enemies, zone, asOf, rest), out var error, zone);
        Assert.Equal("", error);
        return pack!;
    }

    [Fact]
    public void ItReadsWhatTheFormatHas()
    {
        var pack = Good("""
            {"id":11837,"nameId":9545,"name":"Bozjan Antlion","known":{"respawn":41,"reset":150,"when":{}},"want":[{"kind":"drops","have":28,"need":300}]},
            {"id":20040,"known":{"when":{"hours":[22,4],"weather":[7,190]},"weak":["fire","wind"]},"want":[{"kind":"weakness"},{"kind":"night"}],"later":{"new":1}},
            {"id":5,"known":{"weak":[]}},
            {"id":6}
            """, rest: ""","places":[{"x":1.5,"y":-2,"z":3,"kind":"night"}],"unlisted":[{"kind":"weakness"}],"more":[]""");
        Assert.Equal(DateTimeOffset.Parse("2026-12-26T05:41:00Z").ToUnixTimeMilliseconds(), pack.AsOfMs);
        var antlion = pack.Enemies[11837];
        Assert.Equal((9545u, 41, true, (byte?)null), (antlion.NameId, antlion.Respawn, antlion.When!.Always, antlion.Weak));
        Assert.True(antlion.Asks(HudSign.Drops, out var want));
        Assert.Equal((28, 300, true), (want.Have, want.Need, want.Kind.AddsKills));
        var ankou = pack.Enemies[20040];
        Assert.Equal((22, 4, true), (ankou.When!.From, ankou.When.To, ankou.When.Night));
        Assert.Equal([7, 190], ankou.When.WeatherIds);
        Assert.Equal((byte)9, ankou.Weak);
        Assert.Equal("kill at night", ankou.Wants[1].Kind.Word);
        Assert.Equal((byte)0, pack.Enemies[5].Weak);
        Assert.Null(pack.Enemies[6].When); // missing is not "any time"
        Assert.Null(pack.Enemies[6].Weak);
        Assert.Equal(new Vector3(1.5f, -2, 3), Assert.Single(pack.Places).At);
        Assert.Single(pack.Unlisted);
    }

    [Theory]
    [InlineData("kill at night", "kill at night")] // 13
    [InlineData("sixteen letters.", "")]
    [InlineData("sixteen letters1", "sixteen letters1")]
    [InlineData("seventeen letters", "")]
    [InlineData("a/b: c+d-9", "a/b: c+d-9")]
    [InlineData("<b>", "")]
    [InlineData("  ", "")]
    [InlineData(null, "")]
    public void AWordIsShortAndPlain(string? text, string word) => Assert.Equal(word, HudPack.WordOf(text));

    public static TheoryData<string, string> Broken => new()
    {
        { "", "empty" },
        { "{", "broken" },
        { "[]", "not an object" },
        { Json("{\"id\":1,\"known\":{\"weak\":[\"fir\"]}}"), "weak" },
        { Json("").Replace("\"format\":1", "\"format\":2"), "format" },
        { Json("", zone: 975), "wrong zone" },
        { Json("", asOf: "yesterday"), "broken" },
        { Json("{\"id\":0}"), "enemy" },
        { Json("{\"id\":1},{\"id\":1}"), "broken" }, // twice
        { Json("{\"id\":1,\"known\":{\"respawn\":0}}"), "respawn" },
        { Json("{\"id\":1,\"known\":{\"respawn\":7201}}"), "respawn" },
        { Json("{\"id\":1,\"known\":{\"reset\":1001}}"), "reset" },
        { Json("{\"id\":1,\"known\":{\"when\":{\"hours\":[4,4]}}}"), "hours" },
        { Json("{\"id\":1,\"known\":{\"when\":{\"hours\":[4,24]}}}"), "hours" },
        { Json("{\"id\":1,\"known\":{\"when\":{\"weather\":[]}}}"), "weather" },
        { Json("{\"id\":1,\"known\":{\"when\":{\"weather\":[0]}}}"), "weather" },
        { Json("{\"id\":1,\"known\":{\"when\":{\"weather\":[1,2,3,4,5,6,7,8,9]}}}"), "weather" },
        { Json("{\"id\":1,\"want\":[{\"kind\":\"notthere\"}]}"), "broken" },
        { Json("{\"id\":1,\"want\":[{\"kind\":\"drops\",\"have\":-1,\"need\":3}]}"), "have" },
        { Json("{\"id\":1,\"want\":[{\"kind\":\"drops\",\"have\":1,\"need\":0}]}"), "need" },
        { Json("{\"id\":1,\"want\":[{\"kind\":\"drops\"},{\"kind\":\"drops\"},{\"kind\":\"drops\"},{\"kind\":\"drops\"},{\"kind\":\"drops\"}]}"), "too many wants" },
        { Json("", kinds: "{\"drops\":{\"at\":\"alive\",\"order\":1000}}"), "order" },
        { Json("", kinds: "{\"drops\":{\"at\":\"asleep\",\"order\":1}}"), "kind" },
        { Json("", kinds: "{" + string.Join(",", Enumerable.Range(0, 17).Select(i => $"\"k{i}\":{{\"at\":\"alive\",\"order\":1}}")) + "}"), "too many kinds" },
        { Json(string.Join(",", Enumerable.Range(1, 1001).Select(i => $"{{\"id\":{i}}}"))), "too many enemies" },
        { Json("", rest: ",\"places\":[" + string.Join(",", Enumerable.Repeat("{\"x\":1,\"y\":1,\"z\":1,\"kind\":\"night\"}", 501)) + "]"), "too many places" },
        { Json("", rest: ",\"places\":[{\"x\":1e9,\"y\":1,\"z\":1,\"kind\":\"night\"}]"), "x" },
        { new string(' ', HudPack.MaxBytes + 1), "too large" }
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public void OneBrokenEntryIsNoFile(string json, string why)
    {
        Assert.Null(Read(json, out var error));
        Assert.Equal(why, error);
    }

    [Fact]
    public void AConditionFromALaterVersionIsNotKnownButTheFileStands() =>
        Assert.Null(Good("""{"id":1,"known":{"when":{"moon":[3],"hours":[18,6]}}}""").Enemies[1].When);
}
