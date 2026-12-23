using System.Runtime.CompilerServices;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using PluginConfiguration = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

/// <summary>
/// C-2 (job 0420T): the loot pairing tokens belong to one Record in period. The module cannot be loaded offline, so
/// <see cref="Module"/> mirrors its FollowLootPairing, lootIntake and RecordContainerExchange wiring over the real
/// <see cref="LootPairing"/>, <see cref="LootIntake"/> and the real recording version of the configuration; a source check
/// pins the module to that wiring.
/// </summary>
public class LootPairingToggleTests
{
    private static readonly Guid Visit = Guid.Parse("4463f91b-5bd4-4d59-8830-261375699a11");

    private sealed class Module
    {
        public readonly PluginConfiguration Config = new();
        public readonly LootPairing Pairing = new();
        private LootIntake? route;
        private int version = -1;

        /// <summary>The module's FollowLootPairing.</summary>
        public void Follow()
        {
            if (version == Config.RecordingVersion) return;
            if (version >= 0) Pairing.Clear();
            version = Config.RecordingVersion;
        }

        /// <summary>The module's lootIntake getter (the structured row route and the chat route).</summary>
        public LootIntake Intake
        {
            get
            {
                Follow();
                return route ??= new LootIntake(Pairing);
            }
        }

        /// <summary>The module's RecordContainerExchange pairing step.</summary>
        public bool ContainerRecords(LootPairing.Route r, uint item, long ms)
        {
            Follow();
            return Pairing.Records(r, Visit, item, 1, ms, 77u);
        }

        /// <summary>The signal tick and every other tick: no pairing work of their own.</summary>
        public void Tick() { }
    }

    private static int? P(int i) => i == 0 ? 21801 : 0;

    [Fact]
    public void AnOldTokenDoesNotHideTheSameNoticeAfterARecordInToggle()
    {
        var m = new Module();
        Assert.True(m.Intake.Row(Visit, 1232, P, ForayZones.EurekaPagos, 1000) is { Record: true });
        Assert.Equal(1, m.Pairing.Count);
        m.Config.RecordEureka = false;
        m.Config.RecordEureka = true;
        // Same item inside the token window, but in the new period: the chat line records, it does not pair with the old row.
        var chat = m.Intake.Chat(Visit, true, [21801], "You obtain a thing.", "thing", "Own Name", 1100);
        Assert.Equal(LootIntake.ChatOutcome.Taken, chat.Outcome);
    }

    [Fact]
    public void WithoutAToggleTheSameNoticeStillPairs()
    {
        var m = new Module();
        Assert.True(m.Intake.Row(Visit, 1232, P, ForayZones.EurekaPagos, 1000) is { Record: true });
        var chat = m.Intake.Chat(Visit, true, [21801], "You obtain a thing.", "thing", "Own Name", 1100);
        Assert.Equal(LootIntake.ChatOutcome.Paired, chat.Outcome);
    }

    [Fact]
    public void ANewTokenMadeAfterTheToggleIsNeverDroppedByALaterTick()
    {
        var m = new Module();
        Assert.True(m.Intake.Row(Visit, 1232, P, ForayZones.EurekaPagos, 1000) is { Record: true });
        m.Config.RecordBozja = false;
        // First use after the toggle: the old token goes, the new notice is recorded and leaves its own token.
        Assert.True(m.Intake.Row(Visit, 1232, P, ForayZones.EurekaPagos, 1200) is { Record: true });
        m.Tick();
        m.Tick();
        Assert.Equal(1, m.Pairing.Count); // the old token is gone, only the new one remains
        var chat = m.Intake.Chat(Visit, true, [21801], "You obtain a thing.", "thing", "Own Name", 1300);
        Assert.Equal(LootIntake.ChatOutcome.Paired, chat.Outcome);
    }

    [Fact]
    public void ASeveralTimesToggledPeriodClearsOnceAtTheFirstUseOnly()
    {
        var m = new Module();
        Assert.True(m.ContainerRecords(LootPairing.Route.Structured, 21801, 1000));
        m.Config.RecordEureka = false;
        m.Config.RecordEureka = true;
        m.Config.RecordOccultCrescent = false;
        Assert.True(m.ContainerRecords(LootPairing.Route.Structured, 21801, 1100)); // old token gone, records again
        Assert.Equal(1, m.Pairing.Count);
        Assert.False(m.ContainerRecords(LootPairing.Route.Fallback, 21801, 1150)); // the new token pairs
    }

    [Fact]
    public void TheContainerRouteDropsTheOldTokenBeforeItReadsThem()
    {
        var m = new Module();
        Assert.True(m.ContainerRecords(LootPairing.Route.Structured, 21801, 1000));
        m.Config.RecordBozja = false;
        // The other route is the first to run after the toggle: the old token must not pair with it.
        Assert.True(m.ContainerRecords(LootPairing.Route.Fallback, 21801, 1050));
    }

    [Fact]
    public void TheModuleFollowsTheRecordingVersionBeforeEitherRouteAndNeverAtATick()
    {
        var plugin = Path.Combine(Path.GetDirectoryName(SourceFile())!, "..", "XivForays.Plugin", "Gathering");
        var main = File.ReadAllText(Path.Combine(plugin, "ForaySignalModule.cs"));
        var container = File.ReadAllText(Path.Combine(plugin, "ForaySignalModule.Container.cs"));

        // The follow method is exactly the mirrored logic (guard, clear after the first version, then adopt the version).
        Assert.Equal(
            "if (lootPairingVersion == forayService.RecordingVersion) return; " +
            "if (lootPairingVersion >= 0) lootPairing.Clear(); " +
            "lootPairingVersion = forayService.RecordingVersion;",
            Flat(BodyAfter(main, "private void FollowLootPairing()")));
        Assert.Contains("private int lootPairingVersion = -1;", main);

        // Both routes follow before they read: the intake getter (rows and chat) and the container exchange.
        Assert.Equal("get { FollowLootPairing(); return lootIntakeRoute ??= new LootIntake(lootPairing); }",
            Flat(BodyAfter(main, "private LootIntake lootIntake")));
        Assert.Equal(
            "var visit = forayService.VisitId; var now = Environment.TickCount64; FollowLootPairing(); " +
            "if (lootPairing.Records(route, visit, item, quantity, now, source)) " +
            "containers.Exchange(visit, source, item, quantity, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), now, discarded); " +
            "else if (discarded) containers.Discard(visit, item, now, source);",
            Flat(BodyAfter(container, "private void RecordContainerExchange")));

        // No other Clear of the pairing than the follow method and the module's disable path, and none in any tick body.
        Assert.Equal(2, Count(main, "lootPairing.Clear()"));
        Assert.Equal(0, Count(container, "lootPairing.Clear()"));
        var disable = BodyAfter(main, "lootListening = false;", openAtStart: false);
        Assert.Contains("lootPairing.Clear()", disable);
        Assert.Contains("FollowLootPairing();", Flat(BodyAfter(main, "internal void FollowRecording()")));
        var tick = Flat(BodyAfter(main, "private void SignalTick()"));
        Assert.DoesNotContain("lootPairing", tick);
    }

    /// <summary>The text inside the first brace block after the marker (or, with openAtStart false, the 600 characters after it).</summary>
    private static string BodyAfter(string text, string marker, bool openAtStart = true)
    {
        var at = text.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0, marker);
        if (!openAtStart) return text.Substring(at, Math.Min(600, text.Length - at));
        var open = text.IndexOf('{', at);
        var depth = 0;
        for (var k = open; k < text.Length; k++)
        {
            if (text[k] == '{') depth++;
            else if (text[k] == '}' && --depth == 0) return text.Substring(open + 1, k - open - 1);
        }
        throw new InvalidOperationException(marker);
    }

    private static string Flat(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();

    private static int Count(string text, string what) =>
        text.Split(what, StringSplitOptions.None).Length - 1;

    private static string SourceFile([CallerFilePath] string path = "") => path;
}
