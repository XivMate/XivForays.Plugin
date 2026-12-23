using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Quest activity names only the four Eureka quests (job 1832R).</summary>
public class EurekaQuestsTests
{
    private const uint Eureka = 68614, Pagos = 68478;
    private static readonly uint[] Listed = [68614, 68478, 68148, 68149];

    // A full journal: 30 slots, Eureka in slot 5 and Pagos in the last one, 28 quests that must never leave.
    private static QuestStep[] FullJournal(byte sequence = 1, ulong variables = 0) => Enumerable.Range(0, 30).Select(i =>
        new QuestStep(i == 4 ? Eureka : i == 29 ? Pagos : 69800u + (uint)i, sequence, false, variables)).ToArray();

    /// <summary>What the server receives: queue the records that pass, batch them and return every number in the JSON.</summary>
    private static List<long> Sent(IEnumerable<Observation> records, out List<JsonElement> rows)
    {
        var batcher = new ObservationBatcher();
        foreach (var record in records)
            if (EurekaQuests.Keep(record) is { } kept)
                batcher.Enqueue(kept);
        rows = [];
        var numbers = new List<long>();
        while (batcher.Next() is { } batch)
        {
            var json = JsonSerializer.SerializeToElement(batch, ObservationJson.Options);
            rows.AddRange(json.GetProperty("observations").EnumerateArray());
            Collect(json, numbers);
            batcher.Complete(batch, UploadOutcome.Accepted, false);
        }
        return numbers;
    }

    private static void Collect(JsonElement value, List<long> into)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var property in value.EnumerateObject())
                Collect(property.Value, into);
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray())
                Collect(item, into);
        else if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
            into.Add(number);
    }

    private static void OnlyListedQuests(List<long> numbers) =>
        Assert.DoesNotContain(numbers, n => n is >= 65536 and < 80000 && !Listed.Contains((uint)n));

    [Fact]
    public void AFullJournalKeepsOnlyTheListedQuestsInSlotOrder()
    {
        var kept = EurekaQuests.Filter(FullJournal(3))!;
        Assert.Equal([Eureka, Pagos], kept.Select(step => step.Id));
        Assert.Equal(Listed.Order(), EurekaQuests.Ids.Order());
        Assert.Null(EurekaQuests.Filter(null));
        Assert.Empty(EurekaQuests.Filter(FullJournal()[5..29])!);
    }

    [Theory]
    [InlineData((byte)31)]
    [InlineData((byte)32)]
    [InlineData((byte)33)]
    [InlineData((byte)34)]
    [InlineData((byte)35)]
    public void AnUnfilteredJournalIsCutOnEveryQuestKindAndInEveryQuestZone(byte kind)
    {
        foreach (var zone in ForayZones.QuestZones)
        {
            var record = new Observation
            {
                Kind = (ObservationKind)kind, TerritoryId = zone, ActiveQuests = QuestCapture.ActiveQuests(FullJournal(2))
            };
            OnlyListedQuests(Sent([record], out var rows));
            Assert.Equal("[[68614,2],[68478,2]]", Assert.Single(rows).GetProperty("activeQuests").GetRawText());
        }
    }

    [Fact]
    public void AReplayedSessionWithThirtyQuestsNeverSendsAnotherQuest()
    {
        QuestStep[][] polls =
        [
            FullJournal(), FullJournal(2), FullJournal(2, 5), // every quest advances, then every quest's variables change
            FullJournal(2, 5)[..4], // 26 quests leave the journal as complete, both Eureka ones included
            FullJournal(1)
        ];
        // Once with the journal filtered when read, as the plugin does, and once with only the last check.
        foreach (var filtered in new[] { true, false })
        {
            var tracker = new QuestStateTracker();
            var records = new List<Observation>();
            foreach (var poll in polls)
            {
                var steps = filtered ? EurekaQuests.Filter(poll)! : poll;
                var context = new Observation { TerritoryId = 732, ActiveQuests = QuestCapture.ActiveQuests(steps) };
                tracker.Observe(steps, _ => true, (step, change) => records.Add(context with
                {
                    Kind = ObservationKind.QuestState, QuestId = step.Id, QuestSequence = step.Sequence,
                    QuestChange = (byte)change, QuestVariables = step.VariableBytes()
                }));
                // The same second: talk to a quest NPC, its cutscene, and the game's own quest lines.
                records.Add(context with { Kind = ObservationKind.NpcInteraction, ObjectId = 7, EventId = 69801, EventScene = 2 });
                records.Add(context with { Kind = ObservationKind.Cutscene, EventId = 69802, CutsceneState = 1 });
                records.AddRange(EurekaQuests.NoticeRows.Select(row =>
                    new Observation { Kind = ObservationKind.Notice, TerritoryId = 732, NoticeRow = row, NoticeParams = [69564, 0] }));
            }

            OnlyListedQuests(Sent(records, out var rows));
            var states = rows.Where(row => row.GetProperty("kind").GetInt32() == 34).ToArray();
            Assert.Equal(
                [(68614, 2), (68478, 2), (68614, 4), (68478, 4), (68614, 3), (68478, 3), (68614, 1), (68478, 1)],
                states.Select(row => (row.GetProperty("questId").GetInt32(), row.GetProperty("questChange").GetInt32())));
            // The conversation and the cutscene stay, without the event that named the quest.
            Assert.Equal(5, rows.Count(row => row.GetProperty("kind").GetInt32() == 32));
            Assert.Equal(5, rows.Count(row => row.GetProperty("kind").GetInt32() == 35));
            Assert.All(rows, row => Assert.False(row.TryGetProperty("eventId", out _) || row.TryGetProperty("eventScene", out _)));
            Assert.DoesNotContain(rows, row => row.GetProperty("kind").GetInt32() == 23);
        }
    }

    [Theory]
    [InlineData(68614u, true)] // a listed quest
    [InlineData(721344u, true)] // the Eureka zone stories: NPC talk events, not quests
    [InlineData(69893u, false)]
    [InlineData(65537u, false)]
    public void EventIdsOfOtherQuestsAreRemoved(uint id, bool stays)
    {
        var sent = EurekaQuests.Keep(new Observation { Kind = ObservationKind.NpcInteraction, EventId = id, EventScene = 1 })!;
        Assert.Equal(stays ? id : null, sent.EventId);
        Assert.Equal(stays ? (short)1 : null, sent.EventScene);

        var pose = new EnemyPose { EventId = id, BnpcId = 5 };
        var expected = stays ? id : (uint?)null;
        Assert.Equal(expected, EurekaQuests.Keep(new Observation { Pose = pose })!.Pose!.EventId);
        var change = EurekaQuests.Keep(new Observation { FormChange = new EnemyFormChange { Before = pose, After = pose } })!.FormChange!;
        Assert.Equal((expected, expected), (change.Before!.EventId, change.After.EventId));
        Assert.Equal(5u, change.After.BnpcId);
    }

    [Fact]
    public void QuestNoticeRowsStayOutOfTheNoticeNetAndProgressNoticesPass()
    {
        Assert.All(EurekaQuests.NoticeRows, row => Assert.False(new NoticeNet().Accept(row, [68614], 1_000)));
        var unlock = new Observation { Kind = ObservationKind.QuestState, QuestChange = 5, NoticeRow = 3781, NoticeParams = [0] };
        Assert.Same(unlock, EurekaQuests.Keep(unlock));
        var kill = new Observation { Kind = ObservationKind.SelfDefeat, TerritoryId = 920, ActiveRelicQuests = [69506] };
        Assert.Same(kill, EurekaQuests.Keep(kill));
        var note = new Observation { Kind = ObservationKind.QuestNote, NoteText = "Going to speak to the scholar", ActiveQuests = [] };
        Assert.Same(note, EurekaQuests.Keep(note));
    }
}
