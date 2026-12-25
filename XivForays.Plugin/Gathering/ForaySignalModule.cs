using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using XivMate.DataGathering.Forays.Dalamud.Services;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

internal sealed partial class ForaySignalModule(
    IChatGui chatGui,
    IFramework framework,
    IObjectTable objects,
    IDataManager data,
    IPartyList partyList,
    IFateTable fateTable,
    ForayService forayService,
    ObservationService observations,
    ChecklistService checklist,
    PlayerContextSampler playerContext,
    EnemyTrackingService enemies,
    ActorDeathHook actorDeath,
    ActionDamageHook damage,
    ZoneSwitch zones,
    PacketLedger ledger,
    FateRewardWindow fateRewards,
    SchedulerService scheduler,
    ICommandManager commands,
    LightGainLog lightLog,
    FateRewardTracker rewardTracker,
    FateRewardLog rewardLog,
    IAddonLifecycle addonLifecycle,
    ITargetManager targets,
    ICondition condition,
    IGameInventory gameInventory,
    BufferWarnings bufferWarnings,
    IPluginLog log
#if XIVFORAYS_DEV
    , ObserverSampler observerSampler
#endif
    ) : IModule
{
    /// <summary>How often an unresolved defeat notice looks for its enemy again.</summary>
    private const int DefeatResolveMs = 100;

    private readonly LootPairing lootPairing = new();
    private LootIntake? lootIntakeRoute;
    private LootIntake lootIntake
    {
        get
        {
            FollowLootPairing();
            return lootIntakeRoute ??= new LootIntake(lootPairing);
        }
    }

    private int lootPairingVersion = -1;

    /// <summary>
    /// Pairing tokens belong to one Record in period: the first use after the toggle drops the old ones, before either route
    /// reads them, so an old token cannot hide a new notice and a new token is never dropped.
    /// </summary>
    private void FollowLootPairing()
    {
        if (lootPairingVersion == forayService.RecordingVersion) return;
        if (lootPairingVersion >= 0) lootPairing.Clear();
        lootPairingVersion = forayService.RecordingVersion;
    }
    private readonly DropLinker linker = new();
    private readonly CofferWait cofferWait = new();
    private readonly LightTracker light = new();
    private readonly FateCompletionWatch fateWatch = new();
    private readonly ChainEndDetector chainEnd = new();
    private readonly RecordingWatch recording = new();
    private long noticeOrdinal;
    private readonly KettleLightValueSource lightSource = new(log, () => data.GameData.Repositories.TryGetValue("ffxiv", out var repo) ? repo.Version : null, EurekaDirectorAddress);
#if DEV_SCANNER
    // Developer builds only: one Dalamud log line per kettle record and /xfkettle (local chat echo of the last 5).
    private Dev.KettleDevLog? kettleDev = new(commands, chatGui, log);
#endif
    private readonly Lazy<long?> gameVersion = new(() =>
        LogNotices.GameVersionNumber(data.GameData.Repositories.TryGetValue("ffxiv", out var repo) ? repo.Version : null));
    private Dictionary<ulong, TreasureSample> treasures = new();
    private Dictionary<ushort, Observation> encounters = new();
    private readonly HashSet<ushort> joinedEncounters = new();
    private int encounterVersion;
    private readonly PortalTracker portals = new();
    private Guid visitId;
    private long lastHeartbeat;
    private (Observation Context, Vector3 Position, ushort? Server, long SinceHeartbeatMs)? lastSeen;
    private long lastPortalScan;
    private long lastContextRead;
    private readonly TreasureClassCache treasureClasses = new();
    private Dictionary<ulong, TreasureSample> treasureSpare = new();
    private readonly List<PortalSnapshot> portalTable = new();
    private bool lootListening;

    public bool Enabled { get; private set; }

    private void StopStep(System.Action stop) => PluginLifetime.TryStop(stop, m => log.Warning(m));

    public void LoadConfig(Configuration.Configuration configuration)
    {
        if (Enabled == configuration.CanCrowdsourceData)
            return;

        Enabled = configuration.CanCrowdsourceData;
        if (Enabled)
        {
            ledger.Settled += LedgerSettled;
            ClearExp();
            Listen(ZonePart.GameChat, TurnOnChat, () => chatGui.ChatMessage -= OnGameNotice, listeners: 1);
            Listen(ZonePart.GameLines, TurnOnLines, () => chatGui.LogMessage -= OnLogMessage, listeners: 1);
            Listen(ZonePart.RewardWindow, TurnOnRewardWindow, () => addonLifecycle.UnregisterListener(OnRewardAddon), listeners: 1);
            Listen(ZonePart.BagComparison, TurnOnBags, () => gameInventory.InventoryChangedRaw -= OnInventoryChangedRaw, listeners: 1);
            Listen(ZonePart.QuestWindows, TurnOnQuests, StopQuestCapture, jobs: 1, listeners: 1);
            Listen(ZonePart.ChecklistSave, TurnOnChecklist, TurnOffChecklist, jobs: 1);
            rewardTracker.ExpCompletion += NoteExpCompletion;
            lootListening = true;
            scheduler.ScheduleOnFrameworkThread(ZonePart.SignalTimer, SignalTick, StreamRates.SignalScanMs);
            scheduler.ScheduleOnFrameworkThread(ZonePart.DefeatTimer, ResolveTick, DefeatResolveMs);
            actorDeath.Facts = new GameFacts(IsAwardRow);
        }
        else
        {
            // LoadConfig can fail midway through subscribing. A missing listener must not strand the rest.
            foreach (var takeOut in listeners)
                StopStep(takeOut);
            listeners.Clear();
            StopStep(checklist.Flush);
            // Closing the plugin takes nothing back. Sharing off does.
            if (disposing && actorDeath.Facts is { } facts)
                StopStep(() => facts.Payouts.Flush().ForEach(observations.Record));
            actorDeath.Facts = null;
            rewardTracker.ExpCompletion -= NoteExpCompletion;
            lootListening = false;
            forayService.ClearChatFilters();
            StopStep(FlushBozja);
            if (disposing) // Closing the plugin takes nothing back. Sharing off does, and drops these.
            {
                StopStep(() => cofferWait.Flush(ledger));
                StopStep(() => linker.FlushLoot(Emit));
                StopStep(() => EmitAppraisals(true));
            }
            actorDeath.Appraisals.Clear();
            lastSeen = null;
            rewardTracker.Clear();
            lastRewardSignature = null;
            lootPairing.Clear();
            cofferWait.Clear();
            linker.Clear();
            blindDefeats.Clear();
            actorDeath.Evidence.Clear();
            damage.Reset();
            StopStep(() => ledger.Reset(disposing ? "disposal" : "recording"));
            ledger.Settled -= LedgerSettled;
            ClearBurst();
            light.Clear();
            chainEnd.Clear();
            fateWatch.Observe(Guid.Empty, [], 0, 0, 0);
            ClearGains();
            fateRewards.Clear();
            // Kind 26: the matcher and the inventory subscription change on the framework thread only.
            StopContainersOnFrameworkThread();
            scheduler.CancelScheduledTask(SignalTick);
            scheduler.CancelScheduledTask(ResolveTick);
            treasures.Clear();
            encounters.Clear();
            joinedEncounters.Clear();
            potHunt.Clear();
            lastHeartbeat = 0;
            playerContext.Reset();
            syncWindow.Reset();
        }
    }

    private readonly List<System.Action> listeners = [];
    private void Listen(ZonePart part, System.Action on, System.Action off, int jobs = 0, int listeners = 0) =>
        this.listeners.Add(zones.Add(part, on, off, jobs, listeners));

    private void TurnOnChat() => chatGui.ChatMessage += OnGameNotice;
    private void TurnOnBags() => gameInventory.InventoryChangedRaw += OnInventoryChangedRaw;
    private void TurnOnChecklist() => framework.Update += checklist.EndFrame;

    private void TurnOffChecklist()
    {
        framework.Update -= checklist.EndFrame;
        checklist.Flush();
    }

    private void TurnOnLines()
    {
        chatGui.LogMessage += OnLogMessage;
        // The whole quest sheet: read before the first drop asks for it on the game thread.
        _ = System.Threading.Tasks.Task.Run(() => relicQuests.Value);
    }

    private void TurnOnRewardWindow()
    {
        addonLifecycle.RegisterListener(AddonEvent.PostSetup, FateRewardAddon, OnRewardAddon);
        addonLifecycle.RegisterListener(AddonEvent.PostRefresh, FateRewardAddon, OnRewardAddon);
    }

    /// <summary>
    /// Language-independent notices (task 2026-11-08-1353): the LogMessage row id and its integer parameters. Read-only:
    /// the message is never prevented or changed. Names of the source/target are compared in memory only.
    /// </summary>
    private void OnLogMessage(ILogMessage message)
    {
        if (message != null)
        {
#if XIVFORAYS_DEV
            var meter = HookMeter.Start();
#endif
            NoticeGate.Log(message.LogMessageId, message, ReadLogMessage);
#if XIVFORAYS_DEV
            HookMeter.Stop("line", meter);
#endif
        }
    }

    private void ReadLogMessage(ILogMessage message, uint row)
    {
        var tick = CaptureKey.TickUs();
        if (!Enabled || !framework.IsInFrameworkUpdateThread)
            return;
        var player = objects.LocalPlayer;
        if ((player == null || forayService.IsLoading) && forayService.IsReceiving())
        {
            ReadWhileLoading(message, row, tick);
            return;
        }
        if (player == null)
            return;
        var recordable = forayService.IsInRecordableTerritory();
        // The line and the result it is about are one appraisal (kind 38).
        var appraised = row == LogNotices.ExchangeDiscardedRow && forayService.RecordsAppraisals &&
                        message.TryGetIntParameter(0, out var fragment) && message.TryGetIntParameter(2, out var discarded) &&
                        actorDeath.Appraisals.Discarded(actorDeath.FactBasis, (uint)fragment, (uint)discarded, false, Environment.TickCount64);
        if (!recordable && !forayService.IsInKuganeOptIn())
            return;

#if XIVFORAYS_DEV
        if (ObserverLog.Recording && (recordable || LogNotices.IsExchange(message.LogMessageId)))
        {
            try
            {
                ObserverSampler.LogMessage(message);
                if (recordable && LogNotices.LootRows.Contains(message.LogMessageId))
                    observerSampler.Snapshot(ObserverTrigger.Loot);
                else if (recordable && ElementalExpRows.IsExpRow(message.LogMessageId))
                    observerSampler.Snapshot(ObserverTrigger.Exp);
            }
            catch (Exception)
            {
                // Local diagnostics cannot interrupt capture.
            }
        }
#endif

        try
        {
            int? Int(int index) => message.TryGetIntParameter(index, out var value) ? value : null;
            var now = Environment.TickCount64;
            var unknownExchange = LogNotices.IsExchange(row) && !NoteContainerExchange(message);
            RecordQuestNotice(message);

            if (!recordable)
            {
                RecordNotReceived(message, row, tick);
                return;
            }

            if (SyncWindow.IsSyncRow(row))
            {
                syncWindow.Zone(forayService.TerritoryId);
                syncWindow.Note(row, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), partyList.Length > 1);
            }
            PrepareLedgerScope();
            var delubrum = ForayZones.IsDelubrum(forayService.TerritoryId);
            var raid = ForayZones.IsRaid(forayService.TerritoryId, forayService.CurrentMapId);
            if (raid && row is RaidFights.SealedRow or RaidFights.UnsealedRow)
                actorDeath.Fights.Row(forayService.VisitId, row, (uint)Math.Max(0, Int(0) ?? 0), forayService.CurrentMapId, tick);
            var field = ForayZones.IsBozjaField(forayService.TerritoryId);
            NoteLedgerLine(message, row, tick, field);
            if (appraised)
                return;

            if (!field && (LogNotices.IsCofferFound(row) || LogNotices.CarrotHintLevel(row) != null))
                NoteBunnyRow(message, player.Position, now);

            if (RecordNotReceived(message, row, tick))
                return;

            // Kind 25 (field work P1): the EXP rows are recorded in full, never through the kind 23 net.
            if (row == FieldworkRows.ChallengeCompletedRow && ForayZones.IsEureka(forayService.TerritoryId))
            {
                PrepareExpScope();
                expQueue.NoteChallenge(forayService.VisitId, now);
            }
            if (ElementalExpRows.IsExpRow(row))
            {
                RecordExpNotice(row, NoticeParameters(message), tick);
                return;
            }

            if (LightGainRows.Type(row) is { } gainType)
            {
                LightPairing? packet = null;
                ledger.Guard(() => packet = ledger.PairLight(row == 3743, tick));
                RecordGainNotice(row, gainType, NoticeParameters(message), packet);
                if (KettleRows.IsKettleRow(row))
                    RecordKettleNotice(row, player.Position, packet);
                return;
            }

            if (LogNotices.Chain(row, Int) is { } chain)
            {
                RecordChain(chain.Number, chain.SecondsLeft, tick);
                return;
            }

            if (delubrum && LogNotices.Mettle(row, Int) is { } runMettle)
            {
                Emit(RaidLoot.Mettle(observations.GetContext(), runMettle, MettleBuffsNow(), tick, actorDeath.Fights));
                return;
            }
            if (raid && field && LogNotices.Mettle(row, Int) is { } raidMettle &&
                RaidLoot.WonMettle(observations.GetContext(), raidMettle, MettleBuffsNow(), tick, actorDeath.Fights) is { } wonMettle)
            {
                Emit(wonMettle);
                return;
            }

            if (field && LogNotices.Mettle(row, Int) is { } mettle)
            {
                PrepareExpScope();
                bozja.Follow(forayService.VisitId, forayService.RecordingVersion, tick);
                bozja.NoteMettle(mettle, tick, MettleBuffsNow(), WithExpCap(observations.GetContext()));
                return;
            }

            // Every numeric field receipt uses the dedicated route, including legacy item and gil rows.
            if (field && BozjaPickups.Loot(row, Int) is { } pickup)
            {
                RecordBozjaRow(row, pickup.ItemId, pickup.Quantity, now, tick);
                return;
            }

            // Item IDs and amounts use the same rows across zones. Eureka links by packet. The Occult Crescent records the
            // award packet and keeps its own source rules.
            if (!field && lootIntake.Row(forayService.VisitId, row, Int, forayService.TerritoryId, now) is { } loot)
            {
                var eureka = ForayZones.IsEureka(forayService.TerritoryId);
                var occult = ForayZones.IsOccultCrescent(forayService.TerritoryId);
                var itemRow = LogNotices.IsPacketLootRow(row) || occult && LogNotices.IsOccultPayRow(row);
                actorDeath.Awards.Read(forayService.VisitId, forayService.RecordingVersion, row, now);
                if (loot.Record)
                {
                    if (itemRow)
                        LootCounters.RowTaken();
                    RecordLoot(loot.ItemId, loot.Quantity, row, player.Position, now, eureka || occult || delubrum ? tick : null);
                }
                else if (itemRow)
                {
                    LootCounters.RowPaired();
                    // Prefer the numeric receipt while its chat copy is still held.
                    if (loot.ChatOrdinal is not { } chatOrdinal || !(eureka
                            ? burst.Revise(forayService.VisitId, chatOrdinal, held =>
                                PacketLootRecords.EnrichFromRow(held, row, checked((int)loot.ItemId), loot.Quantity, tick, ledger, LootOwnerTrack))
                            : linker.RevisePickup(forayService.VisitId, chatOrdinal, row, loot.ItemId, loot.Quantity, occult
                                ? held => PacketLootRecords.StampOccultRow(held, row, checked((int)loot.ItemId), tick, ledger)
                                : null)))
                    {
                        LootCounters.RowAfterChatGone();
                        // Its chat line's record has left already, without the row.
                        if (AwardCheck.Counts(forayService.TerritoryId, 517, row))
                            actorDeath.Awards.Sent(forayService.VisitId, row, true);
                    }
                }
                if (itemRow && eureka)
                    NoteLootRowForInventory(loot.ItemId, now);
                return;
            }

            if (row == LogNotices.DefeatRow)
            {
                ReadDefeat(message, row, field, now, tick);
                return;
            }

            if (LogNotices.IsOccultNoticeRow(row) && ForayZones.IsOccultCrescent(forayService.TerritoryId))
            {
                RecordOccultNotice(row, NoticeParameters(message), tick);
                return;
            }

            if (RecordLevelExp(message, row, field && !raid, tick))
                return;

            if (RecordUnlistedReward(message, row, unknownExchange, tick))
                return;

            var at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (!noticeNet.BeginFallback(forayService.TerritoryId, at) || !RecordNotice(row, NoticeParameters(message), at))
                actorDeath.Facts?.Line(actorDeath.FactBasis, forayService.VisitId, row, now);
        }
        catch (Exception ex)
        {
            log.Warning($"Foray notice reading failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>
    /// A reward the player could not take, in every recorded zone, live or while loading: one kind 23 record with the row and
    /// its numbers, never thinned out, with the number of its award message when there is one. Another player's line is not
    /// the recorder's. True when the row is one of these, so that nothing else records it a second time.
    /// </summary>
    private bool RecordNotReceived(ILogMessage message, uint row, long tick)
    {
        if (!NotReceivedRows.Is(row))
            return false;
#if XIVFORAYS_DEV
        ObserverLog.Note((int)ObservationKind.Notice, "logmessage", row);
#endif
        var context = observations.GetContext();
        if (InventoryFullRows.IsFull(row))
            rewardTracker.NoteInventoryFull(context.VisitId, context.ObservedAtMs);
        if (message.SourceEntity is { IsPlayer: true } source &&
            (forayService.Own() is not { } own || source.HomeWorldId != own.World || source.Name.ExtractText() != own.Name))
            return true;
        var notice = context with
        {
            Kind = ObservationKind.Notice, NoticeRow = row,
            NoticeParams = LogNotices.RawParameters(message.ParameterCount, i => message.TryGetIntParameter(i, out var value) ? value : null)
        };
        ledger.Guard(() => notice = PacketLootRecords.StampNotReceived(notice, tick, ledger));
        Emit(notice);
        return true;
    }

    /// <summary>False when nobody can be told apart, because the own character was not seen in this visit yet.</summary>
    private bool ReadDefeat(ILogMessage message, uint row, bool field, long now, long tick)
    {
        var source = message.SourceEntity;
        var target = message.TargetEntity;
        if (forayService.Own() is not { } own)
            return false;
        if (field)
        {
            if (source is { IsPlayer: true } && target is { IsPlayer: false })
                RecordBozjaDefeat(source, own, LogNotices.EnemyNameId(target.ObjStrId), now, tick);
            return true;
        }
        var self = source is { IsPlayer: true } && source.HomeWorldId == own.World && source.Name.ExtractText() == own.Name;
        // The party member is compared here in memory only; the record carries the category.
        var party = !self && source is { IsPlayer: true } && IsPartyMember(source);
        // Another player (not self, not party): category 3 only (field work P3); nothing about them is kept.
        var by = LogNotices.DefeatBy(row, self, party, source is { IsPlayer: true }, target?.IsPlayer ?? true);
        if (by != null && target != null)
            RecordDefeat(by.Value, LogNotices.EnemyNameId(target.ObjStrId), now, tick);
        return true;
    }

    private void NoteLedgerLine(ILogMessage message, uint row, long tick, bool field)
    {
        if (AwardCheck.IsGainRow(row) && message.TryGetIntParameter(1, out var gain) && gain > 0)
            actorDeath.Gains.Read(forayService.VisitId, forayService.RecordingVersion, 0, Environment.TickCount64);
        if (!(field && row is LogNotices.DefeatRow or LogNotices.ChainRow) &&
            PacketLedger.AcceptsNotice(row, ForayZones.IsEureka(forayService.TerritoryId),
                ForayZones.IsOccultCrescent(forayService.TerritoryId)))
            ledger.Guard(() => ledger.AddNotice(row, tick, NoticeParameters(message)));
    }

    /// <summary>
    /// A loading screen inside the zone, or no own character for a moment: rewards, kills, chains and EXP are kept, without a
    /// position. Outside the Bozja fields a pickup gets no source and a kill no enemy, because what was around can't be read.
    /// </summary>
    private void ReadWhileLoading(ILogMessage message, uint row, long tick)
    {
        try
        {
            int? Int(int index) => message.TryGetIntParameter(index, out var value) ? value : null;
            var now = Environment.TickCount64;
            PrepareLedgerScope();
            var field = ForayZones.IsBozjaField(forayService.TerritoryId);
            NoteLedgerLine(message, row, tick, field);
            var raid = ForayZones.IsRaid(forayService.TerritoryId, forayService.CurrentMapId);
            if (row == FieldworkRows.ChallengeCompletedRow && ForayZones.IsEureka(forayService.TerritoryId))
            {
                PrepareExpScope();
                expQueue.NoteChallenge(forayService.VisitId, now);
            }
            if (RecordNotReceived(message, row, tick))
                return;
            if (ElementalExpRows.IsExpRow(row))
                RecordExpNotice(row, NoticeParameters(message), tick, blind: true);
            else if (LogNotices.Chain(row, Int) is { } chain)
                RecordChain(chain.Number, chain.SecondsLeft, tick);
            else if (row == LogNotices.DefeatRow)
            {
                if (!ReadDefeat(message, row, field, now, tick))
                    actorDeath.Facts?.Line(actorDeath.FactBasis, forayService.VisitId, row, now);
            }
            else if (ForayZones.IsDelubrum(forayService.TerritoryId) && LogNotices.Mettle(row, Int) is { } runMettle)
                Emit(RaidLoot.Mettle(observations.GetContext(), runMettle, MettleBuffsNow(), tick, actorDeath.Fights));
            else if (raid && field && LogNotices.Mettle(row, Int) is { } raidMettle &&
                     RaidLoot.WonMettle(observations.GetContext(), raidMettle, MettleBuffsNow(), tick, actorDeath.Fights) is { } wonMettle)
                Emit(wonMettle);
            else if (field && LogNotices.Mettle(row, Int) is { } mettle)
            {
                PrepareExpScope();
                bozja.Follow(forayService.VisitId, forayService.RecordingVersion, tick);
                bozja.NoteMettle(mettle, tick, MettleBuffsNow(), WithExpCap(observations.GetContext()));
            }
            else if (field && BozjaPickups.Loot(row, Int) is { } pickup)
                RecordBozjaRow(row, pickup.ItemId, pickup.Quantity, now, tick);
            else if (RecordLevelExp(message, row, field && !raid, tick))
                return;
            else if (!field && lootIntake.Row(forayService.VisitId, row, Int, forayService.TerritoryId, now) is { } loot)
            {
                if (!loot.Record)
                    return;
                LootCounters.RowTaken();
                actorDeath.Awards.Read(forayService.VisitId, forayService.RecordingVersion, row, now);
                PrepareExpScope();
                Emit(BeginNotice(observations.GetContext(), now) with
                {
                    Kind = ObservationKind.Loot, GameId = loot.ItemId, Quantity = loot.Quantity, NoticeRow = row,
                    LootSource = (byte)LootSource.NotKnown, ExpLinkMethod = (byte)ExpLinkMethod.Open
                });
            }
            else // Not kept here. The count says that it came.
                actorDeath.Facts?.Line(actorDeath.FactBasis, forayService.VisitId, row, now);
        }
        catch (Exception ex)
        {
            log.Warning($"Foray notice reading failed ({ex.GetType().Name}).");
        }
    }

    private void RecordChain(uint number, uint? secondsLeft, long packetTick)
    {
        const uint row = LogNotices.ChainRow;
        PrepareExpScope();
        var chainRecord = BeginNotice(observations.GetContext()) with
        {
            Kind = ObservationKind.Chain, NoticeRow = row, ChainNumber = number, ChainSecondsLeft = secondsLeft,
            ChainEvent = ChainEvents.Notice
        };
        if (ForayZones.IsBozjaField(chainRecord.TerritoryId))
        {
            bozja.Follow(forayService.VisitId, forayService.RecordingVersion, packetTick);
            bozja.NoteChain(packetTick);
            Emit(chainRecord);
            return;
        }
        chainRecord = StampNotice(chainRecord, () => ledger.PairChain(checked((int)number), packetTick));
#if XIVFORAYS_DEV
        ObserverLog.Note((int)ObservationKind.Chain, "logmessage", row,
            quantity: secondsLeft, chain: number, ordinal: chainRecord.NoticeOrdinal);
#endif
        // A notice that starts a new chain ends the old one first (field work P2).
        if (chainEnd.Notice(chainRecord, number, secondsLeft) is { } ended)
            EmitChainEnd(ended);
        NoteChainNotice(number, chainRecord.ObservedAtMs);
        linker.Chain(chainRecord, Emit);
        playerContext.NoteChain(chainRecord.VisitId, number, chainRecord.ObservedAtMs);
    }

    /// <summary>
    /// Chain end (P2): the chain timer (UIState.Chain, the same field kind 19 reads) on each signal sample. Read-only
    /// static-address struct; nothing is called.
    /// </summary>
    private unsafe void SampleChainEnd(Observation context)
    {
        var ui = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState.Instance();
#if XIVFORAYS_DEV
        if (ui != null && ObserverLog.Recording)
            ObserverLog.Note((int)ObservationKind.Chain, "memory",
                parameters: [BitConverter.SingleToInt32Bits(ui->Chain.RemainingTime), BitConverter.SingleToInt32Bits(ui->Chain.MaxTime)]);
#endif
        if (ui != null && chainEnd.Sample(context, ui->Chain.RemainingTime, ui->Chain.MaxTime) is { } ended)
            EmitChainEnd(ended);
    }

    /// <summary>A chain end record (kind 10, chainEvent 2). Recorded directly: it never goes through the drop linker.</summary>
    private void EmitChainEnd(Observation ended)
    {
        var trace = ended.VisitId == forayService.VisitId ? chainEnd.LastTrace : null;
        linker.ClearChain(ended, trace?.SeenEndedMs, trace is { BoundarySupported: false });
        playerContext.NoteChainEnd(forayService.VisitId, ended.VisitId);
#if XIVFORAYS_DEV
        if (chainEnd.LastTrace is { } t)
            log.Information($"[dev fieldwork] chain end cause {t.Cause} number {t.Number?.ToString() ?? "-"} last evidence remaining {t.LastRemaining:0.00}/{t.LastMax:0.00} at {t.LastEvidenceMs}, end seen at {t.SeenEndedMs}, end estimated {t.EndAtMs}{ObserverSeq.Stamp()}");
#endif
        Emit(ended);
    }

    private Observation WithNoticeSnapshot(Observation notice)
    {
        var offset = GameClock.ServerOffsetMs();
        return WithParty(notice with { ExpAtCap = ExpAtCapNow(notice.TerritoryId), ServerOffsetMs = offset, PartyKey = GameClock.PartyKey(partyList, offset) });
    }

    private Observation WithParty(Observation notice)
    {
        Vector3 origin;
        uint self;
        try
        {
            if (forayService.IsLoading || objects.LocalPlayer is not { } player)
                return notice;
            origin = player.Position;
            self = player.EntityId;
        }
        catch (Exception) { return notice; }

        // PartyList contains the recorder when grouped. Unloaded peers count toward
        // the total only. A changing or unreadable roster must not lose the notice.
        try
        {
            var size = partyList.Length;
            if (size == 0)
                return NoticeSnapshot.Apply(notice, origin, [], true);
            Span<Vector3?> others = stackalloc Vector3?[7];
            var count = 0;
            var foundSelf = false;
            foreach (var member in partyList)
            {
                if (member.EntityId == self)
                    foundSelf = true;
                else if (count < others.Length)
                    others[count++] = member.GameObject?.Position;
                else
                    return NoticeSnapshot.Apply(notice, origin, [], false);
            }
            return NoticeSnapshot.Apply(notice, origin, others[..count],
                foundSelf && size == count + 1 && size == partyList.Length);
        }
        catch (Exception) { return NoticeSnapshot.Apply(notice, origin, [], false); }
    }

    private void ObserveDefeat(uint row, byte by)
    {
        forayService.ChatFilters.DefeatNotice(row, by);
#if XIVFORAYS_DEV
        if (LogNotices.IsOwnOrParty(by))
        {
            try
            {
                observerSampler.Snapshot(by == (byte)ObjectCategory.Self ? ObserverTrigger.OwnKill : ObserverTrigger.PartyKill);
            }
            catch (Exception)
            {
                // Local diagnostics cannot interrupt capture.
            }
        }
#endif
    }

    /// <summary>Outside the two Bozja fields, look up the enemy now and retry on ResolveTick.</summary>
    private void RecordDefeat(byte by, uint? enemyNameId, long mono, long packetTick)
    {
        const uint row = LogNotices.DefeatRow;
        ObserveDefeat(row, by);
        PrepareExpScope();
        var context = BeginNotice(observations.GetContext(), mono);
#if XIVFORAYS_DEV
        ObserverLog.Note((int)ObservationKind.SelfDefeat, "logmessage", row,
            parameters: [(int)by], ordinal: context.NoticeOrdinal, nameId: enemyNameId);
#endif
        var chainAtKill = playerContext.ChainAt(context.VisitId, context.ObservedAtMs);
        // The defeat record carries the chain for kettle light in Pagos and Pyros.
        var kettleChain = KettleRows.InKettleZone(context.TerritoryId) ? chainAtKill : default;
        var defeat = context with
        {
            Kind = ObservationKind.SelfDefeat,
            DefeatBy = by,
            NoticeRow = row,
            NoticeDefeatBy = by,
#if XIVFORAYS_DEV
            ObserverNameId = enemyNameId,
#endif
            ChainNumber = kettleChain.Number,
            ChainAgeMs = kettleChain.AgeMs
        };
        defeat = WithNoticeSnapshot(defeat);
        defeat = StampNotice(defeat, () => ledger.PairDefeat(packetTick));
        RememberDefeatPacket(defeat);
        defeat = StampPacketChain(defeat);
        if (forayService.IsLoading || objects.LocalPlayer == null)
            blindDefeats.Add(defeat.NoticeOrdinal!.Value);
        else if (actorDeath.Installed && defeat.NoticeOrdinal is { } ordinal)
            actorDeath.Evidence.Note(defeat.VisitId, forayService.RecordingVersion, ordinal, enemyNameId, mono, mono, by);
        NoteContainerDefeat(defeat);
        FollowBunnyScope(context, mono);
        coffers.Defeat(mono);
        NoteDefeatNotice(defeat, enemyNameId);
        linker.DefeatDone ??= NoteExpDefeatDone;
        // Allocate the EXP key only when ready to hand it to the linker.
        var expKey = NoteExpDefeatNotice(defeat);
        linker.Defeat(defeat, enemyNameId, ResolveDefeat, Emit, expKey, chainAtKill.Number);
    }

    // Kills whose enemy can't be looked up: the enemies in view after a loading screen are others.
    private readonly HashSet<long> blindDefeats = [];

    private Observation? ResolveDefeat(Observation defeat, uint? nameId, bool final, long now)
    {
        using var scan = enemies.NewDefeatScan();
        return ResolveDefeat(defeat, nameId, final, now, scan);
    }

    private Observation? ResolveDefeat(Observation defeat, uint? nameId, bool final, long now,
        DefeatScan<IBattleNpc> scan)
    {
        // The chain packet can follow the defeat notice. Re-query its death sequence on every resolve attempt.
        defeat = StampPacketChain(defeat);
        if (defeat.NoticeOrdinal is { } blind && blindDefeats.Contains(blind))
        {
            if (!final)
                return null;
            blindDefeats.Remove(blind);
            defeat = defeat with { EnemyMatch = (byte)EnemyMatch.None };
            return defeat;
        }
        Observation? found;
        if (!actorDeath.Installed)
            found = enemies.IdentifyDefeat(defeat, nameId, final, now, scan);
        else
        {
            enemies.IdentifyDefeat(defeat, nameId, false, now, scan, waitForPacket: true);
            found = enemies.IdentifyActorDeath(defeat, nameId, actorDeath.Evidence, partyList) ??
                    (final ? enemies.FinishVisibleDefeat(defeat) : null);
        }
        // The checklist hears of an own kill when it is resolved, not when the burst window releases the record.
        if (found is { Kind: ObservationKind.SelfDefeat, DefeatBy: 1 } && forayService.IsContentEnabled(found.TerritoryId))
            EarlyChecklist(found);
        return found;
    }

    /// <summary>
    /// A loot notice (kind 9) with its link: the latest defeat (via the linker), the player's chain, the notice row,
    /// and the FATE id when a FATE reward window is open (then never a kill link).
    /// </summary>
    private long? RecordLoot(uint itemId, uint? quantity, uint? noticeRow, Vector3 playerPosition, long mono, long? rowTickUs = null)
    {
        PrepareExpScope();
        ledger.Guard(() => ledger.NoteLoot(checked((int)itemId), checked((int)(quantity ?? 1)), CaptureKey.TickUs()));
        var context = BeginNotice(observations.GetContext(), mono);
        var chain = playerContext.ChainAt(context.VisitId, context.ObservedAtMs);
        fateRewards.Observe(context.VisitId, CurrentFates(context.TerritoryId), context.ObservedAtMs);
        var fate = fateRewards.Open(context.VisitId, context.ObservedAtMs, playerPosition.X, playerPosition.Z);
        var loot = context with
        {
            Kind = ObservationKind.Loot,
            GameId = itemId,
            Quantity = quantity,
            NoticeRow = noticeRow,
            ChainNumber = chain.Number,
            ChainAgeMs = chain.AgeMs
        };
        loot = OccultQuests.Stamp(WithNoticeSnapshot(loot), () => ReadQuestSteps());
        // The Challenge Log pays in the middle of a kill's items or a coffer's: no kill, no coffer.
        if (rowTickUs is { } gilTick && PacketLootRecords.StampChallenge(loot, gilTick, ledger) is { ChallengeLogEntry: not null } challenge)
        {
            Emit(challenge);
            return challenge.NoticeOrdinal;
        }
        // Item rows (job 1508P): the kill drop rows pair with their award packet; every packet row keeps its own tick.
        var payout = false;
        if (ForayZones.IsOccultCrescent(context.TerritoryId))
        {
            payout = noticeRow is { } payRow && LogNotices.IsOccultPayRow(payRow);
            if (noticeRow is { } occultRow && rowTickUs is { } occultTick)
                loot = PacketLootRecords.StampOccultRow(loot, occultRow, checked((int)itemId), occultTick, ledger);
        }
        else if (ForayZones.IsDelubrum(context.TerritoryId))
            loot = RaidLoot.Stamp(loot, noticeRow, rowTickUs, ledger, actorDeath.Fights, RaidCoffersNear(playerPosition), LootOwnerTrack);
        else if (noticeRow is { } packetRow && rowTickUs is { } rowTick && LogNotices.IsPacketLootRow(packetRow))
            loot = PacketLootRecords.StampRow(loot, packetRow, checked((int)itemId), rowTick, ledger, LootOwnerTrack);
#if XIVFORAYS_DEV
        ObserverLog.Note((int)ObservationKind.Loot, noticeRow != null ? "logmessage" : "chat", noticeRow,
            itemId, quantity, ordinal: loot.NoticeOrdinal);
#endif
        var hasDefeat = linker.HasDefeatCandidate(loot);
        FollowBunnyScope(context, mono);
        void Finish(Observation done)
        {
            linker.Loot(done, fate, Emit);
            // A pickup that waited past its visit leaves at once; that visit's coffers have ended.
            if (done.VisitId != forayService.VisitId)
                linker.FlushOtherVisits(forayService.VisitId, Emit);
            else if (PacketLootRecords.CanBeCofferContents(done, payout))
                coffers.Loot(itemId, quantity ?? 1, mono, hasDefeat, fate.HasValue,
                    done.LootSource == (byte)LootSource.Coffer ? done.ObjectId : null, PacketLootRecords.ProvenWithoutKill(done));
        }
        if (ForayZones.IsOccultCrescent(loot.TerritoryId) && (payout || noticeRow is { } itemRow && LogNotices.IsKillDropRow(itemRow)))
        {
            var near = CoffersNear(playerPosition);
            StampAwardedCoffer(PacketLootRecords.StampOccultCoffer(loot, near, linker.HasOwnDefeatCandidate(loot)), near, Finish);
        }
        else
            Finish(loot);
        return loot.NoticeOrdinal;
    }

    // A pot coffer's items can wait up to 0.1 s for the use message (CofferWait); everything else goes on at once.
    private void StampAwardedCoffer(Observation loot, CoffersInReach coffers, Action<Observation> finish)
    {
        uint? BaseOf(uint entity) => objects.SearchByEntityId(entity)?.BaseId;
        void Answer(Observation pot) => finish(PacketLootRecords.StampFieldCoffer(pot, coffers, ledger));
        var atRow = PacketLootRecords.StampPotCoffer(loot, ledger, BaseOf);
        if (!cofferWait.Hold(loot, atRow, ledger, BaseOf, CaptureKey.TickUs(), Answer))
            Answer(atRow);
    }

    private void AnswerCoffers() => cofferWait.Tick(CaptureKey.TickUs(), forayService.VisitId, ledger);

    /// <summary>The raid coffers in reach right now. A coffer that the sampling has not met yet is first seen here.</summary>
    private List<(ulong Id, uint BaseId)> RaidCoffersNear(Vector3 playerPosition)
    {
#if XIVFORAYS_DEV
        var meter = HookMeter.Start();
#endif
        var near = new List<(ulong, uint)>();
        foreach (var obj in objects)
        {
            if (obj.ObjectKind != ObjectKind.Treasure || obj.BaseId == 0)
                continue;
            actorDeath.Fights.Seen(forayService.VisitId, obj.GameObjectId, obj.BaseId, forayService.CurrentMapId, CaptureKey.TickUs());
            if (Vector3.Distance(obj.Position, playerPosition) <= CoffersInReach.Reach)
                near.Add((obj.GameObjectId, obj.BaseId));
        }
#if XIVFORAYS_DEV
        HookMeter.Stop("object scan for a raid pickup", meter);
#endif
        return near;
    }

    /// <summary>The field coffers in reach right now. Nobody is identified: only where players from outside the party stand.</summary>
    private CoffersInReach CoffersNear(Vector3 playerPosition)
    {
        var coffers = new List<(ulong, Vector3)>();
        foreach (var obj in objects)
            if (obj.ObjectKind == ObjectKind.Treasure && obj.BaseId != 0)
                coffers.Add((obj.GameObjectId, obj.Position));
        var found = CoffersInReach.At(playerPosition, coffers, []);
        if (!found.Any)
            return found;
        var strangers = new List<Vector3>();
        foreach (var obj in objects)
            if (obj is IPlayerCharacter other && other.EntityId != objects.LocalPlayer?.EntityId &&
                !partyList.Any(member => member.EntityId == other.EntityId))
                strangers.Add(other.Position);
        return CoffersInReach.At(playerPosition, coffers, strangers);
    }

    private List<FateSnapshot> CurrentFates(uint territory)
    {
        var list = new List<FateSnapshot>();
        foreach (var fate in fateTable)
            if (fate.TerritoryType.RowId == territory)
                list.Add(new FateSnapshot(fate.FateId, (byte)fate.State, fate.Progress, fate.StartTimeEpoch,
                    fate.Position.X, fate.Position.Y, fate.Position.Z, fate.Radius));
        return list;
    }

    private bool IsPartyMember(ILogMessageEntity source)
    {
        var name = source.Name.ExtractText();
        foreach (var member in partyList)
            if (member.World.RowId == source.HomeWorldId && member.Name.TextValue == name)
                return true;
        return false;
    }

    /// <summary>Records only while the record's content (Eureka, Bozja, Occult Crescent) is ticked.</summary>
    private void Emit(Observation observation)
    {
        if (!forayService.IsContentEnabled(observation.TerritoryId))
            return;
#if XIVFORAYS_DEV
        if (observation.Kind == ObservationKind.SelfDefeat && observation.DefeatBy == (byte)ObjectCategory.OtherPlayer)
            log.Information($"[dev fieldwork] non-party defeat categorised {observation.DefeatBy}, enemy found {(observation.EnemyTrackId != null ? "yes" : "no")} match {observation.EnemyMatch?.ToString() ?? "-"}{ObserverSeq.Stamp()}");
#endif
        // Kettle light: own and party kills only (a non-party kill, defeatBy 3, is recorded but never linked to light).
        if (observation.Kind == ObservationKind.SelfDefeat && LogNotices.IsOwnOrParty(observation.DefeatBy) &&
            KettleRows.InKettleZone(observation.TerritoryId))
            light.NoteKill(observation.VisitId, observation.TerritoryId, LightKill.From(observation));
        if (observation.NoticeOrdinal != null && ForayZones.IsEureka(observation.TerritoryId))
        {
            HoldBurstRecord(observation);
            return;
        }
        SendSignal(observation);
    }

    private void SendSignal(Observation observation)
    {
        if (!ForayZones.IsBozjaField(observation.TerritoryId) ||
            observation.Kind is not (ObservationKind.SelfDefeat or ObservationKind.Chain))
            observation = PacketBeforeEmit(observation);
        if (observation.Kind == ObservationKind.Notice && ForayZones.IsOccultCrescent(observation.TerritoryId))
        {
            var line = observation;
            if (!ledger.Guard(() => observation = PacketLootRecords.LevelExp(line, ledger)))
                observation = line with { LootSource = null, EncounterId = null };
        }
        // The FATE id of an item row is final only now (job 1508P); the kill identity was resolved at the row. One Core step
        // sets the packet values and tells the FATE reward tracker of the loot (a loot notice that follows no kill can be a
        // FATE reward item), so the tracker never sees a provisional receipt.
        if (observation.Kind == ObservationKind.Loot)
        {
            var before = observation;
            if (!ledger.Guard(() => observation = PacketLootRecords.Finalize(before, ledger, rewardTracker)))
                observation = PacketLootRecords.Finalize(before, ledger, rewardTracker);
        }
        if (observation.Kind is ObservationKind.SelfDefeat or ObservationKind.ElementalExp)
        {
            syncWindow.Zone(forayService.TerritoryId);
            observation = observation with
            {
                SyncWindow = ForayZones.IsBozjaField(observation.TerritoryId)
                    ? syncWindow.FieldAt(observation.ObservedAtMs, FieldLevelSync())
                    : syncWindow.At(observation.ObservedAtMs, observation.Situation?.LevelSynced, ForayZones.IsEureka(observation.TerritoryId))
            };
        }
        QueueSignal(observation);
    }

    // Both routes end here, the general one and the pickups of the Southern Front and Zadnor.
    private void QueueSignal(Observation observation)
    {
        observation = FieldShares(observation);
        observation = actorDeath.Bundles.Stamp(observation);
#if XIVFORAYS_DEV
        observation = ObserverLog.NoteObservation(observation);
#endif
        var taken = observations.TryRecord(observation);
        if (observation is { Kind: ObservationKind.Loot, NoticeRow: { } awardRow } &&
            AwardCheck.Counts(observation.TerritoryId, 517, awardRow))
            actorDeath.Awards.Sent(observation.VisitId, awardRow, taken);
        if (AwardCheck.IsGain(observation))
            actorDeath.Gains.Sent(observation.VisitId, 0, taken);
        if (!taken)
            return;
        if (observation.Kind == ObservationKind.SelfDefeat && ForayZones.IsBozjaField(observation.TerritoryId) &&
            ledger.PathState == PacketPath.On)
            bozja.NoteDefeat(observation);
        try
        {
            checklist.Note(observation);
        }
        catch (Exception)
        {
            log.Warning("Checklist observation could not be processed.");
        }
    }

    private LightSnapshot LightNow(Guid currentVisit, long nowMs)
    {
        var chain = playerContext.ChainAt(currentVisit, nowMs);
        return new LightSnapshot(chain.Number, chain.AgeMs, (byte)Math.Max(1, partyList.Length));
    }

    /// <summary>A kettle LogMessage row (grade, full, forge). Row id only: the message text is never read.</summary>
    private void RecordKettleNotice(uint row, Vector3 playerPosition, LightPairing? packet)
    {
        var context = observations.GetContext();
        if (!KettleRows.InKettleZone(context.TerritoryId))
            return;
        context = StampLightNotice(context, packet);
        light.Notice(context.ObservedAtMs, context.VisitId, context.TerritoryId, row,
            LightNow(context.VisitId, context.ObservedAtMs), context);
    }

    /// <summary>Kind 20 housekeeping: finished events out, the kettle value polled, FATE completions noted.</summary>
    private void LightTick(Observation context, Vector3 playerPosition)
    {
        var now = context.ObservedAtMs;
        lastLightReading = null;
        if (!KettleRows.InKettleZone(context.TerritoryId))
        {
            EmitLight(light.Flush(), context);
            return;
        }

        foreach (var fate in fateWatch.Observe(context.VisitId, CurrentFates(context.TerritoryId), now, playerPosition.X,
                     playerPosition.Z))
        {
            light.NoteFate(context.VisitId, context.TerritoryId, fate);
            NoteGainFate(fate.FateId, now, null);
        }

        lastLightReading = ReadLight(context, "memory");
        if (lastLightReading is { } reading)
            ledger.NoteMemoryBaseline(context.VisitId, reading.Yield, reading.Bar, CaptureKey.TickUs());
        light.Value(now, context.VisitId, context.TerritoryId, lastLightReading, LightNow(context.VisitId, now), context);
        EmitLight(light.Tick(now), context);
    }

    /// <summary>
    /// Kind 20 out. Each event carries the context captured in its own visit when it began; <paramref name="fallback"/>
    /// (the current zone's context) is used only for an event without one, and the resolve tick passes none, so an
    /// event finishing after a zone change (in Kugane, say) never takes that zone's map or weather.
    /// </summary>
    private void EmitLight(List<LightEvent> events, Observation? fallback)
    {
        foreach (var evt in events)
        {
#if DEV_SCANNER
            kettleDev?.Record(evt);
#endif
            if ((evt.Context ?? fallback) is { } basis)
            {
                var sampled = evt.ToObservation(basis);
                var record = StampLightIdentity(PacketLightRecords.Kettle(sampled, ledger.PathState, ledger.Why));
                if (ledger.PathState == PacketPath.Off)
                    record = PacketLightRecords.Kettle(sampled, ledger.PathState, ledger.Why);
                Emit(record);
            }
        }
    }

    /// <summary>
    /// The active content director's address when it is the Eureka director, else 0. Read each sample (never cached). Uses
    /// the FFXIVClientStructs static instance and its type field only; nothing is called that changes game state.
    /// </summary>
    private static unsafe ulong EurekaDirectorAddress(IProcessMemory memory)
    {
        var events = EventFramework.Instance();
        if (!KettleLightChain.PlausiblePointer((ulong)events))
            return 0;
        // Taking a field address only computes its offset. Read the fields through ReadProcessMemory so a stale
        // framework or director pointer cannot fault, and validate the full range before each read.
        var slot = (ulong)&events->DirectorModule.ActiveContentDirector;
        if (!KettleLightChain.CanRead(slot, sizeof(ulong)) || !memory.TryReadPointer(slot, out var director) ||
            !KettleLightChain.PlausiblePointer(director))
            return 0;
        var typeAddress = (ulong)&((PublicContentDirector*)director)->Type;
        if (!KettleLightChain.CanRead(typeAddress, sizeof(int)) || !memory.TryReadInt32(typeAddress, out var rawType))
            return 0;
        var typeMask = (1UL << (sizeof(PublicContentDirectorType) * 8)) - 1;
        return (PublicContentDirectorType)((ulong)rawType & typeMask) == PublicContentDirectorType.Eureka ? director : 0;
    }

    private void ResolveTick()
    {
        if (!Enabled || linker.PendingCount == 0 && light.PendingCount == 0 && expQueue.PendingCount == 0 &&
            expQueue.UnresolvedCount == 0 &&
            bunnyNotices.PendingCount == 0 && burst.PendingCount == 0 && bozja.PendingCount == 0 && cofferWait.Count == 0)
            return;
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        try
        {
            PrepareExpScope();
            if (cofferWait.Count > 0)
                AnswerCoffers();
            if (bunnyNotices.PendingCount > 0)
            {
                var mono = Environment.TickCount64;
                PrepareBunnyScope(mono);
                bunnyNotices.Tick(mono, RecordBunnyNotice);
            }
            using (var scan = enemies.NewDefeatScan())
                linker.Tick(nowMs, (d, name, final, at) => ResolveDefeat(d, name, final, at, scan), Emit);
            DrainBozja();
            SendBurstRecords(Environment.TickCount64);
            if (light.PendingCount > 0)
                EmitLight(light.Tick(nowMs), null);
            if (expQueue.PendingCount > 0)
                EmitExp(expQueue.Tick(forayService.VisitId, nowMs, Environment.TickCount64));
        }
        catch (Exception ex)
        {
            log.Warning($"Foray defeat linking failed ({ex.GetType().Name}).");
        }
        finally
        {
            // Retry first, even after a long frame pause. A failed retry must still age out lost callbacks.
            expQueue.ExpireDefeats(nowMs);
        }
    }

    /// <summary>
    /// Local loot and system fallbacks. Chain and defeat notices use only structured rows.
    /// </summary>
    private void OnGameNotice(IHandleableChatMessage chat)
    {
        if (chat != null)
            NoticeGate.Game((XivChatType)chat.LogKind, chat, ReadGameNotice);
    }

    private void ReadGameNotice(IHandleableChatMessage chat, XivChatType kind)
    {
        var isLoot = kind == XivChatType.LootNotice;
        if (isLoot)
            LootCounters.Seen();
        if (!Enabled || !framework.IsInFrameworkUpdateThread)
        {
            if (isLoot)
                LootCounters.Refused();
            return;
        }

        // Check the system channel before accessing the message. Only typed numbers leave this method.
#if XIVFORAYS_DEV
        if (ObserverLog.Recording && NoticeGate.Observed(kind) &&
            objects.LocalPlayer is { } observerPlayer && forayService.IsInRecordableTerritory())
        {
            try
            {
                observerSampler.Chat(chat, observerPlayer);
            }
            catch (Exception)
            {
                ObserverLog.Write(ObserverLine.Chat(ObserverSeq.Event(), (int)kind, "<redacted>"));
            }
        }
#endif
        if (kind is not (XivChatType.SystemMessage or XivChatType.LootNotice or XivChatType.SystemError) ||
            objects.LocalPlayer is not { } player)
        {
            if (isLoot)
                LootCounters.Refused();
            return;
        }
        var recordable = forayService.IsInRecordableTerritory();
        if (recordable && !ForayZones.IsBozjaField(forayService.TerritoryId) && (kind is XivChatType.SystemMessage or XivChatType.SystemError) &&
            (chat.SourceKind is XivChatRelationKind.None or XivChatRelationKind.LocalPlayer))
            NoteBunnyFallback(chat.OriginalMessage, player.Position);
        if (kind == XivChatType.SystemMessage)
        {
            if (forayService.LockboxPlace() != 0 &&
                chat.SourceKind is XivChatRelationKind.None or XivChatRelationKind.LocalPlayer)
                NoteContainerFallback(chat.OriginalMessage);
            return;
        }

        if (chat.SourceKind != XivChatRelationKind.LocalPlayer || !recordable)
        {
            if (isLoot && chat.SourceKind != XivChatRelationKind.LocalPlayer)
                LootCounters.RefusedNotOwn();
            else if (isLoot)
                LootCounters.Refused();
            return;
        }

        var bozjaField = ForayZones.IsBozjaField(forayService.TerritoryId);
        if (isLoot)
            forayService.ChatFilters.LootNotice();
        // These fields use numeric defeat and chain rows only. System errors cannot
        // establish credit, identify a missing reward or replace a filtered row.
        if (bozjaField && kind == XivChatType.SystemError)
            return;

        var message = chat.OriginalMessage;
        var text = message.ExtractText().Trim();
        var now = Environment.TickCount64;
        if (kind == XivChatType.SystemError)
        {
            if (EnglishNotices.IsCannotCarry(text))
            {
                var capItem = SeString.Parse(message.Data.Span).Payloads.OfType<ItemPayload>().FirstOrDefault();
                var capItemId = capItem?.ItemId ?? 0;
                if (capItemId == 0 && EnglishNotices.CannotCarryName(text) is { } name)
                {
                    capItemId = EnglishNotices.NamedCurrencyId(name);
                    if (capItemId == 0)
                        capItemId = EnglishItemId(name);
                }

                if (capItemId != 0)
                {
#if XIVFORAYS_DEV
                    ObserverLog.Note(0, "chat", gameId: capItemId);
#endif
                    var capContext = observations.GetContext();
                    rewardTracker.NoteCapped(capContext.VisitId, capItemId, capContext.ObservedAtMs);
                }

                return;
            }

            if (EnglishNotices.IsUniqueOwned(text))
            {
#if XIVFORAYS_DEV
                ObserverLog.Note(0, "chat");
#endif
                var uniqueContext = observations.GetContext();
                rewardTracker.NoteUnique(uniqueContext.VisitId, uniqueContext.ObservedAtMs);
            }

            return;
        }

        var items = SeString.Parse(message.Data.Span).Payloads.OfType<ItemPayload>().Take(2)
            .Select(i => bozjaField ? i.RawItemId : i.ItemId).ToArray();
        string? itemName = null;
        if (items.Length == 1 && items[0] != 0)
        {
            if (bozjaField && BozjaPickups.IsKeyItem(items[0]))
            {
                if (data.GetExcelSheet<EventItem>().TryGetRow(items[0], out var keyItem))
                    itemName = keyItem.Name.ExtractText();
            }
            else if (data.GetExcelSheet<Item>().TryGetRow(items[0] % 500_000, out var itemRow))
                itemName = itemRow.Name.ExtractText();
        }
        // "You obtain ..." or, when the chat shows the player's own name, "[own name form] obtains ..." (job 1432L).
        // The source tag, the text rules and the pairing with the item row are decided in LootIntake (job 1508P).
        if (bozjaField)
        {
            RecordBozjaChat(chat.SourceKind == XivChatRelationKind.LocalPlayer, items, text, itemName,
                player.Name.TextValue, now);
            return;
        }
        var result = lootIntake.Chat(forayService.VisitId, chat.SourceKind == XivChatRelationKind.LocalPlayer, items, text,
            itemName, player.Name.TextValue, now);
        if (result.Outcome != LootIntake.ChatOutcome.Taken)
        {
            if (result.Outcome == LootIntake.ChatOutcome.Paired)
                LootCounters.ChatPaired();
            else
                LootCounters.Refused();
            return;
        }

        LootCounters.Taken();
        if (RecordLoot(result.ItemId, result.Quantity, null, player.Position, now) is { } ordinal)
            lootIntake.NoteChatRecord(forayService.VisitId, result.ItemId, result.Quantity, ordinal);
    }

    private const string FateRewardAddon = "FateReward";
    private string? lastRewardSignature;
    private bool rewardReadFailed;

    private void OnRewardAddon(AddonEvent type, AddonArgs args)
    {
        if (Enabled && framework.IsInFrameworkUpdateThread)
            ReadRewardWindow();
    }

    /// <summary>Kind 24: reads the reward entry of the reward window (the front of the game's reward queue) when one is there.</summary>
    private void ReadRewardWindow()
    {
        try
        {
            if (objects.LocalPlayer == null || !forayService.IsInRecordableTerritory())
                return;
            var read = FateRewardReader.ReadFront(out var empty);
            if (empty)
            {
                lastRewardSignature = null;
                PrepareExpScope();
                expQueue.NoteEmptyRewardFront();
            }
            if (read == null)
                return;
            var context = observations.GetContext();
            if (!forayService.IsContentEnabled(context.TerritoryId))
                return;
            byte? level = null;
            foreach (var fate in fateTable)
                if (fate.FateId == read.FateId && fate.Level > 0)
                    level = fate.Level;
            var job = playerContext.CurrentJob();
            var firstWindow = rewardTracker.NoteWindow(context, read, level, job?.Job, job?.Level,
                (byte)Math.Max(1, partyList.Length),
                ForayZones.IsBozjaField(context.TerritoryId) ? MettleBuffsNow() : null);
            var signature = read.Signature;
            if (signature != lastRewardSignature)
            {
                lastRewardSignature = signature;
                rewardLog.Add(FateRewardLog.Line(read));
#if XIVFORAYS_DEV
                if (firstWindow && read.RawWords is { } words)
                    rewardLog.Add(FateRewardLog.RawLine(read.FateId, words));
#endif
            }
            if (read.IsPlausible)
                NoteGainFate(read.FateId, context.ObservedAtMs, read.Rank);
        }
        catch (Exception ex)
        {
            if (!rewardReadFailed)
            {
                rewardReadFailed = true;
                log.Warning($"FATE reward reading failed ({ex.GetType().Name}); further failures are not logged.");
            }
        }
    }

    private void EmitReward(Observation record)
    {
        record = OccultQuests.Stamp(record, () => ReadQuestSteps());
        rewardLog.Add(FateRewardLog.Line(record));
        Emit(record);
    }

    /// <summary>
    /// A Record in toggle moved: everything seen before it is forgotten without a record. Called in the frame of the
    /// click and at the start of every tick.
    /// </summary>
    internal void FollowRecording()
    {
        if (!recording.Moved(forayService.RecordingVersion))
            return;
        cofferWait.Clear();
        rewardTracker.Clear();
        fateRewards.Clear();
        fateWatch.Observe(Guid.Empty, [], 0, 0, 0);
        light.Clear();
        lastLightReading = null;
        ClearGains();
        treasures.Clear();
        encounters.Clear();
        joinedEncounters.Clear();
        portals.Clear();
        potHunt.Clear();
        playerContext.Reset();
        FollowLootPairing();
        ClearContainers();
        actorDeath.Appraisals.DropOpen();
        if (Enabled)
            PrepareExpScope();
    }

    /// <summary>The visit was left and everything held is out: its last counts, at the last moment and place it was read.
    /// Not when the plugin closes: nothing is recorded or sent any more then.</summary>
    private void SendLastHeartbeat()
    {
        if (lastSeen is not { } seen)
            return;
        lastSeen = null;
        var visit = seen.Context.VisitId;
        observations.Record(Heartbeat.Create(seen.Context, seen.Position, gameVersion.Value, lootListening,
            deathPackets: actorDeath.DeathsSeen(visit) is > 0 and var deaths ? deaths : null,
            awards: actorDeath.Awards.Last(visit), gains: actorDeath.Gains.Last(visit), appraisals: actorDeath.Appraisals.Counts(visit)).AsLast(seen.Server, seen.SinceHeartbeatMs));
    }

    private void SignalTick()
    {
        FollowRecording();
        // Before anything of a visit that ended is closed or counted.
        if (Enabled && cofferWait.Count > 0)
        {
            try
            {
                AnswerCoffers();
            }
            catch (Exception ex)
            {
                log.Warning($"Foray loot finishing failed ({ex.GetType().Name}).");
            }
        }
        // Overdue burst-held loot is finalized (and the reward tracker told of it) before the tracker can finish a completion
        // in this tick: after a frame pause this tick can run before ResolveTick. The same drain ResolveTick uses.
        if (Enabled && linker.RecordingVersion == forayService.RecordingVersion)
        {
            try
            {
                SendBurstRecords(Environment.TickCount64);
            }
            catch (Exception ex)
            {
                log.Warning($"Foray loot finishing failed ({ex.GetType().Name}).");
            }
        }
        if (Enabled)
        {
            try
            {
                DrainBozja();
            }
            catch (Exception ex)
            {
                log.Warning($"Foray loot finishing failed ({ex.GetType().Name}).");
            }
        }
        PrepareLedgerScope();
        ledger.Guard(() => ledger.Settle(CaptureKey.TickUs()));
        TickFacts();
        if (Enabled)
        {
            try
            {
                rewardTracker.Tick(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), EmitReward);
            }
            catch (Exception ex)
            {
                log.Warning($"FATE reward finishing failed ({ex.GetType().Name}).");
            }
        }

        // Chain end (P2): a chain followed when the visit changed ends (cause 3, or 1/2 if its timer had already run
        // out), also when the new zone is not recorded.
        if (Enabled && linker.RecordingVersion == forayService.RecordingVersion &&
            chainEnd.Running && chainEnd.VisitId != forayService.VisitId &&
            chainEnd.Follow(forayService.VisitId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) is { } left)
            EmitChainEnd(left);
        // Kind 25 (P1): EXP notices of a departed visit leave here too, before the gate, so a visit into a zone that is
        // not recorded cannot leave them waiting for the next Eureka visit's sample.
        // The departed visit's defeats are finished first (only those: a defeat already in the new visit keeps
        // retrying), so their enemy reaches the pinned EXP links before those notices leave.
        if (Enabled)
        {
            PrepareExpScope();
            PrepareBunnyScope(Environment.TickCount64);
        }

        // Kind 28 (P5): an open death closes on a visit change (also into a zone that is not recorded); cleared when its area is unticked.
        if (Enabled)
            playerContext.CloseDeath(forayService.VisitId, forayService.IsContentEnabled, Emit);
        // Record in unticked for the zone the player is in: this visit's pending EXP notices (kind 25) and the followed
        // chain (kind 10 chain end) are dropped unrecorded, so reticking cannot join reads across the gap.
        if (Enabled && ForayZones.IsUnticked(forayService.TerritoryId, forayService.IsContentEnabled))
        {
            ClearExp();
            chainEnd.Clear();
        }

        // Kind 38: runs in Gangos too, and before the last counts of a visit leave.
        if (Enabled)
            EmitAppraisals(false);
        checklist.EndFrame(framework); // What was held until after leaving can still count.

        if (Enabled && lastSeen is { } seen && seen.Context.VisitId != forayService.VisitId)
            SendLastHeartbeat();

        // Kind 26 (P4): runs in Kugane too (opt-in), where nothing below this point runs.
        ContainerTick();

        if (!Enabled || !forayService.IsInRecordableTerritory())
            return;

        var player = objects.LocalPlayer;
        if (player == null)
            return;

        try
        {
            var context = observations.GetContext();
            if (visitId != context.VisitId)
            {
                rewardTracker.FlushOtherVisits(context.VisitId, EmitReward);
                linker.FlushOtherVisits(context.VisitId, Emit);
                EmitLight(light.Flush(), context);
                GainTick(context, true);
                gainKills.Clear();
                gainSamples.Clear();
                visitId = context.VisitId;
                treasures.Clear();
                encounters.Clear();
                joinedEncounters.Clear();
                lastHeartbeat = 0;
                lastPortalScan = 0;
                lastContextRead = 0;
            }

            // Coverage heartbeat: own position + context, grouped by VisitId (no name, no content ID).
            var now = Environment.TickCount64;
            if (Heartbeat.IsDue(now, lastHeartbeat))
            {
                lastHeartbeat = now;
                var offset = GameClock.ServerOffsetMs();
                observations.Record(Heartbeat.Create(context, player.Position, gameVersion.Value, lootListening,
                    forayService.ChatFilters.Read(now), actorDeath.DeathsSeen(context.VisitId),
                    actorDeath.Awards.For(context.VisitId, forayService.RecordingVersion, now),
                    actorDeath.Gains.For(context.VisitId, forayService.RecordingVersion, now),
                    actorDeath.Appraisals.Counts(context.VisitId), GameClock.PartyKey(partyList, offset),
                    (byte)Math.Clamp(partyList.Length, 1, 8), offset, observations.Lost()));
            }
            lastSeen = (context, player.Position, ServerNumber.For(context.VisitId), now - lastHeartbeat);
            forayService.Own();

            if (rewardTracker.WantsWindowRead(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
                ReadRewardWindow();
            if (ForayZones.IsOccultCrescent(context.TerritoryId))
                SamplePotBuff(context, player, now);
            SampleTreasure(context, player.Position, now);
            coffers.Tick(now, Emit);
            if (Throttle.Due(now, ref lastPortalScan, StreamRates.PortalScanMs))
                SamplePortals(context);
            if (ForayZones.HasCriticalEngagements(context.TerritoryId))
                SampleEncounters(context);
            LightTick(context, player.Position);
            GainTick(context, false);
            SampleChainEnd(context);
            // Kind 19 player context: on change (at most every 5 s) or every 60 s.
            if (Throttle.Due(now, ref lastContextRead, StreamRates.PlayerContextReadMs))
                playerContext.Tick(context, observations.Record);
        }
        catch (Exception ex)
        {
            log.Warning($"Foray signal sampling failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Kind 37: the payout runs, the counts and the state of the packet path. Also where nothing is recorded, so a visit's last counts leave.</summary>
    private void TickFacts()
    {
        if (!Enabled || actorDeath.Facts is not { } facts)
            return;
        try
        {
            // First: what a ticked zone paid just before its visit ended still belongs to it.
            foreach (var run in facts.Payouts.Due(forayService.VisitId, CaptureKey.TickUs()))
                observations.Record(run);
            if (ForayZones.IsUnticked(forayService.TerritoryId, forayService.IsContentEnabled))
                facts.Clear();
            var recorded = forayService.IsInRecordableTerritory();
            foreach (var fact in facts.Tick(actorDeath.FactBasis, forayService.VisitId,
                         recorded ? ledger.PathState : null, ledger.Why, Environment.TickCount64))
                observations.Record(fact);
        }
        catch (Exception ex)
        {
            log.Warning($"Game message counts failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Kind 21: Baldesion Arsenal portals (event objects 2009726 / 2009727) on the Hydatos field map.</summary>
    private void SamplePortals(Observation context)
    {
        var table = portalTable;
        table.Clear();
        if (PortalTracker.InScope(context.TerritoryId, context.MapId))
        {
            foreach (var obj in objects)
                if (obj.ObjectKind == ObjectKind.EventObj && PortalTracker.IsPortal(obj.BaseId))
                    table.Add(new PortalSnapshot(obj.GameObjectId, obj.BaseId, obj.Position.X, obj.Position.Y,
                        obj.Position.Z));
        }
        else if (portals.IsIdle)
        {
            return;
        }

        portals.Sample(context, table, Emit);
    }

    private void SampleTreasure(Observation context, Vector3 playerPosition, long mono)
    {
        FollowBunnyScope(context, mono);
        var raid = ForayZones.IsRaid(context.TerritoryId, context.MapId);
        var current = treasureSpare;
        current.Clear();
        foreach (var obj in objects)
        {
            if (obj.BaseId == 0)
                continue;

            var (kind, grade) = ClassifyTreasure(obj);
            if (kind == 0)
                continue;

            var position = obj.Position;
            var id = obj.GameObjectId;
            if (raid && obj.ObjectKind == ObjectKind.Treasure)
                actorDeath.Fights.Seen(context.VisitId, id, obj.BaseId, context.MapId, CaptureKey.TickUs());
            var sample = new TreasureSample(id, obj.BaseId, kind, grade, position);
            var hadPrevious = treasures.TryGetValue(id, out var previous);
            var bunnyGrade = FieldworkRows.BunnyCofferGrade(obj.BaseId);
            if (kind == 1 && (obj.ObjectKind == ObjectKind.Treasure || bunnyGrade != null) &&
                (!hadPrevious || sample.IsFirstSight(previous)))
            {
                var sighting = new CofferSighting(id, obj.BaseId, grade ?? bunnyGrade, position, playerPosition,
                    context.ObservedAtMs, mono);
#if XIVFORAYS_DEV
                if (!coffers.Seen(sighting))
                    log.Information($"[dev fieldwork] coffer sighting rejected: objectId={id} distance={Vector3.Distance(position, playerPosition):F1}");
#else
                coffers.Seen(sighting);
#endif
            }

            if (sample.Record(context, hadPrevious ? previous : null) is { } record)
            {
                current[id] = sample;
#if XIVFORAYS_DEV
                record = ObserverLog.NoteObservation(record);
#endif
                observations.Record(record);
            }
            else
            {
                // Keep the last emitted point so slow movement can reach the threshold.
                current[id] = previous;
            }
        }

        foreach (var (id, previous) in treasures)
        {
            if (previous.Kind == 1 && (!current.TryGetValue(id, out var present) || present.BaseId != previous.BaseId))
                coffers.Gone(id, previous.BaseId, mono);
        }

        treasureSpare = treasures;
        treasures = current;
    }

    private (byte Kind, byte? Grade) ClassifyTreasure(IGameObject obj)
    {
        // Only treasure-like kinds can classify; the rest never reach the cache or a sheet.
        if (obj.ObjectKind is not (ObjectKind.Treasure or ObjectKind.EventObj) && obj is not IBattleNpc)
            return (0, null);
        var key = obj is IBattleNpc npc ? npc.NameId : obj.BaseId;
        return treasureClasses.Get((int)obj.ObjectKind, key, () => ClassifyTreasureUncached(obj));
    }

    private (byte Kind, byte? Grade) ClassifyTreasureUncached(IGameObject obj)
    {
        if (obj.ObjectKind == ObjectKind.Treasure)
        {
            byte? grade = null;
            if (data.GetExcelSheet<Treasure>().TryGetRow(obj.BaseId, out var treasure))
            {
                grade = treasure.SGB.RowId switch
                {
                    1596 => 1,
                    1597 => 2,
                    1598 => 3,
                    _ => null
                };
            }

            return (1, grade);
        }

        if (obj.ObjectKind == ObjectKind.EventObj)
        {
            if (FieldworkRows.EventCofferGrade(obj.BaseId) is { } grade)
                return (1, grade);

            if (obj.BaseId == FieldworkRows.OccultCarrot)
                return (4, null);

            if (data.GetExcelSheet<EObjName>(ClientLanguage.English).TryGetRow(obj.BaseId, out var row))
                return ClassifyTreasureName(row.Singular.ExtractText());
        }
        else if (obj is IBattleNpc npc &&
                 data.GetExcelSheet<BNpcName>(ClientLanguage.English).TryGetRow(npc.NameId, out var row))
        {
            return ClassifyTreasureName(row.Singular.ExtractText());
        }

        return (0, null);
    }

    private static (byte Kind, byte? Grade) ClassifyTreasureName(string name) => name.ToLowerInvariant() switch
    {
        "bronze coffer" or "bronze treasure coffer" => (1, 1),
        "silver coffer" or "silver treasure coffer" => (1, 2),
        "gold coffer" or "gold treasure coffer" => (1, 3),
        "treasure coffer" => (1, null),
        "happy bunny" => (2, null),
        "persistent pot" or "pleading pot" => (3, null),
        "chewed carrot" or "fortune carrot" => (4, null),
        _ => (0, null)
    };

    private unsafe void SampleEncounters(Observation context)
    {
        // Bozja and Zadnor CEs live in the Bozja director's DynamicEventContainer; the Horns use the
        // Occult Crescent director's. Same struct, so the sampling below is shared.
        // Task 2026-11-08-1353: read-only, no game function calls. The active content director (static address) is the
        // zone's public content director; its type field is checked before the cast.
        DynamicEventContainer* container = null;
        var events = EventFramework.Instance();
        var director = events == null ? null : events->DirectorModule.ActiveContentDirector;
        if (director == null)
            return;
        var type = ((PublicContentDirector*)director)->Type;
        if (ForayZones.IsBozja(context.TerritoryId) && type == PublicContentDirectorType.Bozja)
            container = &((PublicContentBozja*)director)->DynamicEventContainer;
        else if (ForayZones.IsOccultCrescent(context.TerritoryId) && type == PublicContentDirectorType.OccultCrescent)
            container = &((PublicContentOccultCrescent*)director)->DynamicEventContainer;
        if (container == null)
            return;
        var current = new Dictionary<ushort, Observation>();
        foreach (ref var encounter in container->Events)
        {
            var id = encounter.DynamicEventId;
            if (id == 0 || encounter.State == DynamicEventState.Inactive)
                continue;

            var marker = encounter.MapMarker;
            var sample = context with
            {
                Kind = ObservationKind.CriticalEncounter,
                GameId = id,
                StartedAt = encounter.StartTimestamp > 0 ? encounter.StartTimestamp : null,
                State = (byte)encounter.State,
                Progress = encounter.Progress,
                SecondsLeft = encounter.SecondsLeft,
                X = marker.Position == Vector3.Zero ? null : marker.Position.X,
                Y = marker.Position == Vector3.Zero ? null : marker.Position.Y,
                Z = marker.Position == Vector3.Zero ? null : marker.Position.Z,
                Radius = marker.Radius > 0 ? marker.Radius : null
            };
            current[id] = sample;
            if (ForayZones.IsOccultCrescent(context.TerritoryId) && encounter.State == DynamicEventState.Battle &&
                container->CurrentEventId == id)
                joinedEncounters.Add(id);
            if (!encounters.TryGetValue(id, out var previous) || previous.State != sample.State ||
                previous.Progress != sample.Progress || previous.StartedAt != sample.StartedAt ||
                previous.X != sample.X || previous.Y != sample.Y || previous.Z != sample.Z ||
                previous.Radius != sample.Radius)
                observations.Record(sample);
        }

        var endTick = CaptureKey.TickUs();
        foreach (var (id, previous) in encounters)
        {
            if (!current.ContainsKey(id))
            {
                var end = context with
                {
                    Kind = ObservationKind.CriticalEncounter,
                    GameId = id,
                    StartedAt = previous.StartedAt,
                    State = (byte)DynamicEventState.Inactive,
                    X = previous.X,
                    Y = previous.Y,
                    Z = previous.Z,
                    Radius = previous.Radius
                };
                if (joinedEncounters.Remove(id) && encounterVersion == forayService.RecordingVersion)
                    end = OccultQuests.Stamp(end with { JoinedEncounter = true }, () => ReadQuestSteps());
                if (!observations.TryRecord(end))
                    continue;
                if (ForayZones.IsBozjaField(context.TerritoryId))
                    bozja.NoteEncounterEnd(end, previous, encounterVersion, endTick);
                else if (ForayZones.IsOccultCrescent(context.TerritoryId))
                    linker.NoteEncounterEnd(end.VisitId, id, end.ObservedAtMs,
                        previous.State == 3 && encounterVersion == forayService.RecordingVersion);
            }
        }

        encounters = current;
        encounterVersion = forayService.RecordingVersion;
    }



    public void Dispose()
    {
        disposing = true;
        if (!Enabled) ledger.Guard(() => ledger.Settle(CaptureKey.TickUs(), true, "disposal"));
        StopStep(() => LoadConfig(new Configuration.Configuration()));
#if DEV_SCANNER
        kettleDev?.Dispose();
        kettleDev = null;
#endif
    }
}
