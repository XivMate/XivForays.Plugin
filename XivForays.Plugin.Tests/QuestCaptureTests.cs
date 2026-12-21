using System.Numerics;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using JsonConvert = Newtonsoft.Json.JsonConvert;
using PluginConfiguration = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

public class QuestCaptureTests
{
    [Theory]
    [InlineData("Contributor A, proceed.", "<player>, proceed.")]
    [InlineData("Proceed, CONTRIBUTOR.", "Proceed, <player>.")]
    [InlineData("Proceed, a!", "Proceed, <player>!")]
    [InlineData("Contributor B, proceed.", "<other player>, proceed.")]
    [InlineData("Proceed, B.", "Proceed, <other player>.")]
    [InlineData("Contributors can proceed.", "Contributors can proceed.")]
    public void DialogueRedactsFullAndPartialNames(string text, string expected) =>
        Assert.Equal(expected, QuestCapture.Redact(text, "Contributor A", ["Contributor B"]));

    [Fact]
    public void InteractionPlayerTargetRetainsOnlyCategory()
    {
        var position = new Vector3(8, 9, 10);
        var player = QuestTarget.Create(1, true, 1000, 2000, position);
        var record = player.Apply(new Observation { Kind = ObservationKind.NpcInteraction, PlayerX = 7 });
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(record, ObservationJson.Options));
        Assert.Equal(1, wire.RootElement.GetProperty("targetKind").GetByte());
        Assert.Equal(7, wire.RootElement.GetProperty("playerX").GetSingle());
        foreach (var field in new[] { "objectId", "gameId", "x", "y", "z", "name", "eventId", "eventScene" })
            Assert.False(wire.RootElement.TryGetProperty(field, out _));
    }

    [Fact]
    public void InteractionNpcTargetHasIdsAndPosition()
    {
        var npc = QuestTarget.Create(3, false, 1000, 2000, new Vector3(8, 9, 10));
        var record = npc.Apply(new Observation { Kind = ObservationKind.NpcInteraction });
        Assert.Equal(1000UL, record.ObjectId);
        Assert.Equal(2000u, record.GameId);
        Assert.Equal(8f, record.X);
        Assert.Equal(9f, record.Y);
        Assert.Equal(10f, record.Z);
    }

    [Fact]
    public void DialogueDedupesBySpeakerTextAndChannelForFiveSeconds()
    {
        var dedupe = new QuestDedupe<(string, string, QuestDialogueChannel)>();
        var line = ("NPC", "First line", QuestDialogueChannel.Talk);
        Assert.True(dedupe.Accept(line, 1000));
        Assert.False(dedupe.Accept(line, 5999));
        Assert.True(dedupe.Accept(("NPC", "Other line", QuestDialogueChannel.Talk), 5999));
        Assert.True(dedupe.Accept(("NPC", "First line", QuestDialogueChannel.BattleTalk), 5999));
        Assert.True(dedupe.Accept(line, 6000));
    }

    [Fact]
    public void InteractionDedupesByTargetAndEventAndClearsWithScope()
    {
        var dedupe = new QuestDedupe<(ulong, uint?)>();
        Assert.True(dedupe.Accept((101, 5), 1000));
        Assert.False(dedupe.Accept((101, 5), 5999));
        Assert.True(dedupe.Accept((101, 6), 5999));
        Assert.True(dedupe.Accept((102, 5), 5999));
        Assert.True(dedupe.Accept((101, 5), 6000));
        dedupe.Clear();
        Assert.True(dedupe.Accept((102, 5), 6000));
    }

    [Fact]
    public void DialogueCapPreservesCharacterAndRedactionBoundaries()
    {
        Assert.Equal(300, QuestCapture.CapDialogue(new string('a', 305)).Length);
        var prefix = new string('a', 299);
        Assert.Equal(prefix, QuestCapture.CapDialogue(prefix + "🌙"));
        Assert.Equal(prefix, QuestCapture.CapDialogue(prefix + "<player>"));
        Assert.Equal(prefix, QuestCapture.CapDialogue(prefix + "<other player>"));
    }

    [Fact]
    public void QuestChangesFollowAQuietBaselineAndSkipAbandonedQuests()
    {
        var tracker = new QuestStateTracker();
        var changes = new List<(uint Id, byte Step, QuestChange Change)>();
        void Record(QuestStep quest, QuestChange change) => changes.Add((quest.Id, quest.Sequence, change));
        bool IsComplete(uint id) => id is 30 or 40;
        tracker.Observe([new(10, 1), new(40, 1, true)], IsComplete, Record);
        Assert.Empty(changes);
        tracker.Observe([new(10, 1), new(30, 0), new(40, 1, true)], IsComplete, Record);
        tracker.Observe([new(10, 1), new(30, 2)], IsComplete, Record);
        tracker.Observe([], IsComplete, Record);
        Assert.Equal([(30u, (byte)0, QuestChange.Accepted), (30u, (byte)2, QuestChange.StepChanged),
            (30u, (byte)2, QuestChange.Completed)], changes);
        tracker.Clear();
        tracker.Observe([new(50, 1)], IsComplete, Record);
        Assert.Equal(3, changes.Count);
    }

    [Fact]
    public void VariableChangesInsideOneSequenceAreRecordedAndPackedBytesRoundTrip()
    {
        var tracker = new QuestStateTracker();
        var changes = new List<(byte Step, QuestChange Change, int[] Variables)>();
        void Record(QuestStep quest, QuestChange change) => changes.Add((quest.Sequence, change, quest.VariableBytes()));
        var packed = QuestStep.Pack([1, 0, 0, 0, 0, 0]);
        tracker.Observe([new(70, 1, false, 0)], _ => false, Record);
        tracker.Observe([new(70, 1, false, 0)], _ => false, Record);
        Assert.Empty(changes);
        tracker.Observe([new(70, 1, false, packed)], _ => false, Record);
        tracker.Observe([new(70, 1, false, packed)], _ => false, Record);
        var change = Assert.Single(changes);
        Assert.Equal(((byte)1, QuestChange.VariablesChanged), (change.Step, change.Change));
        Assert.Equal(new int[] { 1, 0, 0, 0, 0, 0 }, change.Variables);
        Assert.Equal(new int[] { 1, 2, 3, 4, 5, 6 }, new QuestStep(1, 0, false, QuestStep.Pack([1, 2, 3, 4, 5, 6])).VariableBytes());
        // A sequence change wins over a variable change in the same poll.
        tracker.Observe([new(70, 2, false, 0)], _ => false, Record);
        Assert.Equal(QuestChange.StepChanged, changes[^1].Change);
    }

    [Fact]
    public void ChallengeLogUnlockIsAProgressNoticeRowAndWiresAsNumbersOnly()
    {
        Assert.Contains(3781u, FieldworkRows.QuestProgressNoticeRows);
        Assert.DoesNotContain(FieldworkRows.ChallengeCompletedRow, FieldworkRows.QuestProgressNoticeRows);
        var record = new Observation
        {
            Kind = ObservationKind.QuestState, QuestChange = (byte)QuestChange.Notice, NoticeRow = 3781, NoticeParams = [0, 0, 0],
            QuestVariables = [1, 0, 0, 0, 0, 0]
        };
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(record, ObservationJson.Options));
        Assert.Equal(34, wire.RootElement.GetProperty("kind").GetByte());
        Assert.Equal(5, wire.RootElement.GetProperty("questChange").GetByte());
        Assert.Equal(3781, wire.RootElement.GetProperty("noticeRow").GetInt32());
        Assert.Equal(6, wire.RootElement.GetProperty("questVariables").GetArrayLength());
        Assert.False(wire.RootElement.TryGetProperty("questId", out _));
        Assert.False(wire.RootElement.TryGetProperty("dialogueText", out _));
    }

    [Fact]
    public void ActiveQuestContextIsCappedAndHasNumericPairs()
    {
        var steps = Enumerable.Range(1, 30).Select(id => new QuestStep((uint)id, (byte)(id + 1)));
        var active = QuestCapture.ActiveQuests(steps);
        Assert.Equal(8, active.Length);
        Assert.Equal(new uint[] { 1, 2 }, active[0]);
        Assert.Equal(new uint[] { 8, 9 }, active[^1]);

        var record = new Observation { Kind = ObservationKind.QuestState, ActiveQuests = active, QuestId = 10, QuestSequence = 3, QuestChange = 2 };
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(record, ObservationJson.Options));
        Assert.Equal(8, wire.RootElement.GetProperty("activeQuests").GetArrayLength());
        Assert.Equal(34, wire.RootElement.GetProperty("kind").GetByte());
        Assert.Equal(3, wire.RootElement.GetProperty("questSequence").GetByte());
        Assert.False(wire.RootElement.TryGetProperty("dialogueText", out _));
    }

    [Fact]
    public void BozjaRelicSelectorExcludesStoryWeekliesAndOtherWeaponGenres()
    {
        var ids = BozjaJournal.RelicQuests([
            (65537, 91, 50), (65538, 91, 152), (65539, 91, 252), (65540, 91, 355),
            (65541, 91, 101), (65542, 91, 212), (65543, 91, 312), (65544, 92, 50),
            (65545, 91, 49), (65546, 91, 60), (65547, 91, 450)
        ]);
        Assert.NotNull(ids);
        Assert.Equal(new uint[] { 65537, 65538, 65539, 65540 }, ids.Order());
        Assert.Null(BozjaJournal.RelicQuests([]));
        Assert.Null(BozjaJournal.RelicQuests([(65537, 91, 101)]));
    }

    [Fact]
    public void RelicOnlyKeepsAcceptedStepsInSlotOrderAndDistinguishesUnknownFromEmpty()
    {
        var ids = new HashSet<uint> { 65537, 65538, 65539 };
        QuestStep[] steps = [new(65539, 3), new(65540, 7), new(65537, 1)];
        Assert.Equal(new[] { steps[0], steps[2] }, BozjaJournal.Filter(steps, false, ids));
        Assert.Empty(BozjaJournal.Filter([steps[1]], false, ids)!);
        Assert.Empty(BozjaJournal.Filter([], false, ids)!);
        Assert.Null(BozjaJournal.Filter(null, false, ids));
        Assert.Null(BozjaJournal.Filter(steps, false, null));
        Assert.Null(BozjaJournal.Filter([], false, null));
        Assert.Same(steps, BozjaJournal.Filter(steps, true, null));
        Assert.Same(steps, BozjaJournal.Filter(steps, true, ids));
        Assert.Null(BozjaJournal.Filter(null, true, ids));
    }

    [Fact]
    public void FullBozjaJournalRequiresAnExplicitSavedChoice()
    {
        Assert.False(new PluginConfiguration().RecordFullBozjaJournal);
        var config = JsonConvert.DeserializeObject<PluginConfiguration>("""{"RecordBozja":true}""")!;
        Assert.False(config.RecordFullBozjaJournal);
        config.RecordFullBozjaJournal = true;
        var saved = JsonConvert.SerializeObject(config);
        Assert.True(JsonConvert.DeserializeObject<PluginConfiguration>(saved)!.RecordFullBozjaJournal);
    }

    [Theory]
    [InlineData(920, 1)]
    [InlineData(920, 2)]
    [InlineData(975, 1)]
    [InlineData(975, 2)]
    public void BozjaKillsKeepEveryJournalSlotInOrder(uint zone, byte by)
    {
        var kill = new Observation { TerritoryId = zone, Kind = ObservationKind.SelfDefeat, DefeatBy = by };
        var steps = Enumerable.Range(0, 12).Select(i => new QuestStep(0x10000u | (uint)(30 - i), (byte)i)).ToArray();
        var record = QuestCapture.WithBozjaJournal(kill, () => steps, 71);
        Assert.Equal(71u, record.EncounterId);
        Assert.Equal(steps.Length, record.JournalQuests!.Length);
        for (var i = 0; i < steps.Length; i++)
            Assert.Equal(new uint[] { steps[i].Id, steps[i].Sequence }, record.JournalQuests[i]);
        Assert.Null(record.ActiveQuests);
    }

    [Theory]
    [InlineData(920, 3)]
    [InlineData(975, 3)]
    [InlineData(827, 1)]
    [InlineData(936, 2)]
    [InlineData(937, 1)]
    [InlineData(1252, 1)]
    [InlineData(1346, 2)]
    public void ExcludedKillsNeverReadTheJournalOrAddAnEngagement(uint zone, byte by)
    {
        var kill = new Observation { TerritoryId = zone, Kind = ObservationKind.SelfDefeat, DefeatBy = by };
        Assert.Same(kill, QuestCapture.WithBozjaJournal(kill, () => throw new InvalidOperationException(), 71));
        if (!ForayZones.IsBozjaField(zone))
        {
            var pickup = new Observation { TerritoryId = zone, Kind = ObservationKind.Loot };
            Assert.Same(pickup, QuestCapture.WithBozjaJournal(pickup, () => throw new InvalidOperationException()));
        }
    }

    [Fact]
    public void CutsceneEdgesKeepStartingEventAndMonotonicDuration()
    {
        var tracker = new QuestCutsceneTracker();
        Assert.Null(tracker.Observe(false, 100, null));
        Assert.Equal(new CutsceneEdge(1, 102, null), tracker.Observe(true, 1000, 102));
        Assert.Null(tracker.Observe(true, 1200, null));
        Assert.Equal(new CutsceneEdge(2, 102, 1250), tracker.Observe(false, 2250, 103));
        Assert.Null(tracker.Observe(false, 2300, null));
        Assert.Equal(new CutsceneEdge(1, null, null), tracker.Observe(true, 3000, null));
        tracker.Clear();
        Assert.Null(tracker.Observe(true, 3500, 105));
        Assert.Null(tracker.Observe(false, 4000, null));
    }

    [Theory]
    [InlineData(732u, true, false, true)]
    [InlineData(763u, true, false, true)]
    [InlineData(795u, true, false, true)]
    [InlineData(827u, true, false, true)]
    [InlineData(827u, false, true, false)]
    [InlineData(628u, true, false, false)]
    [InlineData(628u, false, true, true)]
    [InlineData(635u, true, false, false)]
    [InlineData(635u, false, true, true)]
    [InlineData(920u, true, true, false)]
    [InlineData(129u, true, true, false)]
    public void QuestZoneGateUsesTheEurekaToggleOrTheOutsideOptIn(uint zone, bool eureka, bool outside, bool allowed) =>
        Assert.Equal(allowed, ForayZones.IsQuestRecordingEnabled(zone, eureka, outside));

    [Fact]
    public void OutsideOptInDefaultsOffAndCountsEveryRealChange()
    {
        var config = JsonConvert.DeserializeObject<PluginConfiguration>("{}")!;
        Assert.False(config.RecordQuestNpcsOutsideEureka);
        config.RecordQuestNpcsOutsideEureka = true;
        config.RecordQuestNpcsOutsideEureka = true;
        Assert.Equal(1, config.RecordingVersion);
        Assert.False(config.RecordLockboxesInKugane);
        config.RecordQuestNpcsOutsideEureka = false;
        Assert.Equal(2, config.RecordingVersion);
    }
}
