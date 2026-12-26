using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using static XivForays.Plugin.Tests.HudPackTests;

namespace XivForays.Plugin.Tests;

/// <summary>Which signs an enemy has: a ring for what is missing, two things at most, nothing where nothing is missing.</summary>
public class HudRulesTests
{
    internal static readonly HudSettings Everything = new(true, true, true, true, true, true, true);
    private static readonly HudSettings Collect = Everything with { Times = false, KnownWeakness = false };

    private static HudRules Rules(string enemies, uint zone = 920, HudSettings? settings = null, byte known = 0)
    {
        var pack = Good(enemies, zone);
        return new HudRules { Pack = pack, Territory = zone, Settings = settings ?? Everything, NowMs = pack.AsOfMs + 60_000, WeaknessOf = _ => known };
    }

    private static HudSubject Enemy(uint id = 1, bool placeMissing = false, bool canDrop = true) => new(id, 100, true, placeMissing, canDrop);

    private static (HudSign, string)[] Signs(HudRules rules, HudSubject subject) => rules.All(subject).Select(i => (i.Sign, i.Text)).ToArray();

    private static (HudSign, string)[] Row(HudRules rules, HudSubject subject, float yalms = 10)
    {
        var row = new List<HudItem>();
        HudRules.Row(rules.All(subject), yalms, row);
        return row.Select(i => (i.Sign, i.Text)).ToArray();
    }

    private const string Drops = """{"id":1,"want":[{"kind":"drops","have":118,"need":300}]}""";

    [Theory]
    [InlineData(920u, true)]
    [InlineData(975u, true)]
    [InlineData(ForayZones.SouthHorn, false)]
    [InlineData(ForayZones.NorthHorn, false)]
    [InlineData(ForayZones.EurekaAnemos, false)]
    [InlineData(ForayZones.EurekaHydatos, false)]
    public void DropsAreCountedInBozjaAndZadnorOnly(uint zone, bool counted) =>
        Assert.Equal(counted ? [(HudSign.Drops, "118/300")] : [], Signs(Rules(Drops, zone), Enemy()));

    [Fact]
    public void WhatIsFinishedHasNoSign()
    {
        Assert.Empty(Signs(Rules("""{"id":1,"want":[]}"""), Enemy()));
        Assert.Empty(Signs(Rules(Drops), Enemy(2))); // not in the list: nothing is asked
        Assert.Empty(Signs(Rules("""{"id":1,"want":[{"kind":"drops","have":300,"need":300}]}"""), Enemy()));
        Assert.Empty(Signs(Rules(Drops), Enemy(canDrop: false)));
    }

    [Fact]
    public void AtMostTwoThingsInTheOrderOfTheList()
    {
        var rules = Rules("""{"id":1,"want":[{"kind":"night"},{"kind":"drops","have":1,"need":3},{"kind":"weakness"}]}""", 920);
        Assert.Equal([(HudSign.Drops, "1/3"), (HudSign.Place, "")], Row(rules, Enemy(placeMissing: true)));
        Assert.Equal([HudSign.Drops, HudSign.Place, HudSign.Asked], Signs(rules, Enemy(placeMissing: true)).Select(s => s.Item1));

        var horn = Rules("""{"id":1,"want":[{"kind":"night"},{"kind":"weakness"}]}""", ForayZones.SouthHorn);
        Assert.Equal([(HudSign.Weakness, ""), (HudSign.Place, "")], Row(horn, Enemy(placeMissing: true)));
        Assert.Equal([(HudSign.Weakness, ""), (HudSign.Asked, "kill at night")], Row(horn, Enemy()));
    }

    [Fact]
    public void TheListDecidesTheOrder()
    {
        var json = Json(Drops).Replace("\"place\":{\"at\":\"alive\",\"order\":30}", "\"place\":{\"at\":\"alive\",\"order\":5}");
        var rules = new HudRules { Pack = Read(json, out _), Territory = 920, Settings = Everything };
        Assert.Equal(HudSign.Place, rules.All(Enemy(placeMissing: true))[0].Sign);
    }

    [Fact]
    public void TwoElementsOfOneEnemyAreOneThing()
    {
        var rules = Rules("""{"id":1,"known":{"weak":["fire","wind"]},"want":[{"kind":"night"}]}""", ForayZones.NorthHorn);
        Assert.Equal([(HudSign.Asked, "kill at night"), (HudSign.Fire, ""), (HudSign.Wind, "")], Row(rules, Enemy()));
    }

    [Fact]
    public void FarAwayThereIsNoTextAndNoWhiteSquare()
    {
        var rules = Rules("""{"id":1,"want":[{"kind":"night"},{"kind":"drops","have":1,"need":3}]}""");
        Assert.Equal([(HudSign.Drops, "1/3"), (HudSign.Asked, "kill at night")], Row(rules, Enemy(), HudRules.TextYalms));
        Assert.Equal([(HudSign.Drops, "")], Row(rules, Enemy(), HudRules.TextYalms + 1));
    }

    [Fact]
    public void NoWordNoSign() => Assert.Empty(Signs(Rules("""{"id":1,"want":[{"kind":"nameless"}]}"""), Enemy()));

    [Theory]
    [InlineData("""{"id":1,"want":[{"kind":"weakness"}]}""", 0, true, "")]
    [InlineData("""{"id":1,"want":[{"kind":"weakness"}]}""", 4, false, "Lightning")] // Just seen here: the list is older.
    [InlineData("""{"id":1,"known":{"weak":[]},"want":[]}""", 0, false, "")] // Cast, and it has none.
    [InlineData("""{"id":1,"want":[]}""", 0, false, "")]
    [InlineData("""{"id":1,"known":{"weak":["ice"]},"want":[]}""", 0, false, "Ice")]
    public void TheWeaknessIsAskedForOnlyWhileNobodyKnowsIt(string enemy, byte book, bool asked, string element)
    {
        var signs = Signs(Rules(enemy, ForayZones.SouthHorn, known: book), Enemy()).Select(s => s.Item1.ToString()).ToArray();
        Assert.Equal(asked ? ["Weakness"] : element.Length > 0 ? [element] : [], signs);
    }

    [Fact]
    public void AWeaknessIsForFoesInTheHornsOnly()
    {
        Assert.Empty(Signs(Rules("""{"id":1,"want":[{"kind":"weakness"}]}"""), Enemy()));
        Assert.Empty(Signs(Rules("""{"id":1,"want":[{"kind":"weakness"}]}""", ForayZones.SouthHorn), Enemy() with { Foe = false }));
    }

    [Fact]
    public void HelpOffLeavesOnlyWhatHasARing()
    {
        var rules = Rules("""{"id":1,"known":{"weak":["ice"]},"want":[{"kind":"night"}]}""", ForayZones.SouthHorn, Collect);
        Assert.All(rules.All(Enemy(placeMissing: true)), i => Assert.True(i.Asks));
        rules.Settings = default(HudSettings) with { KnownWeakness = true };
        Assert.Equal([(HudSign.Ice, "")], Signs(rules, Enemy(placeMissing: true)));
        rules.Settings = default;
        Assert.Empty(rules.All(Enemy(placeMissing: true)));
    }

    [Fact]
    public void AnOwnKillCountsAtOnceAndNeverTwice()
    {
        var rules = Rules(Drops);
        var asOf = rules.Pack!.AsOfMs;
        var kill = Guid.NewGuid();
        rules.Kills.Add(kill, 1, asOf + 1000);
        rules.Kills.Add(kill, 1, asOf + 1500); // The notice and the scan both tell of it.
        Assert.Equal((HudSign.Drops, "119/300"), Assert.Single(Signs(rules, Enemy())));

        // The next file has counted it.
        rules.Pack = Good("""{"id":1,"want":[{"kind":"drops","have":119,"need":300}]}""", asOf: "2026-12-26T05:44:00Z");
        Assert.Equal((HudSign.Drops, "119/300"), Assert.Single(Signs(rules, Enemy())));
        rules.Kills.Add(Guid.NewGuid(), 2, rules.Pack.AsOfMs + 1); // another enemy
        Assert.Equal((HudSign.Drops, "119/300"), Assert.Single(Signs(rules, Enemy())));
    }

    [Fact]
    public void TheLastKillTakesTheSignAway()
    {
        var rules = Rules("""{"id":1,"want":[{"kind":"drops","have":299,"need":300}]}""");
        rules.Kills.Add(Guid.NewGuid(), 1, rules.Pack!.AsOfMs + 1000);
        Assert.Empty(Signs(rules, Enemy()));
    }

    [Theory]
    [InlineData(HudRules.NumberKeepsMs, "118/300")]
    [InlineData(HudRules.NumberKeepsMs + 1, "")]
    [InlineData(-15 * 60_000 - 1, "")] // From the future: not to be trusted.
    public void AnOldNumberIsLeftOutAndTheSignStays(long age, string number)
    {
        var rules = Rules(Drops);
        rules.NowMs = rules.Pack!.AsOfMs + age;
        Assert.Equal((HudSign.Drops, number), Assert.Single(Signs(rules, Enemy())));
    }

    [Fact]
    public void WithoutAListNothingIsAskedButPlaces()
    {
        var rules = new HudRules { Territory = 920, Settings = Everything, WeaknessOf = _ => 0 };
        Assert.Equal([(HudSign.Place, "")], Signs(rules, Enemy(placeMissing: true)));
        rules.Territory = ForayZones.SouthHorn;
        Assert.Empty(Signs(rules, Enemy())); // Somebody may have cast on it: only the list can say.
        rules.WeaknessOf = _ => 1;
        Assert.Equal([(HudSign.Fire, "")], Signs(rules, Enemy()));
    }

    [Fact]
    public void NoNumberInTheOccultCrescent()
    {
        const string counted = """{"id":1,"want":[{"kind":"night","have":3,"need":10}]}""";
        Assert.Equal([(HudSign.Asked, "kill at night 3/10")], Signs(Rules(counted), Enemy()));
        Assert.Equal([(HudSign.Asked, "kill at night")], Signs(Rules(counted, ForayZones.NorthHorn), Enemy()));
    }

    [Fact]
    public void TheListKnowsTheRespawnBeforeThePlugin()
    {
        var rules = Rules("""{"id":1,"known":{"respawn":77,"when":{"hours":[18,6]}}},{"id":2,"want":[{"kind":"respawn"}]},{"id":3}""");
        Assert.Equal((77, false), (rules.Return(1, "any time", null).Seconds, rules.Return(1, "any time", null).Asked));
        Assert.True(rules.Return(1, "any time", null).When!.Night);
        Assert.Equal((0, true), (rules.Return(2, "any time", null).Seconds, rules.Return(2, "any time", null).Asked));
        Assert.False(rules.Return(3, "", null).Asked);
    }
}
