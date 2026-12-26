using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using PluginConfiguration = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

/// <summary>
/// What was seen before an area was unticked is never sent after it is ticked again. The modules cannot be loaded
/// offline, so each test reads from their source whether a history is cleared when the recording version moves, then
/// drives the real classes with that wiring. A module that forgets the clear fails here with the record it would send.
/// </summary>
public class OptOutHistoryTests
{
    private static readonly Guid Visit = Guid.Parse("4463f91b-5bd4-4d59-8830-261375699a11");
    private const int Start = 1793940000;
    private const long T0 = Start * 1000L;
    private const uint Territory = ForayZones.EurekaHydatos;

    private readonly PluginConfiguration config = new();
    private readonly List<Observation> sent = [];

    private static Observation At(int second) => new()
    {
        ObservedAtMs = T0 + second * 1000L, VisitId = Visit, TerritoryId = Territory, MapId = PortalTracker.FieldMapId
    };

    /// <summary>The upload gate: only what is ticked at this moment.</summary>
    private void Send(Observation o)
    {
        if (new UploadScope(true, config.RecordEureka, config.RecordBozja, config.RecordOccultCrescent, false, false).Allows(o))
            sent.Add(o);
    }

    private static string Source(string relative, [CallerFilePath] string here = "") => Regex.Replace(
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "XivForays.Plugin", relative)), @"\s+", " ");

    /// <summary>The body of the block that follows <paramref name="head"/>, or "" when the head is not there.</summary>
    private static string Block(string source, string head)
    {
        var at = source.IndexOf(head, StringComparison.Ordinal);
        if (at < 0)
            return "";
        var open = source.IndexOf('{', at + head.Length);
        for (int i = open, depth = 0; i < source.Length; i++)
        {
            depth += source[i] == '{' ? 1 : source[i] == '}' ? -1 : 0;
            if (depth == 0)
                return source[open..i];
        }
        return "";
    }

    private static string Follow(string file) => Block(Source(file), "internal void FollowRecording()");
    private static string Signals => Follow("Gathering/ForaySignalModule.cs");
    private static string Fates => Follow("Gathering/Fate/FateModule.cs");
    private static string Enemies => Follow("Gathering/Enemy/EnemyLocationGatherer.cs");
    private static string Click => Block(Source("Plugin.cs"), "private void RefreshUploadScope()");

    /// <summary>One module: it forgets in the frame of the click and again at the start of its tick, if it is wired so.</summary>
    private sealed class Module(PluginConfiguration config, string file, string tick, string service, bool clears, Action clear)
    {
        private readonly RecordingWatch watch = new();
        private readonly bool onClick = Click.Contains(service + ".FollowRecording();");
        private readonly bool onTick = Block(Source(file), "private void " + tick + "()").StartsWith("{ FollowRecording();");

        private void Look()
        {
            if (watch.Moved(config.RecordingVersion) && clears)
                clear();
        }

        public void Frame() { if (onClick) Look(); }
        public void Tick() { if (onTick) Look(); }
    }

    private Module SignalModule(string call, Action clear) => new(config, "Gathering/ForaySignalModule.cs", "SignalTick",
        "OfType<Gathering.ForaySignalModule>().First()", Signals.Contains(call), clear);
    private Module FateModule(Action clear) => new(config, "Gathering/Fate/FateModule.cs", "FateTick",
        "GetRequiredService<FateModule>()", Fates.Contains("lifecycle.Clear();"), clear);
    private Module EnemyModule(Action clear) => new(config, "Gathering/Enemy/EnemyLocationGatherer.cs", "EnemyTick",
        "GetRequiredService<EnemyLocationGatherer>()", Enemies.Contains("enemies.Reset();"), clear);

    private void UntickAndRetick(Module module)
    {
        config.RecordEureka = false;
        module.Frame();
        config.RecordEureka = true;
        module.Frame();
    }

    private static Observation FateEnd(int second) => At(second) with
    {
        Kind = ObservationKind.FateEnded, GameId = 1423, Outcome = FateOutcome.Success, StartedAt = Start - 300
    };

    private static readonly FateSnapshot Running = new(1423, FateLifecycle.Running, 40, Start, 100, 20, -300, 30);

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(12)] // in the tick that would finish it
    public void AHeldFateRewardIsForgotten(int untickedAt)
    {
        var tracker = new FateRewardTracker();
        var module = SignalModule("rewardTracker.Clear();", tracker.Clear);
        module.Tick();
        tracker.NoteEnd(FateEnd(0), 60, true, 37, 80, 1);
        tracker.NoteInventoryFull(Visit, T0 + 500);
        for (var second = 1; second <= 60; second++)
        {
            if (second == untickedAt)
                UntickAndRetick(module);
            module.Tick();
            tracker.Tick(T0 + second * 1000L, Send);
        }
        Assert.Empty(sent);
    }

    [Fact]
    public void AFateRewardAfterTheRetickIsKept()
    {
        var tracker = new FateRewardTracker();
        var module = SignalModule("rewardTracker.Clear();", tracker.Clear);
        module.Tick();
        UntickAndRetick(module);
        // Ends after the retick, before the next tick.
        tracker.NoteEnd(FateEnd(1), 60, true, 37, 80, 1);
        for (var second = 2; second <= 60; second++)
        {
            module.Tick();
            tracker.Tick(T0 + second * 1000L, Send);
        }
        Assert.Equal(ObservationKind.FateReward, Assert.Single(sent).Kind);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void AFateSeenBeforeIsForgotten(bool tickWhileOff, bool leaves)
    {
        var fates = new FateLifecycle();
        var module = FateModule(fates.Clear);
        module.Tick();
        fates.Sample(At(5), [Running], Send);
        Assert.Equal(ObservationKind.FateStarted, Assert.Single(sent).Kind);
        sent.Clear();

        config.RecordEureka = false;
        module.Frame();
        if (tickWhileOff)
        {
            module.Tick();
            fates.Interrupt();
        }
        config.RecordEureka = true;
        module.Frame();
        module.Tick();
        if (leaves)
            fates.LeaveVisit(T0 + 20_000, Send);
        else
            fates.Sample(At(20), [], Send);
        Assert.Empty(sent);
    }

    [Fact]
    public void AFateStillRunningAfterTheRetickStartsAFreshRecord()
    {
        var fates = new FateLifecycle();
        var module = FateModule(fates.Clear);
        module.Tick();
        fates.Sample(At(5), [Running], Send);
        UntickAndRetick(module);
        sent.Clear();
        module.Tick();
        fates.Sample(At(20), [Running], Send);
        module.Tick();
        fates.Sample(At(30), [Running with { State = FateLifecycle.Ended, Progress = 100 }], Send);
        Assert.Equal([ObservationKind.FateStarted, ObservationKind.FateEnded], sent.Select(o => o.Kind));
    }

    [Fact]
    public void TheOlderFateRouteForgetsItsFates() => Assert.Contains("legacy.Clear();", Fates);

    [Fact]
    public void ADeathIsNotJoinedToARespawnAcrossTheUntick()
    {
        var respawns = new RespawnMatcher(false);
        var module = EnemyModule(respawns.Clear);
        module.Tick();
        respawns.Died(Guid.NewGuid(), 9000, 77, Vector3.One, 0, T0, Vector3.Zero);
        UntickAndRetick(module);
        module.Tick();
        Assert.Null(respawns.Appeared(9000, 77, Vector3.One, 0, T0 + 60_000));

        // A death after the next retick, before a tick, still finds its respawn.
        UntickAndRetick(module);
        respawns.Died(Guid.NewGuid(), 9000, 77, Vector3.One, 0, T0 + 70_000, Vector3.Zero);
        module.Tick();
        Assert.NotNull(respawns.Appeared(9000, 77, Vector3.One, 0, T0 + 130_000));
    }

    [Fact]
    public void APortalSeenBeforeIsForgotten()
    {
        var portals = new PortalTracker();
        var module = SignalModule("portals.Clear();", portals.Clear);
        module.Tick();
        portals.Sample(At(0), [new PortalSnapshot(5, PortalTracker.BlueBaseId, 1, 2, 3)], Send);
        Assert.Single(sent);
        sent.Clear();
        UntickAndRetick(module);
        module.Tick();
        portals.Sample(At(60), [], Send);
        Assert.Empty(sent);
        // Still there after a retick: seen anew.
        portals.Sample(At(61), [new PortalSnapshot(5, PortalTracker.BlueBaseId, 1, 2, 3)], Send);
        Assert.Single(sent);
    }

    [Fact]
    public void APickupAfterTheRetickIsNotHiddenByTheSamePickupBefore()
    {
        var pairing = new LootPairing();
        var intake = new LootIntake(pairing);
        var module = SignalModule("FollowLootPairing();", pairing.Clear);
        module.Tick();
        int? P(int i) => i == 0 ? 21801 : 0;
        Assert.True(intake.Row(Visit, 1232, P, Territory, 1000) is { Record: true });
        UntickAndRetick(module);
        // The same item in chat, before the next tick. An old token would take it for the row's second copy.
        Assert.Equal(LootIntake.ChatOutcome.Taken,
            intake.Chat(Visit, true, [21801], "You obtain a thing.", "thing", "Own Name", 1100).Outcome);
        // Its own row after the tick still pairs with it: the new token was kept.
        module.Tick();
        Assert.True(intake.Row(Visit, 1232, P, Territory, 1200) is { Record: false });
    }

    [Theory]
    [InlineData("fateRewards.Clear();")]
    [InlineData("fateWatch.Observe(Guid.Empty, [], 0, 0, 0);")]
    [InlineData("light.Clear();")]
    [InlineData("lastLightReading = null;")]
    [InlineData("ClearGains();")]
    [InlineData("treasures.Clear();")]
    [InlineData("encounters.Clear();")]
    [InlineData("joinedEncounters.Clear();")]
    [InlineData("potHunt.Clear();")]
    [InlineData("playerContext.Reset();")]
    [InlineData("ClearContainers();")]
    [InlineData("PrepareExpScope();")] // held drops, defeats, EXP, chain and burst
    public void TheSignalModuleForgets(string call) => Assert.Contains(" " + call, Signals);

    [Fact]
    public void TheWatchTellsEachMoveOnceAndNotTheFirstLook()
    {
        var watch = new RecordingWatch();
        Assert.False(watch.Moved(4));
        Assert.False(watch.Moved(4));
        Assert.True(watch.Moved(6));
        Assert.False(watch.Moved(6));
    }
}
