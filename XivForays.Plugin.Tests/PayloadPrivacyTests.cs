using System.Numerics;
using System.Reflection;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public partial class PayloadPrivacyTests
{
    [Fact]
    public void DeathPacketHasOnlyNumericEvidenceAndTheVisitGuid()
    {
        var packet = DeathPackets.Create(Guid.Empty, 920, 1, 100, 2, 300, 4, ObjectCategory.Party,
            Vector3.Zero, new(3, 4, 0));
        AssertReviewed(packet);
        var wire = JsonSerializer.SerializeToElement(packet, ObservationJson.Options);
        Assert.Equal(36, wire.GetProperty("kind").GetInt32());
        Assert.Equal(5f, wire.GetProperty("deathDistance").GetSingle());
        Assert.Equal(2, wire.GetProperty("deathPacketDefeatBy").GetInt32());
        Assert.All(wire.EnumerateObject().Where(p => p.Name != "visitId"),
            property => Assert.Equal(JsonValueKind.Number, property.Value.ValueKind));
        Assert.Equal(Names("kind visitId territoryId mapId observedAtMs captureSession captureSeq captureTickUs " +
            "gameId pktSeq pktTickUs deathPacketDefeatBy deathDistance playerX playerY playerZ").Order(), Paths(wire).Order());
    }

    [Fact]
    public void NoticesRetainOnlyRecorderCoordinatesAndPartyCountsEvenWhenHeld()
    {
        foreach (var kind in new[] { ObservationKind.Loot, ObservationKind.SelfDefeat })
        {
            var original = Context with { Kind = kind };
            var snapshot = NoticeSnapshot.Apply(original, new(1, 2, 3),
                [new Vector3(1, 32, 3), new Vector3(1, 32.1f, 3), null, new Vector3(float.NaN, 2, 3)], true);
            var record = PacketStamp.AtEnqueue(snapshot, PacketPath.Off, PacketPathWhy.Gap);
            AssertReviewed(record);
            var wire = JsonSerializer.SerializeToElement(record, ObservationJson.Options);
            Assert.Equal(1f, wire.GetProperty("playerX").GetSingle());
            Assert.Equal(2f, wire.GetProperty("playerY").GetSingle());
            Assert.Equal(3f, wire.GetProperty("playerZ").GetSingle());
            Assert.Equal(5, wire.GetProperty("partyTotal").GetInt32());
            Assert.Equal(1, wire.GetProperty("partyWithin30").GetInt32());
            Assert.False(wire.TryGetProperty("x", out _));
            var solo = NoticeSnapshot.Apply(original, Vector3.Zero, [], true);
            Assert.Equal((byte)1, solo.PartyTotal);
            Assert.Equal((byte)0, solo.PartyWithin30);
            var unknown = NoticeSnapshot.Apply(original, Vector3.Zero, [], false);
            Assert.Null(unknown.PartyTotal);
            Assert.Null(unknown.PartyWithin30);
            var invalid = NoticeSnapshot.Apply(original, new(float.PositiveInfinity, 2, 3), [], true);
            Assert.Null(invalid.PlayerX);
            Assert.Null(invalid.PartyWithin30);
            AssertReviewed(invalid);
        }
    }

    [Fact]
    public void ADefeatSaysJobLevelAndDistanceOfEachMemberAndNothingElse()
    {
        Vector3?[] others = [null, new Vector3(0, 30.2f, 0), new Vector3(4, 0, 0)];
        (int, int)[] who = [(24, 40), (19, 41), (19, 41)];
        var defeat = NoticeSnapshot.Apply(Context with { Kind = ObservationKind.SelfDefeat }, Vector3.Zero, others, true, who);
        Assert.Equal(new int?[][] { [19, 41, 4], [19, 41, 31], [24, 40, null] }, defeat.PartyNear);
        Assert.Equal((byte)1, defeat.PartyWithin30);
        AssertReviewed(PacketStamp.AtEnqueue(defeat, PacketPath.Off, PacketPathWhy.Gap));
        Assert.Null(NoticeSnapshot.Apply(Context with { Kind = ObservationKind.Loot }, Vector3.Zero, others, true, who).PartyNear);
        Assert.Null(NoticeSnapshot.Apply(Context with { Kind = ObservationKind.SelfDefeat }, Vector3.Zero, others, false, who).PartyNear);
        Assert.Null(NoticeSnapshot.Apply(Context with { Kind = ObservationKind.SelfDefeat }, Vector3.Zero, [], true).PartyNear);
        Assert.Equal(40, ContextRules.PayLevel(ForayZones.EurekaPagos, [24, 70, 4, 45, 40, 1]));
        Assert.Equal(25, ContextRules.PayLevel(ForayZones.Zadnor, [21, 80, 1, 25, 0, 0]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void PartyTotalIncludesSelfAndUnloadedMembersButNearCountExcludesBoth(byte size)
    {
        foreach (var kind in new[] { ObservationKind.Loot, ObservationKind.SelfDefeat })
        {
            var snapshot = NoticeSnapshot.Apply(Context with { Kind = kind }, Vector3.Zero,
                new Vector3?[size - 1], true);
            Assert.Equal(size, snapshot.PartyTotal);
            Assert.Equal(size, snapshot.PartySize);
            Assert.Equal((byte)0, snapshot.PartyWithin30);
        }
    }

    [Fact]
    public void BozjaPickupOmitsUnrelatedQuestsAndUnknownJournal()
    {
        var pickup = new Observation { TerritoryId = 975, Kind = ObservationKind.Loot };
        QuestStep[] steps = [new(65537, 2), new(65538, 3)];
        JsonElement Wire(IReadOnlySet<uint>? ids) => JsonSerializer.SerializeToElement(
            QuestCapture.WithBozjaJournal(pickup, () => BozjaJournal.Filter(steps, ids)), ObservationJson.Options);

        Assert.Equal("[65538]", Wire(new HashSet<uint> { 65538 }).GetProperty("activeRelicQuests").GetRawText());
        Assert.Equal(0, Wire(new HashSet<uint> { 65539 }).GetProperty("activeRelicQuests").GetArrayLength());
        Assert.False(Wire(null).TryGetProperty("activeRelicQuests", out _));
    }

    [Fact]
    public void BozjaKillAndPickupSendOnlyOpenRelicQuestIdsWithoutSteps()
    {
        QuestStep[] journal = [new(70001, 1), new(69507, 2), new(70002, 3), new(69506, 4), new(70003, 5)];
        var relicQuests = new HashSet<uint> { 69506, 69507 };
        var kill = new Observation { TerritoryId = 920, Kind = ObservationKind.SelfDefeat, DefeatBy = 1 };
        var pickup = new Observation { TerritoryId = 975, Kind = ObservationKind.Loot };

        foreach (var record in new[] { kill, pickup })
        {
            var stamped = QuestCapture.WithBozjaJournal(record, () => BozjaJournal.Filter(journal, relicQuests));
            var json = JsonSerializer.Serialize(stamped, ObservationJson.Options);
            using var wire = JsonDocument.Parse(json);
            Assert.False(wire.RootElement.TryGetProperty("journalQuests", out _));
            Assert.Equal("[69507,69506]", wire.RootElement.GetProperty("activeRelicQuests").GetRawText());
            foreach (var step in journal)
                Assert.DoesNotContain($"[{step.Id},{step.Sequence}]", json);
            Assert.DoesNotContain("70001", json);
            Assert.DoesNotContain("70002", json);
            Assert.DoesNotContain("70003", json);
        }
    }

    [Fact]
    public void BozjaJournalSendsOnlyIdsAndDistinguishesEmptyFromUnreadable()
    {
        var kill = new Observation { TerritoryId = 920, Kind = ObservationKind.SelfDefeat, DefeatBy = 2 };
        JsonElement Wire(QuestStep[]? steps) => JsonSerializer.SerializeToElement(
            QuestCapture.WithBozjaJournal(kill, () => steps), ObservationJson.Options);

        Assert.False(Wire(null).TryGetProperty("activeRelicQuests", out _));
        Assert.Equal(0, Wire([]).GetProperty("activeRelicQuests").GetArrayLength());
        var read = Wire([new QuestStep(65537, 2, true, 1234)]);
        Assert.Equal("[65537]", read.GetProperty("activeRelicQuests").GetRawText());
        Assert.False(read.TryGetProperty("questVariables", out _));
    }

    [Fact]
    public void DamageUploadsContainOnlySideTotalsAndNumericStatusWithoutRuntimeIdentity()
    {
        var accumulator = new DamageAccumulator();
        var side = DamageAccumulator.Classify(987654321, 0, true, 1, new uint[] { 987654321 });
        accumulator.Hit(123456789, side, 73, 100, true, 876543219, 765432198, 654321987);
        var original = new Observation { Kind = ObservationKind.SelfDefeat };
        var stamped = DamageRecords.Apply(original, accumulator.Find(123456789), 0);
        AssertReviewed(stamped);
        var json = JsonSerializer.Serialize(stamped, ObservationJson.Options);
        using var wire = JsonDocument.Parse(json);
        using var baseline = JsonDocument.Parse(JsonSerializer.Serialize(original, ObservationJson.Options));
        var added = wire.RootElement.EnumerateObject().Select(p => p.Name)
            .Except(baseline.RootElement.EnumerateObject().Select(p => p.Name)).Order().ToArray();
        Assert.Equal(new[] { "dmgCoverage", "dmgMaxHp", "dmgOther", "dmgOwn", "dmgParty", "dmgPath", "dmgPathWhy",
            "dmgUnknown", "firstTouch", "outsiderActions", "outsiderTouched" }.Order(), added);
        foreach (var name in added)
            Assert.Equal(name == "outsiderTouched" ? JsonValueKind.False : JsonValueKind.Number,
                wire.RootElement.GetProperty(name).ValueKind);
        foreach (var identity in new[] { "987654321", "123456789", "876543219", "765432198", "654321987" })
            Assert.DoesNotContain(identity, json);
        Assert.Equal(typeof(int?), typeof(Observation).GetProperty(nameof(Observation.DmgParty))!.PropertyType);
        Assert.Equal(73, wire.RootElement.GetProperty("dmgParty").GetInt32());
    }

    [Fact]
    public void PacketWindowIngredientsSerializeOnlyNumericTicksAndCaptureKeys()
    {
        var record = new Observation { PktTickUs = 150, PktCandidateTicksUs = [100, 120], PktFateSeqs = [3, 4],
            PktFateTicksUs = [130, 140], PktFateCategories = [2353, 2357], PktFateIds = [71, 72], PktFateStates = [5, 7],
            PacketFallback = new PacketFallback(Gain: new Observation { GainAmount = 99 }) };
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(record, ObservationJson.Options));
        Assert.Equal(150, wire.RootElement.GetProperty("pktTickUs").GetInt64());
        Assert.Equal(new long[] { 100, 120 }, wire.RootElement.GetProperty("pktCandidateTicksUs").EnumerateArray()
            .Select(v => { Assert.Equal(JsonValueKind.Number, v.ValueKind); return v.GetInt64(); }));
        Assert.Equal(new long[] { 3, 4 }, wire.RootElement.GetProperty("pktFateSeqs").EnumerateArray()
            .Select(v => { Assert.Equal(JsonValueKind.Number, v.ValueKind); return v.GetInt64(); }));
        foreach (var (name, values) in new (string, long[])[]
                 { ("pktFateTicksUs", [130, 140]), ("pktFateCategories", [2353, 2357]),
                     ("pktFateIds", [71, 72]), ("pktFateStates", [5, 7]) })
            Assert.Equal(values, wire.RootElement.GetProperty(name).EnumerateArray()
                .Select(v => { Assert.Equal(JsonValueKind.Number, v.ValueKind); return v.GetInt64(); }));
        Assert.False(wire.RootElement.TryGetProperty("packetFallback", out _));
        using var empty = JsonDocument.Parse(JsonSerializer.Serialize(new Observation(), ObservationJson.Options));
        Assert.False(empty.RootElement.TryGetProperty("pktTickUs", out _));
        Assert.False(empty.RootElement.TryGetProperty("pktCandidateTicksUs", out _));
        Assert.False(empty.RootElement.TryGetProperty("pktFateSeqs", out _));
        foreach (var name in new[] { "pktFateTicksUs", "pktFateCategories", "pktFateIds", "pktFateStates" })
            Assert.False(empty.RootElement.TryGetProperty(name, out _));
    }

    [Fact]
    public void StampedFateIngredientsExcludeRuntimeIdentities()
    {
        var ledger = new PacketLedger();
        ledger.Add(1, 100, 123456789, 6, 987654321, 0, 0, 0, 0, 0);
        ledger.Add(2, 120, 876543219, 2353, 71, 5, 0, 0, 0, 0);
        ledger.Add(long.MaxValue, 130, 0, 109, 0x80040001, 0x80000010, 10, 100, 10, 0);
        var record = PacketStamp.ForNotice(new Observation(), ledger.PairExp(10, 140), ledger.PathState,
            ledger.Why, ledger, ledger.Entries.Single(e => e.Seq == long.MaxValue));
        var json = JsonSerializer.Serialize(record, ObservationJson.Options);
        Assert.DoesNotContain("123456789", json);
        Assert.DoesNotContain("987654321", json);
        Assert.DoesNotContain("876543219", json);
        Assert.Equal(new long[] { 120 }, record.PktFateTicksUs);
        Assert.Equal(new ushort[] { 2353 }, record.PktFateCategories);
        Assert.Equal(new uint[] { 71 }, record.PktFateIds);
        Assert.Equal(new uint[] { 5 }, record.PktFateStates);
        Assert.Equal(typeof(long[]), typeof(Observation).GetProperty(nameof(Observation.PktFateTicksUs))!.PropertyType);
        Assert.Equal(typeof(ushort[]), typeof(Observation).GetProperty(nameof(Observation.PktFateCategories))!.PropertyType);
        Assert.Equal(typeof(uint[]), typeof(Observation).GetProperty(nameof(Observation.PktFateIds))!.PropertyType);
        Assert.Equal(typeof(uint[]), typeof(Observation).GetProperty(nameof(Observation.PktFateStates))!.PropertyType);
    }

    [Fact]
    public void PacketFieldsCannotExposeRuntimeIdentitiesAndContainOnlyNumbersOrFlags()
    {
        var properties = typeof(Observation).GetProperties(BindingFlags.Instance | BindingFlags.Public);
        Assert.DoesNotContain(properties, p => p.Name.Contains("Entity", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains("ActorId", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains("ObjectId", StringComparison.OrdinalIgnoreCase) && p.Name != nameof(Observation.ObjectId));
        foreach (var property in properties.Where(p => p.Name.StartsWith("Pkt") || p.Name.StartsWith("PacketPath")))
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (type.IsArray) type = type.GetElementType()!;
            Assert.Contains(type, new[] { typeof(long), typeof(uint), typeof(int), typeof(ushort), typeof(byte), typeof(bool), typeof(double) });
        }
    }

    [Theory]
    [InlineData(9, 0)]
    [InlineData(13, 1)]
    public void FieldPartyEvidenceAddsOnlyTwoNumbers(int kind, byte flag)
    {
        var bare = new Observation { TerritoryId = 920, Kind = (ObservationKind)kind };
        var record = bare with { PartyTotal = 1, KillerInParty = flag };
        AssertReviewed(record);
        var wire = JsonSerializer.SerializeToElement(record, ObservationJson.Options);
        var original = JsonSerializer.SerializeToElement(bare, ObservationJson.Options);
        Assert.Equal(new[] { "killerInParty", "partyTotal" }, Paths(wire).Except(Paths(original)).Order());
        Assert.Equal((byte)1, wire.GetProperty("partyTotal").GetByte());
        Assert.Equal(flag, wire.GetProperty("killerInParty").GetByte());
#if XIVFORAYS_DEV
        var line = ObserverLine.Record(new ObserverEvent(1, 2, 3, 4), kind, details: record);
        Assert.Contains($" killerInParty={flag}", line);
#endif
    }

    private static readonly string[] PersonalFragments =
        ["name", "sender", "chat", "message", "text", "content", "account", "character", "world", "party", "retainer", "key", "ip"];

    private static Observation Context => new()
    {
        ObservedAtMs = 1793940205000,
        VisitId = Guid.Parse("4463f91b-5bd4-4d59-8830-261375699a11"),
        TerritoryId = 827,
        MapId = 520,
        WeatherId = 3,
        ShownWeatherId = 2,
        PlayerElementalLevel = 60,
        PlayerEffectiveElementalLevel = 60,
        PlayerElementalSynced = false
    };

    // Game data ids whose names contain a personal fragment but are not personal: a BNpcName row and a nameplate icon.
    // currentworldid: the local player's OWN current world (kind 19, instance matching); no other player's world is sent.
    private static readonly string[] AllowedNames = ["chainnumber", "nameid", "nameplateiconid", "currentworldid",
        "characternumber", "characternumbering"]; // 1, 2, 3 on this PC and a random number (Core/CharacterNumbers.cs).

    [Theory]
    [InlineData(typeof(Observation))]
    [InlineData(typeof(ObservationBatch))]
    [InlineData(typeof(EnemyPose))]
    [InlineData(typeof(EnemyFormChange))]
    [InlineData(typeof(EnemyIdleTrack))]
    [InlineData(typeof(EnemyAggro))]
    [InlineData(typeof(AggroPlayer))]
    [InlineData(typeof(AggroLink))]
    [InlineData(typeof(EnemyRespawn))]
    [InlineData(typeof(EnemyArrival))]
    [InlineData(typeof(PlayerContext))]
    [InlineData(typeof(EurekaContext))]
    [InlineData(typeof(OccultContext))]
    public void UploadTypesHaveOnlyApprovedFields(Type type) => AssertOnlyApprovedFields(type, new HashSet<Type>());

    [Theory]
    [InlineData(nameof(Observation.CaptureSession), "captureSession", 71L)]
    [InlineData(nameof(Observation.CaptureSeq), "captureSeq", 81L)]
    [InlineData(nameof(Observation.CaptureTickUs), "captureTickUs", 91L)]
    public void CaptureKeysAreNullableLongsAndSerializeOnlyAsNumbers(string property, string wireName, long value)
    {
        Assert.Equal(typeof(long?), typeof(Observation).GetProperty(property)!.PropertyType);
        var record = Context with { CaptureSession = 71, CaptureSeq = 81, CaptureTickUs = 91 };
        using var wire = JsonDocument.Parse(JsonSerializer.Serialize(record, ObservationJson.Options));
        Assert.Equal(JsonValueKind.Number, wire.RootElement.GetProperty(wireName).ValueKind);
        Assert.Equal(value, wire.RootElement.GetProperty(wireName).GetInt64());
        using var original = JsonDocument.Parse(JsonSerializer.Serialize(Context, ObservationJson.Options));
        Assert.Equal(new[] { "captureSeq", "captureSession", "captureTickUs" }, wire.RootElement.EnumerateObject()
            .Select(p => p.Name).Except(original.RootElement.EnumerateObject().Select(p => p.Name)).Order());
    }

    // Walks the upload type and every nested record: only numbers, bools, enums, Guids (random track/visit ids) and
    // arrays of those or of nested upload records. Reviewed strings are notes, dialogue and the fixed link rule version.
    private static void AssertOnlyApprovedFields(Type type, HashSet<Type> seen)
    {
        if (!seen.Add(type))
            return;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var t = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            while (t.IsArray)
                t = t.GetElementType()!;
            if (type == typeof(Observation) && property.Name is nameof(Observation.PartyNear))
            {
                Assert.Equal(typeof(int?[][]), property.PropertyType); // Job, level and distance of each member, no identity.
                continue;
            }
            if (type == typeof(Observation) && property.Name is nameof(Observation.PartyDamage))
            {
                Assert.Equal(typeof(int[][]), property.PropertyType); // Job, level and damage of each member, no identity.
                continue;
            }
            if (type == typeof(Observation) &&
                property.Name is nameof(Observation.DialogueSpeaker) or nameof(Observation.DialogueText) or nameof(Observation.NoteText)
                    or nameof(Observation.LinkRule))
            {
                Assert.Equal(typeof(string), t);
                continue;
            }
            Assert.NotEqual(typeof(string), t);
            Assert.NotEqual(typeof(char), t);
            Assert.NotEqual(typeof(object), t);
            var nested = t.Namespace == typeof(Observation).Namespace && t.IsClass;
            Assert.True(t.IsPrimitive || t.IsEnum || t == typeof(Guid) || nested,
                $"{type.Name}.{property.Name} has unexpected type {t.Name}");
            if (nested)
                AssertOnlyApprovedFields(t, seen);

            var name = property.Name.ToLowerInvariant();
            if (type == typeof(Observation) && property.Name is nameof(Observation.PartyTotal) or nameof(Observation.PartyWithin30) or nameof(Observation.KillerInParty))
            {
                Assert.Equal(typeof(byte?), property.PropertyType);
                continue;
            }
            if (type == typeof(Observation) && property.Name is nameof(Observation.DmgParty) or nameof(Observation.PartyFarthest))
            {
                Assert.Equal(typeof(int?), property.PropertyType); // One party-side total or distance, never member identities or arrays.
                continue;
            }
            if (type == typeof(Observation) && property.Name == nameof(Observation.PartyKey))
            {
                Assert.Equal(typeof(long?), property.PropertyType); // One daily number for the own party, never one per member.
                continue;
            }
            if (type == typeof(Observation) && name == "objectid")
            {
                Assert.Equal(typeof(ulong), t);
                continue; // Treasures and NPC or event objects use this field. Player targets have only a category.
            }
            if (AllowedNames.Contains(name))
                continue;
            Assert.DoesNotContain(PersonalFragments, fragment => name == fragment || (fragment.Length > 2 && name.Contains(fragment)));
            Assert.False(name.Contains("objectid") || name.Contains("entityid") || name.Contains("contentid") ||
                         name.Contains("taggerid") || name.Contains("ownerid") || name.Contains("sourceid") ||
                         name.Contains("targetid"), $"{type.Name}.{property.Name} looks like a game object id");
        }
    }

    [Fact]
    public void HeartbeatCarriesOnlyOwnPositionAndContext()
    {
        var heartbeat = Heartbeat.Create(Context, new Vector3(1.5f, 2.5f, -3.5f));
        AssertReviewed(heartbeat);
        var json = JsonSerializer.Serialize(heartbeat, ObservationJson.Options);
        using var document = JsonDocument.Parse(json);
        var keys = document.RootElement.EnumerateObject().Select(p => p.Name).Order().ToArray();

        string[] allowed =
        [
            "kind", "mapId", "observedAtMs", "playerEffectiveElementalLevel", "playerElementalLevel",
            "playerElementalSynced", "shownWeatherId", "territoryId", "visitId", "weatherId", "x", "y", "z"
        ];
        Assert.Equal(allowed.Order(), keys);
        Assert.Equal(14, document.RootElement.GetProperty("kind").GetInt32());
        Assert.Equal(1.5f, document.RootElement.GetProperty("x").GetSingle());
    }

    [Fact]
    public void HeartbeatDropsEnemyFieldsEvenIfTheContextHadThem()
    {
        var context = Context with { GameId = 123, EnemyTrackId = Guid.NewGuid(), ModelCharaId = 9, Quantity = 4 };
        var heartbeat = Heartbeat.Create(context, Vector3.Zero);
        Assert.Null(heartbeat.GameId);
        Assert.Null(heartbeat.EnemyTrackId);
        Assert.Null(heartbeat.ModelCharaId);
        Assert.Null(heartbeat.Quantity);
    }

    [Fact]
    public void HeartbeatIsDueEveryThirtySeconds()
    {
        Assert.Equal(30_000, Heartbeat.IntervalMs);
        Assert.True(Heartbeat.IsDue(100, 0));
        Assert.False(Heartbeat.IsDue(10_000 + 29_999, 10_000));
        Assert.True(Heartbeat.IsDue(40_000, 10_000));
    }

    [Fact]
    public void StreamRatesAreTheLowLoadOnes()
    {
        Assert.Equal(30_000, StreamRates.EnemyPeriodicSampleMs);
        Assert.Equal(15_000, StreamRates.LegacySnapshotMs);
        Assert.False(StreamRates.MovedEnough(10, 0, 10));
        Assert.True(StreamRates.MovedEnough(15, 0, 0));
    }

    [Fact]
    public void EnemyRecordsSerializeModelFields()
    {
        var enemy = Context with { Kind = ObservationKind.EnemyAppeared, GameId = 7777, ModelCharaId = 4321, ModelScale = 1.25f };
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(enemy, ObservationJson.Options));
        Assert.Equal(4321, document.RootElement.GetProperty("modelCharaId").GetInt32());
        Assert.Equal(1.25f, document.RootElement.GetProperty("modelScale").GetSingle());
        Assert.False(document.RootElement.TryGetProperty("x", out _));
    }

    // The extra records of revision 91: beyond what every record carries, only these, and none of them about another player.
    [Theory]
    [InlineData(39, "gameId actionId actionType castMs")]
    [InlineData(40, "gameId statusId")]
    [InlineData(41, "gameId enemyTrackId layoutId x y z homePosition[] homeDistance pullDistance chaseMs")]
    [InlineData(42, "chestPlace")]
    [InlineData(43, "gameId enemyKnowledgeLevel")]
    [InlineData(44, "gameId actionId useSequence useResult useDamage useEffects[] enemyCombatLevel enemyElementalLevel enemyKnowledgeLevel " +
        "enemyHp enemyMaxHp x y z enemyRotation playerX playerY playerZ playerRotation essenceStatusId essenceParam")]
    [InlineData(45, "gameId actionId useSequence useEnd useEndMs useHpNext useHpNextMs")]
    public void ExtraRecordsNameAndNumberNoOtherPlayer(int kind, string own)
    {
        var shared = Names(Basis + Zone);
        Assert.Equal(Names(own).Order(), Names(Reviewed((ObservationKind)kind)).Except(shared).Order());
        Assert.DoesNotContain(shared, field => field.StartsWith("party") || field.StartsWith("target") || field.Contains("name", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void KindNumbersMatchTheIngestContract()
    {
        Assert.Equal(12, (int)ObservationKind.CriticalEncounter);
        Assert.Equal(13, (int)ObservationKind.SelfDefeat);
        Assert.Equal(14, (int)ObservationKind.RecordingActive);
        Assert.Equal(15, (int)ObservationKind.EnemySpawnPose);
        Assert.Equal(16, (int)ObservationKind.EnemyFormChange);
        Assert.Equal(17, (int)ObservationKind.EnemyIdleTrack);
        Assert.Equal(18, (int)ObservationKind.EnemyAggro);
        Assert.Equal(19, (int)ObservationKind.PlayerContext);
        Assert.Equal(20, (int)ObservationKind.KettleLight);
        Assert.Equal(21, (int)ObservationKind.Portal);
        Assert.Equal(22, (int)ObservationKind.LightGain);
        Assert.Equal(23, (int)ObservationKind.Notice);
        Assert.Equal(24, (int)ObservationKind.FateReward);
        Assert.Equal(25, (int)ObservationKind.ElementalExp);
        Assert.Equal(26, (int)ObservationKind.ContainerOpened);
        Assert.Equal(27, (int)ObservationKind.FieldMark);
        Assert.Equal(28, (int)ObservationKind.Death);
        Assert.Equal(29, (int)ObservationKind.BunnyCoffer);
        Assert.Equal(30, (int)ObservationKind.CarrotHint);
        Assert.Equal(31, (int)ObservationKind.QuestNote);
        Assert.Equal(32, (int)ObservationKind.NpcInteraction);
        Assert.Equal(33, (int)ObservationKind.Dialogue);
        Assert.Equal(34, (int)ObservationKind.QuestState);
        Assert.Equal(35, (int)ObservationKind.Cutscene);
        Assert.Equal(36, (int)ObservationKind.DeathPacket);
        Assert.Equal(37, (int)ObservationKind.GameFact);
        Assert.Equal(38, (int)ObservationKind.Appraisal);
        Assert.Equal(39, (int)ObservationKind.EnemyCast);
        Assert.Equal(40, (int)ObservationKind.EnemyEffect);
        Assert.Equal(41, (int)ObservationKind.EnemyLetGo);
        Assert.Equal(42, (int)ObservationKind.ChestPlaceEmpty);
        Assert.Equal(43, (int)ObservationKind.LibraNothing);
        Assert.Equal(44, (int)ObservationKind.OwnUse);
        Assert.Equal(45, (int)ObservationKind.OwnUseEnd);
        Assert.Equal(Enumerable.Range(1, 45), Enum.GetValues<ObservationKind>().Select(k => (int)k));
    }
}
