using XivMate.DataGathering.Forays.Dalamud.Core;
using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;
using PluginConfiguration = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

/// <summary>Two switches over the boxes there were. None of the old ones may be lost on the way.</summary>
public class HudSettingsTests
{
    // Every box of the version before, with the value that isn't the one of a new profile.
    private static readonly Dictionary<string, JToken> Old = new()
    {
        ["RecordEureka"] = false, ["RecordBozja"] = false, ["RecordOccultCrescent"] = false,
        ["RecordLockboxesInKugane"] = true, ["RecordQuestNpcsOutsideEureka"] = true,
        ["OverlayGameEnabled"] = false, ["OverlayMapEnabled"] = false, ["OverlayWindowEnabled"] = true, ["OverlayPointer"] = false,
        ["OverlayRespawn"] = false, ["OverlayEnemyMarkers"] = false, ["OverlayShowConfirmed"] = true, ["OverlayPackWatch"] = false,
        ["OverlayPackRadius"] = 72f, ["OverlayPackRings"] = true,
        ["OverlayMapConfirmed"] = true, ["OverlayMapToConfirm"] = false, ["OverlayMapWalkPast"] = false, ["OverlayMapNeverSeen"] = false,
        ["OverlayMapSpawnsNow"] = false, ["OverlayListSpawnsNow"] = false, ["OverlayWorldSpawnsNow"] = false,
        ["OverlayResetTether"] = !OwnBuild.Yes,
        ["OverlayWeaknessMissing"] = false, ["OverlayDropRolls"] = false, ["OverlayWeaknessKnown"] = false,
        ["OverlayEventEnemies"] = true, ["OverlayMapPendingOnly"] = true, ["OverlayMapMaxMarkers"] = 1500, ["OverlayDisplayYalms"] = 150f,
        ["OverlayMarkerScale"] = 1.2f, ["OverlayOpacity"] = 0.58f, ["OverlayMaxMarkers"] = 40, ["OverlayListRows"] = 6,
        ["OverlayHideInCombat"] = true
    };

    private static PluginConfiguration Load(JObject saved)
    {
        var config = JsonConvert.DeserializeObject<PluginConfiguration>(saved.ToString())!;
        _ = config.MigrateOverlay() | config.MigrateHud();
        return config;
    }

    private static JObject Profile(params (string Name, JToken Value)[] values)
    {
        var saved = new JObject { ["OverlaySettingsVersion"] = 3 };
        foreach (var (name, value) in values)
            saved[name] = value;
        return saved;
    }

    [Fact]
    public void EveryOldSettingIsReadOverAndSavedAgainUnderItsOldName()
    {
        var fresh = JObject.FromObject(new PluginConfiguration());
        var saved = Profile(Old.Select(o => (o.Key, o.Value)).ToArray());
        var config = Load(saved);
        var again = JObject.FromObject(Load(JObject.FromObject(config)));
        foreach (var (name, value) in Old)
        {
            Assert.True(fresh.ContainsKey(name), name);
            Assert.False(JToken.DeepEquals(fresh[name], value), name + " is no test: a new profile has the same");
            Assert.Equal(value.ToString(Formatting.None), JObject.FromObject(config)[name]!.ToString(Formatting.None));
            Assert.Equal(value.ToString(Formatting.None), again[name]!.ToString(Formatting.None));
        }

        Assert.Equal(3, config.OverlaySettingsVersion); // So an older version doesn't migrate again.
        Assert.False(config.MigrateHud());
    }

    [Fact]
    public void EverySettingHasItsLineInThePageAndItsBoxOnAPage()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "XivForays.Plugin.sln")))
            root = root.Parent!;
        var page = File.ReadAllText(Path.Combine(root.FullName, "docs", "SIGNS.md"));
        var tabs = string.Concat(Directory.GetFiles(Path.Combine(root.FullName, "XivForays.Plugin", "Windows", "Tabs"), "*.cs").Select(File.ReadAllText));
        // From the source, so the ones this test project doesn't compile and the ones of other builds are looked at too.
        var names = Directory.GetFiles(Path.Combine(root.FullName, "XivForays.Plugin", "Configuration"), "Configuration*.cs")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"^    public [\w.<>, ]+? (\w+)\s*\{", RegexOptions.Multiline)).Select(m => m.Groups[1].Value).ToArray();
        Assert.True(names.Length > 50 && names.Contains("CanCrowdsourceData"), string.Join(",", names));
        foreach (var name in names)
        {
            Assert.True(page.Contains('`' + name + '`'), name + " is not in docs/SIGNS.md");
            var row = page.Split('\n').FirstOrDefault(l => l.StartsWith("| `" + name + "` |", StringComparison.Ordinal));
            if (row != null && !row.Contains("Gone:"))
                Assert.True(tabs.Contains("configuration." + name), name + " has no box");
        }

        foreach (var name in Old.Keys)
            Assert.True(typeof(PluginConfiguration).GetProperty(name) != null, name);
    }

    [Fact]
    public void ANewProfileCollectsAndShowsNothingKnown()
    {
        var config = new PluginConfiguration();
        Assert.False(config.MigrateHud());
        Assert.True(config is { HudCollect: true, HudPlaces: true, HudAskRespawn: true, HudAskedNew: true, HudKnown: false, OverlayPackWatch: true });
        Assert.True(config.Hud is { Places: true, Drops: true, Weakness: true, RespawnAsked: true, Asked: true, Times: false, KnownWeakness: false, Clocks: true });
        Assert.False(config.HudResetLine);
        // The boxes under the switch are ticked already, so one tick brings everything.
        config.HudKnown = true;
        Assert.True(config.Hud is { Times: true, KnownWeakness: true });
#if XIVFORAYS_ROUTE
        Assert.False(config.HudTestList);
#endif
#if XIVFORAYS_OWN
        Assert.True(config.HudResetLine);
#else
        Assert.False(config.HudResetLine); // Its own box, not ticked.
#endif
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnOldProfileKeepsItsCountdownOnlyInTheOwnBuild(bool respawn)
    {
        var config = Load(Profile(("OverlayRespawn", respawn)));
        Assert.Equal(respawn, config.OverlayRespawn);
        Assert.Equal(respawn, config.HudAskRespawn);
#if XIVFORAYS_OWN
        Assert.Equal(respawn, config.HudKnown);
#else
        Assert.False(config.HudKnown);
#endif
        Assert.False(config.OverlayPackWatch); // Never asked for: it doesn't turn up by itself.
    }

#if XIVFORAYS_OWN
    [Theory]
    [InlineData("OverlayWeaknessKnown")]
    [InlineData("OverlayResetTether")]
    public void ATickedHelpKeepsTheSwitchOn(string name) =>
        Assert.True(Load(Profile(("OverlayRespawn", false), (name, true))).HudKnown);
#endif

    /// <summary>As 0.0.0.30 saved it: it knew neither the drop count nor the weakness signs.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AProfileOf30KeepsItsSwitchesAndGetsTheNewSigns(bool chosen)
    {
        var saved = JObject.FromObject(new PluginConfiguration { HudCollect = chosen, HudKnown = chosen, OverlayRespawn = !chosen, HudPlaces = !chosen, OverlayOpacity = 0.58f });
        foreach (var name in new[] { "OverlayWeaknessMissing", "OverlayWeaknessKnown", "OverlayDropRolls", "OverlayResetTether", "WeaknessSeen", "WeaknessSeenByEnemy", "WeaknessNameOfEnemy" })
            saved.Remove(name);
        saved["HudTestList"] = false; // 0.0.0.30 saved it without a box for it.
        var config = Load(saved);
        Assert.True(config.HudCollect == chosen && config.HudKnown == chosen && config.OverlayRespawn == !chosen && config.HudPlaces == !chosen);
        Assert.Equal(0.58f, config.OverlayOpacity);
        Assert.True(config is { OverlayWeaknessMissing: true, OverlayWeaknessKnown: true, OverlayDropRolls: true });
        Assert.Equal((chosen, chosen, chosen), (config.Hud.Weakness, config.Hud.Drops, config.Hud.KnownWeakness));
        Assert.Empty(config.WeaknessSeenByEnemy);
    }

    [Fact]
    public void TheSwitchesStandAboveTheBoxesAndChangeNoneOfThem()
    {
        var config = new PluginConfiguration { HudCollect = false, HudKnown = false };
        Assert.Equal(default, config.Hud);
        Assert.False(config.Hud.Any);
        Assert.True(config is { HudPlaces: true, OverlayRespawn: true, HudAskRespawn: true });
    }

    [Fact]
    public void ThePackHelperIsPartOfHelpUsCollect()
    {
        var config = new PluginConfiguration { OverlayPackWatch = true, OverlayPackRings = true, HudCollect = false };
        Assert.False(config.OverlayFeatures.PackWatch);
        Assert.True(config.OverlayPackWatch);
        config.HudCollect = true;
        Assert.True(config.OverlayFeatures.PackWatch);
    }

    [Fact]
    public void SignsOffIsNeverRecordingOff()
    {
        var config = new PluginConfiguration();
        string Recording() => string.Join(",", typeof(PluginConfiguration).GetProperties().Where(p => p.Name.StartsWith("Record", StringComparison.Ordinal)).Select(p => p.Name + Convert.ToString(p.GetValue(config), CultureInfo.InvariantCulture)));
        var before = Recording();
        config.HudCollect = config.HudKnown = config.OverlayGameEnabled = config.OverlayMapEnabled = config.OverlayWindowEnabled = false;
        Assert.Equal(before, Recording());

        // And nothing that records asks for them.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "XivForays.Plugin.sln")))
            root = root.Parent!;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root.FullName, "XivForays.Plugin", "Gathering"), "*.cs", SearchOption.AllDirectories)
                     .Concat(Directory.GetFiles(Path.Combine(root.FullName, "XivForays.Plugin", "Services"), "EnemyTracking*.cs")))
            Assert.DoesNotContain(".Hud", File.ReadAllText(file));
    }
}
