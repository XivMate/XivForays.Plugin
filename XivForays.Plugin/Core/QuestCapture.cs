using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum QuestInteractionTrigger : byte
{
    Talk = 1, SelectString = 2, SelectIconString = 3, SelectYesno = 4, Journal = 5, EventState = 6
}

internal enum QuestDialogueChannel : byte
{
    Talk = 1, BattleTalk = 2, NpcDialogue = 3, NpcAnnouncement = 4
}

internal enum QuestChange : byte
{
    Accepted = 1, StepChanged = 2, Completed = 3,
    /// <summary>The sequence stayed the same but one of the quest's six variable bytes changed (progress inside a step).</summary>
    VariablesChanged = 4,
    /// <summary>A progress system line, by LogMessage row id (see <see cref="FieldworkRows.QuestProgressNoticeRows"/>). No quest id.</summary>
    Notice = 5
}

internal readonly record struct QuestTarget(byte Kind, ulong? ObjectId = null, uint? BaseId = null, Vector3? Position = null)
{
    public static QuestTarget Create(byte kind, bool player, ulong objectId, uint baseId, Vector3 position) =>
        player ? new QuestTarget(kind) : new QuestTarget(kind, objectId, baseId, position);

    public Observation Apply(Observation record) => record with
    {
        TargetKind = Kind,
        ObjectId = ObjectId,
        GameId = BaseId,
        X = Position?.X,
        Y = Position?.Y,
        Z = Position?.Z
    };
}

/// <summary>One normal quest entry. <c>Variables</c> packs the six QuestWork variable bytes, byte 0 in the lowest byte.</summary>
internal readonly record struct QuestStep(uint Id, byte Sequence, bool AlreadyComplete = false, ulong Variables = 0)
{
    public static ulong Pack(ReadOnlySpan<byte> variables)
    {
        ulong packed = 0;
        for (var i = 0; i < variables.Length && i < 6; i++)
            packed |= (ulong)variables[i] << (8 * i);
        return packed;
    }

    public int[] VariableBytes()
    {
        var packed = Variables;
        var bytes = new int[6];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = (int)((packed >> (8 * i)) & 0xFF);
        return bytes;
    }
}

internal sealed class QuestStateTracker
{
    private QuestStep[]? previous;

    public void Clear() => previous = null;

    public void Observe(QuestStep[] current, Func<uint, bool> isComplete, Action<QuestStep, QuestChange> emit)
    {
        var old = previous;
        previous = current;
        if (old == null)
            return;

        foreach (var step in current)
        {
            var index = Array.FindIndex(old, entry => entry.Id == step.Id);
            if (index < 0)
                emit(step, QuestChange.Accepted);
            else if (old[index].Sequence != step.Sequence)
                emit(step, QuestChange.StepChanged);
            else if (old[index].Variables != step.Variables)
                emit(step, QuestChange.VariablesChanged);
        }

        foreach (var step in old)
            if (!step.AlreadyComplete && !Array.Exists(current, entry => entry.Id == step.Id) && isComplete(step.Id))
                emit(step, QuestChange.Completed);
    }
}

internal readonly record struct CutsceneEdge(byte State, uint? EventId, long? DurationMs, uint? CutsceneId = null);

internal sealed class QuestCutsceneTracker
{
    private bool? watching;
    private long? startedAt;
    private uint? eventId, cutsceneId;

    public void Clear()
    {
        watching = null;
        startedAt = null;
        eventId = cutsceneId = null;
    }

    public CutsceneEdge? Observe(bool active, long now, uint? currentEventId, uint? currentCutsceneId = null)
    {
        // The game may load the cutscene after its flag is set: the first number seen while it runs is kept.
        if (active && startedAt != null && currentCutsceneId != null)
            cutsceneId ??= currentCutsceneId;
        if (watching == active)
            return null;

        var previous = watching;
        watching = active;
        if (active && previous == false)
        {
            startedAt = now;
            eventId = currentEventId;
            cutsceneId = currentCutsceneId;
            return new CutsceneEdge(1, eventId, null, cutsceneId);
        }

        if (!active && startedAt is { } start)
        {
            var end = new CutsceneEdge(2, eventId, now - start, cutsceneId);
            startedAt = null;
            eventId = cutsceneId = null;
            return end;
        }

        return null;
    }
}

/// <summary>First observation per key in a fixed time window, with bounded memory during bursts.</summary>
internal sealed class QuestDedupe<T> where T : notnull
{
    private const int Capacity = 256;
    private readonly HashSet<T> seen = [];
    private readonly Queue<(T Key, long At)> expiry = new();

    public void Clear()
    {
        seen.Clear();
        expiry.Clear();
    }

    public bool Accept(T key, long now)
    {
        while (expiry.TryPeek(out var head) && now - head.At >= FieldworkRows.QuestRepeatMs)
            seen.Remove(expiry.Dequeue().Key);

        if (seen.Count == Capacity || !seen.Add(key))
            return false;

        expiry.Enqueue((key, now));
        return true;
    }
}

internal static class QuestCapture
{
    public static bool IsQuestKind(ObservationKind kind) =>
        kind is >= ObservationKind.QuestNote and <= ObservationKind.Cutscene;

    public static uint[][] ActiveQuests(IEnumerable<QuestStep> steps) => steps
        .Take(FieldworkRows.ActiveQuestLimit).Select(step => new uint[] { step.Id, step.Sequence }).ToArray();

    /// <summary>Read the selected quests only for eligible notices. No engagement is inferred from a journal.</summary>
    public static Observation WithBozjaJournal(Observation record, Func<QuestStep[]?> readSteps)
    {
        var kill = record.Kind == ObservationKind.SelfDefeat && LogNotices.IsOwnOrParty(record.DefeatBy);
        if (!ForayZones.IsBozjaField(record.TerritoryId) || (!kill && record.Kind != ObservationKind.Loot))
            return record;

        // readSteps returns only the open relic quests (from the whole accepted journal), or null when unreadable.
        return record with { ActiveRelicQuests = readSteps()?.Select(step => step.Id).ToArray() };
    }

    /// <summary>
    /// Replaces the own name and the given names, whole or a part of them, in any capitals. Names have Latin letters
    /// only, so only a Latin letter or digit next to a match makes it another word: Japanese, Chinese and Korean text
    /// puts its own letters directly after a name. The own name is also found with the German genitive s.
    /// </summary>
    public static string Redact(string text, string localName, IEnumerable<string> otherNames)
    {
        var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        AddParts(localName, "<player>", replacements);
        foreach (var name in otherNames)
            AddParts(name, "<other player>", replacements);
        if (replacements.Count == 0)
            return text;

        const string wordCharacter = @"[0-9A-Za-z\u00C0-\u00D6\u00D8-\u00F6\u00F8-\u024F\u0300-\u036F\u1E00-\u1EFF]";
        var alternatives = string.Join("|", replacements.OrderByDescending(entry => entry.Key.Length).Select(entry =>
            Regex.Escape(entry.Key).Replace("'", "['\u2019]") +
            (entry.Value == "<player>" ? $"(?=s?(?!{wordCharacter}))" : $"(?!{wordCharacter})")));
        return Regex.Replace(text, $"(?<!{wordCharacter})(?:{alternatives})",
            match => replacements.GetValueOrDefault(match.Value.Replace('\u2019', '\''), "<player>"),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static void AddParts(string name, string replacement, Dictionary<string, string> replacements)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;
        replacements.TryAdd(name, replacement);
        foreach (var part in name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            replacements.TryAdd(part, replacement);
    }

    public static HashSet<string> SpeakerNames(IEnumerable<string> names) =>
        names.Where(name => name.Length != 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool KnownSpeaker(string speaker, IReadOnlySet<string> names) =>
        speaker.Length != 0 && (speaker.All(c => c is '?' or '？') ||
            speaker.Length <= FieldworkRows.DialogueTextLimit && names.Contains(speaker));

    public static string CapDialogue(string text)
    {
        var length = FieldworkRows.DialogueTextLimit;
        if (text.Length <= length)
            return text;
        if (char.IsHighSurrogate(text[length - 1]))
            length--;
        // Keep a redaction placeholder intact at the truncation boundary.
        var start = text.LastIndexOf('<', length - 1);
        if (start >= 0 && (CrossesCutoff(text, start, "<player>", length) ||
                           CrossesCutoff(text, start, "<other player>", length)))
            length = start;
        return text[..length];
    }

    private static bool CrossesCutoff(string text, int start, string token, int length) =>
        start + token.Length > length && text.AsSpan(start).StartsWith(token, StringComparison.Ordinal);
}
