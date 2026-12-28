using System;
using System.Text.Json.Serialization;

namespace XivMate.DataGathering.Forays.Dalamud.Models;

/// <summary>
/// One upload. <see cref="CaptureRevision"/> (job 2210P) is the capture logic version (Core.ContextRules.CaptureRevision)
/// of every record in the batch, so the server can tell old and new capture rules apart for every kind, not only kind 19.
/// The server keeps unknown envelope members in RawIngest (Envelope, on the batch's first document).
/// <see cref="BuildCommit"/> and <see cref="BuildDev"/> (job 1240L) name the exact build (git commit as a number, dev or release) that made the batch.
/// </summary>
internal sealed record ObservationBatch(int SchemaVersion, Guid BatchId, Observation[] Observations, int? CaptureRevision = null, uint? BuildCommit = null, bool? BuildDev = null);

internal enum ObservationKind
{
    EnemyAppeared = 1,
    EnemySample = 2,
    EnemyDied = 3,
    EnemyDisappeared = 4,
    FateStarted = 5,
    FateUpdated = 6,
    FateEnded = 7,
    FateDisappeared = 8,
    Loot = 9,
    Chain = 10,
    Treasure = 11,
    CriticalEncounter = 12,
    SelfDefeat = 13,

    /// <summary>Coverage heartbeat (every 30 s while recording): own position, zone, map, weather and levels. Grouped by VisitId (and the API key server-side).</summary>
    RecordingActive = 14,

    /// <summary>Pose capture v2: one settled spawn pose per enemy instance (plus at most one near retake). See docs/CAPTURE_DESIGN.md.</summary>
    EnemySpawnPose = 15,

    /// <summary>Pose capture v2: an enemy's form key changed (mutation, adaptation, model, scale, ids): before and after.</summary>
    EnemyFormChange = 16,

    /// <summary>Pose capture v2, capture-pass mode only: a 60 s idle track after the spawn pose.</summary>
    EnemyIdleTrack = 17,

    /// <summary>Pose capture v2: an enemy's out-of-combat to in-combat edge, with the local player's state (categories only).</summary>
    EnemyAggro = 18,

    /// <summary>The local player's foray context (levels, magia board, chain, group jobs, allow-listed statuses, instance).</summary>
    PlayerContext = 19,

    /// <summary>Eurekan kettle light (Pagos, Pyros): a light notice, a change of the kettle value, or a forge conversion, linked to its cause. See docs/WHAT_WE_COLLECT.md.</summary>
    KettleLight = 20,

    /// <summary>Baldesion Arsenal portal (Hydatos field map): an Unstable (blue) or Stable (red) Aetherial Node entering the object table (state 1) or leaving it (state 0). See docs/WHAT_WE_COLLECT.md.</summary>
    Portal = 21,

    /// <summary>One Eureka light gain (Pagos, Pyros): the light notice row, the kettle value before and after, the linked kill, chain, party, EXP buffs and EXP. See docs/CAPTURE_SPEC.md.</summary>
    LightGain = 22,

    /// <summary>Discovery net (Eureka zones): a LogMessage row id with its integer parameters. Numbers only, throttled and deduped.</summary>
    Notice = 23,

    /// <summary>One FATE reward for the local player (0.0.0.19): rank and listed rewards from the game's reward window, every item received from the "You obtain" notices, the FATE level, the player's level and job, and the party size. Numbers only. See docs/CAPTURE_SPEC.md.</summary>
    FateReward = 24,

    /// <summary>Field work P1 (job 2356P): one Eureka elemental EXP notice (gain, loss, level up or down, far below level) with its kill link, chain, party and EXP before and after. Numbers only. See docs/CAPTURE_SPEC.md.</summary>
    ElementalExp = 25,

    /// <summary>A Eureka or Bozja lockbox opened with a matching exchange notice. Numbers and game ids only. See docs/CAPTURE_SPEC.md.</summary>
    ContainerOpened = 26,

    /// <summary>Field work P6 (job 2356P): a marker from /xivforays mark &lt;experiment&gt; &lt;step&gt; (two integers, no text) with the shared context.</summary>
    FieldMark = 27,

    /// <summary>Field work P5 (job 2356P): one death of the local player, from the KO to the revive, with raise seen and the EXP and level before and after.</summary>
    Death = 28,
    BunnyCoffer = 29,
    CarrotHint = 30,
    QuestNote = 31,
    NpcInteraction = 32,
    Dialogue = 33,
    QuestState = 34,
    Cutscene = 35,
    DeathPacket = 36,

    /// <summary>One thing the game said, as it came, or how often messages came that no record holds (<see cref="Core.GameFacts"/>).</summary>
    GameFact = 37,

    /// <summary>One appraisal of a forgotten fragment (<see cref="Core.Appraisals"/>).</summary>
    Appraisal = 38,

    /// <summary>A skill an enemy casts, once per visit (<see cref="Core.EnemyCastNotes"/>).</summary>
    EnemyCast = 39,

    /// <summary>An effect an enemy puts on itself, once per visit (<see cref="Core.EnemyEffectNotes"/>).</summary>
    EnemyEffect = 40,

    /// <summary>An enemy gave up a chase (<see cref="Core.LetGoNotes"/>).</summary>
    EnemyLetGo = 41,

    /// <summary>A known chest place passed with no chest there (<see cref="Core.ChestPlaceNotes"/>).</summary>
    ChestPlaceEmpty = 42,

    /// <summary>The own Occult Libra left no weakness on an enemy (<see cref="Core.LibraNotes"/>).</summary>
    LibraNothing = 43,

    /// <summary>An own use of a watched action on an enemy (<see cref="Core.OwnUseNotes"/>).</summary>
    OwnUse = 44,

    /// <summary>What became of that enemy within 5 s (<see cref="Core.OwnUseNotes"/>).</summary>
    OwnUseEnd = 45
}

/// <summary>Kind 14: why the plugin holds no list of the zone. A fixed set, so no other text can be sent.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ListNone>))]
internal enum ListNone : byte
{
    [JsonStringEnumMemberName("notAsked")] NotAsked,
    [JsonStringEnumMemberName("waiting")] Waiting,
    [JsonStringEnumMemberName("404")] NotThere,
    [JsonStringEnumMemberName("failed")] Failed,
    [JsonStringEnumMemberName("unreadable")] Unreadable
}

/// <summary>FATE result on FateEnded: from the end state (Ended/Failed), else from the last progress (100 = success).</summary>
internal enum FateOutcome : byte
{
    Unknown = 0,
    Success = 1,
    Failed = 2
}

internal sealed record Observation
{
    /// <summary>Random positive numeric session ID, shared by captures from this plugin load.</summary>
    public long? CaptureSession { get; init; }
    /// <summary>Sequence in the session's shared record and hook event stream, starting at 1.</summary>
    public long? CaptureSeq { get; init; }
    /// <summary>Monotonic microseconds at capture, retained when a context produces a record.</summary>
    public long? CaptureTickUs { get; init; }
#if XIVFORAYS_DEV
    [System.Text.Json.Serialization.JsonIgnore]
    internal uint? ObserverNameId { get; init; }
    internal uint? ObserverBaseId { get; init; }
    internal byte? ObserverClaim { get; init; }
    internal int? ObserverResolveAttempts { get; init; }
    internal long? ObserverResolveMs { get; init; }
#endif
    internal long NoticeMonoMs { get; init; }
    public ObservationKind Kind { get; init; }
    public long ObservedAtMs { get; init; }
    public Guid VisitId { get; init; }
    public uint TerritoryId { get; init; }
    public uint MapId { get; init; }
    /// <summary>Calculated weather (UTC time and the zone's weather rate table), not the client's displayed weather.</summary>
    public byte? WeatherId { get; init; }
    /// <summary>The weather the client is showing; differs from WeatherId when the game overrides it (Hydatos Ovni NM).</summary>
    public byte? ShownWeatherId { get; init; }
    public uint? PlayerElementalLevel { get; init; }
    public uint? PlayerEffectiveElementalLevel { get; init; }
    public bool? PlayerElementalSynced { get; init; }
    public uint? PlayerKnowledgeLevel { get; init; }
    public uint? PlayerEffectiveKnowledgeLevel { get; init; }
    /// <summary>The own resistance rank in Bozja, Zadnor and Delubrum Reginae (since capture revision 92).</summary>
    public uint? PlayerResistanceRank { get; init; }
    public uint? GameId { get; init; }
    /// <summary>Kind 11 and paired kind 29: treasure ID. Kind 9 with <see cref="LootSource"/> 4: the coffer's kind 11 ID. Kinds 32 and 33: a confirmed NPC or event object ID.</summary>
    public ulong? ObjectId { get; init; }
    public byte? TargetKind { get; init; }
    /// <summary>Kind 31: the note as received, local player name replaced by a placeholder.</summary>
    public string? NoteText { get; init; }
    /// <summary>Kind 31: true when the received text still held the literal target token (the game did not expand it).</summary>
    public bool? NoteHadTargetToken { get; init; }
    public uint? EventId { get; init; }
    public short? EventScene { get; init; }
    public byte? InteractionTrigger { get; init; }
    public string? DialogueSpeaker { get; init; }
    public string? DialogueText { get; init; }
    public byte? DialogueChannel { get; init; }
    public uint[][]? ActiveQuests { get; init; }
    /// <summary>Bozja field pickups and own or party kills carry open Resistance weapon quest IDs in slot order.
    /// Empty when none match, null when the journal or relic list is unavailable. In the Occult Crescent, item receipts,
    /// FATE rewards and joined engagement ends carry the open quests from <see cref="Core.OccultQuests"/> only.</summary>
    public uint[]? ActiveRelicQuests { get; init; }
    /// <summary>Kinds 29 and 30 in the Occult Crescent: the pot FATE (1976 or 1977, in the North Horn 2072 or 2073) that started this coffer hunt.
    /// Absent when that is not certain.</summary>
    public uint? PotFateId { get; init; }
    /// <summary>Kinds 29 and 30: true after the pot offered a second coffer (notice 10994) in the same hunt.</summary>
    public bool? PotContinuation { get; init; }
    /// <summary>Kind 12 end record in the Occult Crescent, from capture revision 87 also in Bozja and Zadnor: true when the game named this engagement as the player's own
    /// while it was being fought.</summary>
    public bool? JoinedEncounter { get; init; }
    public uint? QuestId { get; init; }
    public byte? QuestSequence { get; init; }
    public byte? QuestChange { get; init; }
    /// <summary>Kind 34: the quest's six variable bytes (progress inside a step). Absent for a notice (questChange 5).</summary>
    public int[]? QuestVariables { get; init; }
    public byte? CutsceneState { get; init; }
    public long? CutsceneDurationMs { get; init; }
    /// <summary>Kind 35: which cutscene ran, the game's own number.</summary>
    public uint? CutsceneId { get; init; }
    public Guid? EnemyTrackId { get; init; }
    public float? X { get; init; }
    public float? Y { get; init; }
    public float? Z { get; init; }
    public byte? EnemyElementalLevel { get; init; }
    public byte? EnemyKnowledgeLevel { get; init; }
    public byte? EnemyCombatLevel { get; init; }
    /// <summary>Kind 13: 1 death-callback snapshot, 2 tracker cache, 3 state read at resolve. Independent of EnemyMatch identity confidence.</summary>
    public byte? StateConfidence { get; init; }
    /// <summary>Kind 13: 0 for a death snapshot; cache age for confidence 2; ms since the death packet for confidence 3 (absent without packet timing).</summary>
    public uint? StateAgeMs { get; init; }
    public byte? ElementId { get; init; }
    public bool? IsAdapted { get; init; }
    public bool? IsMutated { get; init; }
    /// <summary>Kinds 1 and 2, Occult Crescent (90): weakness statuses on the enemy, bits 1 fire, 2 ice, 4 lightning, 8 wind.</summary>
    public byte? Weakness { get; init; }
    public bool? IsInCombat { get; init; }
    public float? Radius { get; init; }
    public int? StartedAt { get; init; }
    public byte? State { get; init; }
    public byte? Progress { get; init; }
    public uint? Quantity { get; init; }
    public uint? ChainNumber { get; init; }
    public byte? TreasureKind { get; init; }
    public byte? TreasureGrade { get; init; }
    public uint? SecondsLeft { get; init; }

    /// <summary>Kind 42: the number of the place in the list shipped with the plugin (per zone).</summary>
    public ushort? ChestPlace { get; init; }

    /// <summary>Kind 41: flat yalms from the game's spawn place and from where the fight began, and how long it was after someone.</summary>
    public float? HomeDistance { get; init; }
    public float? PullDistance { get; init; }
    public uint? ChaseMs { get; init; }

    /// <summary>Kind 40: the Status row of an effect the enemy put on itself.</summary>
    public uint? StatusId { get; init; }

    /// <summary>Kind 39: the skill being cast and its whole cast time.</summary>
    public uint? ActionId { get; init; }
    public byte? ActionType { get; init; }
    public uint? CastMs { get; init; }

    /// <summary>Kinds 44 and 45: the game's running number of the result message. It joins the two records of one use.</summary>
    public uint? UseSequence { get; init; }

    /// <summary>Kind 44: 1 killed outright, 2 no effect, 3 miss, 4 damage only, by the message's own effect entries.</summary>
    public byte? UseResult { get; init; }
    public uint? UseDamage { get; init; }
    /// <summary>Kind 44: the effect types on the enemy, as they came.</summary>
    public uint[]? UseEffects { get; init; }

    /// <summary>Kind 44: the enemy's health while the result message is handled, before it is applied.</summary>
    public uint? EnemyHp { get; init; }
    public uint? EnemyMaxHp { get; init; }

    /// <summary>Kind 44: facing in radians, as the game holds it.</summary>
    public float? EnemyRotation { get; init; }
    public float? PlayerRotation { get; init; }

    /// <summary>Kind 44: the own essence status ("Spirit of the ...") and its parameter.</summary>
    public uint? EssenceStatusId { get; init; }
    public ushort? EssenceParam { get; init; }

    /// <summary>Kind 45: 1 the enemy died, 2 alive after 5 s, 3 it left view first; and how long after the use.</summary>
    public byte? UseEnd { get; init; }
    public uint? UseEndMs { get; init; }
    /// <summary>Kind 45: the first other health value seen after the use, and when. Checks <see cref="EnemyHp"/>.</summary>
    public uint? UseHpNext { get; init; }
    public uint? UseHpNextMs { get; init; }

    /// <summary>Enemy ModelChara row ID (Character.ModelContainer.ModelCharaId).</summary>
    public int? ModelCharaId { get; init; }

    /// <summary>Enemy object scale (GameObject.Scale).</summary>
    public float? ModelScale { get; init; }

    internal FateOutcome? Outcome { get; init; }
    internal Core.BunnyCofferOutcome? CofferOutcome { get; init; }

    /// <summary>The result code, interpreted according to the record kind.</summary>
    [JsonPropertyName("outcome")]
    public byte? OutcomeCode => Kind == ObservationKind.BunnyCoffer ? (byte?)CofferOutcome : (byte?)Outcome;

    /// <summary>FateEnded only: true when no Ended/Failed state was seen and the outcome comes from the last progress.</summary>
    public bool? OutcomeInferred { get; init; }

    /// <summary>FateEnded only: seconds from the FATE start (StartedAt) to this observation.</summary>
    public uint? DurationSeconds { get; init; }

    // Pose capture v2 (docs/CAPTURE_DESIGN.md). schemaVersion stays 1; the nested objects carry poseVersion.

    /// <summary>Kinds 1-4, 15, 16, 18: GameObject.LayoutId (raw; 0 is sent as null).</summary>
    public uint? LayoutId { get; init; }

    /// <summary>Kinds 1-4, 15, 18: Character.FateId (FATE adds; 0 is sent as null).</summary>
    public ushort? FateId { get; init; }

    /// <summary>Kinds 1-4: Character.DefaultPosition [x, y, z] (raw home point; all-zero is sent as null).</summary>
    public float[]? HomePosition { get; init; }

    /// <summary>Kind 3: the claimer category (<see cref="Core.ObjectCategory"/>) from CombatTaggerId. Never the id.</summary>
    public byte? Claim { get; init; }

    /// <summary>Kind 3: Character.CombatTagType (raw).</summary>
    public byte? ClaimType { get; init; }

    /// <summary>Kind 3: the category of the enemy's last target while alive.</summary>
    public byte? LastTargetCategory { get; init; }

    /// <summary>Kind 16: the previous track when a bnpcId change made the tracker start a new track.</summary>
    public Guid? BeforeTrackId { get; init; }

    /// <summary>Kind 15.</summary>
    public EnemyPose? Pose { get; init; }

    /// <summary>Kind 16.</summary>
    public EnemyFormChange? FormChange { get; init; }

    /// <summary>Kind 17.</summary>
    public EnemyIdleTrack? Idle { get; init; }

    /// <summary>Kind 18.</summary>
    public EnemyAggro? Aggro { get; init; }

    /// <summary>Kind 1: this appearance matched an earlier death of the same enemy at the same spawn point (this visit).</summary>
    public EnemyRespawn? Respawn { get; init; }

    /// <summary>Kind 1, from capture revision 59.</summary>
    public EnemyArrival? Arrival { get; init; }

    /// <summary>
    /// Kind 1 (task 2026-11-08-1212): the same heuristic as pose.seenSpawning. HomePosition (DefaultPosition) is the
    /// position at which the client created the object (it equals ACT's AddCombatant position), so it is the spawn
    /// point only when the object was created at its spawn: seenSpawning, or a respawn match seen from nearby.
    /// </summary>
    public bool? SeenSpawning { get; init; }

    /// <summary>Kind 1: first seen in the visit's first 5 s of scanning (zone-in or enable).</summary>
    public bool? PresentAtStart { get; init; }

    /// <summary>Kind 1: the player's distance to the enemy when first seen (yalms).</summary>
    public float? FirstSeenDistance { get; init; }

    /// <summary>Kind 19.</summary>
    public PlayerContext? Situation { get; init; }

    /// <summary>Kind 10: seconds left on the chain from the structured notice (0 = maximum chain reached).</summary>
    public uint? ChainSecondsLeft { get; init; }

    /// <summary>Kind 14: the game version (ffxivgame.ver digits as one number, e.g. 2025100100000000).</summary>
    public long? GameVersion { get; init; }

    // Drop linking (capture revision 4). Categories and game ids only: never a name or another player's id.

    /// <summary>Kind 13: kill category, 0 unknown in the Bozja fields, 1 own, 2 party, 3 other player. Kinds 9, 10 and 25: of the linked defeat.</summary>
    public byte? DefeatBy { get; init; }

    /// <summary>Kind 13: the enemy's form bits (1 mutated, 2 adapted; 0 normal), as Core.PoseMath.Form.</summary>
    public byte? Form { get; init; }

    /// <summary>Kind 13: how the enemy was found (Core.EnemyMatch).</summary>
    public byte? EnemyMatch { get; init; }

    /// <summary>Kind 13: how many enemies the match chose from.</summary>
    public byte? EnemyCandidates { get; init; }

    /// <summary>Structured LogMessage row. Absent on a chat fallback.</summary>
    public uint? NoticeRow { get; init; }

    /// <summary>Arrival order of a defeat, EXP, chain or loot notice within this plugin load.</summary>
    public long? NoticeOrdinal { get; init; }

    /// <summary>Kind 13: the original notice's killer category before matching ActorControl evidence.</summary>
    public byte? NoticeDefeatBy { get; init; }

    /// <summary>Kind 36 killer category, also on kind 13 for the matching death packet.</summary>
    public byte? DeathPacketDefeatBy { get; init; }

    /// <summary>
    /// Kind 36: category of the packet's second killer field, only when its first is empty and the second names a player
    /// (a damage-over-time kill): 1 own, 2 party, 3 another player, 0 not resolved. Evidence only, it never links a drop.
    /// </summary>
    public byte? DeathPacketSecondBy { get; init; }

    /// <summary>
    /// Kind 36: whether this enemy can have paid the player at all, in the codes below. Elsewhere:
    /// Whether the one dead enemy in question can have paid this reward: 1 the player, the party or a pet of theirs hit it,
    /// 2 its own attack on one of them came back to it, 3 its death packet (or the defeat line, without packets) names one of them
    /// as the killer. The rest leave the reward open, with the death as a candidate: 4 only others hit it, 5 its fight had begun before it was seen, 6 the party
    /// or a hit could not be read, 7 hits were not being read. Absent when no single death was in question.
    /// </summary>
    public byte? HitProof { get; init; }

    /// <summary>
    /// Kind 9, Bozja field: 1 when the death packet named no killer and the only defeat notice for it says whose kill
    /// it was. Absent on a link whose packet names the killer.
    /// </summary>
    public byte? KillerFromNotice { get; init; }

    /// <summary>Kind 36: three-dimensional distance from the recorder to the enemy in yalms.</summary>
    public float? DeathDistance { get; init; }

    /// <summary>The enemyTrackId of the linked defeat, when the enemy was found.</summary>
    public Guid? DefeatTrackId { get; init; }

    /// <summary>Kinds 9, 10 and 25: ms from the linked defeat notice to this notice. On a linked Bozja field pickup: ms from
    /// the death packet to the award packet, rounded up (from capture revision 36).</summary>
    public uint? DefeatAgeMs { get; init; }

    /// <summary>Kinds 9, 10 and 25: 1 sole candidate, 3 other-player fallback, 5 open. Values 2 and 4 are historical.</summary>
    public byte? ExpLinkMethod { get; init; }

    /// <summary>Kinds 9, 10 and 25: observed candidate count at pairing.</summary>
    public int? ExpLinkCandidates { get; init; }

    public long[]? ExpLinkCandidateOrdinals { get; init; }
    public long? ExpLinkProposedOrdinal { get; init; }
    public bool? BurstLevelChanged { get; init; }
    public bool? BurstUnsynced { get; init; }
    public bool? BurstOwnKo { get; init; }
    public bool? BurstIncompleteRoster { get; init; }
    public bool? BurstIncompleteWindow { get; init; }

    [JsonIgnore]
    public bool HasCleanDefeatLink => BurstIncompleteWindow != true && DefeatTrackId.HasValue && Core.LogNotices.IsOwnOrParty(DefeatBy) &&
        (Kind == ObservationKind.Chain || Kind == ObservationKind.ElementalExp && ExpSource == Core.ExpSource.Kill) &&
        (ExpLinkMethod is (byte)Core.ExpLinkMethod.SoleCandidate or (byte)Core.ExpLinkMethod.InOrder ||
         Kind == ObservationKind.Chain && ExpLinkMethod == (byte)Core.ExpLinkMethod.LatestOwnOrParty);

    /// <summary>Runtime only (job 1914C): the enemy track of the packet owner death on a packet-linked kind 25 record. Never serialized.</summary>
    [JsonIgnore] internal Guid? PacketOwnerTrackId { get; init; }

    /// <summary>
    /// Runtime only: a kill EXP record whose packet verdict is linked (one owner death), with the owner's enemy track resolved.
    /// Used by the checklist in place of <see cref="HasCleanDefeatLink"/> while the packet path is on.
    /// </summary>
    [JsonIgnore]
    public bool HasPacketDefeatLink => Kind == ObservationKind.ElementalExp && PacketPath == 1 &&
        PktVerdict == (byte)Core.LinkVerdict.Linked && PktOwnerSeq.HasValue && PacketOwnerTrackId.HasValue &&
        ExpSource == Core.ExpSource.Kill && BurstIncompleteWindow != true &&
        (DefeatBy == null || Core.LogNotices.IsOwnOrParty(DefeatBy));

    /// <summary>Kinds 3, 9: ms since the chain notice whose number is in <see cref="ChainNumber"/>.</summary>
    public uint? ChainAgeMs { get; init; }

    /// <summary>Kind 9: the sole candidate or linked defeat's linked chain packet; otherwise the existing defeat-chain value.</summary>
    public uint? LootKillChainNumber { get; init; }

    // Runtime fallback survives a delayed resolve if the packet path goes off before upload. Never serialized.
    [JsonIgnore] internal bool ChainFromPacket { get; init; }
    [JsonIgnore] internal uint? ChainBeforePacket { get; init; }
    [JsonIgnore] internal bool? LootTierBeforePacket { get; init; }
    [JsonIgnore] internal Core.PacketFallback? PacketFallback { get; init; }

    /// <summary>Kind 9: true when the linked kill and the receipt have known chain numbers in different tiers.</summary>
    public bool? LootChainTierCrossed { get; init; }

    /// <summary>
    /// Earlier kind 9 records: the FATE whose reward window was open. Kinds 20 and 22: the FATE
    /// completion linked to the light. Kind 25: the uniquely matched EXP reward.
    /// </summary>
    public uint? FateRewardId { get; init; }

    /// <summary>Kind 9: a nearby-in-time completion that could explain the receipt.</summary>
    public uint? FateRewardCandidateId { get; init; }

    /// <summary>
    /// Bozja field or Occult Crescent pickup source, and kind 23 when an engagement paid it (3). 0 unknown, 1 enemy, 2 skirmish or FATE,
    /// 3 critical engagement, 4 coffer (Occult Crescent only), 5 Challenge Log (gil in Eureka, Bozja and Zadnor). Otherwise absent in Eureka.
    /// </summary>
    public byte? LootSource { get; init; }

    /// <summary>Kind 9, <see cref="LootSource"/> 5: the number of the Challenge Log entry that paid this gil.</summary>
    public uint? ChallengeLogEntry { get; init; }

    /// <summary>Source of a kind 9 engagement award, or of its phantom job EXP or mettle in kind 23. Same id as kind 12 <c>gameId</c>.</summary>
    public uint? EncounterId { get; init; }

    /// <summary>Kind 9, <see cref="LootSource"/> 3: the raw number the game sent when the player joined that engagement; the same for every run of it.</summary>
    public uint? EncounterNumber { get; init; }

    /// <summary>Kind 9, <see cref="LootSource"/> 3: microseconds from the end of the player's engagement to the item award packet.</summary>
    public long? EncounterGapUs { get; init; }

    /// <summary>Kind 14 in the Bozjan Southern Front and Zadnor carries the capture rules version independently of the batch.</summary>
    public int? CaptureRevision { get; init; }

    /// <summary>Kind 14, Bozjan Southern Front and Zadnor: this build reads item and cluster pickups there, so none recorded means none seen.</summary>
    public bool? BozjaLootRows { get; init; }

    /// <summary>Kind 14: the loot and defeat notice hook is attached.</summary>
    public bool? LootListening { get; init; }

    /// <summary>Kind 14: 1 for silence after a local award, 0 for a received loot line, absent if unknown.</summary>
    public int? LootSilent { get; init; }

    /// <summary>Kind 14: 1 for silence after a local kill, 0 for a received defeat notice, absent if unknown.</summary>
    public int? DefeatSilent { get; init; }

    /// <summary>Kind 14: enemy death packets seen so far in this visit (Core.DeathCount). Absent when deaths are not being read.</summary>
    public int? DeathPackets { get; init; }

    /// <summary>
    /// Kind 14: own item and currency awards of this visit (Core.AwardCheck): [came, stored, line never read, record not taken].
    /// Absent before the first one.
    /// </summary>
    public int[]? Awards { get; init; }

    /// <summary>Kind 14: the same for the own mettle gains of Bozja and the own elemental EXP gains of Eureka.</summary>
    public int[]? Gains { get; init; }

    /// <summary>
    /// Kind 14: forgotten fragments of this visit (Core.Appraisals): [gone from the bags, results shown, stored, record not taken].
    /// Absent before the first one.
    /// </summary>
    public int[]? Appraisals { get; init; }

    /// <summary>
    /// Kind 14: records the plugin had to drop since it was started: [memory full, enemy samples for the same reason, refused by the
    /// server, too large, unreadable, deaths over the limit of a visit]. All 0: none.
    /// </summary>
    public int[]? RecordsLost { get; init; }

    /// <summary>Kind 14, since capture revision 93: the date (asOf) of the zone's list from the server that the plugin holds.</summary>
    public long? ListAsOfMs { get; init; }

    /// <summary>Kind 14, since capture revision 93, when it holds none, as one word from a fixed set.</summary>
    public ListNone? ListNone { get; init; }

    /// <summary>
    /// Kind 14, once a visit, since capture revision 95: which of this PC's characters it is, 1 the first one seen
    /// (<see cref="Core.CharacterBook"/>). Absent when the game gives no character.
    /// </summary>
    public int? CharacterNumber { get; init; }

    /// <summary>Kind 14, beside <see cref="CharacterNumber"/>: the random number of this PC's list of characters.</summary>
    public int? CharacterNumbering { get; init; }

    /// <summary>Kind 38: the fragment handed in. Absent when only the result was seen.</summary>
    public uint? FragmentId { get; init; }

    /// <summary>Kind 38: what came out, with <see cref="Quantity"/> as its amount. Absent when the fragment went and no result was seen.</summary>
    public uint? AppraisalResultId { get; init; }

    /// <summary>Kind 38: true when the game threw the result away, false when it was kept, absent when nobody could tell.</summary>
    public bool? AppraisalDiscarded { get; init; }

    /// <summary>Kind 38: how many of that fragment the bags hold afterwards.</summary>
    public int? FragmentsLeft { get; init; }

    /// <summary>Kind 38: running number within the visit, from 1. A missing number is a record that did not arrive.</summary>
    public int? AppraisalNumber { get; init; }

    /// <summary>Kind 14, only the extra one when a visit ends: milliseconds since the regular one before it.</summary>
    public long? SinceHeartbeatMs { get; init; }

    /// <summary>Kind 14: number of the game server of this visit (<see cref="Core.ServerNumber"/>).</summary>
    public ushort? ZoneServerId { get; init; }

    // Kettle light (kind 20). Row ids and numbers only: the notice text is never read. Also uses gameId (bnpc id),
    // enemyCombatLevel, enemyElementalLevel, form, isMutated, isAdapted, defeatBy, defeatTrackId, chainNumber and
    // chainAgeMs (all of the linked kill), fateRewardId (the linked FATE), and noticeRow.

    /// <summary>Kind 20: the kettle yield counter (whole kettles) before the change; absent when it cannot be read.</summary>
    public int? LightYieldBefore { get; init; }

    /// <summary>Sequence of the packet paired at the notice. Kind 36 uses its own capture sequence.</summary>
    public long? PktSeq { get; init; }

    /// <summary>Kinds 9 and 23 (revision 75): number of the first payout message of the run that holds <see cref="PktSeq"/>.</summary>
    public long? BundleStartSeq { get; init; }

    /// <summary>Number of the message directly in front of that run (a kill: its death). Absent when nothing came within 0.1 s.</summary>
    public long? FrontSeq { get; init; }

    /// <summary>The kind of that message (actor control category; 6 is a death).</summary>
    public uint? FrontCategory { get; init; }

    /// <summary>Microseconds between that message and the first payout message of the run, as the plugin got them.</summary>
    public long? FrontAgeUs { get; init; }

    /// <summary>Kind 9 (revision 75): [stock, limit] when the purse stood at its limit after this payment: the amount can be cut off.</summary>
    public int[]? PurseFull { get; init; }

    /// <summary>The paired packet's monotonic hook-entry tick in microseconds, not the notice context tick.</summary>
    public long? PktTickUs { get; init; }

    /// <summary>Packet ownership verdict: 0 none, 1 linked, 2 several deaths, 3 death and FATE, 4 FATE, 5 open.</summary>
    public byte? PktVerdict { get; init; }

    /// <summary>The owner death's capture sequence, only for a linked reward; never a runtime entity.</summary>
    public long? PktOwnerSeq { get; init; }

    /// <summary>Kind 9: version of the rule that linked a Bozja field award to its enemy.</summary>
    public string? LinkRule { get; init; }

    /// <summary>Kind 9: 1 if the drop table agrees, 2 if the enemy or eligible item pairing is unknown.</summary>
    public byte? LinkTable { get; init; }

    /// <summary>
    /// Kind 9: linked Bozja field kill, 1 own or 2 party. Under link-v4 also 3 another player's and 4 not named.
    /// Absent without an enemy link.
    /// </summary>
    public byte? LinkKind { get; init; }

    /// <summary>
    /// Kind 9, Southern Front fragments, memories and clusters: the answer of drop rule version 2. 1 linked, 2 likely,
    /// 3 open, 4 out of sight, 5 event payout. Only 1 carries an enemy link. For 2 the kill is <see cref="PktOrderDeathSeq"/>.
    /// Absent when the packet evidence was not complete enough to ask the rule.
    /// </summary>
    public byte? DropAnswer { get; init; }

    /// <summary>
    /// Kind 9, Bozja fields: 1 when the kill this drop would have gone to had a kill of another killer within 20 ms, so the two
    /// can be mixed up. Never linked; <see cref="DropAnswer"/> is 3 then and <see cref="PktOrderDeathSeq"/> names that kill.
    /// </summary>
    public byte? DropMixed { get; init; }

    /// <summary>Runtime only. Recheck the selected death at enqueue even if the candidate list was capped.</summary>
    [JsonIgnore] internal (long Seq, long TickUs, uint? Base, Core.LinkRule.Kind Kind)? FieldLootDeath { get; init; }

    /// <summary>
    /// Kind 9 from a kill drop row: the preceding death in packet order within the ownership span.
    /// Bozja field awards skip deaths already used for a pickup. Equal to the owner when linked.
    /// Capture-local like <see cref="PktCandidates"/>; never a runtime entity.
    /// </summary>
    public long? PktOrderDeathSeq { get; init; }

    /// <summary>Runtime only (job 1508P): the monotonic capture tick, in microseconds, of the packet loot row that made this kind 9 record. Never serialized.</summary>
    [JsonIgnore] internal long? LootRowTickUs { get; init; }

    /// <summary>Runtime only (job 1508P): the enemy track of a Linked kill drop row's owner death, resolved at the row while its visit was current. Never serialized.</summary>
    [JsonIgnore] internal Guid? LootOwnerTrackId { get; init; }

    /// <summary>Runtime only: a coffer's opening follows this award, but nothing proves the pickup is the coffer's. Its source stays open. Never serialized.</summary>
    /// <summary>
    /// Kind 9, Occult Crescent. Named after a coffer: 1 the game says that the player used it (pot and carrot coffers), 2 it is
    /// the only field coffer in reach and nothing else can have paid. Left open: 3 somebody else used it or stands at it,
    /// 4 nothing shows the player at a coffer, 5 another opening or payout in the same moment, 6 the line fits several awards,
    /// 7 a kill, FATE or engagement can have paid it, 8 several coffers are in reach.
    /// </summary>
    public byte? CofferProof { get; init; }

    /// <summary>Kind 9, Occult Crescent, left open: the runtime ids of the coffers it can have come from, nearest first, up to 8. With <see cref="LootSource"/> 6: the coffers of that fight in reach, when more than one.</summary>
    public ulong[]? CofferCandidates { get; init; }

    [JsonIgnore] internal bool CofferUnclear { get; init; }

    /// <summary>Kind 9 in Castrum Lacus Litore and the Dalriada, not sent: what the coffers in reach paid, decided at the line.</summary>
    [JsonIgnore] internal Core.RaidPay? RaidPay { get; init; }

    /// <summary>Kind 9 in the Occult Crescent, not sent: the field coffer that paid this, if no FATE or engagement ends near it.</summary>
    [JsonIgnore] internal ulong? FieldCoffer { get; init; }

    /// <summary>Kind 9 in the Occult Crescent, not sent: false when the award lacks what comes with every FATE or engagement payout.</summary>
    [JsonIgnore] internal bool? EventMarked { get; init; }

    /// <summary>Candidate death capture sequences, oldest first, at most 8; never runtime entities.</summary>
    public long[]? PktCandidates { get; init; }

    /// <summary>Death hook-entry ticks in microseconds, in exactly the same order as PktCandidates.</summary>
    public long[]? PktCandidateTicksUs { get; init; }

    /// <summary>FATE packet capture sequences in the ownership window; never runtime entities or FATE names.</summary>
    public long[]? PktFateSeqs { get; init; }

    /// <summary>FATE hook-entry ticks in microseconds, in exactly the same order as PktFateSeqs.</summary>
    public long[]? PktFateTicksUs { get; init; }

    /// <summary>Raw FATE packet categories (2353 or 2357), in exactly the same order as PktFateSeqs.</summary>
    public ushort[]? PktFateCategories { get; init; }

    /// <summary>Game-defined FATE IDs from packet a1, in exactly the same order as PktFateSeqs; never runtime entities.</summary>
    public uint[]? PktFateIds { get; init; }

    /// <summary>Raw, undecoded FATE states from packet a2, in exactly the same order as PktFateSeqs.</summary>
    public uint[]? PktFateStates { get; init; }

    /// <summary>Settled group balance known at emit: 1 balanced, 2 imbalanced, 3 not checkable.</summary>
    public byte? PktBalance { get; init; }

    /// <summary>Kind 10: paired chain number. Kinds 9, 13, 20, 22 and 25: chain packet linked to the same death.</summary>
    public uint? PktChainNumber { get; init; }

    /// <summary>Chain packet duration in hundredths of a second, paired on kind 10 or from the same death on kinds 9, 13, 20, 22 and 25.</summary>
    public uint? PktChainSecondsX100 { get; init; }

    /// <summary>Kind 25: raw elemental EXP total after the packet.</summary>
    public uint? PktExpTotalAfter { get; init; }

    /// <summary>Kind 25: raw EXP required for the next level.</summary>
    public uint? PktExpToNext { get; init; }

    /// <summary>Kind 25: raw EXP gained in the paired packet.</summary>
    public uint? PktExpAmount { get; init; }

    /// <summary>Kind 25: raw EXP bonus percent in the paired packet.</summary>
    public uint? PktExpBonus { get; init; }

    /// <summary>More than one eligible packet existed when the notice paired.</summary>
    public bool? PktAmbiguous { get; init; }

    /// <summary>Packet path, 0 off, 1 on, 2 degraded or unpaired.</summary>
    public byte? PacketPath { get; init; }

    /// <summary>Packet path reason, 0 none, 1 hook, 2 gap, 3 unpaired, 4 guard failure, 5 ambiguous field award.</summary>
    public byte? PacketPathWhy { get; init; }

    public int? DmgOwn { get; init; }
    public int? DmgParty { get; init; }
    public int? DmgOther { get; init; }
    public int? DmgUnknown { get; init; }
    public int? DmgMaxHp { get; init; }
    /// <summary>Kind 13: [job, level EXP goes by, damage] for each other party member; [0, 0, damage] is the rest of <see cref="DmgParty"/>.</summary>
    public int[][]? PartyDamage { get; init; }
    public bool? OutsiderTouched { get; init; }

    /// <summary>Kill records: side of the first action seen on the enemy, 1 own, 2 party, 3 outsider, 0 unknown.</summary>
    public byte? FirstTouch { get; init; }

    /// <summary>Kill records: count of actions by a player outside the party (or their pet or chocobo) that targeted the enemy, zero-damage ones included.</summary>
    public int? OutsiderActions { get; init; }

    /// <summary>Kill and EXP records: 1 when the kill fell while level synced or within 60 s of a level sync prompt in a party, else 0.</summary>
    public byte? SyncWindow { get; init; }
    public double? DmgCoverage { get; init; }
    public byte? DmgPath { get; init; }
    public byte? DmgPathWhy { get; init; }

    /// <summary>Kind 36: all damage on the enemy (attacks, what came back to it, over time) by side: own, party, alliance, other
    /// players, NPCs, unknown.</summary>
    public int[]? FightDamage { get; init; }
    /// <summary>Kind 36: the same as parts of its full health. The last blow counts whole, so the sum can be above 1.</summary>
    public double[]? FightShares { get; init; }
    /// <summary>Kind 36: the part of fightDamage that was the enemy's own attack coming back (Reflect, thorns, counters). Absent: none.</summary>
    public int[]? FightBack { get; init; }
    /// <summary>Kind 36: the part of fightDamage that was damage over time. Absent: none.</summary>
    public int[]? FightTicks { get; init; }
    public int? FightMaxHp { get; init; }
    /// <summary>Kind 36: its health right before the first damage we saw.</summary>
    public int? FightHpFirst { get; init; }
    /// <summary>Kind 36: health it got back since then.</summary>
    public int? FightHealed { get; init; }
    /// <summary>Kind 36: health it lost since then that no damage we read explains.</summary>
    public int? FightMissing { get; init; }
    /// <summary>Kind 36: how many different players outside the party damaged it, 48 at most.</summary>
    public int? FightOthers { get; init; }
    /// <summary>Kind 36: 0 no damage seen, 1 seen from full health, 2 first seen later.</summary>
    public byte? FightSeen { get; init; }
    /// <summary>Kind 36: 0 the party list could not be read whole, 1 read and unchanged during the fight, 2 somebody came or went.</summary>
    public byte? FightRoster { get; init; }
    /// <summary>Kind 36: every hit in order, three numbers each: ms since the first one, who and how, amount. Who and how is
    /// attacker * 100 + side * 10 + how. The attacker is a number for this one fight, 0 unknown; the side is the place in
    /// fightDamage; how is 0 attack, 1 came back, 2 over time, 3 to 5 the same by a pet or chocobo.</summary>
    public int[]? FightHits { get; init; }
    /// <summary>Kind 36: hits after the last one listed, 600 are kept. The sums hold them all. Absent: none.</summary>
    public int? FightHitsCut { get; init; }
    /// <summary>Kind 36: healing of the enemy in the form of fightHits, how 6 a heal the game reported, 7 a rise of its health. One
    /// heal can be both. Absent: none.</summary>
    public int[]? FightHeals { get; init; }
    /// <summary>Kind 36: heals after the last one listed, 60 are kept. Absent: none.</summary>
    public int? FightHealsCut { get; init; }
    /// <summary>Kind 36: ms from the first hit to the death message.</summary>
    public int? FightEndMs { get; init; }
    /// <summary>Kind 36: ms from the first hit to when the enemy, having given up, was whole again. The sums hold only what came later.
    /// fightHits and fightHeals keep the earlier ones too. Absent: it never gave up.</summary>
    public int? FightAgainMs { get; init; }
    /// <summary>Kind 9: milliseconds from the death message to the award message, for the kill in pktOwnerSeq, else in pktOrderDeathSeq.</summary>
    public double? PktGapMs { get; init; }

    /// <summary>Kinds 20 and 22: kettle packet yield after the update.</summary>
    public int? PktKettleYield { get; init; }

    /// <summary>Kinds 20 and 22: kettle packet bar after the update.</summary>
    public int? PktKettleBar { get; init; }

    /// <summary>Kinds 20 and 22: raw kettle packet a5, including unclassified values; 255 denotes a forge.</summary>
    public uint? PktKettleA5 { get; init; }

    /// <summary>Kinds 20 and 22: baseline yield from the prior packet, an eligible earlier memory reading or the same territory/director carried value.</summary>
    public int? PktKettleBaseYield { get; init; }

    /// <summary>Kinds 20 and 22: baseline bar from the prior packet, an eligible earlier memory reading or the same territory/director carried value.</summary>
    public int? PktKettleBaseBar { get; init; }

    /// <summary>Kinds 20 and 22: amount kind, 1 exact, 2 at least, 3 unknown, 4 forge, 5 full no change; absent for fallback values.</summary>
    public byte? PktAmountKind { get; init; }

    /// <summary>Kinds 20 and 22: amount reason, 0 none, 1 no baseline, 2 continuity lost, 3 forge, 4 full, 5 path off, 6 unclassified a5.</summary>
    public byte? PktAmountWhy { get; init; }

    /// <summary>Kind 20: packet baseline bar, or the last 1 s sample before the notice on fallback.</summary>
    public int? LightBarBefore { get; init; }

    /// <summary>Kind 20: the yield counter after the change.</summary>
    public int? LightYieldAfter { get; init; }

    /// <summary>Kind 20: the light bar after the change.</summary>
    public int? LightBarAfter { get; init; }

    /// <summary>Kind 20: light gained, (yieldAfter - yieldBefore) * cap + barAfter - barBefore; negative at the forge. Absent when the yield changed and the cap is unknown.</summary>
    public int? LightDelta { get; init; }

    /// <summary>Kind 20: bar points per yield (the rollover size); absent while unknown.</summary>
    public int? LightCap { get; init; }

    /// <summary>Kind 20: the grade of the notice row: 1 feeble, 2 gentle, 3 bright, 4 brilliant, 5 blinding, 6 newborn star, 7 exploding star. Absent without a grade notice.</summary>
    public byte? LightTier { get; init; }

    /// <summary>Kind 20: true when the "cannot accumulate any more" notice came (the kettle was full).</summary>
    public bool? LightFull { get; init; }

    /// <summary>Kind 20: true when the crystal forge converted the light (the kettle was emptied).</summary>
    public bool? ForgeEmptied { get; init; }

    /// <summary>Kind 20: what produced the record: 1 notice only, 2 value change only, 3 both.</summary>
    public byte? LightSource { get; init; }

    /// <summary>Kind 20: 0 no cause found, 1 one kill, 2 one FATE completion, 3 ambiguous (several candidates, none chosen).</summary>
    public byte? LightLink { get; init; }

    /// <summary>Kind 20: how many kills and FATE completions were candidates in the window.</summary>
    public byte? LightCandidates { get; init; }

    /// <summary>Kind 20, ambiguous only: the track ids of the candidate kills (at most 8, newest first).</summary>
    public Guid[]? LightCandidateTracks { get; init; }

    /// <summary>Kind 20: ms from the linked kill or FATE completion to the notice or value change.</summary>
    public uint? LightLinkAgeMs { get; init; }

    /// <summary>Kind 20, FATE link: 1 when the player stood inside the FATE radius at completion (a proxy for credit), 0 outside.</summary>
    public byte? LightFateCredit { get; init; }

    /// <summary>Runtime party size. Prefer the receipt snapshot, falling back to the roster when unavailable.</summary>
    [JsonIgnore] internal byte? PartySize { get => PartyTotal ?? field; init; }

    /// <summary>Bozja field kinds 9 and 13: death packet killer on the party roster (1 yes, 0 no).</summary>
    public byte? KillerInParty { get; init; }

    /// <summary>Kind 20: the player's party size (1 = solo), a number only.</summary>
    public byte? GroupSize { get; init; }

    /// <summary>Kind 21: a random id for one portal object in this visit (never the game's object id).</summary>
    public Guid? ObjectTrackId { get; init; }

    /// <summary>Kind 21: 1 = blue (Unstable Aetherial Node), 2 = red (Stable Aetherial Node).</summary>
    public byte? PortalColour { get; init; }

    /// <summary>Kind 21 gone record: ms from first to last sighting.</summary>
    public uint? VisibleMs { get; init; }

    // Light gain (kind 22) and notice net (kind 23). Row ids and numbers only: the notice text is never read. Kind 22 also
    // uses noticeRow, gameId, isMutated, isAdapted, form, defeatBy, defeatTrackId (the linked kill), chainNumber, chainAgeMs
    // and situation (the player context at the notice: chain timer, party rows, level, EXP buff statuses, EXP).

    /// <summary>Kind 22: 1 feeble, 2 gentle, 3 bright, 4 brilliant, 5 blinding, 6 newborn star, 7 exploding star, 8 kettle full, 9 forge converted.</summary>
    public byte? GainType { get; init; }

    /// <summary>Kinds 22 and 23: at most 6 LogMessage integer parameters. Kind 30: at most 4.</summary>
    public int[]? NoticeParams { get; init; }

    /// <summary>Kind 37: which fact (<see cref="Core.GameFact"/>).</summary>
    public byte? Fact { get; init; }

    /// <summary>Kind 37: the numbers of that message, zeros at the end left out, -1 for one that could be an actor's number.</summary>
    public long[]? FactValues { get; init; }

    /// <summary>Kind 37, fact 7: [[ActorControl category, how often]].</summary>
    public int[][]? UnreadControls { get; init; }

    /// <summary>Kind 37, fact 7: [[LogMessage row, how often]].</summary>
    public int[][]? UnreadLines { get; init; }

    /// <summary>Kind 37, fact 7: the counts are of this long, from observedAtMs on.</summary>
    public long? UnreadForMs { get; init; }

    /// <summary>
    /// Kind 37, fact 8 (<see cref="Core.PayoutOrder"/>): [number, ActorControl category, arrival in microseconds] of the message in
    /// front of a payout run. Number and arrival are those of captureSeq and captureTickUs. Absent when none came within 2 s.
    /// </summary>
    public long[]? PayFront { get; init; }

    /// <summary>Kind 37, fact 8: the same three numbers of every message in the run, in order.</summary>
    public long[][]? Payouts { get; init; }

    /// <summary>Kind 37, fact 8: the same of the message right behind the run. Absent when none came within 2 s or the visit ended first.</summary>
    public long[]? PayBehind { get; init; }

    /// <summary>Kind 22: what the light came from: 0 nothing linked, 1 a kill, 2 a FATE completion, 3 both close together (not guessed).</summary>
    public byte? GainSource { get; init; }

    /// <summary>Kind 22, FATE source: the reward tier from the kind 24 reward window: 1 gold, 2 silver, 3 bronze, 4 critical engagement. The FATE id is in <see cref="FateRewardId"/>.</summary>
    public byte? GainFateRank { get; init; }

    /// <summary>Kind 22, FATE source: ms from the FATE completion being noted to the light notice (negative when it was noted after the notice).</summary>
    public int? GainFateGapMs { get; init; }

    /// <summary>Kind 22: the light this gain added, from the kettle value before and after with 100 bar points per yield; absent when the value could not be read or the kettle filled.</summary>
    public int? GainAmount { get; init; }

    /// <summary>Kind 22: set instead of <see cref="GainAmount"/> when the kettle filled during the gain, so the true amount is at least this (the rest was lost at the cap).</summary>
    public int? GainAtLeast { get; init; }

    /// <summary>Kind 22: ms from the linked kill to the notice (0 to 3000); absent when no kill came in the 3 s before.</summary>
    public uint? GainKillGapMs { get; init; }

    /// <summary>Kind 22: kettle yield counter, from the last sample at or before the kill (else the notice).</summary>
    public int? GainYieldBefore { get; init; }

    /// <summary>Kind 22: kettle light bar, same sample.</summary>
    public int? GainBarBefore { get; init; }

    /// <summary>Kind 22: kettle yield read about 1 s after the notice. Absent when the memory read is off.</summary>
    public int? GainYieldAfter { get; init; }

    /// <summary>Kind 22: kettle light bar read about 1 s after the notice.</summary>
    public int? GainBarAfter { get; init; }

    /// <summary>Kind 22: elemental level before the kill or notice.</summary>
    public uint? GainElementalLevelBefore { get; init; }

    /// <summary>Kind 22: effective (synced) elemental level before.</summary>
    public uint? GainEffectiveLevelBefore { get; init; }

    /// <summary>Kind 22: elemental level synced flag before.</summary>
    public bool? GainSyncedBefore { get; init; }

    /// <summary>Kind 22: Eureka EXP before.</summary>
    public uint? GainExperienceBefore { get; init; }

    /// <summary>Kind 22: Eureka EXP needed for the level before.</summary>
    public uint? GainExperienceNeededBefore { get; init; }

    /// <summary>Kind 22: elemental level about 1 s after the notice.</summary>
    public uint? GainElementalLevelAfter { get; init; }

    /// <summary>Kind 22: effective elemental level after.</summary>
    public uint? GainEffectiveLevelAfter { get; init; }

    /// <summary>Kind 22: elemental level synced flag after.</summary>
    public bool? GainSyncedAfter { get; init; }

    /// <summary>Kind 22: Eureka EXP after.</summary>
    public uint? GainExperienceAfter { get; init; }

    /// <summary>Kind 22: Eureka EXP needed after.</summary>
    public uint? GainExperienceNeededAfter { get; init; }

    // FATE reward (kind 24). Numbers only: no FATE name, no player name or id. Also uses gameId (the FATE id), outcome,
    // outcomeInferred, startedAt (the FATE's game start), groupSize, playerElementalLevel / playerEffectiveElementalLevel
    // (from the shared context), x / y / z (the FATE centre) and observedAtMs (the FATE end, or the window when no end was seen).

    /// <summary>Kind 24: the FATE's level (FateContext.Level), absent when the FATE was never read.</summary>
    public byte? FateLevel { get; init; }

    /// <summary>Kind 24: the player's own job (ClassJob row id) at the end.</summary>
    public byte? PlayerClassJobId { get; init; }

    /// <summary>Kind 24: the player's own job level at the end.</summary>
    public byte? PlayerJobLevel { get; init; }

    /// <summary>Kind 24: participation rank from the reward window: 1 gold, 2 silver, 3 bronze, 4 critical engagement. Absent when no window was read or its medal value was not 0 to 3 (see <see cref="RewardMedalRaw"/>).</summary>
    public byte? RewardRank { get; init; }

    /// <summary>Kind 24: the window's medal field exactly as the game holds it, so a rank can be re-derived later.</summary>
    public uint? RewardMedalRaw { get; init; }

    /// <summary>Kind 24: the reward window data was read (the list of rewards and the rank are then present).</summary>
    public bool? RewardWindowSeen { get; init; }

    /// <summary>Kind 24: the FATE was seen reaching its end in the FATE table.</summary>
    public bool? RewardEndSeen { get; init; }

    /// <summary>Kind 24: the player stood inside the FATE radius when it ended (a proxy for taking part).</summary>
    public bool? InsideFateRadius { get; init; }

    /// <summary>Kind 24: ms from the FATE end to the window read (negative when the window came first).</summary>
    public int? WindowAfterEndMs { get; init; }

    /// <summary>Kind 24: experience shown in the window.</summary>
    public uint? RewardExperience { get; init; }

    /// <summary>Kind 24: elemental experience from the reward window. Absent when the window was not read.</summary>
    public uint? RewardElementalExperience { get; init; }

    /// <summary>
    /// Kind 9, Bozja field: the mettle gain chat row (log row 9635, amount in its second parameter) that arrived with the
    /// completion this pickup is credited to. Carried by the first pickup of that skirmish or critical engagement block only.
    /// Kind 23, row 9635: the gain of an engagement that paid no item, or of a won raid fight.
    /// </summary>
    public uint? MettleGain { get; init; }

    /// <summary>
    /// Kinds 9 and 23, paid by an engagement, duel or encounter (<see cref="LootSource"/> 3): true when the job stood at the highest
    /// level the account can reach, so the game sent no EXP. Absent means not known, never "below the cap".
    /// </summary>
    public bool? ExpAtCap { get; init; }

    /// <summary>
    /// Kinds 9 (Bozja skirmish or critical engagement credit, lootSource 2 or 3) and 24 (Bozja FATE reward): the player's own
    /// mettle buffs when the reward arrived, [[statusId, param, timeLeftDs]]. The only one known is High Morale (status 2365,
    /// "Mettle earned is increased"). An empty array means the buffs were read and none was active. Absent means unknown
    /// (records from before capture revision 35, or the status list could not be read), never "no buff". From revision 36 it is
    /// read only when the reward arrives (the item or mettle row, or the reward window for kind 24), never later.
    /// </summary>
    public int[][]? MettleBuffs { get; init; }

    /// <summary>Kind 24: the window's flag byte for the experience line, raw.</summary>
    public byte? RewardExperienceFlags { get; init; }

    /// <summary>Kind 24: the window's currency amount (gil or similar), raw.</summary>
    public uint? RewardCurrency { get; init; }

    /// <summary>Kind 24: items listed in the window: [[itemId, amount, flags]].</summary>
    public int[][]? RewardItems { get; init; }

    /// <summary>Kind 24: the window's additional (bonus) item rows: [[itemId, amount]].</summary>
    public int[][]? RewardExtraItems { get; init; }

    /// <summary>
    /// Kind 24: every item the "You obtain" notices gave in the reward period: [[itemId, total quantity, notices]].
    /// Kinds 26 and 29: one entry per received notice in time order, [[itemId, quantity]].
    /// Times line up with <see cref="ContainerNoticeMs"/> or <see cref="LootFromPairedMs"/>, respectively.
    /// </summary>
    public int[][]? ReceivedItems { get; init; }

    /// <summary>
    /// Kind 24: window items (or amounts) not received: [[itemId, missing quantity, reason]]. Reason 1 capped ("You cannot
    /// carry any more [item]." for that item), 2 inventory full, 3 unique already owned, 4 unknown (no notice explains it).
    /// Currency rows (window left side) appear here only with reason 1.
    /// </summary>
    public int[][]? NotReceived { get; init; }

    /// <summary>Kind 24: the window's currency rows (left side, flag 64, e.g. tomestones) paid straight into the currency, taken as received unless capped: [[itemId, amount]].</summary>
    public int[][]? CurrencyPaid { get; init; }

    /// <summary>Kind 24: items the notices gave that the reward window does not list: [[itemId, quantity]]. Present only when the window was read.</summary>
    public int[][]? ReceivedNotInWindow { get; init; }

    /// <summary>Kind 24: zone kind of the FATE: 1 Eureka, 2 Bozja or Zadnor, 3 Occult Crescent, 0 other.</summary>
    public byte? RewardZone { get; init; }

    /// <summary>Kind 24: how many "inventory full" notices came in the reward period.</summary>
    public byte? InventoryFullNotices { get; init; }

    /// <summary>Kind 24: how many other FATE completions were in their reward period at the same time (0 = none).</summary>
    public byte? OverlapCount { get; init; }

    // Field work capture (job 2356P). Numbers and game ids only; "who" is a category. Kinds 25, 27, 28 and the kind 10
    // and kind 13 additions below. Row ids and parameter positions: Core/FieldworkRows.cs.

    /// <summary>Kind 25: EXP points from the notice (row 9051 gain, 9052 loss); absent for level and far-below rows.</summary>
    public int? ExpAmount { get; init; }

    /// <summary>Kind 25: the bonus percent printed with a gain (row 9051, parameter index 2 = the third parameter, FieldworkRows.ExpBonusParam), raw.</summary>
    public int? ExpBonusPercent { get; init; }

    /// <summary>Kind 25: level rows 9053 and 9054: the level before and the level after, from the notice.</summary>
    public int? ExpLevelFrom { get; init; }

    public int? ExpLevelTo { get; init; }

    /// <summary>Kind 25: packet total minus amount without an event level change; otherwise the last sample on fallback.</summary>
    public uint? ExpBefore { get; init; }

    /// <summary>Kind 25: why packet EXP before is absent: 1 event level change, 2 amount exceeds total, 3 no usable packet (sample fallback).</summary>
    public byte? PktExpBeforeWhy { get; init; }

    /// <summary>Kind 25: last sampled requirement on fallback; absent on the packet path.</summary>
    public uint? ExpNeededBefore { get; init; }

    /// <summary>Kind 25: paired packet total after; fallback is the read 1 s after the notice.</summary>
    public uint? ExpAfter { get; init; }

    /// <summary>Kind 25: paired packet requirement after; sampled requirement on fallback.</summary>
    public uint? ExpNeededAfter { get; init; }

    /// <summary>Kind 25: event level notices supply before/after; without a level notice the prior level is retained. Fallback uses both samples.</summary>
    public uint? ExpLevelBefore { get; init; }

    public uint? ExpLevelAfter { get; init; }

    /// <summary>Kind 25: bits (Core.FieldworkRows.ExpFlag*): 1 zone top level, 2 gain but EXP did not move, 4 chain maximum, 8 party spread over 8, 16 FATE synced, 32 level changed at event (or fallback window), 64 EXP or level read missing. Bit 128 means a shared sample window only on fallback (then 2 and 32 are suppressed); packet values never set 128.</summary>
    public int? ExpFlags { get; init; }

    /// <summary>Kind 25: source of the elemental EXP gain, and the evidence or interruption behind that decision.</summary>
    public Core.ExpSource? ExpSource { get; init; }
    public Core.ExpSourceReason? ExpSourceReason { get; init; }

    /// <summary>Kind 25 matched FATE reward: signed notice time minus end or first reward read time.</summary>
    public long? ExpFateGapMs { get; init; }
    public long? ExpFateWindowGapMs { get; init; }

    /// <summary>Kind 25: the pinned defeat as context for source classification.</summary>
    public Guid? ExpKillCandidateTrackId { get; init; }
    public uint? ExpKillCandidateAgeMs { get; init; }
    public byte? ExpKillCandidateBy { get; init; }

    /// <summary>Kind 25: retained completion count and numeric game IDs, with a flag when candidate evidence was lost.</summary>
    public int? ExpFateCandidateCount { get; init; }
    public uint[]? ExpFateCandidateIds { get; init; }
    public byte? ExpFateCandidatesTruncated { get; init; }

    /// <summary>Kind 10: 1 chain notice (as before), 2 chain end (field work P2). Absent on records before job 2356P.</summary>
    public byte? ChainEvent { get; init; }

    /// <summary>Kind 10 chain end: 1 timed out, 2 maximum chain reached then expired, 3 zone change.</summary>
    public byte? ChainEndCause { get; init; }

    /// <summary>Kind 28: Unix ms of the KO and of the revive (absent while still dead at a zone change).</summary>
    public long? KoAtMs { get; init; }

    public long? ReviveAtMs { get; init; }

    /// <summary>Kind 28: 0 none, 1 Raise, 2 Reraise or Spirit of the Remembered, seen while dead or on the revive read.</summary>
    public byte? RaiseSeen { get; init; }

    /// <summary>Kind 28: EXP lost, from memory (EXP and level before the KO vs after the revive), when it can be worked out.</summary>
    public int? ExpLost { get; init; }

    /// <summary>Kind 28: elemental level and EXP before the KO and after the revive.</summary>
    public uint? DeathLevelBefore { get; init; }

    public uint? DeathLevelAfter { get; init; }

    public uint? DeathExpBefore { get; init; }

    public uint? DeathExpAfter { get; init; }

    /// <summary>Kind 27: the two integers typed after /xivforays mark.</summary>
    public int? MarkExperiment { get; init; }

    public int? MarkStep { get; init; }

    // Container opened (kind 26, field work P4, job 0056C). Numbers and game ids only. Also uses receivedItems (the
    // matched loot) and observedAtMs (the inventory change). Never a position. In Kugane only the fields of
    // Core.KuganeRecords are set. Rules and windows: Core/FieldworkRows.cs.

    /// <summary>Kind 26: 1 a lockbox (inventory count dropped by one).</summary>
    public byte? ContainerKind { get; init; }

    /// <summary>Kind 26, lockbox: the Item row id of the lockbox whose count dropped.</summary>
    public uint? ContainerItemId { get; init; }

    /// <summary>Kind 26: where it was opened: 1 a Eureka zone, 2 opted-in Kugane, 3 a Bozja zone.</summary>
    public byte? Place { get; init; }

    /// <summary>Kind 26: ms from the opening to each received item's exchange notice, negative when the notice came first.</summary>
    public int[]? ContainerNoticeMs { get; init; }

    /// <summary>Kind 26: bits 1 exchange inside two matching openings' windows, 2 defeat in the window, 4 exchange near a defeat, 8 exchange result discarded for full inventory.</summary>
    public byte? ContainerFlags { get; init; }

    // Kind 29: the notice and coffer sighting use Unix milliseconds; offsets use the monotonic clock.
    public long? NoticeAtMs { get; init; }
    public long? PairedAtMs { get; init; }
    public long? PairedFromNoticeMs { get; init; }
    // Recorder position, including kinds 9 and 13 at notice time. Kind 13 X/Y/Z remain the enemy position.
    public float? PlayerX { get; init; }
    public float? PlayerY { get; init; }
    public float? PlayerZ { get; init; }
    /// <summary>Kinds 9 and 13: other party members visible within 30 yalms.</summary>
    public byte? PartyWithin30 { get; init; }
    /// <summary>Kinds 9, 13 and 14: total members including the recorder (1 solo), including unloaded members.</summary>
    public byte? PartyTotal { get; init; }
    /// <summary>Kinds 9 and 13: whole yalms, rounded up, to the farthest other party member. Absent when solo or when any position is unknown.</summary>
    public int? PartyFarthest { get; init; }
    /// <summary>Kind 13, in a party: each other member as [job, level EXP goes by (0 unknown), whole yalms or null when not in sight].</summary>
    public int?[][]? PartyNear { get; init; }
    /// <summary>Kinds 9 and 23, Castrum Lacus Litore, the Dalriada and Delubrum Reginae, with <see cref="LootSource"/> 6: PlaceName row of the arena whose fight paid, the lowest when two arenas are one fight.</summary>
    public uint? FightPlaceId { get; init; }
    /// <summary>With <see cref="FightPlaceId"/>: milliseconds from the end of that fight to the item or mettle.</summary>
    public long? FightEndAgeMs { get; init; }
    /// <summary>Kinds 9, 13, 36 and 37: milliseconds to add to observedAtMs to get the server's time (Core.ServerClock).</summary>
    public int? ServerOffsetMs { get; init; }
    /// <summary>Kinds 9, 13, 14 and 36: one number for the own party that day, the same for every member (Core.PartyKey). Absent when solo or unknown.</summary>
    public long? PartyKey { get; init; }
    public float? PairDistance { get; init; }
    public long? OpenedAtMs { get; init; }
    public long? GoneAtMs { get; init; }
    public int[]? LootFromPairedMs { get; init; }
    public byte? Flags { get; init; }

    // Kind 30: level 0 is another bunny notice. Direction is English text evidence only.
    public byte? HintLevel { get; init; }
    public byte? Direction { get; init; }
}
