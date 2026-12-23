using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using XivMate.DataGathering.Forays.Dalamud.Services;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

internal sealed partial class ForaySignalModule
{
    private const string TalkAddon = "Talk";
    private const string BattleTalkAddon = "_BattleTalk";
    private static readonly string[] InteractionAddons =
        [TalkAddon, "SelectString", "SelectIconString", "SelectYesno", "JournalAccept", "JournalResult"];
    private static readonly string[] DialogueAddons = [TalkAddon, BattleTalkAddon];

    private readonly QuestStateTracker questState = new();
    private readonly QuestCutsceneTracker questCutscene = new();
    private readonly QuestDedupe<(QuestTarget Target, uint? EventId)> questInteractions = new();
    private readonly QuestDedupe<(string Speaker, string Text, QuestDialogueChannel Channel)> questDialogue = new();
    private (ulong ObjectId, uint EventId)? lastQuestEvent;
    private int? talkLine;
    private int? battleTalkLine;
    private Guid questVisit;
    private int questRecordingVersion;
    private long lastQuestPoll;
    private Task<GameLines>? gameLines;
    private CancellationTokenSource gameLinesStop = new();

    private void StartQuestCapture()
    {
        if (gameLinesStop.IsCancellationRequested)
        {
            gameLinesStop = new CancellationTokenSource();
            if (gameLines is not { IsCompletedSuccessfully: true })
                gameLines = null;
        }
        chatGui.ChatMessage += OnQuestChat;
        addonLifecycle.RegisterListener(AddonEvent.PostSetup, InteractionAddons, OnQuestInteractionAddon);
        addonLifecycle.RegisterListener(AddonEvent.PostDraw, DialogueAddons, OnQuestDialogueAddon);
        addonLifecycle.RegisterListener(AddonEvent.PostRefresh, TalkAddon, ResetQuestDialogueLine);
        addonLifecycle.RegisterListener(AddonEvent.PostShow, BattleTalkAddon, ResetQuestDialogueLine);
        addonLifecycle.RegisterListener(AddonEvent.PostHide, DialogueAddons, ResetQuestDialogueLine);
        addonLifecycle.RegisterListener(AddonEvent.PreFinalize, DialogueAddons, ResetQuestDialogueLine);
        framework.Update += QuestTick;
        // The whole quest sheet: read before the first drop asks for it on the game thread.
        _ = Task.Run(() => relicQuests.Value);
    }

    private void StopQuestCapture()
    {
        StopStep(gameLinesStop.Cancel);
        StopStep(() => framework.Update -= QuestTick);
        StopStep(() => chatGui.ChatMessage -= OnQuestChat);
        StopStep(() => addonLifecycle.UnregisterListener(OnQuestInteractionAddon, OnQuestDialogueAddon, ResetQuestDialogueLine));
        // Clearing on the framework thread also covers turning sharing off and back on between updates.
        if (framework.IsInFrameworkUpdateThread)
            ClearQuestScope();
        else
            _ = framework.RunOnFrameworkThread(ClearQuestScope);
    }

    private void ClearQuestScope()
    {
        questVisit = Guid.Empty;
        lastQuestPoll = 0;
        lastQuestEvent = null;
        talkLine = null;
        battleTalkLine = null;
        questState.Clear();
        questCutscene.Clear();
        questInteractions.Clear();
        questDialogue.Clear();
    }

    private IPlayerCharacter? QuestPlayer()
    {
        if (!framework.IsInFrameworkUpdateThread)
            return null;
        if (!Enabled || !forayService.IsInQuestRecordingTerritory() || objects.LocalPlayer is not { } player)
        {
            if (questVisit != Guid.Empty)
                ClearQuestScope();
            return null;
        }

        if (questVisit != forayService.VisitId || questRecordingVersion != forayService.RecordingVersion)
        {
            ClearQuestScope();
            questVisit = forayService.VisitId;
            questRecordingVersion = forayService.RecordingVersion;
            // Once per load, off the game thread. Until it is done, no line is stored.
            if (gameLines == null)
            {
                var stop = gameLinesStop.Token;
                gameLines = Task.Run(() => GameLinesReader.Load(data.GameData, stop));
            }
        }
        return player;
    }

    private unsafe void QuestTick(IFramework _)
    {
        try
        {
            if (QuestPlayer() is not { } player)
                return;

            var now = Environment.TickCount64;
            var events = EventFramework.Instance();
            var state = InteractionState(events);
            if (state is { } active)
            {
                var key = (active.ObjectId.Id, active.EventId.Id);
                if (lastQuestEvent != key && objects.SearchById(key.Item1) is { } actor && IsInteractionObject(actor))
                    RecordQuestInteraction(player, actor, QuestInteractionTrigger.EventState, active.EventId.Id,
                        EventScene(events, active), now);
                lastQuestEvent = key;
            }
            else
            {
                lastQuestEvent = null;
            }

            var watching = condition[ConditionFlag.OccupiedInCutSceneEvent] ||
                           condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78];
            if (questCutscene.Observe(watching, now, watching ? CutsceneEventId(events) : null) is { } edge)
            {
                observations.Record(QuestContext(player) with
                {
                    Kind = ObservationKind.Cutscene, EventId = edge.EventId,
                    CutsceneState = edge.State, CutsceneDurationMs = edge.DurationMs
                });
            }

            if (Throttle.Due(now, ref lastQuestPoll, FieldworkRows.QuestPollMs) &&
                EurekaQuests.Filter(ReadQuestSteps(includeCompletion: true)) is { } steps)
            {
                Observation? context = null;
                questState.Observe(steps, id => QuestManager.IsQuestComplete(id), (step, change) =>
                {
                    context ??= observations.GetQuestContext(player.Position, QuestCapture.ActiveQuests(steps));
                    observations.Record(context with
                    {
                        Kind = ObservationKind.QuestState, QuestId = step.Id,
                        QuestSequence = step.Sequence, QuestChange = (byte)change, QuestVariables = step.VariableBytes()
                    });
                });
            }
        }
        catch (Exception ex)
        {
            log.Warning($"Quest sampling failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>
    /// Kind 34, change 5: a progress system line (challenge log unlock) by LogMessage row id and its integer parameters.
    /// The chat text is never read. Called on the framework thread from the LogMessage handler.
    /// </summary>
    private void RecordQuestNotice(ILogMessage message)
    {
        if (!FieldworkRows.QuestProgressNoticeRows.Contains(message.LogMessageId) || QuestPlayer() is not { } player)
            return;
        var parameters = new int[message.ParameterCount];
        for (var i = 0; i < parameters.Length; i++)
            parameters[i] = message.TryGetIntParameter(i, out var value) ? value : 0;
        observations.Record(QuestContext(player) with
        {
            Kind = ObservationKind.QuestState, QuestChange = (byte)QuestChange.Notice,
            NoticeRow = message.LogMessageId, NoticeParams = parameters
        });
    }

#if XIVFORAYS_DEV
    /// <summary>Kind 31: records a quest note with the shared quest context and the current target (a player only as a category).</summary>
    internal QuestNoteOutcome RecordQuestNote(string note)
    {
        if (!framework.IsInFrameworkUpdateThread)
            return QuestNoteOutcome.Failed;
        if (string.IsNullOrWhiteSpace(note))
            return QuestNoteOutcome.Empty;
        if (QuestPlayer() is not { } player)
            return QuestNoteOutcome.NotRecording;

        var localName = player.Name.TextValue;
        if (string.IsNullOrWhiteSpace(localName))
            return QuestNoteOutcome.Failed;
        var target = targets.Target;
        var names = objects.PlayerObjects.Where(actor => actor.ObjectKind == ObjectKind.Pc)
            .Select(actor => actor.Name.TextValue).ToList();
        if (target != null && IsPlayerTarget(target))
            names.Add(target.Name.TextValue);
        var prepared = QuestNote.Prepare(note, localName, names);
        var record = QuestContext(player) with
        {
            Kind = ObservationKind.QuestNote, NoteText = prepared.Text, NoteHadTargetToken = prepared.HadTargetToken
        };
        if (target != null)
        {
            var questTarget = IsPlayerTarget(target)
                ? new QuestTarget((byte)ObjectKind.Pc)
                : QuestTarget.Create((byte)target.ObjectKind, false, target.GameObjectId, target.BaseId, target.Position);
            record = questTarget.Apply(record);
        }
        observations.Record(record);
        return QuestNoteOutcome.Recorded;
    }
#endif

    private unsafe Observation QuestContext(IPlayerCharacter player)
    {
        var steps = EurekaQuests.Filter(ReadQuestSteps());
        return observations.GetQuestContext(player.Position, steps == null ? null : QuestCapture.ActiveQuests(steps));
    }

    // Relic (Resistance weapon) quest ids: Quest sheet rows in journal genre 91 with the weapon chapter sort keys
    // (BozjaJournal.RelicQuests; includes For Want of a Memory 69506 and The Will to Resist 69507). Cached, failures too.
    private readonly Lazy<IReadOnlySet<uint>?> relicQuests = new(() =>
    {
        try
        {
            if (!data.GetExcelSheet<JournalGenre>().TryGetRow(BozjaJournal.ResistanceWeaponsGenre, out _))
                return null;
            return BozjaJournal.RelicQuests(new ExcelModule(data.GameData).GetSheet<Quest>()
                .Select(row => (row.RowId, row.JournalGenre.RowId, row.SortKey)));
        }
        catch (Exception)
        {
            return null;
        }
    });

    // Called synchronously from the framework-thread notice handlers, independently of NPC quest tracking.
    private QuestStep[]? ReadJournalSteps()
    {
        try
        {
            // Read the whole accepted journal (not just the HUD-tracked quests), keep only relic quests.
            return BozjaJournal.Filter(ReadQuestSteps(), relicQuests.Value);
        }
        catch (Exception)
        {
            // An unreadable journal must not cost the kill or pickup.
            return null;
        }
    }

    private static unsafe QuestStep[]? ReadQuestSteps(bool includeCompletion = false)
    {
        var manager = QuestManager.Instance();
        if (manager == null)
            return null;

        var limit = manager->NormalQuests.Length;
        var steps = new List<QuestStep>(limit);
        for (var i = 0; i < manager->NormalQuests.Length; i++)
        {
            var work = manager->NormalQuests[i];
            if (work.QuestId == 0)
                continue;
            var id = 0x10000u | work.QuestId; // Quest sheet row, from the normal quest entry ID.
            // Eureka story steps can advance the six variable bytes while the sequence stays put (job 1908Q).
            var variables = includeCompletion ? QuestStep.Pack(work.Variables) : 0;
            steps.Add(new QuestStep(id, work.Sequence, includeCompletion && QuestManager.IsQuestComplete(id), variables));
            if (steps.Count == limit)
                break;
        }
        return steps.ToArray();
    }

    private unsafe void OnQuestInteractionAddon(AddonEvent _, AddonArgs args)
    {
        try
        {
            if (QuestPlayer() is not { } player)
                return;

            var trigger = args.AddonName switch
            {
                TalkAddon => QuestInteractionTrigger.Talk,
                "SelectString" => QuestInteractionTrigger.SelectString,
                "SelectIconString" => QuestInteractionTrigger.SelectIconString,
                "SelectYesno" => QuestInteractionTrigger.SelectYesno,
                _ => QuestInteractionTrigger.Journal
            };
            var events = EventFramework.Instance();
            var state = InteractionState(events);
            var actor = state is { } active ? objects.SearchById(active.ObjectId.Id) : null;
            if (actor == null)
                actor = targets.Target;
            if (actor == null || !IsInteractionObject(actor) && !IsPlayerTarget(actor))
                return;

            var matching = state is { } candidate && !IsPlayerTarget(actor) && candidate.ObjectId.Id == actor.GameObjectId;
            RecordQuestInteraction(player, actor, trigger, matching ? state!.Value.EventId.Id : null,
                matching ? EventScene(events, state!.Value) : null, Environment.TickCount64);
        }
        catch (Exception ex)
        {
            log.Warning($"Quest interaction read failed ({ex.GetType().Name}).");
        }
    }

    private void RecordQuestInteraction(IPlayerCharacter player, IGameObject actor, QuestInteractionTrigger trigger,
        uint? eventId, short? scene, long now)
    {
        var target = IsPlayerTarget(actor)
            ? new QuestTarget((byte)ObjectKind.Pc)
            : QuestTarget.Create((byte)actor.ObjectKind, false, actor.GameObjectId, actor.BaseId, actor.Position);
        // Position can move between events from different addons. Only the category or identity and the event dedupe.
        if (!questInteractions.Accept((target with { Position = null, BaseId = null }, eventId), now))
            return;
        observations.Record(target.Apply(QuestContext(player) with
        {
            Kind = ObservationKind.NpcInteraction, InteractionTrigger = (byte)trigger, EventId = eventId, EventScene = scene
        }));
    }

    private static bool IsPlayerTarget(IGameObject actor) => actor.ObjectKind == ObjectKind.Pc || actor is IPlayerCharacter;

    private static bool IsInteractionObject(IGameObject actor) => actor.ObjectKind is ObjectKind.EventNpc or ObjectKind.EventObj
        or ObjectKind.ReactionEventObject or ObjectKind.Aetheryte ||
        actor is IBattleNpc { BattleNpcKind: BattleNpcSubKind.Combatant } && actor.OwnerId is 0 or 0xE0000000;

    private unsafe EventState? InteractionState(EventFramework* events)
    {
        if (events == null)
            return null;
        var first = events->EventState1;
        var second = events->EventState2;
        if (targets.Target is { } target && !IsPlayerTarget(target))
        {
            var id = target.GameObjectId;
            if (IsActiveEvent(first) && first.ObjectId.Id == id)
                return first;
            if (IsActiveEvent(second) && second.ObjectId.Id == id)
                return second;
        }
        if (IsActiveEvent(first) && first.ObjectId.Id == events->SceneGameObjectId.Id)
            return first;
        if (IsActiveEvent(second) && second.ObjectId.Id == events->SceneGameObjectId.Id)
            return second;
        return null;
    }

    private static bool IsActiveEvent(EventState state) => state.EventId.Id != 0 && state.CurrentEvent != 0;

    private static unsafe short? EventScene(EventFramework* events, EventState state) =>
        events != null && events->SceneGameObjectId.Id == state.ObjectId.Id && events->Scene >= 0 ? events->Scene : null;

    private static unsafe uint? CutsceneEventId(EventFramework* events)
    {
        if (events == null)
            return null;
        var first = events->EventState1;
        var second = events->EventState2;
        if (IsCutsceneEvent(first))
            return !IsCutsceneEvent(second) || first.EventId.Id == second.EventId.Id ? first.EventId.Id : null;
        return IsCutsceneEvent(second) ? second.EventId.Id : null;
    }

    private static bool IsCutsceneEvent(EventState state) => IsActiveEvent(state) && WatchesCutscene((ConditionFlag)state.OccupiedConditionId);

    private static bool WatchesCutscene(ConditionFlag flag) => flag is ConditionFlag.OccupiedInCutSceneEvent
        or ConditionFlag.WatchingCutscene or ConditionFlag.WatchingCutscene78;

    private unsafe void OnQuestDialogueAddon(AddonEvent _, AddonArgs args)
    {
        try
        {
            if (QuestPlayer() is not { } player)
                return;

            var talk = args.AddonName == TalkAddon;
            var addon = (AtkUnitBase*)args.Addon.Address;
            if (addon == null || !addon->IsVisible)
                return;
            var nameNode = talk ? ((AddonTalk*)addon)->GetTextNodeById(2) : addon->GetTextNodeById(4);
            var textNode = talk ? ((AddonTalk*)addon)->GetTextNodeById(3) : addon->GetTextNodeById(6);
            if (textNode == null)
                return;
            ref var lastLine = ref (talk ? ref talkLine : ref battleTalkLine);
            var text = textNode->NodeText.AsReadOnlySeStringSpan();
            if (text.Data.IsEmpty)
            {
                lastLine = null;
                return;
            }
            var speaker = nameNode == null ? default : nameNode->NodeText.AsReadOnlySeStringSpan();
            var hash = new HashCode();
            hash.AddBytes(speaker.Data);
            hash.AddBytes(text.Data);
            var line = hash.ToHashCode();
            if (lastLine == line)
                return;
            lastLine = line;
            if (HasPlayerLink(speaker.Data) || HasPlayerLink(text.Data))
                return;

            RecordQuestDialogue(player, speaker.ExtractText(), text.ExtractText(),
                talk ? QuestDialogueChannel.Talk : QuestDialogueChannel.BattleTalk);
        }
        catch (Exception ex)
        {
            log.Warning($"Quest dialogue window read failed ({ex.GetType().Name}).");
        }
    }

    private void ResetQuestDialogueLine(AddonEvent _, AddonArgs args)
    {
        if (!framework.IsInFrameworkUpdateThread)
            return;
        if (args.AddonName == TalkAddon)
            talkLine = null;
        else
            battleTalkLine = null;
    }

    private void OnQuestChat(IHandleableChatMessage chat)
    {
        if (chat != null)
            NoticeGate.Quest((XivChatType)chat.LogKind, chat, ReadQuestChat);
    }

    private void ReadQuestChat(IHandleableChatMessage chat, QuestDialogueChannel channel)
    {
        try
        {
            if (chat.SourceKind is not (XivChatRelationKind.None or XivChatRelationKind.FriendlyNpc or
                    XivChatRelationKind.EngagedEnemy or XivChatRelationKind.UnengagedEnemy) || QuestPlayer() is not { } player)
                return;
            if (HasPlayerLink(chat.OriginalSender.Data.Span) || HasPlayerLink(chat.OriginalMessage.Data.Span))
                return;

            RecordQuestDialogue(player, chat.OriginalSender.ExtractText(), chat.OriginalMessage.ExtractText(), channel);
        }
        catch (Exception ex)
        {
            log.Warning($"Quest dialogue chat read failed ({ex.GetType().Name}).");
        }
    }

    private void RecordQuestDialogue(IPlayerCharacter player, string speaker, string text, QuestDialogueChannel channel)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        var localName = player.Name.TextValue;
        if (string.IsNullOrWhiteSpace(localName))
            return;

        speaker = speaker.Trim();
        var otherNames = objects.PlayerObjects.Where(actor => actor.ObjectKind == ObjectKind.Pc)
            .Select(actor => actor.Name.TextValue).ToArray();
        if (string.Equals(speaker, localName, StringComparison.OrdinalIgnoreCase) ||
            otherNames.Contains(speaker, StringComparer.OrdinalIgnoreCase) ||
            gameLines is not { IsCompletedSuccessfully: true, Result: var known } ||
            speaker.Length != 0 && !QuestCapture.KnownSpeaker(speaker, known.Speakers))
            return;

        // The whole line is compared in memory only.
        if (!questDialogue.Accept((speaker, text, channel), Environment.TickCount64))
            return;
        var target = targets.Target;
        observations.Record(QuestContext(player) with
        {
            Kind = ObservationKind.Dialogue, DialogueChannel = (byte)channel,
            DialogueSpeaker = speaker.Length == 0 ? null : QuestCapture.CapDialogue(speaker),
            DialogueText = known.Storable(text, localName),
            ObjectId = target != null && !IsPlayerTarget(target) && IsInteractionObject(target) ? target.GameObjectId : null
        });
    }

    private static bool HasPlayerLink(ReadOnlySpan<byte> text) =>
        !text.IsEmpty && SeString.Parse(text).Payloads.Any(payload => payload is PlayerPayload);
}
