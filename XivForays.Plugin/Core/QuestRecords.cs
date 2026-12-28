using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static class QuestRecords
{
    public static Observation Cutscene(Observation context, CutsceneEdge edge) => context with
    {
        Kind = ObservationKind.Cutscene, EventId = edge.EventId,
        CutsceneState = edge.State, CutsceneDurationMs = edge.DurationMs, CutsceneId = edge.CutsceneId
    };

    public static Observation State(Observation context, QuestStep step, QuestChange change) => context with
    {
        Kind = ObservationKind.QuestState, QuestId = step.Id,
        QuestSequence = step.Sequence, QuestChange = (byte)change, QuestVariables = step.VariableBytes()
    };

    public static Observation Notice(Observation context, uint row, int[] parameters) => context with
    {
        Kind = ObservationKind.QuestState, QuestChange = (byte)QuestChange.Notice,
        NoticeRow = row, NoticeParams = parameters
    };

#if XIVFORAYS_OWN
    public static Observation Note(Observation context, QuestNoteText prepared) => context with
    {
        Kind = ObservationKind.QuestNote, NoteText = prepared.Text, NoteHadTargetToken = prepared.HadTargetToken
    };
#endif

    public static Observation Interaction(Observation context, QuestTarget target, QuestInteractionTrigger trigger,
        uint? eventId, short? scene) => target.Apply(context with
    {
        Kind = ObservationKind.NpcInteraction, InteractionTrigger = (byte)trigger, EventId = eventId, EventScene = scene
    });

    public static GameLines? Speaker(string speaker, string localName, IEnumerable<string> otherNames, Func<GameLines?> lines)
    {
        if (string.Equals(speaker, localName, StringComparison.OrdinalIgnoreCase) ||
            otherNames.Contains(speaker, StringComparer.OrdinalIgnoreCase) || lines() is not { } known ||
            speaker.Length != 0 && !QuestCapture.KnownSpeaker(speaker, known.Speakers))
            return null;
        return known;
    }

    public static Observation Dialogue(Observation context, QuestDialogueChannel channel, string speaker,
        string text, string localName, GameLines known, bool player, Func<ulong?> interaction) => context with
    {
        Kind = ObservationKind.Dialogue, DialogueChannel = (byte)channel,
        DialogueSpeaker = speaker.Length == 0 ? null : QuestCapture.CapDialogue(speaker),
        DialogueText = known.Storable(text, localName),
        ObjectId = player ? null : interaction()
    };
}
