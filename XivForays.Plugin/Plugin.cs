using System;
using System.Linq;
#if XIVFORAYS_DEV
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
#endif
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Microsoft.Extensions.DependencyInjection;
using XivMate.DataGathering.Forays.Dalamud.Extensions;
using XivMate.DataGathering.Forays.Dalamud.Gathering;
using XivMate.DataGathering.Forays.Dalamud.Gathering.Enemy;
using XivMate.DataGathering.Forays.Dalamud.Gathering.Fate;
using XivMate.DataGathering.Forays.Dalamud.Services;
using XivMate.DataGathering.Forays.Dalamud.Windows;
using XivMate.DataGathering.Forays.Dalamud.Windows.Tabs;

namespace XivMate.DataGathering.Forays.Dalamud;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService]
    internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;

    [PluginService]
    internal static ITextureProvider TextureProvider { get; private set; } = null!;

    [PluginService]
    internal static ICommandManager CommandManager { get; private set; } = null!;

    [PluginService]
    internal static IClientState ClientState { get; private set; } = null!;

    [PluginService]
    internal static ICondition Condition { get; private set; } = null!;
    [PluginService]
    internal static IChatGui ChatGui { get; private set; } = null!;

    [PluginService]
    internal static IGameGui GameGui { get; private set; } = null!;

    [PluginService]
    internal static IDataManager DataManager { get; private set; } = null!;

    [PluginService]
    internal static IPluginLog Log { get; private set; } = null!;

    [PluginService]
    internal static IFateTable FateTable { get; private set; } = null!;

    [PluginService]
    internal static IObjectTable ObjectTable { get; private set; } = null!;

    [PluginService]
    internal static IFramework Framework { get; private set; } = null!;

    [PluginService]
    internal static IPartyList PartyList { get; private set; } = null!;

    [PluginService]
    internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;

    [PluginService]
    internal static ITargetManager TargetManager { get; private set; } = null!;

    [PluginService]
    internal static IGameInteropProvider GameInterop { get; private set; } = null!;

    [PluginService]
    internal static IGameInventory GameInventory { get; private set; } = null!;

#if XIVFORAYS_DEV
    [PluginService]
    internal static IToastGui ObserverToasts { get; private set; } = null!;
#endif

    private const string CommandName = "/xivforays";

    public Configuration.Configuration Configuration { get; init; }

    /// <summary>One copy records per game process (job 1508G). Created first so every capture gate can see it.</summary>
    internal Core.RecorderLease? RecorderLease { get; private set; }

    public readonly WindowSystem WindowSystem = new("XivMate");
    private readonly Core.PluginLifetime lifetime;
    private ServiceProvider provider = null!;
    private ConfigWindow ConfigWindow { get; init; }
    private MainWindow MainWindow { get; init; }
    private ChecklistWindow ChecklistWindow { get; init; }
    private CollectorOverlayService CollectorOverlay { get; init; }
    private readonly LiveTrackerPanel? liveTracker;
    internal LiveTrackerPanel? TrackerPanel => liveTracker;
    internal LiveTrackerService Tracker => provider.GetRequiredService<LiveTrackerService>();

    // Straight to the browser. Where no page can open yet, the home window says why.
    private void OpenLiveTracker()
    {
        var ready = Tracker.ZoneHere != null && Configuration.CanCrowdsourceData && Configuration.TrackerOn();
        if (ready)
            Tracker.Open(Configuration);
        // Switched off, the window has the tick box.
        if (!ready || Tracker.PageLink(Tracker.PageAddress(Configuration)) == null)
            MainWindow.IsOpen = true;
    }
#if XIVFORAYS_ROUTE
    internal CollectorOverlayService RouteOverlay => CollectorOverlay;
#endif
#if DEV_SCANNER
    private Dev.ScannerHost? devScanner;
#endif
#if XIVFORAYS_DEV
    private readonly Core.ObserverLog observerLog;
    private readonly ObserverHooks observerHooks;
    private readonly ForayService observerForays;
    private readonly ObserverSampler observerSampler;
    private long lastObserverDrops;
    private bool observerFullShown;

    internal string ObserverStatus => observerHooks.StatusLine;
    internal IReadOnlyList<string> UnattachedObserverHooks => observerHooks.UnattachedHooks;
    internal Core.DebugStatus.Recorder RecorderStatus =>
        new(observerLog.Enabled, observerHooks.InScope, observerLog.FileName != null, observerLog.Records, observerLog.Dropped);
#endif

    public Plugin()
    {
        lifetime = new Core.PluginLifetime(ReleaseLease, m => Log?.Warning(m));
        try
        {
            RecorderLease = new Core.RecorderLease(() => Core.RecorderLease.OpenSlot(),
                () => Environment.TickCount64, m => Log?.Warning(m));
        }
        catch (Exception)
        {
            Core.PluginLifetime.TryStop(ReleaseLease, m => Log?.Warning(m));
            RecorderLease = null; // fail open: record as before
        }
        try
        {
            Configuration = PluginInterface.GetPluginConfig() as Configuration.Configuration ??
                            new Configuration.Configuration();
            if (Configuration.MigrateOverlay() | Configuration.MigrateHud())
                PluginInterface.SavePluginConfig(Configuration);
            Core.LogNotes.Full = Configuration.FullLogNotes;

            lifetime.OnStop(Zones.Add(Core.ZonePart.Lease, TurnOnLease, () => Framework.Update -= TickRecorderLease, jobs: 1));
            SetupServices();
            var control = provider.GetRequiredService<ActorDeathHook>();
            var appraisalHook = new AppraisalHook(GameInterop, Framework, provider.GetRequiredService<ForayService>(),
                () => Configuration.CanCrowdsourceData, Log, control.Appraisals, control.FactBasis, () => control.ReadsDiscards, Zones);
            lifetime.OnStop(appraisalHook.Dispose);
            InitializeModules();
            lastUploadScope = provider.GetRequiredService<ApiService>().Scope;

            MainWindow = provider.GetRequiredService<MainWindow>();
            ChecklistWindow = provider.GetRequiredService<ChecklistWindow>();
            CollectorOverlay = provider.GetRequiredService<CollectorOverlayService>();
            CollectorOverlay.ApplyConfig(Configuration);
    #if XIVFORAYS_DEV
            observerForays = provider.GetRequiredService<ForayService>();
            observerSampler = provider.GetRequiredService<ObserverSampler>();
            observerLog = new Core.ObserverLog(DevLogPath("observer.log"), PluginInterface.Manifest.AssemblyVersion.ToString());
            lifetime.OnStop(observerLog.Dispose);
            // Dev builds record the raw observer file from load (job 2243E). Friends/release builds never compile this (XIVFORAYS_DEV).
            observerLog.Enabled = true;
            observerHooks = new ObserverHooks(GameInterop, Log, observerLog, provider.GetRequiredService<ActorDeathHook>(), provider.GetRequiredService<ActionDamageHook>(), Zones);
            lifetime.OnStop(observerHooks.Dispose);
            // Job 2044C: raw messages around rewards and deaths. Stopped first, before the file it writes to.
            var observerMessages = new ObserverMessageHook(GameInterop, Log, observerLog, AddonLifecycle, ObserverToasts, Zones,
                DataManager.GameData.Repositories.TryGetValue("ffxiv", out var game) ? game.Version : null);
            lifetime.OnStop(observerMessages.Dispose);
            observerHooks.Messages = observerMessages;
            lifetime.OnStop(Zones.Add(Core.ZonePart.Diagnostics, TurnOnObserverScope, () =>
            {
                Framework.Update -= UpdateObserverScope;
                Condition.ConditionChange -= ClearObserverScopeOnTransition;
                ClearObserverScope();
                observerSampler.Update(null);
            }, jobs: 1, listeners: 1));
    #endif
    #if DEV_SCANNER
            // Developer-only read-only value scanner; not part of the published build.
            devScanner = new Dev.ScannerHost(Framework, CommandManager, Log, GameGui, System.IO.Path.Combine(PluginInterface.GetPluginConfigDirectory(), "dev-scanner"));
            lifetime.OnStop(devScanner.Dispose);
    #endif

            var tabs = provider.GetServices<ITab>();
            ConfigWindow = new ConfigWindow(this, tabs, Log);
            lifetime.OnStop(ConfigWindow.Dispose);
            lifetime.OnStop(WindowSystem.RemoveAllWindows);
            WindowSystem.AddWindow(ConfigWindow);
            WindowSystem.AddWindow(MainWindow);
            WindowSystem.AddWindow(ChecklistWindow);
            var liveService = provider.GetRequiredService<LiveTrackerService>();
            liveService.Follow(Configuration);
            liveTracker = new LiveTrackerPanel(this, liveService);
            lifetime.OnStop(() => Framework.Update -= ChecklistWindow.RefreshContext);

            // Install UI entry points last so shutdown detaches them before removing any window.
            if (RegisterCommands())
                lifetime.OnStop(() => CommandManager.RemoveHandler(CommandName));
            PluginInterface.UiBuilder.OpenMainUi += ToggleMainUI;
            lifetime.OnStop(() => PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUI);
            PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUI;
            lifetime.OnStop(() => PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUI);
            PluginInterface.UiBuilder.Draw += DrawUI;
            lifetime.OnStop(() => PluginInterface.UiBuilder.Draw -= DrawUI);

            // Last, so a load that fails halfway has turned nothing on. First out, so closing turns everything off at once.
            lifetime.OnStop(Zones.Stop);
            Loaded = true;
            provider.GetRequiredService<ForayService>().Follow();

            if (string.IsNullOrWhiteSpace(Configuration.SystemConfiguration.ApiKey))
            {
                Log.Info("No API key found, opening the home window");
                MainWindow.IsOpen = true;
            }
        }
        catch (Exception)
        {
            Dispose();
            throw;
        }
    }

#if XIVFORAYS_DEV
    private void TurnOnObserverScope()
    {
        Condition.ConditionChange += ClearObserverScopeOnTransition;
        Framework.Update += UpdateObserverScope;
    }

    private void ClearObserverScope()
    {
        observerHooks.InScope = false;
        observerHooks.Messages?.Scope(false, 0);
    }

    private void ClearObserverScopeOnTransition(ConditionFlag flag, bool value)
    {
        if (value && flag is (ConditionFlag.BetweenAreas or ConditionFlag.BetweenAreas51))
            ClearObserverScope();
    }

    private void UpdateObserverScope(IFramework framework)
    {
        Core.ObserverGroup.NextUpdate();
        try
        {
            var inScope = observerLog.Enabled && Configuration.CanCrowdsourceData &&
                          observerForays.IsInRecordableTerritory() && ObjectTable.LocalPlayer != null;
            observerHooks.InScope = inScope;
            observerHooks.Messages?.Scope(inScope, ClientState.TerritoryType);
            if (!observerFullShown && (observerLog.Full || observerHooks.Messages is { RawFull: true }))
            {
                observerFullShown = true;
                ChatGui.PrintError(observerLog.Full
                    ? "XivForays test recording STOPPED: the local files reached their size limit. Nothing was deleted."
                    : "XivForays test recording: raw messages STOPPED at their size limit. The other lines go on. Nothing was deleted.");
            }
            var drops = observerLog.Dropped;
            if (drops != lastObserverDrops)
            {
                provider.GetRequiredService<Core.PacketLedger>().MarkGap("observer");
                lastObserverDrops = drops;
            }
            observerSampler.Update(inScope ? observerForays.VisitId : null);
        }
        catch (Exception)
        {
            observerSampler.Update(null);
            observerHooks.InScope = false;
        }
    }
#endif

    /// <summary>Every hook, listener and timer that belongs to a zone hangs on this one switch.</summary>
    internal Core.ZoneSwitch Zones { get; } = new(() => Environment.TickCount64, m => Log.Warning(m), m => Log.Information(m));

    /// <summary>Everything is in place, so the switch may turn parts on.</summary>
    internal bool Loaded { get; private set; }

    private void TurnOnLease() => Framework.Update += TickRecorderLease;

    // Another copy may take over or give way at any moment inside the zone, so the switch follows each frame there.
    private void TickRecorderLease(IFramework framework)
    {
        RecorderLease?.Tick();
        provider.GetRequiredService<ForayService>().Follow();
    }

    private void SetupServices()
    {
        var services = ConfigureServices();
        provider = services.BuildServiceProvider();
        lifetime.OnStop(provider.Dispose);
        Core.SlowPart.Warn = message => Log.Warning(message);
        // The first use of the record's JSON form builds it, which took too long to happen on the first record.
        _ = System.Threading.Tasks.Task.Run(() => Core.ObservationBatcher.SerializedSize(new Models.Observation()));
        var quiet = Core.QuietSummary.Shared;
        // Read every ten minutes; written once an hour unless full notes are on.
        var memoryReport = new Core.MemoryReport("XivForays", m =>
            {
                if (quiet.Due(Environment.TickCount64) || Core.LogNotes.Full)
                    Log.Information(quiet.Take() is { } held ? m + "; " + held : m);
            }
#if XIVFORAYS_DEV
            , Core.HookMeter.Take
#endif
        );
        // Registered first, so it runs after the report has stopped: what was still held is not lost.
        lifetime.OnStop(() => { if (quiet.Take() is { } held) Log.Information("XivForays stopping; " + held); });
        lifetime.OnStop(memoryReport.Dispose);
        memoryReport.Start();
    }

    private void InitializeModules()
    {
        var modules = provider.GetServices<IModule>();
        foreach (var module in modules)
        {
            module.LoadConfig(Configuration);
        }
    }

    /// <summary>
    /// The local log file in the plugin's folder, in dev builds only (XIVFORAYS_DEV, job 2318S). Release builds do not
    /// compile it: FateRewardLog and LightGainLog get no path, keep their tables in memory and write nothing to disk.
    /// </summary>
#if XIVFORAYS_DEV
    private static string? DevLogPath(string name)
    {
        try
        {
            return System.IO.Path.Combine(PluginInterface.GetPluginConfigDirectory(), name);
        }
        catch (Exception)
        {
            return null; // the local file is optional
        }
    }
#endif

    private bool RegisterCommands()
    {
        return CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = Core.PluginCommands.Help
        });
    }

    private ServiceCollection ConfigureServices()
    {
        var services = new ServiceCollection();

        services.AddSingleton(this);
        services.AddSingleton(TextureProvider);
        services.AddSingleton(ChatGui);
        services.AddSingleton(Condition);
        services.AddSingleton(PluginInterface);
        services.AddSingleton(CommandManager);
        services.AddSingleton(ClientState);
        services.AddSingleton(DataManager);
        services.AddSingleton(Framework);
        services.AddSingleton(FateTable);
        services.AddSingleton(ObjectTable);
        services.AddSingleton(PartyList);
        services.AddSingleton(Log);
        services.AddSingleton(GameGui);
        services.AddSingleton(AddonLifecycle);
        services.AddSingleton(TargetManager);
        services.AddSingleton(GameInventory);
        var warnings = new Core.BufferWarnings(m => Log.Warning(m));
        services.AddSingleton(warnings);
#if XIVFORAYS_DEV
        Core.LineAppender.Warnings = warnings;
        lifetime.OnStop(() => Core.LineAppender.Warnings = null);
        lifetime.OnStop(() => Core.LineAppender.Flush(1000));
#endif
        services.AddSingleton<Core.FateRewardWindow>();
        services.AddSingleton<Core.FateRewardTracker>();
#if XIVFORAYS_DEV
        services.AddSingleton(_ => new Core.FateRewardLog(DevLogPath("fate-rewards.log")));
        services.AddSingleton<ObserverSampler>();
#else
        services.AddSingleton(_ => new Core.FateRewardLog(null)); // release: in memory only, no local file
#endif
        services.AddSingleton<FateModule>();
        // A failing service disposer must not prevent cancellation of the remaining workers.
        var scheduler = new SchedulerService(Framework, Log, Zones);
        lifetime.OnStop(scheduler.Dispose);
        services.AddSingleton(scheduler);
        services.AddSingleton(Zones);
        services.AddSingleton<TerritoryService>();
        services.AddSingleton<ApiService>();
        services.AddSingleton<PoseCaptureService>();
        services.AddSingleton<PlayerContextSampler>();
#if XIVFORAYS_DEV
        services.AddSingleton(_ => new Core.LightGainLog(DevLogPath("light-gains.log")));
#else
        services.AddSingleton(_ => new Core.LightGainLog(null)); // release: in memory only, no local file
#endif
        services.AddSingleton<EnemyTrackingService>();
        services.AddSingleton<EnemyLocationGatherer>();
        services.AddSingleton<ForayService>();
        services.AddSingleton(_ => new Core.PacketLedger(() => Log.Warning("Packet capture disabled.")));
        services.AddSingleton(sp => new ActionDamageHook(GameInterop, Framework, PartyList, ObjectTable,
            sp.GetRequiredService<ForayService>(), () => Configuration.CanCrowdsourceData, Log, Zones));
        services.AddSingleton(sp =>
        {
            // Resolve dependencies before installing the hook so a failed resolution cannot strand it.
            var enemies = sp.GetRequiredService<EnemyTrackingService>();
            var observations = sp.GetRequiredService<ObservationService>();
            var damage = sp.GetRequiredService<ActionDamageHook>();
            damage.OwnLibra = enemies.LibraCast;
            damage.OwnUses = (observations.GetContext, observations.Record);
            return new ActorDeathHook(GameInterop, Framework, sp.GetRequiredService<ForayService>(),
                () => Configuration.CanCrowdsourceData, Log, sp.GetRequiredService<Core.PacketLedger>(), damage,
                (seq, tick, target, killer, second, proof) =>
                {
                    var packet = Core.DamageRecords.OnDeath(enemies.DeathPacket(seq, tick, target, killer, second, PartyList, proof),
                        damage.AtDeath(seq), damage.Why);
                    packet = Core.DamageRecords.Fight(packet, damage.FightAt(seq), damage.Why);
                    observations.Record(packet);
                    return packet;
                }, Zones)
            { SnapshotProvider = enemies.SnapshotEnemyState, RecordFact = observations.Record };
        });
        services.AddSingleton<CollectorOverlayService>();
        services.AddSingleton<LiveTrackerService>();
        services.AddAllTypesImplementing<ITab>();
        services.AddSingleton<ObservationService>();
        services.AddSingleton<ChecklistService>();
        services.AddSingleton<IModule>(sp => sp.GetRequiredService<ObservationService>());
        services.AddSingleton<IModule>(sp => sp.GetRequiredService<FateModule>());
        services.AddSingleton<IModule>(sp => sp.GetRequiredService<EnemyLocationGatherer>());
        services.AddSingleton<IModule, ForaySignalModule>();
        services.AddSingleton<MainWindow>();
        services.AddSingleton<ChecklistWindow>();
        return services;
    }

    internal bool IsDisposed => lifetime.IsDisposed;

    private void ReleaseLease()
    {
        RecorderLease?.Dispose();
    }

    public void Dispose() => lifetime.Dispose();

    private void OnCommand(string command, string args)
    {
#pragma warning disable CS8524 // A number without a name never comes out of Read. A command without an answer (CS8509) is an error.
        Action answer = Core.PluginCommands.Read(args) switch
        {
            Core.PluginCommand.Main => ToggleMainUI,
            Core.PluginCommand.Unknown => () => ChatGui.Print(Core.PluginCommands.UnknownReply),
            Core.PluginCommand.Config => ToggleConfigUI,
            Core.PluginCommand.Checklist => Configuration.ShowChecklist
                ? ChecklistWindow.Toggle
                : () => ChatGui.Print("XivForays: the Eureka checklist is off. Turn it on in /xivforays config."),
            Core.PluginCommand.Mark => () => RecordMark(Core.FieldMark.Parse(args) ?? default),
            Core.PluginCommand.Tracker => OpenLiveTracker,
#if XIVFORAYS_OWN
            Core.PluginCommand.Quest => () => RecordQuestNote(Core.QuestNote.Parse(args) ?? ""),
#endif
#if XIVFORAYS_DEV
            Core.PluginCommand.Observer => () => SetObserver(args),
#endif
        };
#pragma warning restore CS8524
        answer();
    }

#if XIVFORAYS_DEV
    private void SetObserver(string args)
    {
        var parts = args.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 && parts[1].Equals("on", StringComparison.OrdinalIgnoreCase))
            observerLog.Enabled = true;
        else if (parts.Length == 2 && parts[1].Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            observerLog.Enabled = false;
            observerHooks.InScope = false;
        }
        else if (parts.Length != 1)
        {
            ChatGui.Print("Usage: /xivforays observer [on|off]");
            return;
        }
        ChatGui.Print((observerLog.Enabled ? "Observer: on" : "Observer: off") + "\n" + observerHooks.Messages?.Status);
    }
#endif

    /// <summary>
    /// Kind 27 (field work P6): "/xivforays mark E S" records the two numbers with the shared context, only while
    /// recording (sharing on and in a recorded zone). One local chat line says whether it was recorded; it is never sent.
    /// </summary>
    private void RecordMark(Core.FieldMarkArgs mark)
    {
        var recorded = mark.Experiment is { } experiment && mark.Step is { } step && TryRecordMark(experiment, step);
        ChatGui.Print(Core.FieldMark.Reply(mark, recorded));
    }

    internal bool CanRecordMark() =>
        Configuration.CanCrowdsourceData && provider.GetRequiredService<ObservationService>().Enabled &&
        ObjectTable.LocalPlayer != null && provider.GetRequiredService<ForayService>().IsInRecordableTerritory();

    internal bool TryRecordMark(int experiment, int step)
    {
        try
        {
            if (!CanRecordMark())
                return false;
            var observations = provider.GetRequiredService<ObservationService>();
            return observations.TryRecord(Core.FieldMark.Record(observations.GetContext(), experiment, step));
        }
        catch (Exception ex)
        {
            Log.Warning($"Field mark failed ({ex.GetType().Name}).");
            return false;
        }
    }

#if XIVFORAYS_OWN
    /// <summary>Kind 31: "/xivforays quest note". One local chat line says whether it was recorded; it is never sent.</summary>
    private void RecordQuestNote(string note)
    {
        var outcome = Core.QuestNoteOutcome.Failed;
        try
        {
            var module = provider.GetServices<Gathering.IModule>().OfType<Gathering.ForaySignalModule>().FirstOrDefault();
            if (module != null)
                outcome = module.RecordQuestNote(note);
        }
        catch (Exception ex)
        {
            Log.Warning($"Quest note failed ({ex.GetType().Name}).");
        }

        ChatGui.Print(Core.QuestNote.Reply(outcome));
    }
#endif

    // Job 1350F: warns (rate limited) when the UiBuilder draw handlers take over 2 ms.
    private System.Action? drawWindows, drawOverlay; // cached: no delegate allocation per frame
    private Core.HandlerTimer? drawTimerField;
    private Core.HandlerTimer drawTimer => drawTimerField ??= new Core.HandlerTimer(message => Log.Warning(message), quiet: Core.QuietSummary.Shared);

    private Core.UploadScope lastUploadScope;

    // Record-in changes save directly from the settings window without reloading modules.
    private void RefreshUploadScope()
    {
        var scope = provider.GetRequiredService<ApiService>().Scope;
        if (scope == lastUploadScope)
            return;
        provider.GetRequiredService<ObservationService>().RefreshConsent();
        provider.GetRequiredService<FateModule>().RefreshConsent();
        provider.GetRequiredService<EnemyLocationGatherer>().RefreshConsent();
        // Forget what was seen before the click now: a tick later would also drop what was recorded since a retick.
        provider.GetRequiredService<EnemyLocationGatherer>().FollowRecording();
        provider.GetRequiredService<FateModule>().FollowRecording();
        provider.GetServices<Gathering.IModule>().OfType<Gathering.ForaySignalModule>().First().FollowRecording();
        lastUploadScope = scope;
    }

    private void DrawUI()
    {
        if (IsDisposed)
            return;
        using (Core.SlowPart.Draw("all windows"))
            drawTimer.Measure("windows", drawWindows ??= WindowSystem.Draw);
        if (IsDisposed) // A settings change can fail while restarting modules inside the draw callback.
            return;
        RefreshUploadScope();
        provider.GetRequiredService<ForayService>().Follow(); // A tick or the sharing box may just have changed.
        provider.GetRequiredService<ObservationService>().ShowNotices();
        if (!Zones.Here.HasFlag(Core.Place.Map))
            return;
#if XIVFORAYS_DEV
        CollectorOverlay.DrawnOnMap = 0;
        var meter = Core.HookMeter.Start();
#endif
        using (Core.SlowPart.Draw("collector overlay"))
            drawTimer.Measure("collector overlay", drawOverlay ??= CollectorOverlay.Draw);
#if XIVFORAYS_DEV
        Core.HookMeter.Stop(CollectorOverlay.DrawnOnMap switch
        {
            0 => "overlay, no map markers", <= 100 => "overlay, to 100 map markers", <= 400 => "overlay, to 400 map markers",
            _ => "overlay, over 400 map markers"
        }, meter);
#endif
    }

    public void ToggleConfigUI() => ConfigWindow.Toggle();
    public void ToggleMainUI() => MainWindow.Toggle();

    public void ReloadModules() => lifetime.Start(() =>
    {
        RefreshUploadScope();
#if XIVFORAYS_DEV
        observerHooks.InScope = false;
#endif
        InitializeModules();
        CollectorOverlay.ApplyConfig(Configuration);
    });
}
