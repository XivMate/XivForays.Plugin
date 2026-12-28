using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public partial class PayloadPrivacyTests
{
    // Wire names, including array depth. Keep this independent of model reflection.
    private const string Basis = "kind observedAtMs visitId territoryId mapId captureSession captureSeq captureTickUs " +
        "packetPath packetPathWhy playerElementalLevel playerEffectiveElementalLevel playerElementalSynced ";
    private const string Zone = "weatherId shownWeatherId playerKnowledgeLevel playerEffectiveKnowledgeLevel playerResistanceRank ";
    private const string Quest = "playerX playerY playerZ activeQuests[][] ";
    private const string Target = "targetKind objectId gameId x y z ";
    private const string Model = "gameId enemyTrackId layoutId x y z isMutated isAdapted modelCharaId modelScale ";
    private const string DevEnemy = "weakness ";
    private const string Enemy = Model + "enemyCombatLevel enemyElementalLevel enemyKnowledgeLevel elementId isInCombat fateId homePosition[] " + DevEnemy;
    private const string FateFields = "gameId x y z radius startedAt state progress ";
    private const string Packet = "pktSeq pktTickUs pktVerdict pktOwnerSeq pktOrderDeathSeq pktCandidates[] pktCandidateTicksUs[] " +
        "pktFateSeqs[] pktFateTicksUs[] pktFateCategories[] pktFateIds[] pktFateStates[] pktBalance pktAmbiguous pktChainNumber pktChainSecondsX100 " +
        "hitProof dmgOwn dmgParty dmgOther dmgUnknown dmgMaxHp outsiderTouched firstTouch outsiderActions dmgCoverage dmgPath dmgPathWhy ";
    private const string Notice = "noticeRow noticeOrdinal chainNumber chainAgeMs ";
    private const string Recorder = "playerX playerY playerZ partyWithin30 partyTotal partyFarthest serverOffsetMs partyKey ";
    private const string Burst = "burstLevelChanged burstUnsynced burstOwnKo burstIncompleteRoster burstIncompleteWindow ";
    private const string Link = "defeatBy defeatTrackId defeatAgeMs expLinkMethod expLinkCandidates expLinkCandidateOrdinals[] " +
        "expLinkProposedOrdinal " + Burst;
    private const string Kettle = "pktKettleYield pktKettleBar pktKettleA5 pktKettleBaseYield pktKettleBaseBar pktAmountKind pktAmountWhy " +
        "gameId isMutated isAdapted form defeatBy defeatTrackId fateRewardId enemyCombatLevel enemyElementalLevel enemyKnowledgeLevel ";
    private const string Pose = "poseVersion captureRevision bnpcId nameId form layoutId firstSeenMs presentAtStart seenSpawning " +
        "playerDistance collisionLoaded tiltTrusted retake poseIndex firstSeenPosition[] homeDistance firstSeenHomeDistance firstSeenMoved " +
        "seenForMs hitboxRadius position[] rotation scale drawPosition[] drawRotation[] drawScale[] skeletonPosition[] skeletonRotation[] " +
        "skeletonPitch skeletonYaw skeletonRoll skeletonTilt modelCharaId skeleton[] customizeHash equipment[] mainHand[] offHand[] " +
        "attached[][] baseTimeline baseOverride mode modeParam overallSpeed timelines[][] animTime[] inCombat moving readAgeMs " +
        "homePosition[] homeRotation fateId eventId gimmickId battalion relationFlags flags statusFlags actorControlFlags eventState " +
        "targetable namePlateIconId icon renderFlags visibility movementState transformationId hp maxHp claim claimType statuses[][]";
    private const string Situation = "situationVersion captureRevision reason changed eorzeaTime frameworkUtc instanceStartTs directorRowId " +
        "publicInstanceId zoneServerId classJobId level syncedLevel levelSynced hpPct mpPct dead mounted inCombat bozja[] chain[] " +
        "lastChainNumber lastChainAtMs groupSize alliance group[][] statuses[][] eureka.maxElementalLevel eureka.experience " +
        "eureka.experienceNeeded eureka.board[] eureka.magicite eureka.magiaAether eureka.magiaAetherCharge occult.knowledge " +
        "occult.knowledgeNeeded occult.knowledgeLevelSync occult.supportJob occult.supportJobLevels[] occult.silver occult.gold";

    private static string Under(string prefix, string fields) =>
        string.Join(" ", fields.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(f => prefix + "." + f)) + " ";

    private static string Reviewed(ObservationKind kind) =>
        Basis + (QuestCapture.IsQuestKind(kind) ? Quest : Zone) + (kind switch
        {
            ObservationKind.EnemyAppeared => Enemy + "seenSpawning presentAtStart firstSeenDistance " +
                Under("arrival", "appeared inViewBefore gone sinceDeathMs") + " " +
                Under("respawn", "poseVersion captureRevision previousTrackId diedAtMs intervalMs matchedBy anchorDistance sameForm maxPlayerDistance"),
            ObservationKind.EnemySample or ObservationKind.EnemyDisappeared => Enemy,
            ObservationKind.EnemyDied => Enemy + "claim claimType lastTargetCategory chainNumber chainAgeMs",
            ObservationKind.FateStarted or ObservationKind.FateUpdated or ObservationKind.FateDisappeared => FateFields,
            ObservationKind.FateEnded => FateFields + "outcome outcomeInferred durationSeconds",
            ObservationKind.Loot => Recorder + Notice + Link + Packet + "gameId objectId quantity activeRelicQuests[] lootKillChainNumber lootChainTierCrossed " +
                "pktGapMs fateRewardId fateRewardCandidateId lootSource encounterId encounterNumber encounterGapUs mettleGain expAtCap mettleBuffs[][] linkRule linkTable linkKind killerInParty killerFromNotice cofferProof cofferCandidates[] dropAnswer dropMixed challengeLogEntry fightPlaceId fightEndAgeMs bundleStartSeq frontSeq frontCategory frontAgeUs purseFull[]",
            ObservationKind.Chain => Notice + Link + Packet + "chainEvent chainEndCause chainSecondsLeft gameId",
            ObservationKind.Treasure => "gameId objectId treasureKind treasureGrade x y z",
            ObservationKind.CriticalEncounter => FateFields + "secondsLeft joinedEncounter activeRelicQuests[]",
            ObservationKind.SelfDefeat => Recorder + Enemy + Notice + Burst + Packet + "stateConfidence stateAgeMs form enemyMatch enemyCandidates defeatBy " +
                "noticeDefeatBy deathPacketDefeatBy activeRelicQuests[] encounterId syncWindow killerInParty partyNear[][] partyDamage[][]",
            ObservationKind.RecordingActive => "x y z gameVersion lootListening lootSilent defeatSilent captureRevision bozjaLootRows zoneServerId deathPackets awards[] gains[] appraisals[] sinceHeartbeatMs partyKey partyTotal serverOffsetMs recordsLost[] listAsOfMs listNone characterNumber characterNumbering",
            ObservationKind.EnemySpawnPose => Model + "fateId " + Under("pose", Pose),
            ObservationKind.EnemyFormChange => Model + "beforeTrackId " +
                Under("formChange", "poseVersion captureRevision changed beforeAgeMs changeMs drawHeightDelta drawOffsetDelta afterSettled") +
                Under("formChange.before", Pose) + Under("formChange.after", Pose),
            ObservationKind.EnemyIdleTrack => "gameId enemyTrackId layoutId x y z " +
                Under("idle", "poseVersion captureRevision startMs stepMs samples[][] timelines[][] endReason"),
            ObservationKind.EnemyAggro => Model + "fateId isInCombat " +
                Under("aggro", "poseVersion captureRevision targetCategory distanceToPlayer enemyFacingToPlayerDeg playerFacingToEnemyDeg " +
                    "dy enemyHomeDistance enemyMovedSinceSettledY enemyCast[] enemyStatuses[][] enemyStatusFlags enemyHp enemyMaxHp") +
                Under("aggro.player", "moving speed sprinting mounted inCombatAlready casting[] hpPct mpPct stealth") +
                Under("aggro.linked[]", "bnpcId enemyTrackId dtMs distance targetCategory"),
            ObservationKind.PlayerContext => Under("situation", Situation + " currentWorldId"),
            ObservationKind.KettleLight => Notice + Packet + Kettle + "fateId groupSize lightYieldBefore " +
                "lightBarBefore lightYieldAfter lightBarAfter lightDelta lightCap lightTier lightFull forgeEmptied lightSource lightLink " +
                "lightCandidates lightCandidateTracks[] lightLinkAgeMs lightFateCredit",
            ObservationKind.Portal => "gameId objectTrackId portalColour state x y z visibleMs",
            ObservationKind.LightGain => Notice + Packet + Kettle + Under("situation", Situation) +
                "noticeParams[] gainType gainSource gainFateRank gainFateGapMs gainAmount gainAtLeast gainKillGapMs gainYieldBefore gainBarBefore " +
                "gainYieldAfter gainBarAfter gainElementalLevelBefore gainEffectiveLevelBefore gainSyncedBefore gainExperienceBefore " +
                "gainExperienceNeededBefore gainElementalLevelAfter gainEffectiveLevelAfter gainSyncedAfter gainExperienceAfter gainExperienceNeededAfter",
            ObservationKind.Notice => "noticeRow noticeParams[] encounterId expAtCap mettleGain mettleBuffs[][] lootSource fightPlaceId fightEndAgeMs pktSeq pktTickUs bundleStartSeq frontSeq frontCategory frontAgeUs",
            ObservationKind.FateReward => FateFields + "activeRelicQuests[] outcome outcomeInferred durationSeconds fateLevel playerClassJobId playerJobLevel groupSize " +
                "rewardRank rewardMedalRaw rewardWindowSeen rewardEndSeen insideFateRadius windowAfterEndMs rewardExperience rewardElementalExperience mettleBuffs[][] " +
                "rewardExperienceFlags rewardCurrency rewardItems[][] rewardExtraItems[][] receivedItems[][] notReceived[][] currencyPaid[][] " +
                "receivedNotInWindow[][] rewardZone inventoryFullNotices overlapCount",
            ObservationKind.ElementalExp => Notice + Packet + Link + Under("situation", Situation) +
                "gameId form enemyElementalLevel noticeParams[] groupSize syncWindow fateRewardId pktExpTotalAfter pktExpToNext pktExpAmount " +
                "pktExpBonus expAmount expBonusPercent expLevelFrom expLevelTo expBefore pktExpBeforeWhy expNeededBefore expAfter expNeededAfter " +
                "expLevelBefore expLevelAfter expFlags expSource expSourceReason expFateGapMs expFateWindowGapMs expKillCandidateTrackId " +
                "expKillCandidateAgeMs expKillCandidateBy expFateCandidateCount expFateCandidateIds[] expFateCandidatesTruncated",
            ObservationKind.ContainerOpened => "containerKind containerItemId place containerNoticeMs[] containerFlags receivedItems[][]",
            ObservationKind.FieldMark => "markExperiment markStep",
            ObservationKind.Death => "koAtMs reviveAtMs raiseSeen expLost deathLevelBefore deathLevelAfter deathExpBefore deathExpAfter groupSize",
            ObservationKind.BunnyCoffer => "potFateId potContinuation objectId gameId treasureGrade x y z playerX playerY playerZ pairDistance noticeAtMs pairedAtMs " +
                "pairedFromNoticeMs openedAtMs goneAtMs receivedItems[][] lootFromPairedMs[] flags outcome",
            ObservationKind.CarrotHint => "noticeRow noticeParams[] hintLevel direction x y z potFateId potContinuation",
            ObservationKind.QuestNote => Target + "noteText noteHadTargetToken",
            ObservationKind.NpcInteraction => Target + "eventId eventScene interactionTrigger",
            ObservationKind.Dialogue => "objectId dialogueSpeaker dialogueText dialogueChannel",
            ObservationKind.QuestState => "questId questSequence questChange questVariables[] noticeRow noticeParams[]",
            ObservationKind.Cutscene => "eventId cutsceneState cutsceneDurationMs cutsceneId",
            ObservationKind.DeathPacket => "gameId pktSeq pktTickUs deathPacketDefeatBy deathPacketSecondBy deathDistance serverOffsetMs partyKey hitProof enemyTrackId " +
                "dmgOwn dmgParty dmgOther dmgUnknown dmgMaxHp outsiderTouched firstTouch outsiderActions dmgCoverage dmgPath dmgPathWhy " +
                "fightDamage[] fightShares[] fightBack[] fightTicks[] fightMaxHp fightHpFirst fightHealed fightMissing fightOthers fightSeen fightRoster " +
                "fightHits[] fightHitsCut fightHeals[] fightHealsCut fightEndMs fightAgainMs playerX playerY playerZ",
            ObservationKind.GameFact => "fact factValues[] objectId unreadControls[][] unreadLines[][] unreadForMs payFront[] payouts[][] payBehind[] serverOffsetMs",
            ObservationKind.Appraisal => "fragmentId appraisalResultId quantity appraisalDiscarded fragmentsLeft appraisalNumber",
            ObservationKind.EnemyCast => "gameId actionId actionType castMs",
            ObservationKind.EnemyEffect => "gameId statusId",
            ObservationKind.EnemyLetGo => "gameId enemyTrackId layoutId x y z homePosition[] homeDistance pullDistance chaseMs",
            ObservationKind.ChestPlaceEmpty => "chestPlace",
            ObservationKind.LibraNothing => "gameId enemyKnowledgeLevel",
            ObservationKind.OwnUse => "gameId actionId useSequence useResult useDamage useEffects[] enemyCombatLevel enemyElementalLevel " +
                "enemyKnowledgeLevel enemyHp enemyMaxHp x y z enemyRotation playerX playerY playerZ playerRotation essenceStatusId essenceParam",
            ObservationKind.OwnUseEnd => "gameId actionId useSequence useEnd useEndMs useHpNext useHpNextMs",
            _ => throw new InvalidOperationException("Unreviewed kind")
        });

    private static IEnumerable<string> Paths(JsonElement value, string prefix = "")
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var member in value.EnumerateObject())
                foreach (var path in Paths(member.Value, prefix.Length == 0 ? member.Name : prefix + "." + member.Name))
                    yield return path;
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in value.EnumerateArray())
                foreach (var path in Paths(child, prefix + "[]"))
                    yield return path;
        }
        else
            yield return prefix;
    }

    private static string[] Names(string fields) => fields.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    internal static void AssertReviewed(Observation observation)
    {
        var wire = JsonSerializer.SerializeToElement(observation, ObservationJson.Options);
        Assert.Empty(Paths(wire).Except(Names(Reviewed(observation.Kind))));
    }

    // Populate every optional property independently of the reviewed list. A new neutral numeric
    // property otherwise stays null and disappears from the JSON of all existing fixtures.
    private static object Populated(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string))
            return "1";
        if (type.IsArray)
        {
            var item = type.GetElementType()!;
            var array = Array.CreateInstance(item, 1);
            array.SetValue(Populated(item), 0);
            return array;
        }
        var instance = Activator.CreateInstance(type)!;
        if (!type.IsValueType)
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (property.CanWrite && property.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition != JsonIgnoreCondition.Always)
                    property.SetValue(instance, Populated(property.PropertyType));
        return instance;
    }

    [Fact]
    public void EverySerializedFieldMustHaveAnExplicitKindAndPath()
    {
        var kinds = Enum.GetValues<ObservationKind>();
        var reviewed = kinds.SelectMany(kind => Names(Reviewed(kind))).Distinct().Order();
        var full = ((Observation)Populated(typeof(Observation))) with { Kind = ObservationKind.FateEnded, Outcome = FateOutcome.Success };
        var batch = new ObservationBatch(1, Guid.Empty, [full], ContextRules.CaptureRevision);
        var wire = JsonSerializer.SerializeToElement(batch, ObservationJson.Options);
        var expected = new[] { "schemaVersion", "batchId", "captureRevision" }.Concat(reviewed.Select(p => "observations[]." + p));
        Assert.Equal(expected.Order(), Paths(wire).Order());

        foreach (var kind in kinds)
        {
            var record = new Observation { Kind = kind, TerritoryId = ForayZones.EurekaPagos };
            var stamped = CaptureKey.Stamp(PacketStamp.AtEnqueue(record, PacketPath.Off, default));
            AssertReviewed(DamageRecords.Apply(stamped, null, 1));
            if (kind is ObservationKind.Loot or ObservationKind.Chain or ObservationKind.SelfDefeat or ObservationKind.ElementalExp)
                AssertReviewed(new BurstContext().Annotate(stamped, 0));
        }
    }

    [Fact]
    public void NoticeAndQuestProgressAllowNumericParametersWithoutDialogue()
    {
        var notice = new Observation { Kind = ObservationKind.Notice, NoticeRow = 9050, NoticeParams = [1, -2] };
        var progress = new Observation
        {
            Kind = ObservationKind.QuestState, NoticeRow = 3781, QuestChange = (byte)QuestChange.Notice,
            NoticeParams = [1, 0, 3]
        };
        AssertReviewed(notice);
        AssertReviewed(progress);
        Assert.DoesNotContain("dialogueText", Names(Reviewed(notice.Kind)));
        Assert.DoesNotContain("dialogueText", Names(Reviewed(progress.Kind)));
        Assert.DoesNotContain("dialogueSpeaker", Names(Reviewed(progress.Kind)));
        Assert.DoesNotContain("noteText", Names(Reviewed(ObservationKind.Dialogue)));
        var note = QuestTarget.Create(1, true, 123, 456, new(1, 2, 3)).Apply(new Observation
        {
            Kind = ObservationKind.QuestNote, NoteText = "1"
        });
        AssertReviewed(note);
        var paths = Paths(JsonSerializer.SerializeToElement(note, ObservationJson.Options));
        Assert.Empty(paths.Intersect(Names("objectId gameId x y z")));
    }

    [Fact]
    public void LegacyRoutesHaveExplicitPathsIncludingNullsAndRewardChildren()
    {
        const string fate = "fateId name x y z radius startedAt endedAt instanceId territoryId mapId levelId ";
        const string enemy = "mobIngameId mobName level x y z isAdapted isMutated timeStamp element isInCombat hasBeenInCombat territoryId mapId instanceId";
        var options = JsonSerializerOptions.Web;
        Assert.Equal(Names(fate + "reward").Order(), Paths(JsonSerializer.SerializeToElement(new Fate(), options)).Order());
        var nested = new Fate { Reward = new FateReward { Items = [new FateRewardItem()] } };
        Assert.Equal(Names(fate + Under("reward", "fateName experience tomestones completionLevel wasSuccessful receivedAt " +
            "items[].itemId items[].quantity items[].itemName")).Order(), Paths(JsonSerializer.SerializeToElement(nested, options)).Order());
        Assert.Equal(Names(Under("[]", enemy)).Order(),
            Paths(JsonSerializer.SerializeToElement(new[] { new EnemyPosition() }, options)).Order());
    }
}
