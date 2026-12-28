using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using Xunit;
using XivMate.DataGathering.Forays.Dalamud.Configuration;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivForays.Plugin.Tests;

/// <summary>Nothing of the plugin is on outside the ticked zones. Half with zones made up, half from the built plugin file.</summary>
public class ZoneSwitchTests
{
    private const uint Limsa = 129, Savage = 1226, Unreal = 1272, Ultimate = 1238;
    private const uint Eureka = ForayZones.EurekaPyros, Bozja = ForayZones.Zadnor, Horn = ForayZones.SouthHorn, Gangos = ForayZones.Gangos;

    private long now = 1_000;
    private readonly List<string> warnings = [];
    private readonly HashSet<ZonePart> running = [];
    private readonly ZoneSwitch zones;
    private readonly Configuration ticks = new();
    private bool sharing = true;

    public ZoneSwitchTests()
    {
        zones = new ZoneSwitch(() => now, warnings.Add);
        foreach (var part in Enum.GetValues<ZonePart>())
            zones.Add(part, () => Assert.True(running.Add(part)), () => Assert.True(running.Remove(part)));
    }

    private void Go(uint territory) => zones.Follow(Places.Of(territory, ticks, sharing));

    private void AssertOnlyClosing()
    {
        Assert.All(running, part => Assert.True(Places.Closes(part), part.ToString()));
        now += ZoneSwitch.ClosingMs;
        TimersTick();
        Assert.Empty(running);
    }

    // Only a timer of the scheduler ends the closing time, and only while one is on.
    private static readonly HashSet<ZonePart> Timers =
        [ZonePart.SignalTimer, ZonePart.DefeatTimer, ZonePart.EnemyTimer, ZonePart.FateTimer, ZonePart.MapTimer];

    private void TimersTick()
    {
        if (running.Overlaps(Timers))
            zones.CloseDue();
    }

    [Fact]
    public void OnlyTimersOfTheSchedulerRunOnForAMoment()
    {
        var source = Path.Combine(Path.GetDirectoryName(PluginFile())!, "..", "..", "..");
        var scheduled = Directory.GetFiles(source, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("obj" + Path.DirectorySeparatorChar))
            .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), @"ScheduleOnFrameworkThread\(ZonePart\.(\w+)"))
            .Select(m => Enum.Parse<ZonePart>(m.Groups[1].Value)).ToHashSet();
        Assert.Equal(Timers.Order(), scheduled.Order());
        Assert.Subset(scheduled, Enum.GetValues<ZonePart>().Where(Places.Closes).ToHashSet());
    }

    /// <summary>With the quest tick alone no timer runs there, so nothing may wait for one.</summary>
    [Theory]
    [InlineData(FieldworkRows.Kugane)]
    [InlineData(ForayZones.RhalgrsReach)]
    public void LeavingAPlaceWithoutTimersLeavesNothingOn(uint place)
    {
        (ticks.RecordEureka, ticks.RecordBozja, ticks.RecordOccultCrescent, ticks.RecordQuestNpcsOutsideEureka) = (false, false, false, true);
        Go(place);
        Assert.Contains(ZonePart.ChecklistSave, running);
        Go(Limsa);
        Assert.Empty(running);
    }

    [Theory]
    [InlineData(Limsa)]
    [InlineData(Savage)]
    [InlineData(Unreal)]
    [InlineData(Ultimate)]
    [InlineData(1372u)] // Shinryu's Domain (Unreal)
    [InlineData(937u)] // Delubrum Reginae (Savage)
    [InlineData(1099u)] // Eureka Orthos is no Eureka zone.
    [InlineData(FieldworkRows.Kugane)]
    [InlineData(ForayZones.RhalgrsReach)]
    [InlineData(0u)]
    public void NothingIsOnOutsideWhateverIsTickedFirst(uint outside)
    {
        Go(outside);
        Assert.Empty(running);
        foreach (var zone in new[] { Eureka, Bozja, Horn, Gangos })
        {
            Go(zone);
            Assert.NotEmpty(running);
            Go(outside);
            AssertOnlyClosing();
        }
        Assert.Empty(warnings);
    }

    /// <summary>Delubrum Reginae is on with the Bozja tick, its Savage version never: no hook, no listener, no timer, no window.</summary>
    [Fact]
    public void DelubrumReginaeIsOnAndItsSavageVersionIsNot()
    {
        (ticks.RecordLockboxesInKugane, ticks.RecordQuestNpcsOutsideEureka) = (true, true);
        Assert.Equal(Place.Zone | Place.Appraisals | Place.Boxes | Place.Map | Place.Lease, Places.Of(936, ticks, true));
        Assert.Equal(Place.None, Places.Of(937, ticks, true));
        Assert.Equal(Place.None, Places.Of(937, ticks, false));
        Assert.False(ticks.RecordsIn(937));
        Assert.False(ForayZones.IsForayTerritory(937));
        Go(936);
        Assert.Contains(ZonePart.ActorMessages, running);
        Assert.Contains(ZonePart.ActionHits, running);
        Assert.Contains(ZonePart.AppraisalMessages, running);
        Go(937);
        AssertOnlyClosing();
    }

    /// <summary>All zone numbers there can be, with every set of ticks: on exactly where it belongs.</summary>
    [Fact]
    public void EveryZoneNumberWithEveryTick()
    {
        for (var set = 0; set < 64; set++)
        {
            var c = new Configuration
            {
                RecordEureka = (set & 1) != 0, RecordBozja = (set & 2) != 0, RecordOccultCrescent = (set & 4) != 0,
                RecordLockboxesInKugane = (set & 8) != 0, RecordQuestNpcsOutsideEureka = (set & 16) != 0
            };
            var share = (set & 32) != 0;
            for (uint territory = 0; territory < 3000; territory++)
            {
                var place = Places.Of(territory, c, share);
                Assert.Equal(share && c.RecordsIn(territory), place.HasFlag(Place.Lease));
                Assert.Equal(share && c.RecordsTerritory(territory), place.HasFlag(Place.Zone));
                Assert.Equal(c.RecordsTerritory(territory), place.HasFlag(Place.Map));
                if (!ForayZones.IsForayTerritory(territory) && territory is not (ForayZones.Gangos or FieldworkRows.Kugane or ForayZones.RhalgrsReach))
                    Assert.Equal(Place.None, place);
            }
        }
    }

    [Fact]
    public void UntickingSharingOffAndClosingTurnItOffInsideTheZone()
    {
        Go(Bozja);
        Assert.Contains(ZonePart.ActorMessages, running);
        ticks.RecordBozja = false;
        Go(Bozja);
        AssertOnlyClosing();
        ticks.RecordBozja = true;
        Go(Bozja);
        Assert.Contains(ZonePart.ActionHits, running);
        sharing = false;
        Go(Bozja);
        Assert.Equal([ZonePart.MapTimer], running.Where(p => !Places.Closes(p) || p == ZonePart.MapTimer)); // The map displays need no sharing.
        sharing = true;
        Go(Bozja);
        zones.Stop();
        Assert.Empty(running); // At once, the timers too.
        Go(Limsa);
        Go(Bozja);
        Assert.Empty(running);
        zones.Add(ZonePart.ActorMessages, () => Assert.Fail("on after closing"), () => { });
        Assert.Empty(warnings);
    }

    [Fact]
    public void GangosHasOnlyWhatAnAppraisalNeedsAndOnlyWithBozjaTicked()
    {
        Go(Gangos);
        Assert.Equal([ZonePart.Lease, ZonePart.ActorMessages, ZonePart.AppraisalMessages, ZonePart.GameLines, ZonePart.SignalTimer, ZonePart.ChecklistSave],
            running.Order());
        ticks.RecordBozja = false;
        Go(Gangos);
        AssertOnlyClosing();
    }

    [Fact]
    public void KuganeAndRhalgrsReachHaveNoHookOfTheirOwn()
    {
        (ticks.RecordLockboxesInKugane, ticks.RecordQuestNpcsOutsideEureka) = (true, true);
        foreach (var zone in new[] { FieldworkRows.Kugane, ForayZones.RhalgrsReach })
        {
            Go(zone);
            Assert.NotEmpty(running);
            Assert.DoesNotContain(running, p => p is ZonePart.ActorMessages or ZonePart.ActionHits or ZonePart.AppraisalMessages or ZonePart.Diagnostics);
        }
    }

    [Fact]
    public void TheTimersFinishWhatIsHeldAndComingBackInTimeKeepsThem()
    {
        Go(Eureka);
        Go(Limsa);
        Assert.Contains(ZonePart.SignalTimer, running);
        now += ZoneSwitch.ClosingMs - 1;
        zones.CloseDue();
        Assert.Contains(ZonePart.SignalTimer, running);
        Go(Eureka);
        now += ZoneSwitch.ClosingMs * 2;
        zones.CloseDue();
        Assert.Contains(ZonePart.SignalTimer, running);
        Assert.Contains(ZonePart.ActorMessages, running);
    }

    /// <summary>A part that fails halfway is taken back, and the others go on.</summary>
    [Fact]
    public void AFaultTurnsOnlyThatPartOff()
    {
        var undone = 0;
        var tries = 0;
        zones.Add(ZonePart.ActionHits, () => { tries++; throw new InvalidOperationException(); }, () => undone++);
        Go(Eureka);
        Go(Eureka);
        Assert.Equal((1, 1), (tries, undone));
        Assert.Contains(ZonePart.SignalTimer, running);
        Assert.Single(warnings);
        var takeOut = zones.Add(ZonePart.ActorMessages, () => undone = 10, () => undone++);
        takeOut();
        takeOut();
        Assert.Equal(11, undone);
    }

    [Fact]
    public void TheLogSaysOnceWhatIsOnAndWhatIsOffAfterLeaving()
    {
        long at = 0;
        var lines = new List<string>();
        var on = new ZoneSwitch(() => at, warnings.Add, lines.Add);
        var hook = 0;
        var job = 0;
        on.Count(() => (hook, job));
        on.Add(ZonePart.ActionHits, () => hook = 1, () => hook = 0);
        on.Add(ZonePart.SignalTimer, () => job = 1, () => job = 0);

        on.Follow(Place.Zone);
        on.CloseDue();
        on.Follow(Place.None);
        Assert.Equal("[hooks] on 1, frame jobs 1, listeners 0", Assert.Single(lines));
        at += ZoneSwitch.ClosingMs;
        on.CloseDue();
        on.CloseDue();

        Assert.Equal("[hooks] on 0, frame jobs 0, listeners 0, 15 s after leaving", lines[1]);
        Assert.Equal(2, lines.Count);
    }

    [Fact]
    public void TheLogCountsListenersAndNeverCountsAPartAddedAgainTwice()
    {
        var lines = new List<string>();
        var on = new ZoneSwitch(() => 0, warnings.Add, lines.Add);
        on.Follow(Place.Zone);
        for (var round = 0; round < 3; round++) // Sharing off and on again.
        {
            var chat = on.Add(ZonePart.GameChat, () => { }, () => { }, listeners: 1);
            var job = on.Add(ZonePart.ActorMessages, () => { }, () => { }, jobs: 1);
            on.Follow(Place.Zone); // The next frame, same place.
            on.Follow(Place.Zone);
            Assert.Equal("[hooks] on 0, frame jobs 1, listeners 1", lines[^1]);
            chat();
            job();
            on.Follow(Place.Zone);
            Assert.Equal("[hooks] on 0, frame jobs 0, listeners 0", lines[^1]);
        }
        Assert.Equal(6, lines.Count);
    }

    // ---- the built file ----

    // The only things that may be started without the switch. All of them cost nothing while nothing happens, and none is a hook.
    private static readonly string[] Stays =
    [
        "ForayService..ctor IClientState.add_TerritoryChanged",
        "ForayService..ctor IClientState.add_Login",
        "ForayService..ctor IClientState.add_Logout",
        "Plugin..ctor IUiBuilder.add_Draw",
        "Plugin..ctor IUiBuilder.add_OpenMainUi",
        "Plugin..ctor IUiBuilder.add_OpenConfigUi",
        "ChecklistWindow.OnOpen IFramework.add_Update", // While its window is open.
        // One look a second in Eureka and the Horns, so the live tracker knows the whole visit (docs/LIVE_TRACKER.md). Not in the published build.
        "LiveTrackerService.Listen IFramework.add_Update",
        "LiveTrackerService..ctor IClientState.add_TerritoryChanged",
        "LiveTrackerService..ctor IClientState.add_Logout"
    ];

    [Fact]
    public void InTheBuiltPluginOnlyTheSwitchTurnsAHookAListenerOrAFrameJobOn()
    {
        using var file = File.OpenRead(PluginFile());
        using var pe = new PEReader(file);
        var md = pe.GetMetadataReader();
        var starts = new Dictionary<int, string>();
        var switchAdds = new HashSet<int>();
        foreach (var handle in md.MemberReferences)
        {
            var member = md.GetMemberReference(handle);
            var name = md.GetString(member.Name);
            var owner = member.Parent.Kind == HandleKind.TypeReference
                ? md.GetString(md.GetTypeReference((TypeReferenceHandle)member.Parent).Name) : "Hook";
            var space = member.Parent.Kind == HandleKind.TypeReference
                ? md.GetString(md.GetTypeReference((TypeReferenceHandle)member.Parent).Namespace) : "Dalamud";
            if (space.StartsWith("Dalamud", StringComparison.Ordinal) && (name.StartsWith("add_", StringComparison.Ordinal) || name is "RegisterListener" or "HookFromAddress" ||
                                                                       owner == "Hook" && name == "Enable"))
                starts[MetadataTokens.GetToken(handle)] = $"{owner}.{name}";
        }
        for (var row = 1; row <= md.GetTableRowCount(TableIndex.MethodSpec); row++)
            if (starts.TryGetValue(MetadataTokens.GetToken(md.GetMethodSpecification(MetadataTokens.MethodSpecificationHandle(row)).Method), out var generic))
                starts[0x2B000000 | row] = generic;
        var bodies = new List<(string Name, byte[] Code)>();
        var turnOns = new Dictionary<int, string>();
        foreach (var handle in md.MethodDefinitions)
        {
            var method = md.GetMethodDefinition(handle);
            var name = md.GetString(method.Name);
            var type = md.GetString(md.GetTypeDefinition(method.GetDeclaringType()).Name);
            if (method.RelativeVirtualAddress != 0)
                bodies.Add(($"{type}.{name}", pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!));
            if (name.Contains("TurnOn", StringComparison.Ordinal) && type != "ZoneSwitch")
                turnOns[MetadataTokens.GetToken(handle)] = $"{type}.{name}";
            if (type == "ZoneSwitch" && name == "Add")
                switchAdds.Add(MetadataTokens.GetToken(handle));
        }

        var outside = new List<string>();
        var enables = 0;
        var given = new HashSet<string>();
        foreach (var (name, code) in bodies)
        {
            var hands = Tokens(code, 0xFE, 0x06).Select(t => turnOns.GetValueOrDefault(t)).OfType<string>().ToList();
            if (hands.Count > 0 && (Calls(code).Any(switchAdds.Contains) || name.EndsWith(".LoadConfig", StringComparison.Ordinal)))
                given.UnionWith(hands);
            foreach (var token in Calls(code))
            {
                if (turnOns.TryGetValue(token, out var direct) && !name.Contains("TurnOn", StringComparison.Ordinal) && !name.Contains("DisplayClass", StringComparison.Ordinal))
                    outside.Add($"{name} calls {direct}");
                if (!starts.TryGetValue(token, out var start))
                    continue;
                if (start == "Hook.Enable") enables++;
                if (!name.Contains("TurnOn", StringComparison.Ordinal) && !Stays.Contains($"{name} {start}") &&
                    !name.EndsWith("Probe`1.Install", StringComparison.Ordinal) && !name.Contains("<Make>")) // Developer builds: called by TurnOn alone.
                    outside.Add($"{name} {start}");
            }
        }
        Assert.Empty(outside);
        Assert.True(enables >= 4, "The search no longer finds the hooks.");
        Assert.Subset(given, turnOns.Values.Where(n => !n.Contains(">b__", StringComparison.Ordinal) && !n.Contains("DisplayClass", StringComparison.Ordinal) && !n.StartsWith("ObserverHooks.", StringComparison.Ordinal)).ToHashSet());
    }

    /// <summary>A teleport inside the zone shows a loading screen, and rewards come in then. It must not turn anything off.</summary>
    [Fact]
    public void ALoadingScreenOrAMissingCharacterIsNotLeaving()
    {
        var source = File.ReadAllText(Path.Combine(Path.GetDirectoryName(PluginFile())!, "..", "..", "..", "Services", "ForayService.cs"));
        var at = source.IndexOf("internal void Follow()", StringComparison.Ordinal);
        var body = source[at..source.IndexOf("plugin.Zones.Follow(place);", at, StringComparison.Ordinal)];
        foreach (var word in new[] { "IsLoading", "IsReceiving", "IsInRecordable", "IsInTerritory", "LocalPlayer", "MapId", "condition" })
            Assert.DoesNotContain(word, body);
    }

    /// <summary>The first thing every hook does is look at its flag. Before that no count, no clock and no lookup.</summary>
    [Fact]
    public void EveryHookLooksAtItsFlagFirst()
    {
        var services = Path.Combine(Path.GetDirectoryName(PluginFile())!, "..", "..", "..", "Services");
        var seen = 0;
        foreach (var file in Directory.GetFiles(services, "*Hook*.cs"))
        {
            var text = File.ReadAllText(file);
            foreach (var hook in System.Text.RegularExpressions.Regex.Matches(text, @"(?:HookFromAddress<[^;]*?>\(\s*[^;]*?, |Value, )(\w+)\)")
                         .Select(m => m.Groups[1].Value).Distinct())
            {
                var body = System.Text.RegularExpressions.Regex.Match(text, @"void " + hook + @"\([^)]*\)\s*\{\s*(?<first>[^\r\n]*)[\r\n\s]*(?<second>[^\r\n]*)");
                Assert.True(body.Success, hook);
                var first = body.Groups["first"].Value;
                Assert.True(first.StartsWith("if (!intercept)", StringComparison.Ordinal) ||
                            first.StartsWith("original(", StringComparison.Ordinal) && body.Groups["second"].Value.StartsWith("if (!intercept)", StringComparison.Ordinal),
                    $"{Path.GetFileName(file)} {hook}");
                seen++;
            }
        }
        Assert.Equal(12, seen);
    }

    private static IEnumerable<int> Calls(byte[] code) => Tokens(code, 0x28).Concat(Tokens(code, 0x6F));

    private static IEnumerable<int> Tokens(byte[] code, params byte[] op)
    {
        for (var i = 0; i + op.Length + 4 <= code.Length; i++)
            if (code.AsSpan(i, op.Length).SequenceEqual(op))
                yield return BitConverter.ToInt32(code, i + op.Length);
    }

    private static string PluginFile([CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "XivForays.Plugin", "bin", "x64", "Release", "XivForays.Plugin.dll");
}
