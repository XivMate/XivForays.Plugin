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
    [InlineData("Contributors can proceed.", "<player>s can proceed.")] // could be a German genitive
    [InlineData("Contributory", "Contributory")]
    public void DialogueRedactsFullAndPartialNames(string text, string expected) =>
        Assert.Equal(expected, QuestCapture.Redact(text, "Contributor A", ["Contributor B"]));

    // Every way the game or the player can write the own name: full, first, last, any capitals, in any client language.
    [Theory]
    [InlineData("Y'aria Tester, you came!", "<player>, you came!")]
    [InlineData("Well met, Y'aria.", "Well met, <player>.")]
    [InlineData("Mistress Tester is here.", "Mistress <player> is here.")]
    [InlineData("Y'ARIA! TESTER!", "<player>! <player>!")]
    [InlineData("Y'aria\nTester", "<player>\n<player>")]
    [InlineData("Y\u2019aria's blade, Tester\u2019s duty", "<player>'s blade, <player>\u2019s duty")]
    [InlineData("Y-Y'aria?!", "Y-<player>?!")]
    [InlineData("\u00ABY'aria\u00BB", "\u00AB<player>\u00BB")]
    [InlineData("Y'arias Schwert, Testers Weg", "<player>s Schwert, <player>s Weg")]
    [InlineData("L'\u00E9p\u00E9e de Tester", "L'\u00E9p\u00E9e de <player>")]
    [InlineData("Y'aria\u3055\u3093\u3001Tester\u69D8\u306F", "<player>\u3055\u3093\u3001<player>\u69D8\u306F")]
    [InlineData("\u304A\u3044Y'aria Tester\u3001\u884C\u304F\u305E", "\u304A\u3044<player>\u3001\u884C\u304F\u305E")]
    [InlineData("Y'aria\uB2D8", "<player>\uB2D8")]
    public void TheOwnNameNeverGoesOutInSpeechOrNotes(string text, string expected)
    {
        const string own = "Y'aria Tester";
        var speech = QuestCapture.CapDialogue(QuestCapture.Redact(text, own, ["Someone Else"]));
#if XIVFORAYS_OWN
        var note = QuestNote.Prepare(text, own, ["Someone Else"]).Text;
        Assert.Equal(expected, note);
#else
        var note = speech;
#endif
        Assert.Equal(expected, speech);
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(new Observation { DialogueText = speech, NoteText = note }, ObservationJson.Options));
        foreach (var field in new[] { "dialogueText", "noteText" })
        {
            var sent = wire.RootElement.GetProperty(field).GetString()!;
            Assert.DoesNotContain("aria", sent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("tester", sent, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ANameInsideAnotherWordStaysAndTheLongestNameWins()
    {
        Assert.Equal("Arial, malaria", QuestCapture.Redact("Arial, malaria", "Aria Test", []));
        Assert.Equal("<other player>", QuestCapture.Redact("Aria Testa", "Aria Test", ["Aria Testa"]));
    }

    [Fact]
    public void EveryTextMakesTheSameTruePromise()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "XivForays.Plugin.sln")))
            folder = folder.Parent!;
        foreach (var file in new[] { "XivForays.Plugin/XivForays.Plugin.json", "README.md", "docs/WHAT_WE_COLLECT.md", "CHANGELOG.md" })
        {
            var text = File.ReadAllText(Path.Combine(folder.FullName, file));
            Assert.Contains("No player chat is sent; NPC speech is sent only when the game's own files hold the line.", text);
            Assert.DoesNotContain("No player names or chat", text);
        }
    }

#if XIVFORAYS_OWN
    [Fact]
    public void ATypedNameNobodyCanSeeStaysInANote() => // why only the maintainer's builds have the note command
        Assert.Equal("Ask Unseen Person", QuestNote.Prepare("Ask Unseen Person", "Aria Test", []).Text);
#endif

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
        Assert.Equal("[0,0,0]", wire.RootElement.GetProperty("noticeParams").GetRawText());
        Assert.Equal(6, wire.RootElement.GetProperty("questVariables").GetArrayLength());
        Assert.False(wire.RootElement.TryGetProperty("questId", out _));
        Assert.False(wire.RootElement.TryGetProperty("dialogueText", out _));
    }

    [Fact]
    public void ActiveQuestContextIsCappedAndHasNumericPairs()
    {
        var steps = Enumerable.Range(1, 40).Select(id => new QuestStep((uint)id, (byte)(id + 1)));
        var active = QuestCapture.ActiveQuests(steps);
        Assert.Equal(30, active.Length);
        Assert.Equal(new uint[] { 1, 2 }, active[0]);
        Assert.Equal(new uint[] { 30, 31 }, active[^1]);

        var record = new Observation { Kind = ObservationKind.QuestState, ActiveQuests = active, QuestId = 10, QuestSequence = 3, QuestChange = 2 };
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(record, ObservationJson.Options));
        Assert.Equal(30, wire.RootElement.GetProperty("activeQuests").GetArrayLength());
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
            (65545, 91, 49), (65546, 91, 60), (65547, 91, 450), (69565, 91, 213)
        ]);
        Assert.NotNull(ids);
        // 69565 is the holster quest: not a weapon's, but an item of the field needs it.
        Assert.Equal(new uint[] { 65537, 65538, 65539, 65540, 69565 }, ids.Order());
        Assert.Null(BozjaJournal.RelicQuests([]));
        Assert.Null(BozjaJournal.RelicQuests([(65537, 91, 101)]));
    }

    [Fact]
    public void RelicOnlyKeepsAcceptedStepsInSlotOrderAndDistinguishesUnknownFromEmpty()
    {
        var ids = new HashSet<uint> { 65537, 65538, 65539 };
        QuestStep[] steps = [new(65539, 3), new(65540, 7), new(65537, 1)];
        Assert.Equal(new[] { steps[0], steps[2] }, BozjaJournal.Filter(steps, ids));
        Assert.Empty(BozjaJournal.Filter([steps[1]], ids)!);
        Assert.Empty(BozjaJournal.Filter([], ids)!);
        Assert.Null(BozjaJournal.Filter(null, ids));
        Assert.Null(BozjaJournal.Filter(steps, null));
        Assert.Null(BozjaJournal.Filter([], null));
    }

    private static Observation KillIn(Func<QuestStep[]?> read) =>
        QuestCapture.WithBozjaJournal(new Observation { Kind = ObservationKind.Loot, TerritoryId = 920 }, read);

    private static QuestStep[]? RelicOnly(QuestStep[]? journal) =>
        BozjaJournal.Filter(journal, new HashSet<uint> { 69506, 69507 });

    [Fact]
    public void AcceptedButUntrackedRelicQuestIsDetected()
    {
        // 20 accepted quests; the relic quest sits in slot 17, far beyond anything the HUD tracks.
        var journal = Enumerable.Range(1, 20).Select(i => new QuestStep(i == 17 ? 69506u : (uint)(70000 + i), 1)).ToArray();
        Assert.Equal(new uint[] { 69506 }, KillIn(() => RelicOnly(journal)).ActiveRelicQuests);
    }

    [Fact]
    public void TwoOpenRelicQuestsGiveBothIds()
    {
        QuestStep[] journal = [new(69507, 2), new(70001, 1), new(69506, 3)];
        Assert.Equal(new uint[] { 69507, 69506 }, KillIn(() => RelicOnly(journal)).ActiveRelicQuests);
    }

    [Fact]
    public void NoRelicQuestGivesEmptyArray()
    {
        var record = KillIn(() => RelicOnly([new(70001, 1)]));
        Assert.NotNull(record.ActiveRelicQuests);
        Assert.Empty(record.ActiveRelicQuests!);
    }

    [Fact]
    public void UnreadableJournalLeavesFieldAbsent()
    {
        Assert.Null(KillIn(() => RelicOnly(null)).ActiveRelicQuests);
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(KillIn(() => null), ObservationJson.Options));
        Assert.False(wire.RootElement.TryGetProperty("activeRelicQuests", out _));
        using var ok = JsonDocument.Parse(JsonSerializer.Serialize(KillIn(() => []), ObservationJson.Options));
        Assert.Equal(0, ok.RootElement.GetProperty("activeRelicQuests").GetArrayLength());
    }

    [Theory]
    [InlineData(920, 1)]
    [InlineData(920, 2)]
    [InlineData(975, 1)]
    [InlineData(975, 2)]
    public void BozjaKillsKeepAllFilteredRelicIdsInSlotOrder(uint zone, byte by)
    {
        var kill = new Observation { TerritoryId = zone, Kind = ObservationKind.SelfDefeat, DefeatBy = by };
        var steps = Enumerable.Range(0, 12).Select(i => new QuestStep(0x10000u | (uint)(30 - i), (byte)i)).ToArray();
        var record = QuestCapture.WithBozjaJournal(kill, () => steps);
        Assert.Null(record.EncounterId);
        Assert.Equal(steps.Select(step => step.Id), record.ActiveRelicQuests);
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
        Assert.Same(kill, QuestCapture.WithBozjaJournal(kill, () => throw new InvalidOperationException()));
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

    [Fact]
    public void TheCutsceneNumberIsKeptAlsoWhenItComesAfterTheStart()
    {
        var tracker = new QuestCutsceneTracker();
        tracker.Observe(false, 100, null);
        Assert.Null(tracker.Observe(true, 200, null)!.Value.CutsceneId);
        Assert.Null(tracker.Observe(true, 300, null, 900));
        Assert.Null(tracker.Observe(true, 400, null, 901));
        Assert.Equal(900u, tracker.Observe(false, 500, null)!.Value.CutsceneId);
        Assert.Equal(902u, tracker.Observe(true, 600, null, 902)!.Value.CutsceneId);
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
