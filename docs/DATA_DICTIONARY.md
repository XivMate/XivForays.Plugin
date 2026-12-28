# Data dictionary

Every kind of record the plugin sends: what is in it, since when, what was wrong with it, and what it may be used for.
Kept with every capture revision. `DataDictionaryTests` fails when a kind, a field or the current revision is missing here.

The exact rules are in the [capture specification](CAPTURE_SPEC.md), the plain summary in [what we collect](WHAT_WE_COLLECT.md).
"Before the revision numbers" means it is older than the numbered revisions. A record says its own revision in its batch.

**Up to date with capture revision 95.**

## Rules for every kind

- The facts count. A link made by the plugin is a hint: linking is done again later from the facts.
- A drop goes into a rate only when its link is certain. A late reward stays open.
- An absent field means "not known", never "no" or 0. Two exceptions are written only when they are true: the burst fields and `lootChainTierCrossed`. Absent there is "no" or "not known".
- Absent can also mean that this kind or zone never has the field. The lists below say what may be there, not what always is.
- Records that wait to be sent are lost when the plugin closes or sharing is switched off.
- Not collected, by decision: rewards to other players, and bag changes other than an opened lockbox and an appraised fragment.
- Party size, jobs, levels and sync are facts about the party. No record says who somebody is.

## The party number (`partyKey`, kinds 9, 13 and 36, from revision 72, and 14 from 85)

In a party, one number for your party is sent too. It is the same for everyone in the party and new each day. Party members without the plugin are part of it. No names are sent.

One number for the recorder's own party of 2 to 8, made from the party number the game gives, the party size and the server's day (UTC). The recorder's own character, home world, language, the moment they joined and their place in the party list do not enter it. Members without the plugin are part of it through the size.

- **Absent:** solo, no party number from the game, server time unknown, and records that never carried `serverOffsetMs`. Absent is "not known", not "solo".
- **Use:** beside shared kills, never instead of them. Records of two players with the same `partyKey` at about the same time say they were in one party. A shared kill marked "mine" in one record and "my party's" in the other says the same. Processing uses both and **shows every case where they disagree** (same number but no matching side, or matching sides with different numbers). It does not silently pick one.
- **Limits:** join by number and time, not by number alone: the number can stay or come back after members change (one leaves and another joins: the same size again), and it changes at midnight UTC and when the size changes. In an alliance it covers the own party only.
- **Around midnight UTC (processing must accept two numbers there):** the day is the server's day at the moment the record is made. That can be some seconds after the event (records are held before they are written), and the server time is right to about a second (more after a game stall). So within a minute of 00:00 UTC (`observedAtMs` + `serverOffsetMs`) one party can show the old and the new number, between two members and between two records of one member. There a different number is not a disagreement and does not split the party; join on shared kills.
- **At a change in the party** two members can have different numbers for a moment (one game client already counts the new size); treat it like midnight.
- **Not yet checked in game:** that two members read the same party number, and what the game does with it when members change.

## Payout order and full purse (kinds 9 and 23, from revision 75; Southern Front and Zadnor pickups from 76)

A kill's payout messages follow each other with nothing in between, and the message directly in front of them is, as far as recorded, what paid. A death in front can still be wrong: in the recordings 4 of 48 payouts without a seen source had one, and `frontAgeUs` tells only 2 of them.

- **`bundleStartSeq`:** number (as `captureSeq`) of the first payout message of the run that holds the record's `pktSeq`. Payout messages here: actor controls 12, 109, 378, 517, 523, 2101, 2650 to the player.
- **`frontSeq`, `frontCategory`:** number and actor control category of the message directly in front of that run. Category 6 is a death: `frontSeq` is then the `captureSeq` of that enemy's kind 36 record and the `pktSeq` of its kind 13 record.
- **`frontAgeUs`:** microseconds between that message and the run's first one, as the plugin got them. Of 218 recorded kills 212 had the death under 20,000 in front and 6 above that; one death that did not pay stood 75,000 in front.
- **Absent:** no `pktSeq` (no award message), or nothing within 0.1 s in front (the source was not seen).
- **Limits:** the plugin sees actor control messages only, so a message of another type between a death and the payout is not seen; compare the death's tick with `pktTickUs`. A front that is no death is not an enemy kill. Facts for linking, not a link.
- **`purseFull` (kind 9):** `[stock, limit]` when the purse stood at its limit right after this payment. The amount may be cut off: never use it as an amount. The record still counts as a drop. Silver or gold that did not arrive at all has a kind 23 record (row 4577) instead.

## The messages of a payout run (kind 37, fact 8, from revision 77)

One record per payout run, also for a kill that pays only experience or chain. It is there to look at a kill afterwards and ask whether the link is right.

- **`payouts`:** every payout message to the player in the run, in order, each as `[number, category, arrival]`. The number is the message's `captureSeq` (in kinds 9, 23 and 25 `pktSeq`), the arrival its `captureTickUs` in microseconds. The runs are those of `bundleStartSeq`.
- **`payFront`, `payBehind`:** the same three numbers of the message directly in front of the run and right behind it. Category 6 is a death: its number is the `captureSeq` of the kind 36 record.
- **Categories:** 12 experience and chain, 109 a director step (experience, mettle, kettle light; which step is in fact 3 with the same `captureSeq`), 378 a purse, 517 a line about an item or currency (which one is in fact 1), 523 the Challenge Log, 2101 and 2650 further payout messages. A run is no proof that an item came.
- **Absent:** no such message within 2 s, or for `payBehind` the visit ended first. Never guessed.
- **Two kills in one run:** a kill out of sight that pays right behind an own one stands in the same run, with nothing in front of its part. A second category 12, or a pause between two arrivals, is the hint.
- **Deaths:** every death near you has its number and arrival in kind 36 (`captureSeq`, `captureTickUs`); its category is always 6.
- **Limits:** the arrival is when the plugin got the message, not when the server sent it. The server's step number is not known. Messages of another type than actor control are not seen, so a coffer's own message behind its payout is missing.

## Known faults by revision

| Up to | Fault | Affects |
|---|---|---|
| 53 | Delubrum Reginae: no mettle recorded | 23 |
| 55 | The text of an NPC line could hold a player's name | 33 |
| 57 | Two different fragments of one kill both without their enemy | 9 |
| 58 | A redraw of the area counted as births | 1, 15, 16 |
| 59 (58 and 59) | A Bozja or Zadnor reward called certain while a party member was away and another own item came in between | 9 |
| 60 | Rewards and deaths during a loading screen inside the zone missing, neighbours without packet fields | 9, 36, 37 |
| 61 (61 only) | `lootSilent` and `defeatSilent` can be 1 without cause | 14 |
| 62 | Chain, defeat, EXP, full bag and Delubrum mettle lines during a loading screen missing | 10, 13, 23, 25 |
| 63 (63 only) | The extra record at the end of a visit looks like 30 seconds of watching | 14 |
| 66 | Only thrown away appraisals recorded, so no rates | 23 |
| 67 (67 only) | Appraisal numbers start again when a tick changes | 38 |
| 67 | Hooks and listeners on in every zone. No record is wrong because of it | none |
| 68 (68 only) | No `zoneServerId` | 14, 19 |
| 70 | An appraisal can say kept when nobody could tell. Rare | 38 |
| 71 | Deaths above 5,000 in one visit push out older ones that were not sent yet, or are lost | 36 |
| 71 | A finished FATE often has no result (`outcome` 0), and one that ends during a teleport is stored as gone. Nothing false is stored | 7, 8 |
| 73 | A pot coffer's items without a source when the use message came after them, or when a full silver or gold purse put a message in place of the award | 9, 29 |
| 73 | `awards`: an item without an award message counted as recorded, so recorded could be higher than came, and could hide one lost award | 14 |
| 74 | An amount cut off by a full purse is stored as received and not marked | 9, 29 |
| 74 | A reward that did not fit or was already owned is stored in Eureka only (thinned) or counted for a FATE only | 23 |
| 76 | No numbers for a kill that pays only experience or chain, nor for the message behind a payout | 9, 25, 37 |
| 75 (75 only) | Bozjan Southern Front and Zadnor pickups lack the message order (`bundleStartSeq`, `frontSeq`, `frontCategory`, `frontAgeUs`) and the full purse mark (`purseFull`). Absent there says nothing about the purse. Nothing false is stored | 9 |

From 76 nothing is recorded in Delubrum Reginae (Savage) (937). No records from there is by decision, not a fault.

0.0.0.27, the version friends have, is revision 55.

## Fields that several kinds share

**Basis.** On every record: time, visit, zone and order: `kind` `observedAtMs` `visitId` `territoryId` `mapId` `captureSession` `captureSeq` `captureTickUs` `packetPath` `packetPathWhy` `playerElementalLevel` `playerEffectiveElementalLevel` `playerElementalSynced`

**Zone.** On every record but the quest kinds: weather, Occult levels and, from 92, the own resistance rank in Bozja, Zadnor and Delubrum Reginae: `weatherId` `shownWeatherId` `playerKnowledgeLevel` `playerEffectiveKnowledgeLevel` `playerResistanceRank`

**Quest.** On the quest kinds: `playerX` `playerY` `playerZ` `activeQuests`

**Target.** What was talked to: `targetKind` `objectId` `gameId` `x` `y` `z`

**Model.** Enemy type and place: `gameId` `enemyTrackId` `layoutId` `x` `y` `z` `isMutated` `isAdapted` `modelCharaId` `modelScale`

**Enemy.** Enemy levels and state: `gameId` `enemyTrackId` `layoutId` `x` `y` `z` `isMutated` `isAdapted` `modelCharaId` `modelScale` `enemyCombatLevel` `enemyElementalLevel` `enemyKnowledgeLevel` `elementId` `isInCombat` `fateId` `homePosition` `weakness`

**FateFields.** FATE or engagement: `gameId` `x` `y` `z` `radius` `startedAt` `state` `progress`

**Notice.** The line and the chain: `noticeRow` `noticeOrdinal` `chainNumber` `chainAgeMs`

**Packet.** The game's own message and who hit the enemy: `pktSeq` `pktTickUs` `pktVerdict` `pktOwnerSeq` `pktOrderDeathSeq` `pktCandidates` `pktCandidateTicksUs` `pktFateSeqs` `pktFateTicksUs` `pktFateCategories` `pktFateIds` `pktFateStates` `pktBalance` `pktAmbiguous` `pktChainNumber` `pktChainSecondsX100` `hitProof` `dmgOwn` `dmgParty` `dmgOther` `dmgUnknown` `dmgMaxHp` `outsiderTouched` `firstTouch` `outsiderActions` `dmgCoverage` `dmgPath` `dmgPathWhy`

**Recorder.** Your place and your party as counts: `playerX` `playerY` `playerZ` `partyWithin30` `partyTotal` `partyFarthest` `serverOffsetMs` `partyKey`

**Burst.** Doubts about a moment: `burstLevelChanged` `burstUnsynced` `burstOwnKo` `burstIncompleteRoster` `burstIncompleteWindow`

**Link.** The plugin's own link, a hint: `defeatBy` `defeatTrackId` `defeatAgeMs` `expLinkMethod` `expLinkCandidates` `expLinkCandidateOrdinals` `expLinkProposedOrdinal` `burstLevelChanged` `burstUnsynced` `burstOwnKo` `burstIncompleteRoster` `burstIncompleteWindow`

**Kettle.** Kettle amounts: `pktKettleYield` `pktKettleBar` `pktKettleA5` `pktKettleBaseYield` `pktKettleBaseBar` `pktAmountKind` `pktAmountWhy` `gameId` `isMutated` `isAdapted` `form` `defeatBy` `defeatTrackId` `fateRewardId` `enemyCombatLevel` `enemyElementalLevel` `enemyKnowledgeLevel`

## The kinds

### 1 EnemyAppeared: Enemy came into view

An enemy the plugin sees for the first time, with place, type and level.

- **Since:** before the revision numbers; `respawn` and `seenSpawning` for births; `arrival` from 59
- **Shared fields:** Basis, Zone, Enemy
- **Own fields:** `seenSpawning` `presentAtStart` `firstSeenDistance` `arrival` `respawn`
- **Known faults:** Before 59 a redraw of the whole area counts as births.
- **Use:** Spawn places. A birth only with `seenSpawning`, and before 59 not when many came at one moment.

### 2 EnemySample: Enemy seen again

The same enemy after a change, after 15 yalms, or every 30 seconds.

- **Since:** before the revision numbers
- **Shared fields:** Basis, Zone, Enemy
- **Own fields:** none
- **Known faults:** None known.
- **Use:** Where enemies walk, levels, changes of form. Not a count of enemies.

### 3 EnemyDied: Enemy seen dying

An enemy in view whose health reached zero.

- **Since:** before the revision numbers
- **Shared fields:** Basis, Zone, Enemy
- **Own fields:** `claim` `claimType` `lastTargetCategory` `chainNumber` `chainAgeMs`
- **Known faults:** Misses deaths out of view.
- **Use:** Places of deaths. For drops use kind 36.

### 4 EnemyDisappeared: Enemy left the view

It is no longer drawn.

- **Since:** before the revision numbers
- **Shared fields:** Basis, Zone, Enemy
- **Own fields:** none
- **Known faults:** Not a death.
- **Use:** Only to end a sighting.

### 5 FateStarted: FATE first seen

The FATE, its place and its start on the server's clock.

- **Since:** before the revision numbers
- **Shared fields:** Basis, Zone, FateFields
- **Own fields:** none
- **Known faults:** Can come long after the real start: use `startedAt`.
- **Use:** Start times, and telling whether two players share an instance.

### 6 FateUpdated: FATE changed

Progress or place changed.

- **Since:** before the revision numbers
- **Shared fields:** Basis, Zone, FateFields
- **Own fields:** none
- **Known faults:** None known.
- **Use:** How a FATE went.

### 7 FateEnded: FATE ended

That it ended, and won or lost where that is known.

- **Since:** before the revision numbers
- **Shared fields:** Basis, Zone, FateFields
- **Own fields:** `outcome` `outcomeInferred` `durationSeconds`
- **Known faults:** All revisions: the result is often not known (`outcome` 0) though the FATE was won. `outcomeInferred` true means worked out from the progress.
- **Use:** Ends of FATEs. Never a success rate from `outcome`: from revision 56 the FATE messages in kind 37 (fact 2) say it: state 7 won, state 8 failed.

### 8 FateDisappeared: FATE gone

Its entry went away or the player left.

- **Since:** before the revision numbers
- **Shared fields:** Basis, Zone, FateFields
- **Own fields:** none
- **Known faults:** All revisions: a FATE that ends during a teleport comes as this kind and not as 7.
- **Use:** Only to end a sighting.

### 9 Loot: Item, currency or mettle received

One of your own rewards, and what the plugin thinks it came from.

- **Since:** before the revision numbers; packet fields from the revisions in the capture specification
- **Shared fields:** Basis, Zone, Recorder, Notice, Link, Packet
- **Own fields:** `gameId` `objectId` `quantity` `activeRelicQuests` `lootKillChainNumber` `lootChainTierCrossed` `fateRewardId` `fateRewardCandidateId` `lootSource` `encounterId` `encounterNumber` `encounterGapUs` `mettleGain` `expAtCap` `mettleBuffs` `linkRule` `linkTable` `linkKind` `killerInParty` `killerFromNotice` `cofferProof` `cofferCandidates` `dropAnswer` `dropMixed` `challengeLogEntry` `fightPlaceId` `fightEndAgeMs` `bundleStartSeq` `frontSeq` `frontCategory` `frontAgeUs` `purseFull` `pktGapMs`
- **Known faults:** Up to 60 a reward during a teleport is missing, and the one held before it and the first after it lost packet fields. Before 58 two different fragments of one kill both have no enemy. In 58 and 59 a Bozja or Zadnor reward could be called certain while a party member was away and another own item came in between. Up to 73 some pot coffer items have no source (see the table above). When a purse is full the game says so instead of the award, and no amount is stored; when only part of an amount fits, the stored amount is that part, so it is not what the coffer held. Up to 77 fragments of Zadnor Wivre, Golem and Gagana have no enemy, because the drop table was wrong (`dropAnswer` 3, the kill is in `pktOrderDeathSeq`). From 75 such a record carries `purseFull` (Southern Front and Zadnor from 76).
- **Use:** Amounts: in the Southern Front and Zadnor count only records with `noticeRow`. One without it comes from the chat alone and can be a second copy of the same reward. Outside those two fields a `quantity` of 1 can also mean that the line named no number. The enemy only when the link is certain: `dropAnswer` 1 where that rule runs, and 2 to 4 are open, never "no drop". `dropMixed` 1: another killer's kill lay within 20 ms of the kill it would have gone to, so it is never linked; older records have no such mark and the counter on the PC works it out from the deaths. `linkTable` 3 (from 78) is a certain link to an enemy the drop table lists with other fragments: the table may be wrong. In those two fields a link with `defeatAgeMs` above 150 stays out of rates, though the plugin allows 2 seconds. `chainNumber` 0 is no chain, absent is not known. The plugin's own link is a hint. Rates: only what the ledger allows. `pktGapMs` (from 84) is the measured time from the kill's death message to the reward, in milliseconds, for `pktOwnerSeq`, or for `pktOrderDeathSeq` where the link stayed open: with it a tighter or wider limit can be tried on old records.

### 10 Chain: Kill chain

A chain line or the end of a chain.

- **Since:** before the revision numbers
- **Shared fields:** Basis, Zone, Notice, Link, Packet
- **Own fields:** `chainEvent` `chainEndCause` `chainSecondsLeft` `gameId`
- **Known faults:** Up to 62 missing during a loading screen.
- **Use:** Chain numbers and times.

### 11 Treasure: Coffer, bunny, pot or carrot in view

What it is and where.

- **Since:** before the revision numbers; `objectId` from 11
- **Shared fields:** Basis, Zone
- **Own fields:** `gameId` `objectId` `treasureKind` `treasureGrade` `x` `y` `z`
- **Known faults:** None known.
- **Use:** Places. Opening is kind 26, 29 or 37.

### 12 CriticalEncounter: Critical engagement or encounter

State, place and time of an engagement.

- **Since:** before the revision numbers
- **Shared fields:** Basis, Zone, FateFields
- **Own fields:** `secondsLeft` `joinedEncounter` `activeRelicQuests`
- **Known faults:** None known.
- **Use:** Start, end, and whether you took part (`joinedEncounter`; in Bozja and Zadnor from 87, not seen in the game there yet). Absent is "not known".

### 13 SelfDefeat: A kill the game told you about

Your kill, a party member's or another player's, as a category only.

- **Since:** before the revision numbers
- **Shared fields:** Basis, Zone, Recorder, Enemy, Notice, Burst, Packet
- **Own fields:** `stateConfidence` `stateAgeMs` `form` `enemyMatch` `enemyCandidates` `defeatBy` `noticeDefeatBy` `deathPacketDefeatBy` `activeRelicQuests` `encounterId` `syncWindow` `killerInParty` `partyNear` `partyDamage`
- **Known faults:** `partyNear` (from 95) is where members stood when the game told of the kill; level 0 when the party list had none loaded. `partyDamage` (from 95) has the limits of `dmgParty` (direct hits only, no damage over time); job and level are as at the death. Up to 62 missing during a loading screen. From 63 such a kill has no enemy outside the two Bozja fields. From 26 to 78 no damage fields in the Bozjan Southern Front and Zadnor.
- **Use:** Who made the kill. Count deaths with kind 36, not with this. In the Bozjan Southern Front and Zadnor the damage fields are there only when the kill is tied to its own death message (`enemyMatch` 6 with `pktSeq`).

### 14 RecordingActive: Recording is on

Every 30 seconds: your place, and counts of what reached the plugin next to what it recorded. `awards` and `gains` are: came, recorded, not readable, refused. From revision 74 `awards` counts as recorded only the pickups that an award message came for (a coffer's item can come without one), so equal numbers mean that no award was lost.

- **Since:** before the revision numbers; `deathPackets` from 51, `awards` 61, `gains` 63, `sinceHeartbeatMs` 64, `appraisals` 67, `recordsLost`, `partyKey`, `partyTotal` and `serverOffsetMs` 85, `listAsOfMs` and `listNone` 93, `characterNumber` and `characterNumbering` 95
- **Shared fields:** Basis, Zone
- **Own fields:** `x` `y` `z` `gameVersion` `lootListening` `lootSilent` `defeatSilent` `captureRevision` `bozjaLootRows` `zoneServerId` `deathPackets` `awards` `gains` `appraisals` `sinceHeartbeatMs` `recordsLost` `partyKey` `partyTotal` `serverOffsetMs` `listAsOfMs` `listNone` `characterNumber` `characterNumbering`
- **Known faults:** In 63 the extra one at the end of a visit looks like a regular one. No `zoneServerId` in 68, and from 69 only after the first actions near you. The counts can start again within a visit. None is sent when the plugin closes.
- **Use:** Time watched: about 30 seconds each, without those that have `sinceHeartbeatMs`. Equal counts mean that the plugin lost nothing between hearing and recording. They say nothing about what the game never sent to this player, or what was lost on the way to the server. What the plugin itself had to drop is in `recordsLost`, counted since it was started: memory full, enemy samples for the same reason, refused by the server, too large, unreadable, deaths over the limit of a visit. In 85 too large was counted under refused. `listAsOfMs` is the date of the zone's list from the server that the plugin holds; `listNone` says in one word why it holds none (`notAsked`, `waiting`, `404`, `failed`, `unreadable`, see the capture specification). The first heartbeat of a visit often says `notAsked` or `waiting`: judge a visit by its later ones. `characterNumber` (1, 2, 3... in the order first seen) and `characterNumbering` are on one heartbeat of a visit only, normally the first; give the number to the whole visit (from its time on, if a visit holds two). The pair and the upload key name one character. A new `characterNumbering` means another PC or a lost settings file: its numbers start at 1 again and are not the old ones.

### 15 EnemySpawnPose: How an enemy stands

Place, direction, model and pose for photos.

- **Since:** before the revision numbers
- **Shared fields:** Basis, Zone, Model
- **Own fields:** `fateId` `pose`
- **Known faults:** Before 59 a redraw can be marked as a birth.
- **Use:** Pictures and spawn places.

### 16 EnemyFormChange: Enemy changed form

Before and after a mutation or adaptation.

- **Since:** before the revision numbers
- **Shared fields:** Basis, Zone, Model
- **Own fields:** `beforeTrackId` `formChange`
- **Known faults:** Before 59 as kind 15.
- **Use:** Mutation and adaptation.

### 17 EnemyIdleTrack: Enemy standing for a minute

Movement and animation.

- **Since:** before the revision numbers; only with the capture pass on
- **Shared fields:** Basis, Zone
- **Own fields:** `gameId` `enemyTrackId` `layoutId` `x` `y` `z` `idle`
- **Known faults:** None known.
- **Use:** Pictures.

### 18 EnemyAggro: Enemy started to fight

Distance and state when it turned on somebody, as a category.

- **Since:** before the revision numbers
- **Shared fields:** Basis, Zone, Model
- **Own fields:** `fateId` `isInCombat` `aggro`
- **Known faults:** None known.
- **Use:** How far away an enemy notices you.

### 19 PlayerContext: Your state

Job, levels, statuses, and party members as job, level, role, foray levels and (from 95) whether a tank stance is on.

- **Since:** before the revision numbers
- **Shared fields:** Basis, Zone
- **Own fields:** `situation`
- **Known faults:** No `zoneServerId` in 68, and from 69 only after the first actions near you.
- **Use:** Party size, levels and sync at a moment. Never a person.

### 20 KettleLight: Kettle light

The light in your kettle changed.

- **Since:** 5
- **Shared fields:** Basis, Zone, Notice, Packet, Kettle
- **Own fields:** `fateId` `groupSize` `lightYieldBefore` `lightBarBefore` `lightYieldAfter` `lightBarAfter` `lightDelta` `lightCap` `lightTier` `lightFull` `forgeEmptied` `lightSource` `lightLink` `lightCandidates` `lightCandidateTracks` `lightLinkAgeMs` `lightFateCredit`
- **Known faults:** Read with the known game versions only.
- **Use:** Light amounts.

### 21 Portal: Baldesion Arsenal portal

A portal appeared or went.

- **Since:** 5
- **Shared fields:** Basis, Zone
- **Own fields:** `gameId` `objectTrackId` `portalColour` `state` `x` `y` `z` `visibleMs`
- **Known faults:** Up to 5 seconds late.
- **Use:** Portal times and places.

### 22 LightGain: Light gained

One light line with the kettle before and after.

- **Since:** 5
- **Shared fields:** Basis, Zone, Notice, Packet, Kettle
- **Own fields:** `situation` `noticeParams` `gainType` `gainSource` `gainFateRank` `gainFateGapMs` `gainAmount` `gainAtLeast` `gainKillGapMs` `gainYieldBefore` `gainBarBefore` `gainYieldAfter` `gainBarAfter` `gainElementalLevelBefore` `gainEffectiveLevelBefore` `gainSyncedBefore` `gainExperienceBefore` `gainExperienceNeededBefore` `gainElementalLevelAfter` `gainEffectiveLevelAfter` `gainSyncedAfter` `gainExperienceAfter` `gainExperienceNeededAfter`
- **Known faults:** As kind 20.
- **Use:** Light per kill or FATE.

### 23 Notice: Other game line

A line number with its numbers, where no other kind holds it.

- **Since:** 5; counter lines raw from 56
- **Shared fields:** Basis, Zone
- **Own fields:** `noticeRow` `noticeParams` `encounterId` `expAtCap` `mettleGain` `mettleBuffs` `lootSource` `fightPlaceId` `fightEndAgeMs` `pktSeq` `pktTickUs` `bundleStartSeq` `frontSeq` `frontCategory` `frontAgeUs`
- **Known faults:** In Eureka the same line comes once a minute at most, and 12 lines a minute in all. Line 3980 about a fragment is here up to 66, only for results thrown away. From 67 it is in kind 38.
- **Use:** To learn lines. Not for rates. In the Occult Crescent a job EXP line and a repeated payout line also carry `pktSeq` and `pktTickUs`: the same `pktSeq` as a kind 9 record is the same payout.
- **EXP for the job's level (lines 588, 589 and 7300):** `noticeParams` is job, amount and bonus percent. The amount is stored since 56. From 87, `lootSource` 3 and `encounterId` name the engagement, duel or encounter that paid it. Without them it is a kill's, a FATE's (the same EXP is in kind 24, count one) or could not be told. At the level cap no line comes: then `expAtCap` is true on what the engagement did pay (kinds 9 and 23). Absent is "not known", never "below the cap".
- **Not received (from 75):** a reward the player could not take, in every recorded zone, never thinned out. `noticeRow` says why and `noticeParams[0]` is the item (absent or 0: the line names none, so it is no drop by itself). Bag full: 460 1288 1289 1872 2075 4406 4658 7970 10755 10823 11596 11597. Unique item already owned: 461 1235 1241 1255 1268 1269 7002. At its cap: 1958 2173 2175 3539 4512 4575 4577. It is a drop that happened and counts in a chance, never in what was received. No amount is named. `pktSeq` and the bundle numbers link it like a pickup, when the game sent an award message.

### 24 FateReward: Reward of a FATE

Rank and rewards from the reward window, and the items that came.

- **Since:** 6
- **Shared fields:** Basis, Zone, FateFields
- **Own fields:** `activeRelicQuests` `outcome` `outcomeInferred` `durationSeconds` `fateLevel` `playerClassJobId` `playerJobLevel` `groupSize` `rewardRank` `rewardMedalRaw` `rewardWindowSeen` `rewardEndSeen` `insideFateRadius` `windowAfterEndMs` `rewardExperience` `rewardElementalExperience` `mettleBuffs` `rewardExperienceFlags` `rewardCurrency` `rewardItems` `rewardExtraItems` `receivedItems` `notReceived` `currencyPaid` `receivedNotInWindow` `rewardZone` `inventoryFullNotices` `overlapCount`
- **Known faults:** Without the window the rank is missing. A FATE without any reward for you usually has no record. In the Southern Front and Zadnor it lists what the window showed, not what arrived.
- **Use:** Rewards per FATE that paid. Not a success rate. The items can be in kind 9 too: never add the two up.

### 25 ElementalExp: Elemental EXP

One EXP line with the state before and after.

- **Since:** before revision 11 (field work)
- **Shared fields:** Basis, Zone, Notice, Packet, Link
- **Own fields:** `situation` `gameId` `form` `enemyElementalLevel` `noticeParams` `groupSize` `syncWindow` `fateRewardId` `pktExpTotalAfter` `pktExpToNext` `pktExpAmount` `pktExpBonus` `expAmount` `expBonusPercent` `expLevelFrom` `expLevelTo` `expBefore` `pktExpBeforeWhy` `expNeededBefore` `expAfter` `expNeededAfter` `expLevelBefore` `expLevelAfter` `expFlags` `expSource` `expSourceReason` `expFateGapMs` `expFateWindowGapMs` `expKillCandidateTrackId` `expKillCandidateAgeMs` `expKillCandidateBy` `expFateCandidateCount` `expFateCandidateIds` `expFateCandidatesTruncated`
- **Known faults:** Up to 62 missing during a loading screen. The source is a timing guess: `expSource` 0 is unknown and 3 is more than one possible cause.
- **Use:** Amounts where `expAmount` is there: a level change or a warning has none. The cause only with `expSource` 1, 2 or 4, and even then it is a hint.

### 26 ContainerOpened: Lockbox opened

The box and what came out.

- **Since:** before revision 11 (field work)
- **Shared fields:** Basis, Zone
- **Own fields:** `containerKind` `containerItemId` `place` `containerNoticeMs` `containerFlags` `receivedItems`
- **Known faults:** When a box gives another lockbox, that item is not in the list. A box has no record when something outside the four bags changed in the same step. So rates are not exact.
- **Use:** What a box can hold.

### 27 FieldMark: Test mark

Two numbers typed by the player.

- **Since:** before revision 11 (field work)
- **Shared fields:** Basis, Zone
- **Own fields:** `markExperiment` `markStep`
- **Known faults:** None known.
- **Use:** To find a test again.

### 28 Death: Your own death

From the knock-out to the revive, with EXP before and after.

- **Since:** before revision 11 (field work)
- **Shared fields:** Basis, Zone
- **Own fields:** `koAtMs` `reviveAtMs` `raiseSeen` `expLost` `deathLevelBefore` `deathLevelAfter` `deathExpBefore` `deathExpAfter` `groupSize`
- **Known faults:** Read every 2 seconds: a very short one is not seen. `expLost` is absent when the level changed.
- **Use:** EXP lost, without the deaths that cost a level.

### 29 BunnyCoffer: Bunny coffer

The line that a coffer was found, the coffer that fits it and what came then. `outcome`: 1 opened (worked out), 2 gone, 3 not known, 4 no coffer seen. `openedAtMs` and `goneAtMs` are milliseconds after the first sight of the coffer, not times. `noticeAtMs` and `pairedAtMs` are times.

- **Since:** 11
- **Shared fields:** Basis, Zone
- **Own fields:** `potFateId` `potContinuation` `objectId` `gameId` `treasureGrade` `x` `y` `z` `playerX` `playerY` `playerZ` `pairDistance` `noticeAtMs` `pairedAtMs` `pairedFromNoticeMs` `openedAtMs` `goneAtMs` `receivedItems` `lootFromPairedMs` `flags` `outcome`
- **Known faults:** Which coffer and which items belong to it is worked out from time and distance. `receivedItems` is absent without a coffer and empty when no item fitted.
- **Use:** Places of bunny coffers. Contents only with `outcome` 1 and `flags` 0. The items are in kind 9 too: never add the two up.

### 30 CarrotHint: Carrot hint

Direction and distance step of the hint.

- **Since:** 11
- **Shared fields:** Basis, Zone
- **Own fields:** `noticeRow` `noticeParams` `hintLevel` `direction` `x` `y` `z` `potFateId` `potContinuation`
- **Known faults:** The direction needs English text.
- **Use:** Places of bunny coffers.

### 31 QuestNote: Typed note

A typed text.

- **Since:** 12; the maintainer's own builds only
- **Shared fields:** Basis, Quest, Target
- **Own fields:** `noteText` `noteHadTargetToken`
- **Known faults:** Can hold a name. No release from 0.0.0.27 sends it.
- **Use:** Never outside the maintainer's own data.

### 32 NpcInteraction: Talked to an NPC or object

Which one and how.

- **Since:** 12
- **Shared fields:** Basis, Quest, Target
- **Own fields:** `eventId` `eventScene` `interactionTrigger`
- **Known faults:** None known.
- **Use:** Quest steps.

### 33 Dialogue: NPC line

What an NPC said.

- **Since:** 12
- **Shared fields:** Basis, Quest
- **Own fields:** `objectId` `dialogueSpeaker` `dialogueText` `dialogueChannel`
- **Known faults:** Before 56 the text could hold a player's name.
- **Use:** Text from 56 only. Older text never goes public unchecked.

### 34 QuestState: Quest step

A quest was accepted, moved on or finished.

- **Since:** 12, changed in 19 and 20
- **Shared fields:** Basis, Quest
- **Own fields:** `questId` `questSequence` `questChange` `questVariables` `noticeRow` `noticeParams`
- **Known faults:** Before 36 other quests than the four Eureka ones can be in it.
- **Use:** Quest steps.

### 35 Cutscene: Cutscene

Began or ended.

- **Since:** 12
- **Shared fields:** Basis, Quest
- **Own fields:** `eventId` `cutsceneState` `cutsceneDurationMs` `cutsceneId`
- **Known faults:** None known. From 94 `cutsceneId` is read from the game\'s cutscene scheduler; not yet checked in game.
- **Use:** Quest steps.

### 36 DeathPacket: An enemy died, from the game's message

Every enemy death near you, whoever made it, as a category.

- **Since:** 32; `deathPacketSecondBy` from 40, `serverOffsetMs` 51, `hitProof` and `enemyTrackId` 56, the damage fields 79 (Bozjan Southern Front and Zadnor only), the fight fields 84 (every ticked zone), the single hits and the own place 85, `fightAgainMs` 86
- **Shared fields:** Basis, Zone
- **Own fields:** `gameId` `pktSeq` `pktTickUs` `deathPacketDefeatBy` `deathPacketSecondBy` `deathDistance` `serverOffsetMs` `partyKey` `hitProof` `enemyTrackId` `dmgOwn` `dmgParty` `dmgOther` `dmgUnknown` `dmgMaxHp` `outsiderTouched` `firstTouch` `outsiderActions` `dmgCoverage` `dmgPath` `dmgPathWhy` `fightDamage` `fightShares` `fightBack` `fightTicks` `fightMaxHp` `fightHpFirst` `fightHealed` `fightMissing` `fightOthers` `fightSeen` `fightRoster` `fightHits` `fightHitsCut` `fightHeals` `fightHealsCut` `fightEndMs` `fightAgainMs` `playerX` `playerY` `playerZ`
- **Known faults:** Up to 84 a heal on an enemy counted as damage in the `dmg` fields. Up to 60 missing during a loading screen. All revisions: at most 5,000 a visit. After that each new one takes the place of the oldest that was not sent yet, or is lost.
- **Use:** The count of deaths near you. The same number in kind 14 `deathPackets` means that none was lost in the plugin. Not every death is one that could pay you: `hitProof` 1 to 3 is your side, 4 is others only, 5 to 7 is not known. The damage fields are there only with `hitProof` 1, and absent never means that nobody else hit it. For who did how much use the fight fields: the `dmg` fields count attacks only, not what an enemy got back from Reflect and not damage over time. `fightRoster` 1 and `fightSeen` 1 with `fightMissing` near 0 is a fight known whole. `fightHits` holds each hit as three numbers (ms since the first, attacker * 100 + side * 10 + how, amount): use it when a sum has the wrong rule in it, for example with or without reflected damage. With `fightHitsCut` the list is not whole and only the sums are. Attacker numbers hold within one record. With `fightAgainMs` the enemy gave up and was whole again: sums and `hitProof` count only what came later, the lists hold the earlier hits too. Up to 85 an earlier attempt counted in both, and `fightMissing` was too low by what the last blow was too big.

### 37 GameFact: What the game said

A message as numbers, and counts of what the plugin does not know.

- **Since:** 56; `payouts`, `payFront` and `payBehind` (fact 8) from 77
- **Shared fields:** Basis, Zone
- **Own fields:** `fact` `factValues` `objectId` `unreadControls` `unreadLines` `unreadForMs` `payFront` `payouts` `payBehind` `serverOffsetMs`
- **Known faults:** In 56 a loading screen could write a path record. Rewards to others are only a number in a count, never what or whose.
- **Use:** To link again later. Not a second reward next to kind 9 or 38.

### 38 Appraisal: Appraisal of a forgotten fragment

The fragment, the result, kept or thrown away, and how many are left.

- **Since:** 67
- **Shared fields:** Basis, Zone
- **Own fields:** `fragmentId` `appraisalResultId` `quantity` `appraisalDiscarded` `fragmentsLeft` `appraisalNumber`
- **Known faults:** In 67 the numbers start again when a tick changes. Up to 70 `appraisalDiscarded` can be false when it was not known. A reward of the same fragment within 2 ms leaves out the fragment. The last 1.5 seconds before the plugin closes are lost. All revisions: a record without `quantity` need not be a finished appraisal.
- **Use:** Rates from records with `quantity` only, and per fragment only where the fragment is there. Never together with kind 23 or 37.

### 39 EnemyCast: A skill an enemy casts

Which skill, and how long the cast is. Never at whom.

- **Since:** 91
- **Shared fields:** Basis, Zone
- **Own fields:** `gameId` `actionId` `actionType` `castMs`
- **Known faults:** Skills without a cast bar are missed, short casts can be. A missing skill proves nothing.
- **Use:** Which skills an enemy type has.

### 40 EnemyEffect: An effect an enemy puts on itself

A buff or state an enemy gave itself.

- **Since:** 91
- **Shared fields:** Basis, Zone
- **Own fields:** `gameId` `statusId`
- **Known faults:** Effects shorter than the scan can be missed. An effect the game gives no source is left out.
- **Use:** Which effects an enemy type gives itself.

### 41 EnemyLetGo: An enemy gave up a chase

Where an enemy stopped being after someone, how far that is from its place and how long it took.

- **Since:** 91
- **Shared fields:** Basis, Zone
- **Own fields:** `gameId` `enemyTrackId` `layoutId` `x` `y` `z` `homePosition` `homeDistance` `pullDistance` `chaseMs`
- **Known faults:** It also gives up when the one it was after falls or jumps down a ledge: a short chase is not its limit. A chase first seen halfway measures `pullDistance` and `chaseMs` short.
- **Use:** How far each enemy type can be pulled.

### 42 ChestPlaceEmpty: A chest place with no chest

The player passed a known chest place and no chest stood there.

- **Since:** 91
- **Shared fields:** Basis, Zone
- **Own fields:** `chestPlace`
- **Known faults:** Whether it was emptied by this player or never filled is not said. Coffer visibility was only measured from our records (about 100 yalms).
- **Use:** With kind 11, how often a place holds a chest and how soon it respawns.

### 43 LibraNothing: Libra cast and no weakness came

The player's own Occult Libra left no weakness on an enemy.

- **Since:** 91
- **Shared fields:** Basis, Zone
- **Own fields:** `gameId` `enemyKnowledgeLevel`
- **Known faults:** One cast can be resisted by chance, if the game does that: one record is not proof. A cast while the game loads is missed.
- **Use:** Which enemy types to stop asking about.

### 44 OwnUse: An own use that can kill outright

The player used Lost Assassination, Lost Death, Death L or Eagle Eye Shot L on an enemy.

- **Since:** 94
- **Shared fields:** Basis, Zone
- **Own fields:** `gameId` `actionId` `useSequence` `useResult` `useDamage` `useEffects` `enemyCombatLevel` `enemyElementalLevel` `enemyKnowledgeLevel` `enemyHp` `enemyMaxHp` `x` `y` `z` `enemyRotation` `playerX` `playerY` `playerZ` `playerRotation` `essenceStatusId` `essenceParam`
- **Known faults:** `enemyHp` is what the client holds when the result arrives; that it is from before this hit is reasoned, not yet checked in game. It can lag behind other players' hits. Places and facings are the client's own picture, not the server's. The place at the button press is not recorded. An enemy already gone from view has no state.
- **Use:** The chance to kill by health and side.

### 45 OwnUseEnd: What became of that enemy

The enemy died, left view or was still alive 5 s after the use.

- **Since:** 94
- **Shared fields:** Basis, Zone
- **Own fields:** `gameId` `actionId` `useSequence` `useEnd` `useEndMs` `useHpNext` `useHpNextMs`
- **Known faults:** Missing when the zone is left, sharing is switched off or the plugin closes within 5 s. A death does not say who dealt it.
- **Use:** Checks `useResult` and `enemyHp` of kind 44.

From 91 `respawn` of kind 1 can also tell a Bozja or Zadnor star respawning after more than 30 minutes; a star's death waits 35.
