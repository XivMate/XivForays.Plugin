# Capture specification

## Baseline before Friends release

Source audited at plugin `864a94d` and ingest `5658449`. This describes the checked-in code, not production records. The data flow is plugin → `web.xivforays.com/api/forays/` → MongoDB → BestiaryGeneration.

Both uploads require **Allow crowdsourcing** (off on a fresh config) and game collection requires a loaded local player in a matching territory and map. The baseline uses localized place-name substring checks for Eureka, Zadnor, Bozjan Southern Front and South Horn. The base URL is configurable. Every POST uses JSON (camelCase on the wire), `X-Api-Key` and `User-Agent: XivForays/<assembly version>`. No durable upload spool exists.

| Endpoint and shape | Trigger and frequency | JSON fields |
| --- | --- | --- |
| `POST /enemyposition`, array of objects | About every 5 seconds, the plugin enumerates combatant battle NPCs with positive HP and queues a nonempty snapshot. Every 3 seconds a worker attempts one batch, requeues errors and clears the queue above 10 batches. A dead NPC still present in the object table can appear as a stale row until removed. | `mobIngameId` (NPC base ID, not its runtime object ID), `mobName`, `level` (native ForayInfo level on first sight; zero can persist), `x`, `y`, `z` (world coordinates), `isAdapted`, `isMutated`, `timeStamp` (UTC epoch seconds), `element` (native numeric code as text), `isInCombat` (has target or missing HP), `hasBeenInCombat` (observed earlier), `territoryId`, `mapId`, `instanceId` (random local visit GUID). |
| `POST /fateended`, one object | Polls the FATE table every second (0.0.0.19; was every 500 ms). Tracks a Running entry with positive start epoch and nonzero position. Queues it when Ended, Failed or missing from the table, provided the territory still matches. A worker tries one row every 2.5 seconds and requeues errors. | `fateId`, `name`, `x`, `y`, `z`, `radius`, `startedAt` (game epoch seconds), `endedAt` (observed UTC epoch seconds), `instanceId` (separate random local visit GUID), `territoryId`, `mapId`, `levelId` (FATE level), `reward` (always null on this path). |

The baseline has no FATE start/progress upload. The reward module returns before it activates. The diagnostic module subscribes locally to chat and inventory changes and can log matching chat text, sender, inventory changes and FATE reward diagnostics. It does not upload them. The baseline also logs the plugin's API key locally, and the ingest service logs the key, raw request body, FATE account association and Mongo connection string.

## Baseline ingest

`ApiGuidMiddleware` checks the GUID key against the enabled keys in the account database. `ForaysController` binds a typed DTO for each POST and `MongoService` maps it into `MongoEnemyPosition` (one document per array entry) or `MongoFate` (one document per completion). Mongo fields use PascalCase and omit the unused FATE reward. Each document gets a Mongo `_id`, `OwnerKey` (the authenticated key in GUID-string representation) and `PluginVersion` (from the User-Agent). `InstanceId` is also a GUID string. Legacy uploads are append-only and can duplicate on retry after an ambiguous response.

## Baseline BestiaryGeneration reads

- `Infrastructure/CloudMongoClient.cs` opens the configured cloud collections, defaulting to `MongoEnemyPosition` and `MongoFate` in `Configuration/CloudMongoOptions.cs`.
- `Pipeline/Bestiary/BestiaryCommand.cs` uses `MongoEnemyPositionAggregateSource` in `Pipeline/Bestiary/IEnemyPositionAggregateSource.cs` for the Mongo source. It matches territory, groups by base ID, name, level, element and mutation/adaptation flags, and counts documents and distinct visit IDs. It does not use raw XYZ or loot to select the bestiary level.
- `Pipeline/Fates/IFateRecordSource.cs` streams Eureka territory IDs 732, 763, 795 and 827. It reads document and owner IDs, visit ID, territory, FATE ID/name, XYZ, radius, start/end, map and level. `CloudEnemyPositionRepository` and `CloudFateRepository` also serve typed reads for older paths. These types do not declare the new observation fields or an ignore-extra-elements attribute.
- BestiaryGeneration also has local Mongo collections, cloud sync code and log-based analysis paths. This release leaves BestiaryGeneration read-only and does not execute those paths.

## Gaps and why they matter

| Gap | Why it matters |
| --- | --- |
| Enemy elemental level | A zero or stale value leaves many Eureka enemies without a reliable level and makes comparisons to player level unreliable. |
| Player elemental and effective sync level at kills and loot | Separates level-gap effects from synchronization when measuring where drops stop. Requires explicit kill/loot attribution, including no-drop kills. |
| Mutation and adaptation | Base and transformed mobs need separate level/drop distributions. The baseline selects one status and misspells the name in the adaptation branch. |
| Weather on each observation | Allows weather-conditioned spawns, transformations and rewards to be compared. |
| Enemy appearance, disappearance and movement | First/last visible positions and paths help distinguish spawn points, roaming and possible respawn timing. Client visibility alone cannot prove server spawn or despawn. |
| FATE start, update and end with centre/radius | Supports overlap, geography, progress and duration analysis. Missing visibility must be distinguishable from a confirmed end. |
| Coffer, bunny, pot and carrot positions and grades | Maps find/reward locations and helps separate routes and rewards by grade. |
| Chain number | Separates chain effects from level, weather and mutation effects in drop analyses. |
| Occult Crescent knowledge levels and Critical Encounters | Enables later comparisons of enemy/reward level gaps and CE timing and geography. |

## Friends release capture

Recording remains opt-in. The zone gate (`Core/ForayZones.cs`, 0.0.0.12) uses territory IDs for the four Eureka zones (732, 763, 795, 827), Bozjan Southern Front (920), Zadnor (975), Delubrum Reginae normal and Savage (936, 937) and both Occult Crescent Horns (1252, 1346). Any map layer owned by the zone is accepted: the Baldesion Arsenal (maps 520-527 in 827), Castrum Lacus Litore (616 in 920), the Dalriada (673-675 in 975), the Delubrum floors (641-647, shared by 937) and the Forked Tower (Tower of Blood 968-990 in 1252, Tower of Magic 1136-1191 in 1346). Eureka Orthos (1099-1108, 1124) is excluded. A loaded character outside zone transitions is required. `XivForays.Plugin.Tests/GameSheetTerritoryTests.cs` checks the IDs against the local game sheets. A shared random visit ID resets at territory changes. It identifies one recorder's visit, never a shared server instance. No transition synthesizes a kill or event end.

The original two POST routes retain their JSON shape and collection layout. Live enemy rows refresh the native foray level at each sample and drop stale dead rows. Zero still means the native value is unavailable. Mutation and adaptation are checked independently against status IDs resolved from the English game sheet. The legacy FATE endpoint still accepts observed disappearance as a completion and uses the initial centre and radius for compatibility.

### One recorder per game process (single-instance lease)

Two copies of the plugin loaded in one game (a development and a release copy, or a reload leftover) used to record the same visit twice. One copy now records; the others stand by. Two game clients are two processes and both keep recording.

- Store: a process-wide slot, an AppDomain data entry holding two 64-bit numbers: owner token (random, 0 means free) and last renew (clock milliseconds). Changed with Interlocked compare-and-swap. No kernel objects, no names, nothing about the character or account is stored.
- Timings: acquire at load; the holder renews every 1 s from the frame update (in any territory); a standby copy retries every 2 s; a lease is stale at 10 s without a renew.
- Stale takeover guard: a copy takes over a stale lease only if its own previous tick was under 5 s ago (a longer gap is a hitch that paused every copy, not a death; this is separate from the 2 s retry interval) and only after 2 consecutive stale checks.
- Release: Dispose marks the copy disposed first (a leaked frame handler can never take the lease again), then sets the token to 0 only if it is its own, so a reload hands over at once. A leaked copy that stops ticking is taken over after the stale limit.
- Fail open: if the slot cannot be created or has an unexpected shape, the copy records as before and logs one warning.
- Gated while in standby: IsInRecordableTerritory, IsInQuestRecordingTerritory, IsInKuganeOptIn and LockboxPlace (so the enemy, FATE, signal, quest, lockbox, death and action hooks all stop), plus a backstop in ObservationService.TryRecord. Records already queued stay queued and keep uploading; nothing is cleared.
- Eligibility: a copy contends for the lease, and keeps it, only where it would record: data sharing on and the current territory is one of its recorded scopes (its content ticked, its quest opt-in, or the Kugane lockbox opt-in). Otherwise it gives the lease up at once, so a copy with Eureka off cannot block a copy with Eureka on. A plugin that is being disposed admits nothing, whatever its lease says. Standby means another live copy owns the slot: a copy that gave the lease up (it left its recorded zones) still admits the flush of the visit it just left, because the slot is free; with two copies this can at worst duplicate, never lose. Taking its own free lease back is not a takeover and starts no extra visit. The gate also checks the slot at the moment of capture, not a cached state, so a copy taken over stops recording immediately.
- Handover loss: after a stale takeover (10 s without a renew) state the displaced holder had open (an open death, pending EXP, a burst) is dropped, not handed on; the new holder records from its own view. When a copy gives the lease up itself (it left the zones it records), the visit-end flush of the visits it recorded in is still queued, even if the other copy took the lease within the second before the flush (a bounded list of visit ids; fresh capture is never authorized this way). A copy displaced by a takeover before it could release gets no such authorization. A lone copy never loses that flush (a free slot admits). A plugin reload still clears the records not yet sent and the capture state held in memory, exactly as before this change; the lease only makes the hand-over to the other copy immediate.
- Free slot (decided limit, 9 Dec): while nobody holds the lease (both copies outside their scopes), both may admit for up to about 2 s until one acquires; the worst result is a short duplicate, never a loss, and a lone copy needs this so it can flush the visit it leaves. A grace hold before a free slot admits was considered and not built: it would trade a rare short duplicate for a possible short loss.
- Slow frames (decided limit, 9 Dec): a standby copy takes over a dead holder only if its own ticks are under 5 s apart; with frames 5 s or more apart (a frozen game) it never does. This is pathological and accepted.
- Visit id: taking the lease over, or losing it, starts a new visit id, so modules close what they hold as on a zone change. A visit started this way is not a zone entry.
- Debug tab: "Recording: standby, another copy of XivForays is recording in this game", and a lease line (holder, standby or fail-open, takeovers).
- No upload format change. Consumers that merge world events across one sender's concurrent visits need instance evidence (same FATE start time, same NM spawn time), not sender, zone and time alone.
- Evidence: pure logic and tests (`RecorderLeaseTests`). Not yet validated in game with two loaded copies.

### Versioned observations

Kettle validation: release and development builds allow game builds `2026.11.03.0000.0000` and
`2026.11.25.0000.0000` in Pagos and Pyros. On each light notice and 1 s tick, local
development logs record the raw director and block addresses plus yield and bar. Observer record kinds 20 and 22
append `director`, `block`, `yield`, `bar`, `unverified=1`, preserving existing fields and their order. Missing values
are `-`. These raw addresses are not uploaded. Debug shows `kettle value read: unverified` while enabled. The gate,
failure handling and remaining in-game checks are described in [kettle light](KETTLE_LIGHT.md).

`POST /api/forays/observations` carries an object with `schemaVersion: 1`, a random `batchId` GUID and an `observations` array of 1–256 typed records. JSON property names use camelCase. Omitted optional fields mean unavailable or inapplicable. Every record carries numeric `kind`, `observedAtMs` (UTC Unix milliseconds), `visitId`, `territoryId`, `mapId` and optional `weatherId` and `shownWeatherId`. `weatherId` is the CALCULATED weather: the standard Eorzea weather hash of the UTC time (8 Eorzea hour periods) against the zone's weather rate table (TerritoryType.WeatherRate, read from the game sheets at runtime; cumulative rates), so it is correct even when the client shows a different weather (for example while the Ovni NM is up in Hydatos). `shownWeatherId` is the weather row the client is showing; it is absent when none, and differs from `weatherId` when the game overrides the display. Before this change `weatherId` was the live client weather row. In Eureka, player context includes current and effective elemental levels and a synced flag when available. In Occult Crescent, it includes current and effective Knowledge Levels. Both values come from the game's content-value keys. No generic job level substitutes for an unavailable elemental or Knowledge Level.

| Kind | Trigger and specific fields |
| --- | --- |
| 1–4 enemy appeared / sampled / died / disappeared | Scan every 500 ms (local). A sample is recorded only when elemental/Knowledge Level, mutation/adaptation, model ID or scale changes, when the enemy moved 15 yalms since its last record, and once every 30 seconds per live enemy (0.0.0.12; was every 5 s). Includes base ID (`gameId`), random `enemyTrackId`, XYZ, `modelCharaId` and `modelScale` (0.0.0.12), applicable elemental/Knowledge Level and element ID, combat level, mutation/adaptation flags and current combat heuristic. A visible transition to zero HP produces a death. Disappearance uses the last observed XYZ and the time/weather when loss was noticed. Visits do not share enemy IDs. |
| 5–8 FATE first seen running / updated / terminal / disappeared | Poll every second (0.0.0.19; was every 500 ms). Includes FATE ID, observed centre/radius, game start epoch seconds, progress and state. Emits an update on progress or geometry changes. Ended/Failed is terminal. A missing or replaced entry is a separate observation. |
| 9 loot | Item and quantity from LogMessage rows 657, 3538 and 3599 or the loot chat notice (from 0.0.0.23 in any client language: the loot channel, from the local player, with exactly one item link is an item pickup; the quantity is the number printed outside the item name, else 1; English text that is not "You obtain" is never taken, except the own-name form: when the chat shows the player's own name, "[own name] obtains ..." with the name in full ("First Last"), "First L.", "F. Last" or "F. L." form (the Log Window "Name Display Type" setting: the game writes "You" only when the name it would print equals the full name, so Surname Abbreviated, Forename Abbreviated and Initials print the abbreviated own name) is read as "You obtain ...", compared in memory with the local player's name and never stored, and only on a line the game tags as the local player's own (the chat source tag; a party member whose abbreviated name or initials equal ours is tagged as not ours and refused) (capture revision 22; the old item rows 657, 3538 and 3599 are not seen for item pickups; from capture revision 23 in Eureka the game message rows 1232 and 1233 (item, quantity; 1232 carries none) and 2071 and 2072 (FATE reward lines) are the first item route in every client language and the chat line is the fallback, paired by item and quantity so a pickup is one record, see [Item pickup rows](#item-pickup-rows-capture-revision-23)); no text is kept or sent), with `noticeRow` when structured, and the receiver's `chainNumber` and `chainAgeMs` at receipt. A FATE finish within the 5 s window supplies `fateRewardCandidateId` and leaves the item source open. The player reward window can support the item in kind 24. For Eureka loot from the chat line or other rows, keep the source open even when there is only one local kill, since a party drop outside view can produce the same receipt; a pickup from row 1232 or 1233 whose award packet links to one death is tied to that enemy (a Linked row carries `defeatTrackId` and the `pkt*` fields but not `defeatBy`, and keeps `expLinkMethod` open; verdicts 3 and 4, GroupedDeathAndFate and FateAssociated, leave `defeatTrackId` empty; `pktCandidates` lists at most 8 deaths, oldest first). When the chat line comes before its row, the row enriches the record the chat made while it is still in the 1 s burst hold (row id, row tick, award packet pairing and so the kill link and FATE id); if that record already left the hold the row is counted in Debug as "row after chat, record gone" and the record stays chat-only with its open link. Elsewhere a single local defeat within 5 s can supply `defeatTrackId`, `defeatBy` and `defeatAgeMs`. Multiple candidates leave the source open. An accepted link can wait up to 1.5 s for the enemy lookup and retains the receipt's original `observedAtMs`. Capture revision 17 adds `lootKillChainNumber` and `lootChainTierCrossed` for loot with a defeat track. See [Defeat, EXP, chain and loot notice linking](#defeat-exp-chain-and-loot-notice-linking). |
| 10 chain | The EXP chain notice (LogMessage row 549 or the matching English fallback) contributes the chain number and current context. From 0.0.0.15 it carries `defeatTrackId` / `defeatAgeMs` / `defeatBy` when linked. Capture revision 15 uses an independent newest-first queue and keeps uncertain matches open. See [EXP and chain defeat pairing](#defeat-exp-chain-and-loot-notice-linking). From the field work build: `chainEvent` 1 = an "EXP chain #n" notice (absent before), 2 = chain end. A chain end has `chainNumber` = the last notice number this visit (absent if none was seen), no `chainSecondsLeft`, no defeat link, and `chainEndCause`: 1 timed out, 2 the maximum chain (a notice with 0 seconds left; never the number alone) was reached and then expired, 3 the visit changed while the chain could still run (a chain whose timer had already run out when the change was seen ends as 1 or 2 at its estimated expiry). A notice whose seconds parameter is missing has no `chainSecondsLeft`. Its time is the latest evidence (a running timer sample, UIState.Chain on the 1 s signal tick, or a chain notice) plus its remaining seconds, capped at the sample or notice that saw the end; for cause 3 the last running sample, with the old visit's context. A notice that starts a new chain between two samples ends the old chain first; a chain seen only on the timer that ran out before a new chain's notice ends at its estimated expiry with no `chainNumber`. Unticking the zone's content clears a followed chain without a record. An end clears the sampled chain number and age for its current visit. Until the next notice, chain readings (including kinds 9, 13 and 25) are 0 with no age even if the timer is running. An end from a departed visit does not clear the current visit's chain. An end clears eligible defeats through the supported expiry. With an uncertain boundary, nearby defeats stay eligible as open proposals. Earlier chain notices awaiting enemy resolution keep their saved evidence. |
| 11 treasure | Poll every second. Reports recognized coffers, Happy Bunnies, pots and carrots by base ID and world XYZ. From capture revision 11, every record includes `objectId` (unsigned 64-bit runtime treasure object ID). Bunnies report only their first sighting while present in the object table and report again if they leave and return. Coffers, pots and carrots report on first visibility or movement of at least two world units from the last record. `treasureKind` 1/2/3/4 means coffer/bunny/pot/carrot. `treasureGrade` 1/2/3 means bronze/silver/gold where the model or static name identifies it. Missing grade means unknown or inapplicable. |
| 12 Critical Encounter | Poll native dynamic events every second in the Horns and, from 0.0.0.12, in Bozjan Southern Front and Zadnor (the Bozja director's `DynamicEventContainer`; verify in game). Emits first visibility, changed state/start/progress/geometry and an inactive edge if an entry disappears. Includes dynamic event ID, native start timestamp, seconds left when present, progress, state and marker centre/radius when populated. State values 0/1/2/3 mean inactive/register/warmup/battle. |
| 13 self defeat | A LogMessage row 557 or matching English self-defeat notice, with player levels and weather. `defeatBy` is 1 for own, 2 for party and 3 for another player. `noticeDefeatBy` preserves the notice category. A unique compatible ActorControl death event supplies the enemy entity and, when recognised, `deathPacketDefeatBy`. A category conflict or unresolved overlap keeps the original notice category and omits the enemy track. The resolved fields are `enemyTrackId`, `gameId`, `layoutId`, `form` (bits 1 mutated, 2 adapted), `isMutated`, `isAdapted`, levels, XYZ and `fateId`. `enemyMatch` is 0 none, 1 historical single-name match, 2 nearest name match, 3 unique fresh corpse without a name match, 4 nearest fresh corpse without a name match, 5 weak single-name corpse, 6 ActorControl death, or 7 open ActorControl evidence. `enemyCandidates` counts eligible enemies. The visible-corpse fallback samples for up to 1.5 s when the hook is installed and preserves any ambiguity found during retries. Named notices require a name match. Nearest and unnamed fallback matches keep the match evidence without claiming an enemy track. In Pagos and Pyros, the defeat uses its death's chain packet when linked or supported by the display ownership fallback below, with the receiver chain otherwise retained and the notice-based age unchanged. |
| 14 recording active (0.0.0.12) | Every 30 seconds while recording: the local player's own XYZ plus the shared context (zone, map, weather, EL/KL, visit ID). No name, content ID, job or world. Absence of a spawn while heartbeats exist means someone was watching. From 0.0.0.15: `lootListening` (the loot and defeat notice hook is attached), so a kill with no loot record can count as "no drop". |
| 20 kettle light (0.0.0.18, Pagos and Pyros only) | LogMessage rows 9020 to 9027 (grade of light, 9027 = kettle full), 3743 (forge converted the light) and, when the value source can be read, a change or a drop (forge) of the kettle yield or bar. `noticeRow`, `lightTier` (1 feeble to 7 exploding star), `lightFull`, `forgeEmptied`, `lightYieldBefore`, `lightBarBefore`, `lightYieldAfter`, `lightBarAfter` (the game's kettle yield counter and light bar, raw), `lightDelta` (light gained: (yieldAfter - yieldBefore) * cap + barAfter - barBefore; absent when the cap is unknown or the yield dropped), `lightCap` (bar points per yield: 100, from 0.0.0.20; a forge drop gives no `lightDelta`), `lightSource` (1 notice, 2 value, 3 both). Link, 3.5 s window (a FATE completion noted up to 2 s after the change still counts, from 0.0.0.20): `lightLink` 0 none, 1 one kill, 2 one FATE completion, 3 ambiguous, with `lightCandidates` (and `lightCandidateTracks` when ambiguous), `lightLinkAgeMs`. Kill link: `gameId` (bnpc), `enemyCombatLevel`, `enemyElementalLevel`, `form`, `isMutated`, `isAdapted`, `defeatBy`, `defeatTrackId`, `chainNumber` and `chainAgeMs` (chain at the kill). FATE link: `fateRewardId`, `lightFateCredit` (1 inside the FATE radius at completion). `groupSize` (1 = solo). Ambiguous and unlinked records carry the chain at the light message. Kind 13 records in Pagos and Pyros use the same-kill packet chain when available and retain the notice-based `chainAgeMs`. The record is finished 1.6 s after the notice so late-resolved kills can link; its `observedAtMs` is the notice time. |
| 21 Baldesion Arsenal portal | Scanned every 5 seconds (0.0.0.19; was every second), so the appear time can be up to 5 seconds late. Only on the Hydatos field map (territory 827, map 515), only while Eureka recording is ticked. An event object with base ID 2009726 ("Unstable Aetherial Node", blue) or 2009727 ("Stable Aetherial Node", red) entering the object table records `state` 1 once per object per visit, with `gameId` (the base ID), `portalColour` (1 blue, 2 red), world XYZ, `objectTrackId` (a random id for that object in this visit, never the game's object id) and the shared context (`weatherId`, `visitId`, `observedAtMs`). An object that is out of the table for 7.5 seconds (more than one scan; was 5 seconds) records `state` 0 with its last position, `observedAtMs` set to the last time it was seen, and `visibleMs` (first to last sighting). The same object back at the same spot (within 1 yalm) is the same appearance and is not recorded again, so a draw-range flicker adds nothing; the same object id at another spot is a new appearance. Leaving the field map closes any open portal. Out of draw range also removes an object from the table, so a gone record means "no longer visible", not "closed". |
| 22 light gain (0.0.0.18) | Eureka light, Pagos and Pyros. On each light LogMessage row (9020 to 9026 feeble to exploding star = `gainType` 1 to 7, 9027 kettle full = 8, 3743 forge converted = 9; row ids only, no text) the amount is captured at the notice; the existing 1800 ms hold still finishes the other context fields. Carries `noticeRow`, `noticeParams` (integer parameters), the linked kill when one came 0 to 3000 ms before (`gameId`, `isMutated`, `isAdapted`, `form`, `defeatBy`, `defeatTrackId`, `gainKillGapMs`), `chainNumber` / `chainAgeMs`, `gainYieldBefore` / `gainBarBefore` / `gainYieldAfter` / `gainBarAfter` (the kettle value read from game memory, read only, verified game build 2026.11.03.0000.0000, plus the development-only unverified allowance above; absent when off), elemental level, effective level, synced flag, EXP and EXP needed before (`gain*Before`) and after (`gain*After`), and `situation` (the kind 19 context at the notice: chain timer, last chain number, party rows as numbers, level, allow-listed statuses including the EXP buffs). No world, name or id. From 0.0.0.20 it also carries the source of the light: `gainSource` 0 nothing linked, 1 a kill, 2 a FATE completion, 3 a kill and a FATE close together (not guessed); for a FATE, `fateRewardId` (the FATE id), `gainFateRank` (the kind 24 reward window tier: 1 gold, 2 silver, 3 bronze, 4 critical engagement; absent until the window has opened) and `gainFateGapMs` (ms from the FATE completion being noted to the light notice, negative when it was noted after; the window is 3.5 s before to 3 s after). A FATE-only gain has no `gameId` and no `chainNumber`. `gainAmount` is the light the gain added: (yieldAfter - yieldBefore) * 100 + barAfter - barBefore, exact when the value was read and the kettle did not fill (the bar runs 0 to 100 and carries into the next yield, so a gain that crosses the max is computed exactly); when the gain filled the kettle (yield 9, the bar is then set to 100) `gainAmount` is absent and `gainAtLeast` is the least it can have been. These sample-based values are the fallback only. With a paired kettle packet, the amount is fixed at the notice as described below. |
| 23 notice net (0.0.0.18) | Eureka zones only. Every other LogMessage row id (from capture revision 23 not the item rows 1232, 1233, 2071 and 2072, which are kind 9) with its integer parameters (`noticeRow`, `noticeParams`), numbers only, no text. The same row and parameters are sent once per 60 s and at most 12 records leave per minute. Exists so a wrong light row can be found afterwards. |

| 24 FATE reward (0.0.0.19, captureRevision 6) | One record per FATE completion of the local player, finished 11.5 s after the first sign of the FATE finishing (the 10 s reward period, the 1 s loot hold and a 0.5 s grace) (the FATE table end or the reward window, whichever is first) or at once when the visit changes. Sources: (1) the FATE reward window: the front entry of the game's reward queue (FFXIVClientStructs `AgentFateReward.Rewards[0]`, read only, no hook, no call), read when the `FateReward` addon sets up or refreshes, and by polling at most once a second only while a FATE the player stood inside has ended and its window has not been read yet (inside the reward period); there is no constant polling; only entries of reward type FATE with a nonzero FATE id and at most 5 item rows are used; (2) the FATE table (`FateEnded`, kind 7, same time): FATE level, outcome, centre, radius, start; (3) the loot notices (kind 9: the item rows 2071 and 2072 by FATE id, LogMessage rows 657, 3538, 3599 and the loot chat notice, English text on an English client, any language otherwise): every item received. Loot records linked to a kill are never used, and the item rows 1232 and 1233 (kill and coffer drops) are never FATE reward items. Fields: `gameId` (FATE id), `fateLevel`, `outcome` (from the window when seen, else the end), `outcomeInferred`, `startedAt`, `x` `y` `z` `radius` (FATE centre and radius, only when the end was seen), `rewardEndSeen`, `rewardWindowSeen`, `windowAfterEndMs` (negative when the window came first), `insideFateRadius`, `rewardRank` (1 gold, 2 silver, 3 bronze, 4 critical engagement, from the window medal value 0 to 3; absent for any other value), `rewardMedalRaw` (the window's medal field as held, to re-derive the rank), `rewardExperience`, `rewardElementalExperience` (from capture revision 10, the window's elemental EXP, absent when the window was missed), `rewardExperienceFlags`, `rewardCurrency`, `rewardItems` (`[[itemId, amount, flags]]`), `rewardExtraItems` (`[[itemId, amount]]`), `receivedItems` (`[[itemId, total quantity, notices]]`, empty when none), `notReceived` (`[[itemId, missing quantity, reason]]`, only when the window was seen: listed item rows minus received; reason 1 capped, 2 inventory full, 3 unique already owned, 4 unknown. Capped = a "You cannot carry any more [item]." chat notice naming that item in the reward period (real sample: "You cannot carry any more Allagan tomestones of poetics.", chat code 083C; the sheet rows with that text are 1958, 2173, 2175, 3539, 4512, 4575, 4577, 5236, 5254 and which one the FATE window uses is NOT sourced, so the English text is matched; from capture revision 18 the item is the link when present, else the currency name in the text (poetics, item 28), else the English item name). Inventory full = any inventory-full row in the period. Unique = English text "Unable to obtain ... You already possess one of that unique item." (sheet rows 461, 1235, 1241, 1268, 1269; wording from the sheet, no live sample). Reasons are chosen per item in that order: capped for that item, then inventory full, then unique, else unknown), `currencyPaid` (`[[itemId, amount]]`: the window's left-hand currency rows, identified by flag bit 64 in `rewardItems` (item 28 tomestones had flags 64 in two live windows); the game pays them straight into the currency with no "You obtain" line, so they are counted as received unless a capped notice names that currency, in which case they appear in `notReceived` with reason 1 instead. All other rows (`rewardItems` without the flag, and `rewardExtraItems`) are items and need a notice), `receivedNotInWindow` (`[[itemId, quantity]]`: items the notices gave that the window does not list; only when the window was read), `rewardZone` (1 Eureka, 2 Bozja or Zadnor, 3 Occult Crescent, 0 other), `inventoryFullNotices` (LogMessage rows 460, 1288, 1289, 1872, 4406, 4658, 7970, 10823, 11596 in the reward period, row ids only), `overlapCount` (other FATE completions with an overlapping reward period), `playerClassJobId` and `playerJobLevel` (own job at the end), `groupSize` (party size, 1 = solo) and the shared context (`playerElementalLevel`, `playerEffectiveElementalLevel`, `playerElementalSynced`, zone, map, weather, visit). Loot notices are considered from 3 s before to 10 s after the first sign. Items are assigned by one policy. A kind 9 record with a packet FATE id (`fateRewardId`) is credited only to the completion with exactly that FATE id; when none is pending, or its period does not fit, the item stays unassigned (never another FATE, never the nearest by time). A reward row (2071, 2072) without a unique FATE id is never credited to any completion; the reward window's item list is never used for row loot. A record from the loot chat line alone (no row, the fallback when rows never came) keeps the earlier rule: an open receipt is credited only when one overlapping player reward window lists the item and supports its quantity. A finishing FATE by itself supplies no item credit. A record is sent when the window shows a success or any item, or any item was received, or the FATE ended successfully with the player inside the radius; a failed FATE with an empty window, or a FATE watched from outside the circle with nothing received, produces nothing. The window must be read in the zone: leaving before the window arrives loses the window and keeps the end and the notices. Numbers only; the FATE name in the window entry is never read. In dev builds only (from 0.0.0.20), a local copy of each window read and each record (numbers only) goes to `fate-rewards.log` in the plugin config folder; This diagnostic file is development-only. |
| 25 elemental EXP (field work; Eureka only) | One record for every LogMessage row 9051 (gain), 9052 (loss), 9053 (level up), 9054 (level down) and 9061 (far below the recommended level) while recording. These rows stay out of the kind 23 net. `noticeRow` and `noticeParams` are raw. `expAmount` and `expBonusPercent` use parameter indexes 1 and 2 for 9051 and 9052. `expLevelFrom` and `expLevelTo` use indexes 1 and 0 for 9053 and 9054. Capture revision 16 keeps timing-based kill gains open. A settled defeat, when independently supported, supplies `defeatTrackId`, `defeatAgeMs`, `defeatBy`, `gameId`, `enemyElementalLevel` and `form` where available. See [EXP and chain defeat pairing](#defeat-exp-chain-and-loot-notice-linking). The record also carries `chainNumber`, `chainAgeMs`, `groupSize` and `situation` (the kind 19 snapshot at the notice, with the current world omitted). The last 1 s sample before the notice supplies `expBefore`, `expNeededBefore` and `expLevelBefore`. The first sample of the same visit at or after the notice plus 1000 ms supplies `expAfter`, `expNeededAfter` and `expLevelAfter`. `expFlags` describe the existing context and samples. 1 at the zone's top level, 2 printed gain but memory EXP did not move, 4 chain at maximum, 8 party level spread over 8, 16 synced, 32 level changed, 64 a read missing, 128 shared sample window (bits 2 and 32 are omitted in that case). From capture revision 8, read `expSource` and `expSourceReason` before using the defeat or chain evidence. See [Elemental EXP source](#elemental-exp-source-kind-25) below for the fields, rules and bounds. |
| 26 container opened (field work) | A tracked Eureka lockbox (Item ids 22508 Anemos, 23142 Pagos, 23379 Cold-warped, 24141 Pyros, 24142 Heat-warped, 24848 Hydatos, 24849 Moisture-warped) whose inventory count drops by exactly one in one frame (Dalamud IGameInventory.InventoryChangedRaw, net over the frame's slot changes). An exchange of that lockbox in the same visit must occur within 3 s before or after the inventory change. Each notice is used once and the nearer opening of the same lockbox wins. LogMessage rows 1946 and 1948 say "[quantity] [item] exchanged for [quantity] [item]." Row 3980 adds "[item] was discarded due to lack of inventory space." The English system-message fallback uses the source item link or name and the result item link or unambiguous Item sheet name. The routes are paired by visit, source, result and quantity within 3 s. Logogram appraisals and ordinary loot are excluded. `containerKind` 1 (lockbox), `containerItemId`, `place` (1 Eureka zone, 2 Kugane), `receivedItems` [[itemId, quantity]] in notice order, `containerNoticeMs` (ms from the opening to each received item's notice, negative when the notice came first), `containerFlags` (1 exchange inside two matching openings' windows, 2 defeat inside the opening's window, 4 exchange within 3 s of a defeat, 8 exchange result discarded for full inventory). A separate discard line can mark the preceding exchange of that item in the same visit within 3 s. Discarded results are omitted from the received lists. An opening with only a discarded result has both lists empty and flag 8 set, which represents the same inventory-full reason as kind 24's `notReceived` reason 2. Eureka records add shared context. Kugane (TerritoryType 628) requires **Record lockbox openings in Kugane**, off by default. Its record fields are kind, observedAtMs, visitId, territoryId, mapId, place, containerKind, containerItemId, receivedItems, containerNoticeMs and containerFlags. Quest records at 628 pass their own gate, described below. |
| 27 field mark (field work) | Typed as `/xivforays mark <experiment> <step>`: two whole numbers 0 to 9999, no free text. The shared context (time, visitId, territory, map, weather, elemental or knowledge levels) plus `markExperiment` and `markStep`. Recorded only while recording (sharing on, in a ticked and recordable zone with a loaded local player). The command replies in local chat. The checklist buttons use experiment `40` and step `level * 100 + task id`. See the [checklist task ids](#data-capturing-checklist-version-1). |
| 28 death (field work) | One record per death of the local player seen by the 2 s player context read while recording in a foray zone (a KO and revive between two reads is not seen; the tracker arms only after an alive read in the visit). `koAtMs` (first read with dead true; also `observedAtMs`), `reviveAtMs` (first read after with dead false; absent when the visit ended while dead), `raiseSeen` (0 none, 1 Raise, 2 Reraise, Reraiser, Lost Reraise or Spirit of the Remembered seen while dead or on the revive read. The allow-listed IDs are resolved by English name from the Status sheet, where Spirit of the Remembered is row 1641), `deathLevelBefore` / `deathExpBefore` (last alive read before the KO), `deathLevelAfter` / `deathExpAfter` (the read after the revive read when it has both level and EXP, else the revive read), `expLost` (before minus after from level and EXP pairs taken from one read each, same level; 0 when none; absent when no complete pair or the level changed), `groupSize`, the shared context at the KO. A death open at a visit change is recorded at once with the old visit's context. Unticking the zone's content clears an open death, pending kind 25 notices and a followed chain without a record; records finished before stay queued. |
| 29 bunny coffer (capture revision 11) | One record per coffer-found notice (LogMessage row 9002 or 10985, or the matching English system text). Links a nearby coffer's first sighting to the notice and to local loot when the timing fits. Includes the notice's shared context and `noticeAtMs`, with `objectId`, `gameId` (base ID), `treasureGrade` when known, coffer `x`, `y`, `z`, `playerX`, `playerY`, `playerZ`, `pairDistance` and the timing fields when paired. See [Bunny coffers](#bunny-coffers-kind-29) for outcomes, flags and attribution limits. |
| 30 carrot hint (capture revision 11) | One record per carrot hint or related bunny notice in a recorded foray. Includes shared context at the notice, the player's `x`, `y`, `z`, `noticeRow` and up to four integer `noticeParams` when the row is seen, and numeric `hintLevel`. The four English hint texts also give `direction` when seen. See [Carrot hints](#carrot-hints-kind-30). |
| 31 quest note | Command `/xivforays quest <note>` (capture revision 12), only while recording (same gate as kinds 32 to 35; Kugane and Rhalgr's Reach need the quest opt-in). Fields: `noteText` (the text exactly as the plugin received it, capped at 200 characters; the local player name becomes `<player>`, any other player name the client can see, and the player target's name, becomes `<other player>`), `noteHadTargetToken` (true when the received text still contains the literal `<t>`), the target if any (`targetKind`, `objectId`, `gameId` base id, XYZ; a player target is only `targetKind` 1, the Pc category), player XYZ, shared quest context (visit, territory, map, elemental level and sync, `activeQuests` [[questId, sequence]] up to 8). Whether the game expands `<t>` in plugin command arguments is not known without a live test: test with `/xivforays quest Going to speak to <t>`, and `noteHadTargetToken` false with a name in the text means it was expanded. A player name typed by hand that is not visible to the client cannot be matched; the note is meant for short route text only. |
| 32 NPC interaction (capture revision 12) | An interaction addon opens or an active event starts against a recognized object. See [Eureka quest activity](#eureka-quest-activity-kinds-32-to-35) for targets, triggers and event fields. |
| 33 dialogue (capture revision 12) | A new NPC dialogue line in Talk, a battle talk banner or an NPC chat channel. Includes the NPC speaker, redacted line, channel code and optional NPC or event object target ID. |
| 34 quest state (capture revision 12; changed in 19) | Normal quest accepted, sequence changed, or removed with newly confirmed completion. Includes `questId`, `questSequence` and `questChange`. From capture revision 20 it also records a change of the quest's six variable bytes inside one sequence (`questChange` 4, with `questVariables`, six numbers 0 to 255, on every quest change), and a progress system line by LogMessage row (`questChange` 5, `noticeRow`, `noticeParams`, no `questId`). |
| 35 cutscene (capture revision 12) | Cutscene flags start or finish. Includes `cutsceneState`, `eventId` when identifiable, and `cutsceneDurationMs` on an observed end. |

The worker attempts one batch every two seconds. From 0.0.0.12, 5xx, 408, 429, timeouts and network errors retry the same batch with exponential backoff (2 s doubling to 5 min, given up after 8 attempts; later builds 2 s doubling to 60 s and never given up while the server is down, see the next paragraph); other 4xx drop the batch; 401/403/404 drop it and pause that stream for 5 minutes, and a 404 logs one warning that the web friends branch is not deployed. The legacy routes use the same policy; the legacy enemy snapshot is now every 15 s (was 5 s). The in-memory queue retains up to 4,096 pending events plus one retry batch. Older pending events are dropped if it fills. In later builds (observations stream only; still in memory only, nothing is written to disk): enemy samples (kind 2) wait in their own queue of at most 4,096, and everything held (both queues and the retry ring) is at most 20,480 records (16,384 plus 4,096), plus the batch being sent and any 413 halves. Over that limit waiting enemy samples are dropped first, then the oldest records (the main queue's head or the retry batch whose first record is the oldest, whatever its place in the retry order), each counted. Timeouts, network errors, 408 and 429 are `Unreachable`, 5xx is `Retry`; both are retried with the same batch id and backoff (2 s doubling to 60 s), never given up because the server is down. A failed batch goes into a retry ring; attempts take turns between the ring and a new batch whenever new records wait, so any number of bad batches never blocks fresh records. The ring's records count against the same limit, checked on every path that adds records. A batch gets a strike only for a 5xx answered while the server accepted another batch since this batch last failed, and is dropped (counted as refused) after 5 strikes; with nothing else accepted it stays in the ring. Known boundary: if an attempt was stored but its answer was lost, and a later attempt of the same batch gets 413, the two halves get new batch ids and can duplicate those records. Every batch carries `captureRevision` (Core.ContextRules.CaptureRevision) in the envelope next to `schemaVersion`; the server keeps it in RawIngest `Envelope` on the batch's first document. The Debug tab shows the queue: waiting, in batches, waiting to retry, accepted, dropped (queue full, enemy samples, refused, too large), last result and the next try; the log says when uploads work again and how many records were dropped meanwhile. MongoDB stores one document per batch in `MongoForayObservationBatch`. Its deterministic `_id` combines a SHA-256 reference derived from the authenticated GUID and the batch ID so replay of the same batch is idempotent. Fields use PascalCase. BestiaryGeneration does not read this collection yet. No migration or backfill is required.

### Data capturing checklist (version 1)

`/xivforays checklist` opens **Data capturing 1 to 60**. It follows your current Eureka elemental level by default. You
can browse levels 1 to 60 when the level is unknown or **Follow my level** is off. Each kill and contribution row
wants three samples. The challenge log row wants one.

| Task id | Task |
|---|---|
| 10 to 16 | Solo kill, enemy level gap -1 to 5 in order |
| 20 to 26 | Duo kill, enemy level gap -1 to 5 in order |
| 40 | Two solo players deal about half the damage each |
| 41 | Contribution test with tank stance on |
| 42 | Contribution test with only one player in stance |
| 50 | Challenge log noted |

A kill ticks once per enemy track when an own defeat (kind 13, `defeatBy` 1) and a clean own kill-source elemental EXP
record (kind 25, `defeatBy` 1, `expSource` 1 and `expLinkMethod` 1 or 2) share a visit and track ID. Either can arrive
first. Party size comes from kind 25. A size of 1 counts as solo and 2 as duo. The gap uses the paired kind 13
enemy elemental level minus `expLevelBefore` or, if absent, `playerElementalLevel`. The kind 13 enemy level is required. Each pending map holds at most 32 entries. Pending entries older
than 120 seconds relative to the latest observed time expire. Tracks that have already ticked are remembered in
memory until the plugin unloads.

**Done** and **Noted** add one count after the normal kind 27 field mark is queued. The step encodes the viewed
level. Experiment 40 is distinct from the duo drop test (32) and the older tests (1 to 9). The checklist uses the
existing upload format. Counts stay in local plugin settings under `ChecklistCounts` as `level:taskId` keys and
integer values. Undo and reset only change those local counts.

In later builds the automatic kill ticks follow the packet verdict while the packet path is on: a kind 25 kill EXP record counts when its `pktVerdict` is 1 (linked, one owner death) and the owner death's enemy track matches the paired own defeat record; the uploaded `expLinkMethod` (5, open) is not used then. With the packet path off the old rule (`expLinkMethod` 1 or 2) applies. The runtime owner track is never uploaded.

### Bunny coffers (kind 29)

The game sheet identifies the coffer-found rows as 9002 in Eureka and 10985 in Occult Crescent. The English fallback
recognizes the fixed coffer-found text on the local system notice path. Either route starts the record. An opposite
route for the same visit within `BunnyNoticePairMs` (3000 ms) consumes a token so the notice is counted once.

Live Eureka evidence shows row 9002 about 2 s before the treasure object first appeared. In 5 of 11 sightings, local
loot followed 4 to 7 s after first sight. The observed base IDs were 2009530 (gold), 2009531 (silver) and 2009532
(bronze). Opened coffers were observed leaving the object table. Timing and visibility support an attribution, with
uncertainty from competing objects, unrelated loot and objects leaving view.

| Constant | Value and rule |
| --- | --- |
| `CofferPairBeforeMs`, `CofferPairAfterMs` | 2000 ms before to 10000 ms after the notice, inclusive. Assumed bounds, to verify in game. Wait through the window for first sightings of `ObjectKind.Treasure` with `treasureKind` 1. Give earlier notices first choice of the nearest unclaimed coffer. An object ID is claimed once per visit. |
| `CofferPairMaxDistance` | 40 yalms in 3D at first sight using the player position from the same scan (capture revision 18; was 20). Assumed cutoff. A live silver coffer appeared 1365 ms after the notice and was opened 3.99 s later, which a 20 yalm bound can reject. A coffer served as an event object with a bunny coffer base id (2009530 to 2009532) is also offered to the matcher. In developer builds a rejected sighting writes one line with the distance to the game log. |
| `CofferLootAfterMs`, `CofferGoneGraceMs` | 30000 ms from sighting, ending earlier at 3000 ms after disappearance when applicable. Both ends are inclusive. Assumed bounds, to verify in game. |
| `CofferDefeatNearMs` | 3000 ms on either side of a loot notice, using kind 26's near-defeat rule. A defeat candidate or FATE reward link from kind 9 also excludes the loot. Kind 9 retains the five-second defeat lookback for candidate evidence and the existing FATE reward window. |
| `CofferClaimHoldMs` | 12000 ms. Hold loot evidence through the latest possible pairing decision for a coffer sighted by the time of the loot. If loot fits multiple paired coffers, use the most recent first sighting, with the earlier notice winning a tie. |
| `CofferPendingCap`, `CofferSightCap`, `CofferEvidenceCap`, `CofferClaimedIdCap` | Keep at most 16 pending records, 64 recent sightings, 128 entries per defeat, buffered loot or per-coffer loot list, and 1024 claimed object IDs per visit. Pending overflow finalises the oldest as outcome 3. After the claim limit, further notices can still produce an unpaired record with an evidence-limit flag. |

`observedAtMs` and `noticeAtMs` are Unix ms at the found notice. `pairedAtMs` is Unix ms at the coffer's first sight.
`pairedFromNoticeMs` is signed and uses the monotonic clock. `openedAtMs` (first attributed loot) and `goneAtMs`
(first scan without the coffer) are monotonic offsets from pairing, omitted if unseen. `receivedItems` is a time-ordered
list of `[[itemId, quantity]]` from the same notices sent as kind 9. `lootFromPairedMs` gives the corresponding offsets.
A paired record with no matched loot has empty lists. If the English loot fallback recognizes an item with unknown
quantity, the coffer record uses 1, matching the structured path's default. Gil uses item ID 1 when there is a loot
notice for it (capture revision 18: LogMessage rows 1258 and 1605, parameter 1 is the amount, and the English text "You obtain 25,000 gil."; the same notice is also kind 9 with `gameId` 1 and the amount as `quantity`, and is never a FATE reward item).

| Outcome | Meaning |
| --- | --- |
| 1 | Opened by this player, inferred from at least one matched loot notice. A coffer that remains visible can still produce this outcome. |
| 2 | Coffer disappeared from the object table without a loot match by the grace deadline or visit end. |
| 3 | No loot or disappearance was seen before the visit ended, the visit ended while the search was still open, or the pending cap was reached. |
| 4 | The pairing window expired without a matching coffer. The notice and its shared context are present, with no coffer fields. |

| Flag | Meaning |
| --- | --- |
| 1 | Multiple coffers qualified or another coffer-found notice arrived while a record was pending. |
| 2 | A matched loot notice fell in multiple coffers' windows. The competing records both carry this flag. |
| 4 | A defeat notice was seen in the coffer's loot window. |
| 8 | Reserved for an inventory-full discard attributed to this coffer. Existing inventory notices do not establish that attribution. |
| 16 | Disappearance was observed before the first matched loot or no loot was observed. |
| 32 | The coffer was first seen before its found notice. |
| 64 | The pending record limit was reached and this oldest entry was finalised. |
| 128 | A sighting, loot, defeat or claimed-ID limit reduced available evidence. |

A coffer with no loot that remains visible after the loot window stays pending until it disappears or the visit ends.
A visit change or logout finalises the old visit with its own context, even when the new zone is outside the recording gate.
Changing the recording choices clears pending state across the change. Opting out clears the records awaiting upload.
The payload contains only numbers, game IDs and the shared visit context. The notice text and player names are discarded.

### Carrot hints (kind 30)

LogMessage rows 9003 to 9006 in Eureka and 10986 to 10989 in Occult Crescent give `hintLevel` 1 immediately, 2 near,
3 far and 4 far, far, in row order. Rows 9007 to 9012 and 10990 to 10996 are other bunny notices and give level 0.
The first `CarrotNoticeMaxParams` (4) integer parameters are kept in order. The sheet and the live printed words
establish a direction parameter. Its raw integer position and numeric layout still need in-game verification.

The English system-text fallback recognizes only the four hint forms. Its `direction` is 1 north, 2 northeast,
3 east, 4 southeast, 5 south, 6 southwest, 7 west or 8 northwest. When both paths see the hint within 3000 ms, one
record keeps the row and integers from the structured path and the direction from text. With a single path, fields
available only from the other path are omitted. Kind 30 records each notice independently of the existing kind 23
throttle and dedupe. No free text is retained or sent.

### Eureka quest activity (kinds 32 to 35)

All four routes are available in release source. Each record has `observedAtMs`, `visitId`, `territoryId`,
`mapId`, `playerX`, `playerY`, `playerZ` and `activeQuests`. The first eight occupied normal quest slots
are stored as `[[questId, sequence]]`, in slot order. Quest IDs are the full Quest sheet row IDs.
A readable empty list is sent as `[]`. If the manager is unavailable, the field is omitted. Eureka records
also carry `playerElementalLevel`, `playerEffectiveElementalLevel` and `playerElementalSynced` when available.
The sharing switch applies everywhere. The Eureka toggle applies to the four Eureka territories. The separate
**Record quest activity outside Eureka** setting starts off and applies to Kugane (628) and Rhalgr's Reach
(635). Those territories have no heartbeat. Kugane lockboxes use their own opt-in and payload.
Changing a recording toggle, changing visits or leaving the recording scope clears pending quest tracking.

- **32, NPC interaction.** Uses `IAddonLifecycle.PostSetup` for Talk (trigger 1), SelectString (2),
  SelectIconString (3), SelectYesno (4), JournalAccept or JournalResult (5). A framework update
  can also detect the start of an active event for a recognized object (6). It reads
  `EventFramework.Instance()->EventState1` and `EventState2`. A candidate needs a nonzero `CurrentEvent`
  and `EventId.Id`, and its `ObjectId.Id` must match the current target or `SceneGameObjectId.Id`.
  The addon route can fall back to `ITargetManager.Target` when the event actor is unavailable. Fields are
  `interactionTrigger`, `targetKind` (game object category), `objectId`, `gameId` (base ID) and `x`, `y`, `z`.
  A player target has only `targetKind` as target data. `eventId` requires a matching non-player event actor.
  `eventScene` reads `EventFramework.Scene` only when `SceneGameObjectId` matches the event actor.
  Missing event or scene information is omitted. Repeat records for the same target and event ID within
  five seconds are suppressed. Interactions that expose neither a matching event state nor a watched addon can be missed.
- **33, NPC dialogue.** Talk (channel 1) uses the `AddonTalk` text nodes 2 (speaker) and 3 (text).
  The `_BattleTalk` banner (2) uses text nodes 4 and 6. `IAddonLifecycle.PostDraw` reads the displayed lines.
  A line that stays on screen is treated as one display until Talk refreshes or the battle talk banner is shown
  again. `IChatGui.ChatMessage` uses the original sender and
  text for `NPCDialogue` (3) and `NPCDialogueAnnouncements` (4), the two NPC speech channels in the installed API.
  Window speakers and chat speakers without an NPC source classification are checked against localized ENpcResident
  and BNpcName data. Unnamed and game-obscured speakers are supported. Player speakers and lines containing a
  player link are dropped. Plain-text matches for the local name and its parts become `<player>`, and detected
  names and name parts of other visible players become `<other player>`. Neither player channels nor their
  message fields are used. `dialogueSpeaker` and `dialogueText` are capped at 300 UTF-16 units after redaction.
  `dialogueChannel` identifies the route, and `objectId` is included only for a current NPC or event object
  target. Identical speaker, redacted text and channel within five seconds are suppressed.
- **34, quest state.** Framework polling at most once per second reads `QuestManager.Instance()->NormalQuests`
  and each `QuestWork.QuestId` and `Sequence`. The first readable snapshot is a quiet baseline after login
  or entering scope. Later snapshots emit `questChange` 1 for a new entry, 2 for changed sequence and 3 for
  a removed entry when `QuestManager.IsQuestComplete` changes from false to true. A completion uses its last
  observed `questSequence`. A repeatable quest with a previously set completion flag or a change between
  samples can be missed. Abandoned quests do not produce a completion.
  From capture revision 20: every quest change carries `questVariables` (the six `QuestWork.Variables`
  bytes as numbers), and a change of those bytes with the same sequence is `questChange` 4. Reason: the opening Eureka
  quest (69893) can stay at sequence 1 while its steps are done, so a sequence-only poll sees nothing; the variable bytes are where a step's sub-progress lives. Not yet confirmed live that these bytes moved
  on that quest. A sequence change in the same poll wins (`questChange` 2). `questChange` 5 is a progress system line,
  recorded from the LogMessage handler (row ids only, the chat text is never read, same gate as the other quest kinds,
  no `questId`) for rows in `FieldworkRows.QuestProgressNoticeRows`: 3781, "A new challenge log category has been
  unlocked" (row inferred from its place after row 3780, challenge completed, and its timing; its text was
  not read). The active help entry row is not known yet and is not recorded. Chat type 57 (system message) lines are
  not used for quest records: the earlier uploaded tutorial boxes (magia melder, expedition provisioner) came through
  the Talk window (kind 33 channel 1), not the chat.
- **35, cutscene.** The framework update reads the union of the `ICondition` flags `OccupiedInCutSceneEvent`,
  `WatchingCutscene` and `WatchingCutscene78`. `cutsceneState` 1 marks a rising edge and 2 a falling edge.
  The end carries elapsed monotonic time in `cutsceneDurationMs` when both edges were observed in scope.
  `eventId` is taken at the start from an active `EventFramework.EventState1` or `EventState2` whose
  `OccupiedConditionId` matches a cutscene flag. It is omitted when unavailable or ambiguous and retained
  unchanged through the end. No standalone cutscene ID is read. Entering scope mid-cutscene establishes a baseline.

The dedupe window is five seconds, with at most 256 keys per route. The local game-sheet test selects the four
`StmBdy401` to `StmBdy404` unlock quests and joins issuer and script actor IDs to Level placements.
Territory intended use 41 identifies the playable Anemos, Pagos, Pyros and Hydatos instances.
The actor join gives four distinct NPC rows in Kugane and one in Rhalgr's Reach. No actor rows in the four
Eureka territories were resolved by this Quest sheet join. Eureka story steps can use other game scripts.
Addon timing, event and scene attribution, and cutscene edges still need in-game verification.

### Reward window diagnostics (kind 24)

From capture revision 10, `rewardElementalExperience` reads four bytes at byte offset 148 of the reward entry as an unsigned little-endian integer. In two live Eureka FATEs the values at offset 148 matched the gain notices (456,160 and 31,545). The existing `rewardExperience` at offset 128 was 0 in both samples and is recorded separately.

In dev builds, the local `fate-rewards.log` window line includes the amount as `elementalExp`. The first accepted read also adds a `raw fate=<id> base=112 w=<space separated uint values>` line. The 62 unsigned 32-bit words cover byte offsets 112 to 359, with elemental EXP at word index 9 (counting from 0). Offsets 280 to 287 hold a pointer and are represented by two zero words without reading those bytes. The dump excludes the name bytes, is never sent, and is absent from release builds.

### Defeat, EXP, chain and loot notice linking

- Each recorded defeat, EXP, chain or loot notice has a monotonically increasing `noticeOrdinal` within the plugin load. Callback order is preserved even when the records finish in a different order. Alternate routes for the same notice still deduplicate. A derived chain end has no notice ordinal.
- EXP and chain have independent defeat queues. Each looks back 0 to 3000 ms in the same visit at notice arrival. The newest eligible defeat no more than 1000 ms earlier is the proposal, with callback order breaking a timestamp tie. The resolved category supplies priority for own and party defeats. An open choice keeps every competing candidate as evidence until expiry. A proposed or skipped candidate cannot be proposed again. Each queue holds up to 32 defeats across all categories. Overflow leaves affected links open. Changing a recording toggle discards the pending link state.
- `expLinkMethod` is 1 for a sole own or party candidate, 3 for a sole other-player candidate, or 5 for an open link. Historical values are 2 for FIFO and 4 for newest of several. `expLinkCandidates` counts observed candidates and `expLinkCandidateOrdinals` lists their notice ordinals. `expLinkProposedOrdinal` records the newest eligible proposal when available. Timing-only EXP, multiple candidates, skipped candidates, overflow, older candidates without current credit evidence and chain gaps (including a first number above 1) leave the link open. Open records retain their receiver fields and omit the assigned enemy link. An enemy track is usable for per-enemy analysis only with the corresponding kind 13 match evidence.
- A verified chain end clears the queue for that visit through the supported expiry. A timer sampled after expiry preserves defeats after that expiry. An uncertain restart preserves defeats near the boundary as open candidates. The structured and fallback notices pair before restart detection, in either arrival order. Held notices keep their original evidence.
- With the packet path on, `lootKillChainNumber` uses the linked chain packet of a loot record's sole candidate defeat, or its linked defeat. The module retains at most 128 defeat-ordinal to death-packet-sequence mappings, cleared on visit or recording changes and sharing off. The death must still exist in the ledger and the chain packet must be Linked to it, or pass the display ownership rule when no linked chain exists (including chain 0, which has no chain notice). Lookup happens when the existing hold finishes, so a chain notice or packet after the loot callback can supply the number. Other Eureka loot stays open and gains no assigned defeat or enemy track. The exception is the item rows 1232 and 1233 when the packet link is Linked: the award packet ties the drop to one dying enemy, which gives the record its `defeatTrackId` (see Item pickup rows). Without that packet evidence, loot with a `defeatTrackId` keeps the paired chain notice or receiver chain sampled at defeat. The receipt's `chainNumber` and `chainAgeMs` still describe receipt time. `lootChainTierCrossed` is present only as `true` when both numbers are known and in different tiers: 0 to 9, 10 to 19, 20 to 29, and 30 or above. Packet-supported sole-candidate loot can carry these two fields without a defeat track.
- Eureka notice records can carry `burstLevelChanged`, `burstUnsynced`, `burstOwnKo`, `burstIncompleteRoster` and `burstIncompleteWindow`. A flag is present only when true. A complete window covers evidence from the same visit within 1 s before or after the notice. The roster flag covers incomplete group counts or a missing effective elemental member level (from 0.0.0.23 the member's own foray level column is not used, since it is 0 in group rows). The incomplete window flag covers an early send or lost markers, including overflow of the 256 held records or 128 history markers. Keep flagged records in receiver totals. Exclude them from per-enemy fits, along with EXP records whose memory samples are shared (`expFlags` bit 128).

### ActorControl defeat evidence

The release and development builds share one read-only ActorControl hook. While sharing is enabled in a recorded foray, category 6 supplies the defeated entity and the killer from argument 1. The capture code retains the first time for a packet and waits at least 72 ms for overlapping notices and packets before confirming a compatible tracked enemy. Overlap, a conflicting killer category or an already claimed track leaves the match open. The notice ordinal and original category identify the notice whose packet evidence was evaluated. Packet and visible matches share a track claim. Runtime actor identifiers remain in memory. An unavailable address or failed installation logs once and leaves visible-enemy matching active. The local recorder and its files remain development-only. The generated binding, callback order and category mapping still require an in-game check on the supported client.

Kind 13 uses the matched death's numeric state snapshot when available. `stateConfidence` is 1 for
that callback snapshot, 2 for tracker cache, or 3 for a read at resolution. `stateAgeMs` is 0 for a
snapshot, cache age for 2, or time since the death packet for 3 (absent without packet timing).
These fields describe state separately from `enemyMatch`. See [enemy state capture](DEATH_STATE_CAPTURE.md)
for provider guards, failure isolation, coherent fallback state and validation boundaries.

### Per-kill damage by side

Release and development builds share one read-only `ActionEffectHandler.Receive` installation in
`Services/ActionDamageHook.cs`. The development `fx` observer subscribes to that service instead of installing
a second hook. The original handler is called first, before capture work or development callbacks. HP is read
after it returns, so a full-HP reading does not establish the pre-handler HP. No game memory is written. Capture requires sharing, a
loaded recorded foray and the framework thread. Three read or thread faults disable damage capture until reload;
the shared trampoline remains available to development diagnostics. An unresolved address leaves capture off.

`Core/DamageAccumulator.cs` sums positive action-effect damage types 3 (damage), 4 (blocked) and 5 (parried).
The amount is `Value + (Param3 << 16)` when `Param4 & 0x40` is set, otherwise `Value`. Source-applied effects
(`Param4 & 0x80`) do not count as damage to the listed target. Targets must be runtime entities that currently
resolve to unowned combatant battle NPCs. The installed binding exposes the effect bytes but does not document
a reliable DoT/HoT discriminator and amount layout for ActorControl category 23. DoT ticks are therefore
uncounted, rather than guessed. Coverage can expose missing damage but cannot identify its cause.

| Side | Meaning |
| --- | --- |
| `dmgOwn` | Local player and a pet, chocobo or summon whose ownership chain reaches the local player |
| `dmgParty` | Current party members and pets whose ownership chain reaches a party member |
| `dmgOther` | Other resolved sources, including non-party players, their pets, NPCs and alliance members outside the local party |
| `dmgUnknown` | Missing or mismatched caster pointer, unresolved source or owner, or ownership traversal exceeding eight edges |

Party entity IDs are copied into a fixed eight-entry snapshot at most once per second on the framework update.
The snapshot affects future hits only. Earlier damage is never reclassified on a party join or leave. Direct
ownership can identify own or party pets even if their owner is temporarily unloaded. Nested ownership is followed
for at most eight edges; missing intermediate owners and cycles remain unknown. An unloaded source stays unknown
even if its ID occurs in the party snapshot. Local player loss or replacement clears capture on the next framework
update; the local player's death alone does not clear enemy totals. Runtime enemy, source and owner IDs are used only in memory by release capture, never uploaded or logged.
The existing development observer retains its separately documented numeric runtime evidence.

Kinds 13, 10, 25, 20 and 22 carry totals when the existing ledger identifies their single death. Kind 13 uses its
paired death sequence; rewards use a Linked owner death. Chain ends and FATE-source light are explicitly excluded,
even if they retain an earlier notice's packet fields. Kind 9 uses the
same defeat ordinal mapping as kill-chain propagation, including a sole candidate. Multiple candidates do not
choose an enemy. No defeat, loot, reward or chain link is changed by damage capture.

| Field | Meaning |
| --- | --- |
| `dmgOwn`, `dmgParty`, `dmgOther`, `dmgUnknown` | Nonnegative integer damage, each clamped to the signed int maximum |
| `dmgMaxHp` | Latest nonzero maximum HP read on a hit, clamped to the signed int maximum; absent if unknown. A changed maximum clears first-hit confidence |
| `outsiderTouched` | An outsider is a player outside the party or that player's pet or chocobo. Evidence includes any outsider action targeting the enemy (even Provoke, a debuff or a heal), an outsider killer or combat claim at death, or defeat or notice category 3. Outside the [revision 25 Bozja kill rules](#bozjan-southern-front-and-zadnor-loot-evidence-capture-revision-25), positive `dmgOther` or a killer classified as other also sets this flag, including NPC sources. |
| `firstTouch` | Side of the first action seen on the enemy: 1 own, 2 party, 3 outsider, 0 unknown. Absent when no accumulator matched |
| `outsiderActions` | Count of outsider actions on the enemy, each action once, zero-damage ones included. `dmgOther` is unchanged (damage only, and NPC sources still land there) |
| `syncWindow` | Kinds 13 and 25 only. 1 when the kill fell while level synced (LogMessage row 618 to row 619, or the live level sync state), or within 60 s of the FATE level sync prompt (row 2070) shown while in a party; else 0. The window ends at row 619, when the live level sync state reads not synced (this outranks an open row 618), and on a zone change. **In Eureka the live level sync state is ignored** (from 0.0.0.23): it reads synced all the time there because of the zone's own job level sync, so only rows 618, 619 and the prompt decide, the same for kinds 13 and 25. It is not reliable in Eureka yet (a missed row 619 holds the window until the zone changes); use `playerElementalSynced`. A flag only, nothing is excluded in the plugin. Elemental sync zone-entry rows (9067) do not count |
| `dmgCoverage` | Sum of all four unclamped totals divided by the latest known maximum HP, rounded to three decimals; absent if maximum HP is unknown |
| `dmgPath` | 1 when tracked from a first observed hit with full HP read after the handler and no known maximum-HP change, otherwise 0 |
| `dmgPathWhy` | 0 OK, 1 hook not installed, 2 damage capture auto-off, 3 missing first-hit tracking or no matching accumulator, 4 sharing/content off |

If the hook is off or no accumulator matches, totals, maximum HP and coverage are absent and the
path explains why. The outsider flag can still be true from defeat/notice category 3; without damage or that
positive evidence it is absent. A first observed hit below full HP retains partial totals with path 0 and reason 3. Full HP
at first observation is evidence of coverage, not proof that no earlier damage was healed. Coverage is not capped
at 1: overkill, healing or other missing evidence can change it. Unknown damage, missing DoT and late visibility
prevent a zero outsider total alone from establishing that only the party harmed an enemy. Existing fields and
serialization of observations without new fields are unchanged; newly captured eligible records add path flags
even when the hook is off, with a positive outsider flag when the defeat category supplies it. Thus stamping
an eligible record with capture off is not byte-identical to its unstamped serialization. The requirement to
send reason 1 for an unavailable hook conflicts with omitting all new fields in that case; the current wire
contract retains explicit path flags. Observations whose new fields remain unset still serialize unchanged.

Storage is in memory only: a preallocated 256-entry struct array and entity index, oldest-first eviction, current native object-table
binary searches without managed wrappers on hits, no LINQ, strings, boxing or per-hit allocation. Accumulator lookup
and removal use the preallocated hash index; admitting a new enemy scans at most 256 entries. Each callback reads
at most 32 targets and eight effects per target. Larger target groups are truncated without throwing or disabling
capture. Repeated nonzero global-sequence/target pairs are ignored within a fixed 8192-pair window; different
targets of one action remain distinct. Sequence zero is not deduplicated. The window survives enemy eviction
and clears on scope reset. Active accumulators are dropped on despawn at the next framework update and at death.
Changed object address or base ID, or an observed dead-to-alive transition, clears old totals before reuse. Stored
addresses are comparison tokens only and are never dereferenced later. Identical reuse wholly between observations
cannot be distinguished without native lifecycle evidence. Up to 256 death snapshots, keyed by capture sequence,
remain for delayed reward/loot links. Visit, recording-version and sharing changes, Reset and disposal clear the
storage. No disk queue or per-hit timestamp, position or identity is added to uploads. Loot must still refer to a
death present in the ledger; an expired death mapping cannot revive old totals.

Source review confirms that the damage payload contains four side totals and numeric status only, with no
per-source breakdown. The privacy test pins all nine new wire fields and their scalar types and checks that
synthetic runtime identities do not enter the stamped record. The development observer is a separate privacy
boundary: its existing `fx` line includes runtime source/target IDs and hit timing, and expanded damage values
are exact per effect. That local development evidence is not an anonymous side-total payload and is absent from
release builds. The hook's original-first order, post-handler pointer validity, synchronous death ordering, pet
ownership and native lifecycle still need in-game validation. Pure-logic tests cannot establish those properties.

Replay adds `damage.tsv` in `XIVFORAYS_REPLAY_OUTDIR` without feeding anything new to the ledger. Columns are
`session`, `seq`, `tickUs`, `nameId`, `own`, `dmgPcOther`, `dmgNpcSource`, `maxHp`, `coverage`, `expAmount`,
`chain`, `levelGap`. The configured replay player supplies own damage; other 0x1-range sources are undecided
players (`dmgPcOther`), and 0x4-range sources are NPC/pet sources (`dmgNpcSource`). No party membership is inferred.
Other source ranges remain unknown and contribute to coverage. `hook=obj` HP is used as the maximum-HP proxy
requested by replay; an object first observed injured makes that denominator incomplete. Kind 13 HP-to-zero
records and paired defeat rows identify kills, with duplicate death evidence collapsed. Linked packet EXP and
chain values are copied when present; other columns stay empty when unavailable. Scope gaps/backward ticks clear
damage and object baselines too. Old `fx` lines retain only the low 16-bit effect value, so their large hits cannot
be reconstructed. New lines expand damage values before logging. Native capture, pet ownership, first-hit HP,
threading and both build flavours still require separate validation; pure-logic tests do not validate hooks.

### Elemental EXP source (kind 25)

- `expSource` is numeric. 0 unknown, 1 kill, 2 FATE reward, 3 ambiguous, 4 challenge reward. Only positive 9051 gains are classified. A challenge completion (row 3780) makes gains within 1500 ms on either side candidates. A single eligible gain with no competing defeat can be classified as the challenge award. From 0.0.0.23 a single gain with a printed bonus of 0 and exactly one completion marker (row 3780) in the window (the same marker delivered twice at one instant counts once) is also source 4 when a kill is in the window; with a bonus it stays ambiguous. Other gains that printed a bonus above 0 (a kill in a chain) do not count as competing for such a bonus 0 gain; two bonus 0 gains in the same second stay ambiguous. Competing gains around a completion, or gains that share a possible defeat even when completion was missed, stay ambiguous. A challenge, FATE, ambiguous or unknown gain takes no defeat slot. Rows 9052, 9053, 9054 and 9061, and 9051 with absent or non-positive amounts, use source 0 and omit classification details.
- `fateRewardId` is the game ID of the uniquely matched FATE. `expFateGapMs` and `expFateWindowGapMs` are signed notice minus end and notice minus first accepted window-read times in ms, respectively. Absent evidence omits the corresponding gap. Ambiguous results omit both gaps.
- `expKillCandidateTrackId`, `expKillCandidateAgeMs` and `expKillCandidateBy` copy available defeat evidence. This is the paired defeat when settled, or nearby diagnostic evidence when the link is open. The track ID is the same randomly generated enemy track reference as `defeatTrackId`. `expFateCandidateCount` counts retained completions and `expFateCandidateIds` lists their numeric game IDs, up to 8. The same ID can appear for distinct occurrences. An empty list is omitted. `expFateCandidatesTruncated` is 1 if candidate evidence was dropped and is omitted otherwise.
- Read `expSource` first when using defeat or chain context for kill EXP. Use source 1 and a settled link for kill EXP fitting. Challenge, FATE, ambiguous and unknown gains omit the assigned defeat and its enemy fields. Chain fields and EXP samples still carry the original observations.
- For a notice at X, the same visit and territory must have an end observed from X minus 3500 ms to X plus 3000 ms, inclusive. With no observed end at the deadline, use the first valid window read as the anchor. The window read itself must be inside the same envelope and the monotonic hold of 3000 ms after the notice. The hold preserves the first after-sample; it can finish separately from sample and defeat readiness. A read beyond the hold cannot revise the result. An eligible end can still show a completion with an unknown amount when its window is unavailable or stale.
- From capture revision 10, a successful window's positive `rewardElementalExperience` is compared directly with `expAmount`. A unique eligible match gives source 2 and includes `fateRewardId`. Each reward and notice can be used once. Competing equal notices or windows, and overlapping unknown amounts, leave the source ambiguous. A known zero stays in the candidate list and neither matches a positive gain nor competes with a positive equal match.
- Loss and overflow reasons take priority. When the only in-envelope candidates have zero or unknown amounts, a successful end or window gives source 3 and reason 14, even with nearby defeat evidence. This includes a timely successful end whose window misses the deadline. A failed end and failed window with zero EXP contribute no evidence. An eligible positive mismatch alongside zero or unknown candidates keeps reason 5, subject to the existing positive-match, contention and timing rules. The result is ambiguous with a competing unknown amount and unresolved with only known amounts. With no competing source and a defeat in the credit block, the gain can use source 1 with method 5 and a proposed defeat. The current notice paths supply no independent proof of which defeat earned the EXP, so these records are excluded from per-enemy ownership fits.
- Pending notices are bounded at 64 and completion candidates at 8, including successful completions with zero or unknown amounts. The recent evidence span is 6500 ms and referenced candidates stay available while their notices wait. The classifier uses server `startedAt` where available, otherwise a local occurrence generation. The first read of an occurrence survives refreshes. Up to 64 occurrence markers retain reward use for 10.5 s, with the last observed queue front remembered while it stays visible. Overflow or lost evidence can leave a gain unresolved. The kind 24 item receipt period is 10 s after the first sign (loot notices are considered from 3 s before to 10 s after it); the record is finalized later, at 11.5 s, so that a receipt still in the 1 s burst hold and a 0.5 s grace reach it.
- Leaving a visit resolves interrupted holds using only the departing visit's evidence, preserving samples already taken and marking missing reads in `expFlags`. Turning off recording or the content clears pending records. A previously observed reward still at the queue front stays ineligible after the boundary. If the front is unknown, the classifier needs evidence from the new scope, such as a same-scope end or an existing read that finds the queue empty. All new capture comes from the existing end and numeric reward paths.

| `expSourceReason` | Meaning |
| --- | --- |
| 1 | Matched uniquely |
| 2 | Matched a late window inside the hold |
| 3 | No FATE evidence in the envelope |
| 4 | Window after the deadline, observed before the pending gain was finished |
| 5 | Reward amount mismatch |
| 6 | Equal candidate reward amounts |
| 7 | Unknown competing amount alongside other reward evidence, including an end without a usable window |
| 8 | Two notices competing for one reward |
| 9 | Pending queue overflow |
| 10 | Relevant candidate evicted or omitted at capacity |
| 11 | Incomplete evidence, such as an unavailable reward or occurrence history at capacity |
| 12 | Visit changed while classification was pending |
| 13 | Interrupted reward evidence while establishing the queue front after a recording or visit boundary |
| 14 | FATE reward amount unusable. There is a successful completion in the envelope, and all candidate reward amounts are zero or unknown at the deadline. |
| 15 | Challenge completion preceded the gain. |
| 16 | Competing challenge or kill gains |

The envelope is a provisional test setting. The front-only reader can leave a second queued reward hidden beyond the hold. Native reads and in-game timing require separate validation. Pure-logic tests can exercise timing boundaries and classify synthetic evidence.

### Dev-only observer (local file, never uploaded, absent from release builds)

The observer switch starts on in dev builds. Use `/xivforays observer [on|off]` and check the Debug tab for hook availability, counts, dropped lines and the current filename. Native records use the existing opt-in and recorded foray gate. The observer keeps its existing lockbox route in Kugane. The automatic quest routes do not use the observer.

Field-work recorder (dev only, same XIVFORAYS_DEV flag, nothing uploaded, release builds unchanged). New lines in the same file, all with the usual seq, tick and wall fields: `hook=lm` (every LogMessage row with all integer parameters), `hook=chat` (system, loot, progress and NPC channels, numeric chat type, text sanitised), `hook=party` (index, job id, level, X Y Z, distance, loaded flag, HP percent, non-player target id; on own or party defeat or knockout, loot and EXP notices with a 100 ms throttle per trigger, and every 1 s in a party), `hook=obj` (enemy, treasure and event object appear and disappear edges with object id, base id, name id, X Y Z, level, HP; polled at 100 ms), `hook=tgt` (local target changes) and `hook=gap` (one line per unavailable hook). Privacy: the local name is written as `<player>`, visible other players as `<other>`, party members as `<party:N>` (N is a per-session index, local player is 0); chat text that does not match a known template is withheld except numbers. Names, content IDs and worlds never reach disk.
The treasure spawn hook was removed: it recorded zero calls in field use and no coffer route could be verified, so coffer visibility comes from `hook=obj` edges and one `hook=gap` line says so. Raw packet logging stays off: the receive binding takes an untyped pointer with no verified header layout. Files are now one per plugin load (`# observer v2 ... session=<id>`), capped at 1 GB each and 20 GB in total, queue 250,000 lines, and closed files are gzip compressed to `.log.gz` off the hot path.

Each line is `seq=<n> tick=<us> wall=<unix-ms> hook=<name> th=<managed-thread-id> key=value ...`. Sort by `seq` to recover entry order, including nested callbacks that publish after the original returns. `tick` is monotonic and `wall` is UTC. Neither is packet time.

- `ac` retains the category, eight raw arguments and target from the shared hook for local diagnostics.
- `fx` logs the action, action sequences and up to 32 targets with up to 8 effect type and value pairs per target. Damage types 3, 4 and 5 expand the high amount byte; source-applied damage is represented as `0:0` so replay does not charge it to the listed target. Other values retain their effect-specific meanings. This observer uses the shared damage hook.
- `inv` and `invu` log mapped inventory item fields and context, omitting the routing target and crafter account identifier. Quantity is the reported slot quantity.
- `npc` and `trs` log numeric spawn fields and up to 16 advertised treasure items. `evp` logs event and scene fields with up to 32 numeric scene parameters. Capped lists report `trunc=1`.
- `pkt` stays off while the installed packet binding lacks a verified header exposing opcode, size and sequence.
- `rec` logs existing numeric notice, inventory and sample evidence and emitted kinds 9, 10, 13, 25, 26 and 28. `src` distinguishes original signals from emitted records. Chain time and HP percent samples store the raw float bit patterns as decimal integers. Revision 15 adds the notice ordinal, per-attempt resolve count and elapsed ms, numeric enemy name and base rows, claim state, actual and effective elemental level and sync state. HP crossing zero in either direction is logged as a numeric `rec` transition. Kind 9 lines include `defeatTrackId`, `defeatBy` and `defeatAgeMs` when assigned.

Each local `observer-YYYYMMDD.log` starts with `# observer v1 build=<version> utc=<iso>`. A new plugin load starts a new file (1 GB cap per file, 20 GB total; see below). Same-day segments add `.1`, `.2` and following suffixes before `.log`. A new plugin load starts a fresh segment so separate sequence counters do not share a file. The oldest observer files are removed to keep the total at 100 MB. The background queue drops new lines above 50,000 pending entries and drains on unload. Event fields contain numbers and IDs, including runtime actor IDs and generated enemy track IDs. They contain no names, worlds or raw packet payloads; sanitised chat text appears only in the field-work lines described below. The upload format is unchanged. Hook resolution and lifetime, coverage and attribution still require in-game verification.

### Remaining evidence gaps

- An enemy with zero native foray level remains unknown. Check late-loaded, mutated and adapted enemies in game before treating reported levels as complete.
- Brief visibility between polls, deaths outside view, and IDs recycled between polls can be missed. Appearance/disappearance can mean draw range or a visibility change. A visible death does not prove recorder or party credit.
- A controlled run is still needed to establish all credited kills, per-species no-drop denominators and exact kill/loot/chain joins. The English notice filters can miss other client languages and award formats. Treasure sightings do not establish a specific hunt, owner, opening or award.
- Confirm treasure recognition, CE marker geometry and knowledge/elemental sync values in the client. CE samples distinguish registration from battle. An inactive edge records disappearance, which may have other causes than successful completion.

[Native weather API](https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/Game/WeatherManager.cs) · [Player content levels](https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/Game/UI/PlayerState.cs) · [Dynamic event structure](https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/Game/InstanceContent/DynamicEventContainer.cs) · [Coffer model extraction](https://github.com/Sansflaire/LimLoToolkit/blob/main/docs/occult-crescent.md)

Status allow-list (0.0.0.18): `Elemental EXP Up` (id 1732), `Elemental Blessing: EXP` (1461) and `Elemental Harmony` (1587) are added, so they appear in every kind 19 and kind 22 `situation.statuses` as `[id, param, timeLeftDs]`. Kinds 20 to 23 are described in the table above.

Rates (0.0.0.19): the kind 19 player context is read every 2 seconds (was every second); it is still recorded on a change at most every 5 seconds and every 60 seconds otherwise, so a change can be recorded up to 2 seconds later than before. What is recorded does not change.

Weather fields (0.0.0.18): every record that carries the shared context has `weatherId`, the weather calculated from the UTC time and the zone's weather rate table (the game's TerritoryType and WeatherRate sheets), and `shownWeatherId`, the weather the client is showing (the native `GetCurrentWeather`). Each is a numeric game weather id, omitted when unknown (0). They differ when the game overrides the displayed weather, for example while a Hydatos notorious monster is up. No world, name or other player data is attached.


### Item pickup rows (capture revision 23)

Kind 9 item loot in Eureka comes first from LogMessage rows, which are the same in every client language and in every Name
Display Type: 1232 `[item, 0]` and 1233 `[item, quantity]` (your own pickups, quantity 1 when the quantity is absent or 0),
2071 `[item]` and 2072 `[item, quantity]` (FATE reward lines). The English or own-name chat line stays as the fallback, paired
with the row by visit, item and quantity so one pickup is one record whichever comes first. Rows 657, 3538 and 3599 keep their
layout (quantity first). Outside Eureka this section does not apply; for the Bozjan Southern Front and Zadnor see the next one. They are no longer kind 23.

- **Kill link by packet (1232, 1233):** the ledger pairs the row with the item award packet (ActorControl 517, same row, same
  item) 6 ms or so before it. The award has its own kind 4 link: exactly one death packet in the 150 ms before is
  linked to that death, also when a FATE broadcast (2353, 2357) is in the span (those FATE packets stay listed in `pktFateSeqs`; chain, EXP and kettle awards keep verdict 3 in that case) (`defeatTrackId` from the dying enemy, `pktVerdict` 1); several deaths are grouped with every candidate
  (verdict 2) and never guessed; kind 4 does not consume the death, so several award lines of one kill (a crystal and a logogram)
  all link to it. The twin director packet (109 sub 1) gets no link and no record. The record carries the `pkt*` link fields chain
  and EXP records carry, and `pktOrderDeathSeq`. An unlinked record keeps the open link of earlier revisions.
- **FATE id by packet (2071, 2072):** FATE rewards send no award packet. The FATE is the one distinct FATE id of the FATE end
  packets (2357) of the same visit within 250 ms before or after the row, decided when the record leaves the 1 s burst hold. The
  2357 packets are kept in a small separate list (the last 30 s, at most 64) that a visit or territory change does not clear. One
  id: `fateRewardId`. Two or more, or none: no id (never the nearest by time). A reward row with no FATE end packet in the span is
  still a kind 9 record. A row with a FATE id is given only to that FATE's kind 24 record, without the reward window having to
  list it (the window shows only three item slots); with no pending completion of that id it stays unassigned. A reward row
  without a unique id is never given to any completion, even when only one is pending (in all 165 recorded FATE reward groups a
  2357 was within 197 ms of the rows). The kill link of a drop row is resolved to the enemy at the row, not when the record
  leaves the hold, so a visit change in the hold keeps it. The FATE reward tracker is told of a loot record only when the record
  is final.
- **Known limit (chat before the row):** a chat line recorded before its row is enriched by the row only while the record is still
  in the 1 s hold. A row later than that is counted in the Technical details line ("row after chat, record gone") and the record
  stays chat-only. In 904 of 904 recorded pickups the row came before the chat line, within 300 ms.
- **Inventory check (debug only):** a row with a same-item bag gain (containers 0 to 3) within 500 ms is counted as confirmed in the
  Technical details line. Nothing is uploaded.

### Bozjan Southern Front and Zadnor loot evidence (capture revision 25)

These rules apply only in the Bozjan Southern Front (920) and Zadnor (975).

- Every kind 14 heartbeat includes the integer `captureRevision` from `ContextRules.CaptureRevision` on the row
  alongside `observedAtMs`. It matches the batch revision even when `lootListening` is false or absent.
  The revision identifies the capture rules. Check `lootListening` and `bozjaLootRows` separately for pickup coverage.
  Eureka heartbeats keep their existing fields.
- On kind 13 kills, omit `outsiderTouched` if any observed action, killer or reported combat claimant has unresolved
  player attribution. This takes precedence over positive outsider evidence. The accumulator remembers unresolved
  actions for that enemy even after a known first touch and even when the action dealt no damage.
- With attribution resolved, an outsider action (including Provoke), killer, claim or defeat category sets
  `outsiderTouched` to true. A matched accumulator with only own or party player touches gives explicit false.
  Known NPC actions neither count as outsider actions nor make attribution unknown. Their damage stays in `dmgOther`.
  Without matching totals, only defeat or notice category 3 can supply true. Otherwise the field is absent.
  The unresolved state stays in memory. It adds no identity fields and does not change pickup or Eureka touch rules.

### Bozjan Southern Front and Zadnor journal and key items (capture revision 24)

In the Bozjan Southern Front (920) and Zadnor (975), the Bozja recording option covers these fields independently
of NPC quest recording. Delubrum Reginae (936 and 937), Eureka and the Occult Crescent are outside this scope.

- **`journalQuests`** accompanies each own or party kill (kind 13, `defeatBy` 1 or 2) and each own pickup (kind 9).
  The framework thread reads every occupied `QuestManager.NormalQuests` slot in order at the defeat notice or the
  first accepted pickup row or chat line. **Bozja quests** selects which entries to keep at that point.
  Pairing and later emission keep that snapshot. Each pair is `[0x10000 | QuestId, Sequence]`, using the full
  Quest sheet number. The eight-entry limit on `activeQuests` does not apply.
  - **Relic quests only** is the default, including for older configurations. On the first eligible notice
    in this mode the framework thread checks JournalGenre row 91 (Resistance Weapons) and caches the
    `Quest.RowId` values with `Quest.JournalGenre.RowId == 91` and `Quest.SortKey` in 50 to 59, 150 to 159,
    250 to 259 or 350 to 359. These groups cover weapon progression, including one-time steps. The genre
    alone also covers field story and weekly quests. The check uses numeric fields in every client language.
  - **Full journal** (`RecordFullBozjaJournal` enabled) keeps every accepted normal quest without a sheet lookup.
  - A readable journal with no accepted quests in the selected scope gives `[]`. An unreadable journal gives
    null in memory and omits the field on the wire. A missing sheet or genre, failed lookup or empty allowlist
    gives the same unknown result in relic-only mode for the rest of the module's lifetime.
- **`encounterId`** on the same kills is the player's current critical engagement (kind 12 `gameId`) when
  the existing run has one unambiguous id for this visit and recording version with no packet gap. Otherwise
  it is omitted. Kills by other players outside the party (`defeatBy` 3) carry neither field.
- **Key items** keep their full EventItem number (at least 2,000,000) in `gameId`, row and chat pairing, and
  award matching. The chat route uses the raw link number and looks up the name in EventItem for quantity parsing.
  Key items skip the bag count check. Ordinary and HQ items retain their existing matching rules.
- **Evidence gap:** synthetic checks cover the pickup rows below, linked loot chat and matching awards. The
  actual relic item row numbers and parameter layouts, presence of an item link on the local loot line and
  presence and layout of a matching ActorControl 517 award have not been verified. Text alone cannot identify a key item.

### Bozjan Southern Front and Zadnor pickups (capture revision 23)

Own pickups in the Bozjan Southern Front (920) and Zadnor (975) have their own route (`Core/BozjaPickups.cs`), apart from the
Eureka one. Delubrum Reginae and the Occult Crescent keep the chat route. The rows are 1232, 1233, 2071 and 2072 as in Eureka,
plus 4576 for Bozjan Clusters; the chat line is the fallback, paired so one pickup is one record.

- **Clusters:** row 4576 is `[quantity, item]` (quantity first), item 31135. Its chat line has no item link, so earlier builds
  saved no cluster. Its award packet (ActorControl 517) is a1 4576, a2 quantity, a3 item; 1232 and 1233 have the item in a2.
- **One decision:** a pickup is held for 1 s after its row (a chat line without its row for 3 s) with no link at all. Its source is
  decided once, when it leaves the hold. A row gives the item and the quantity, also when the chat line came first. A row and its
  chat line pair within 3 s of running time: a game that stood still between them does not part them.
- **`lootSource`:** 0 not known, 1 an enemy, 2 a skirmish, 3 a critical engagement. On every kind 9 record of the two zones.
- **Enemy:** the award packet with the same row, item and quantity within 500 ms before the row, with a battle NPC death in the 150 ms
  before the award and no engagement end. `pktVerdict` 1: exactly one death, `defeatTrackId` names the enemy; when it
  cannot be looked up the source is not known. `pktVerdict` 2: several deaths, no enemy is named, `pktCandidates` lists at most 8 and `pktOrderDeathSeq` the one directly
  before the award. Deaths of players are never read here. Equal pickups close together are matched in order, and only when every row
  has its award.
- **Skirmish:** for 2071 and 2072, the one FATE end id within 250 ms either side of the row (`fateRewardId`).
- **Critical engagement:** the player's own engagement sends director packet 109 sub 0x80000014 (director 0x8004001B in the Bozjan
  Southern Front, 0x80040021 in Zadnor) with a number at its start and 0 at its end. An award with no death before it and one such
  end in the 250 ms before it is source 3. `encounterGapUs` is the time between the two, `encounterNumber` the number from the start
  (the same for every run of one engagement), `encounterId` the engagement the game names as the player's own while it runs (the same
  id as kind 12 `gameId`; absent when the game named none or two). In the recordings all 23 engagement awards came 0.3 to 88.9 ms
  after the end.
- **Not known:** a death and an engagement end together, two skirmish ends, an award or packet that is missing, a missed packet or
  a standstill of the game in the span, evidence dropped for space, or a chat line without its row. Nothing is linked by time: `defeatBy`, `fateRewardCandidateId` and the defeat
  candidates stay absent.
- **Damage and kill chain fields** are set only when exactly one enemy is the source.
- **Recording options changed or zone left:** what is held is decided with what is known and sent, and the evidence is cleared. When only
  the options changed, a chat line keeps waiting for its row and a row for its chat line.
- **Opted out:** when sharing is turned off, or the area is unticked (also when it is ticked again at once), held pickups are dropped. Nothing leaves after opting out, so the
  pickups of the last second (3 s for a chat line without its row) are not saved.
- **Kind 24:** skirmish reward rows with an id count for that FATE only. A chat line without its row keeps the older kind 24 rules. An
  enemy or engagement award never counts. A chat line without its row later than about 8 s after the FATE can miss the kind 24 record.
- If the packet ledger is off at the moment a record is queued, its `pkt*` fields are absent and the source stays.
- **Debug tab:** the "Bozja drops" line counts finished records by source since the plugin was loaded. Never uploaded.
- Only the local player's own pickups are read. No field describes another player.

Replay of three recorded visits through this route (148 pickups, numbers only): 90 one enemy, 12 several enemies at once, 23 skirmish,
23 critical engagement, 0 not known. 49 are cluster pickups; the recording builds saved none. The replay covers the route from the
packet to the queue. The game callbacks, the enemy lookup and the read of the own engagement id are not covered by it.

## Packet ledger and kettle amounts

The packet path runs in all builds behind the existing sharing, recordable-territory and framework-thread gates.
`PacketLedger` is an append-only in-memory journal, capped at 2048 entries. Settled history older than 30 seconds
of event time is removed; unsettled entries are reconciled before capacity eviction.
It retains raw ActorControl categories 6, 12, 109 (director subs 1, 6 and 0x80000010), 517, 2353 and 2357, and numeric
LogMessage rows 557, 549, 9051, 9053, 9054, 9020 to 9027 and 3743. Runtime entity values remain internal and
are never uploaded. The pure ledger computes ownership links, notice pairings and reconciliation results.
Chain (kind 10), EXP (kind 25), defeat (kind 13) and light (kinds 20 and 22) records carry their paired packet
sequence. Chain and EXP also carry the packet's raw numbers. The existing chain, EXP and loot link fields retain
their previous rules, including open links. Packet ownership is additional evidence, not a replacement for those fields.
The Debug tab shows current journal size, numeric path/reason, unmatched notices, alarm packets and quiet packets, imbalance and grouped
counts, late entries, last and maximum settle lag in ms, forced settles, overflow, unmatched light notices and kettle packets,
and `chainDiffs` (numeric chain corrections that differed from the prior value, counted across the session).
Those existing light counters describe the retained window. The additional ledger statistics count settled session
results, late arrivals, overflow and forced settles. Pairing metadata is separate from immutable entries.

For kinds 20 and 22, a light notice takes the oldest unpaired kettle packet at or before it within 500 ms,
with the same forge flag. Multiple candidates mark the local pairing as ambiguous. The ledger also exposes
the packet's ownership link, which both light record kinds serialize.
One pairing is shared by both kinds. A paired kind 22 bypasses the 400 ms duplicate-notice filter. The filter
continues for an unpaired notice. The packet amount is fixed at the notice, before the existing hold finishes.
Kind 22 keeps sample-based `gainYieldBefore`, `gainBarBefore`, `gainYieldAfter`, `gainBarAfter` and EXP context,
but sample-derived amounts go only to the development local log as `old=` when a packet amount is available.
`pkt=<amountKind>:<amount>` in that log permits comparison. A separate trailing `old=<track or none> pkt=<verdict>`
compares the old time-window kill choice with the packet verdict. The release build writes no diagnostic files.
Kind 20 uses the packet and its baseline for `lightYieldBefore`, `lightBarBefore`, `lightYieldAfter`,
`lightBarAfter` and `lightDelta`; a forge still sets `forgeEmptied` and has no delta.

New nullable fields, omitted when absent:

| Fields | Meaning |
| --- | --- |
| `pktSeq`, `pktTickUs`, `pktAmbiguous` | The paired packet capture sequence and hook-entry tick in microseconds; whether several eligible packets existed at pairing. Kind 13's sequence is its death packet, so reward owners can join to it offline |
| `pktVerdict`, `pktOwnerSeq`, `pktCandidates` | Verdict 0 none, 1 linked, 2 several deaths, 3 death and FATE, 4 FATE associated, 5 open; owner death capture sequence only for linked; candidate death capture sequences, up to 8, oldest first |
| `pktCandidateTicksUs`, `pktFateSeqs` | Candidate death hook-entry ticks in microseconds, in exactly the order of `pktCandidates`; capture sequences of FATE packets in the ownership window. These are numbers and capture keys, never runtime entities |
| `pktFateTicksUs`, `pktFateCategories`, `pktFateIds`, `pktFateStates` | Parallel numeric arrays in exactly the order of `pktFateSeqs`: hook-entry ticks in microseconds (`long`), packet categories 2353 or 2357 (`ushort`), game-defined FATE IDs from a1 (`uint`) and raw, undecoded states from a2 (`uint`). Absent when there is no FATE evidence; never runtime entities or FATE names |
| `journalQuests`, `encounterId` | [Bozjan Southern Front and Zadnor journal and key items](#bozjan-southern-front-and-zadnor-journal-and-key-items-capture-revision-24) on own and party kills (kind 13), with `journalQuests` also on own pickups (kind 9) |
| `lootSource`, `encounterId`, `encounterNumber`, `encounterGapUs` | Pickup source fields for kind 9 in the Bozjan Southern Front and Zadnor. See [Bozjan Southern Front and Zadnor pickups](#bozjan-southern-front-and-zadnor-pickups-capture-revision-23) |
| `captureRevision` | Kind 14 in those two zones from revision 25, integer capture rules version on every heartbeat |
| `bozjaLootRows` | Kind 14 in those two zones: true when this build reads their pickup rows and the notice hook is attached, so no cluster recorded means none seen |
| `pktOrderDeathSeq` | Kind 9 from rows 1232 and 1233, and 4576 in the Bozjan Southern Front and Zadnor: the capture sequence of the death packet directly before the award packet, with no other death packet between them, inside the 150 ms ownership span; absent when there is none. Equal to `pktOwnerSeq` when the verdict is linked. In an area pull (several deaths, verdict 2) the owner stays absent and the deaths stay in `pktCandidates` (at most 8); this field names the death the award follows in packet order. A capture sequence, never a runtime entity |
| `pktBalance` | Balance known at emission: 1 balanced, 2 imbalanced, 3 not checkable. Kind 13 queries its death capture sequence; kind 9 queries the retained candidate death sequences without selecting an owner. Omitted while unsettled or unavailable; no later upload rewrite |
| `pktChainNumber`, `pktChainSecondsX100` | Kind 10 paired chain packet number and duration in hundredths of a second; kinds 9, 13, 20, 22 and 25 use the same death's linked chain packet or the display ownership fallback described below |
| `pktExpTotalAfter`, `pktExpToNext`, `pktExpAmount`, `pktExpBonus` | Kind 25 packet EXP total after, requirement for the next level, gain amount and bonus percent |
| `packetPath`, `packetPathWhy` | Path 1 on, 0 off, 2 unpaired. Reason 0 none, 1 hook unavailable/failure, 2 continuity gap, 3 unpaired, 4 exception guard. Path 2 with reason 3 means the path was on but this notice has no packet to pair with by design: only rows 9051 (EXP), 557, 549, 9020 to 9027, 3743 and, in Eureka, the item rows 1232 and 1233 pair, so a level-up row 9053 or 9054 is always path 2 reason 3 (its level change is attached to the preceding 9051 record) |
| `pktKettleYield`, `pktKettleBar`, `pktKettleA5` | Raw packet yield, bar and a5; 1, 2 and 3 are classified gain updates, 255 is forge; a5 0 with yield 0 bar 0 is a full no-change notification when the baseline is full, otherwise unclassified; other a5 values remain raw unclassified evidence |
| `pktKettleBaseYield`, `pktKettleBaseBar` | Prior packet baseline, eligible earlier memory baseline, or baseline carried for the same territory and director |
| `pktAmountKind`, `pktAmountWhy` | Kind 1 exact, 2 at least, 3 unknown, 4 forge, 5 full, no change (a5 0 with yield 0 bar 0 while the kettle is full). Reason 0 none, 1 no baseline, 2 continuity lost, 3 forge, 4 full kettle, 5 path off, 6 unclassified a5 |

Only a5 1, 2 and 3 supply gain amounts. An a5 0 update with yield 0 and bar 0 never becomes a baseline or
changes the last kettle packet used to gate memory baselines. With a resolved baseline of 9/100 it is kind 5
(full, no change), reason 4, and can own a death reward and pair with notice 9027. Without that full baseline it
is Unknown/UnclassifiedA5 with no gain amount or reward ownership. Other non-forge unclassified updates stay
in the journal with Unknown/UnclassifiedA5, no gain amount and no reward ownership; their value becomes the
next baseline. For each director, amount = (yield - baseline yield) * 100 + bar - baseline bar. A forge becomes
the new baseline including its residual bar. A negative step is unknown (continuity lost), then resets the
baseline to that packet. The kettle baseline is kept across visit or territory changes in the same recording
session, keyed by territory and director. Current packet baselines replace older carried values when leaving
a scope; more than 64 carried entries clears the carried set. A recording-version change, continuity gap,
path reset, disable or plugin reload drops it. The first packet after returning may therefore be at least.
A first packet without an eligible earlier memory reading or matching carried baseline is unknown (no baseline). The 1 s valid
memory reading may supply this first baseline only if its tick precedes the packet and follows the last kettle
packet from another director. Memory samples never replace an existing packet baseline and take priority over
a carried baseline. For classified gain updates at yield 9 and bar 100, the amount is a bound, never exact:
newly full uses (yield - baseline yield) * 100 - baseline bar, and already full uses zero.
Kind 22 sets only `gainAmount` for exact, only `gainAtLeast` for a bound, neither for unknown, forge or full
no change. Kind 20's `lightDelta` carries the step for exact or at least and stays absent for full no change;
consult `pktAmountKind` before interpreting it.

When the packet path is on and a light packet is paired, a linked owner supplies `gameId`, `defeatTrackId`, form,
mutation/adaptation flags and existing enemy level fields in kinds 20 and 22. The framework-thread lookup validates
the current object generation and can use a retained tracked enemy after despawn. An unavailable identity is empty.
Grouped light packets leave kill identity empty; kind 20 lists describable anonymous candidate tracks. No grouped
packet chooses a death. Existing light source/link classifications, killer categories and chain fields retain their
meaning. The old time-window kill choice runs for local comparison only when a packet is present. Development
observer and light-gains diagnostics report disagreements between that choice and the packet owner. The dormant
`NoteGainKill` path remains unused.

### EXP values at the event

Kind 25 row 9051 uses the paired EXP packet's total and requirement for `expAfter` and `expNeededAfter`.
Without an event level notice, `expBefore` is total minus packet amount when total is at least amount.
`pktExpBeforeWhy` is absent on success, 1 for a level change at this event, 2 when amount exceeds total,
and 3 when no usable packet exists and the sampled fallback is retained. The packet does not provide
`expNeededBefore`, so that field is absent on this path.

The ledger associates following 9053/9054 notices in notice order within its 500 ms pairing window,
stopping at the next defeat or EXP notice. Their parameters supply `expLevelFrom`/`expLevelTo` and
`expLevelBefore`/`expLevelAfter`; multiple level notices retain the first from and last to. From 0.0.0.23 only the local player's level notices count: the first must start at (or end at) the player's own level before the gain, and each next one must start where the previous ended; a party member's level notice (same row, other levels) and a repeated notice are ignored. A level notice is used at all only when the gain wrapped the EXP bar (`pktExpTotalAfter` below `pktExpAmount`) or the level read from memory after is above the level read before; a party member at the player's own level who levels up is ignored this way (checked by replaying recorded gains). The member's foray level column (column 3 of a group row) is always 0 in the uploads. Whether it is a column the game does not fill or a read bug is not established, so do not use it; the effective level (column 4) is filled. A level change
leaves `expBefore` absent. Without a level notice, the notice context level (or prior sampled level)
supplies both levels; a later timer read cannot assign another kill's level change to this gain.
Bit 32 describes the event level change, bit 64 a missing EXP or level value, and bit 128 is never set
for packet-derived values. On the sampled fallback, bits 32, 64 and 128 keep their existing meanings.
The unchanged sampled record still goes to the development EXP log for comparison. No extra hold is added.
Synthetic tests cover independent burst totals, level up/down ordering, underflow prevention and fallback.
The callback ordering and level notice association still need the documented live EXP crossing check.

### Chain number from the same kill

In Pagos and Pyros, kind 13 takes `chainNumber` from the chain packet Linked to its paired death packet,
or the display ownership fallback below when no linked chain exists.
The lookup runs at the defeat notice and again by death sequence during defeat resolution and before emission.
This captures a chain packet arriving after the defeat notice without pairing that notice again.
Kinds 20, 22 and 25 take the packet chain number when their reward packet is Linked to a death and the chain
packet is Linked to that same death or passes the display ownership fallback. Grouped, FATE-associated, open
and unpaired rewards keep their previous chain value.
Loot follows the sole-candidate or linked-defeat rule above without changing loot linking. All lookups use the
current visit and the existing ledger ownership rules. `chainAgeMs` keeps its existing notice-based meaning;
`pktChainSecondsX100` is the duration supplied by the selected chain packet.

When no linked chain exists, these records use the same ownership lookup as the Debug light table: chain
packets are considered in tick and sequence order, each consuming exactly one available death within the
preceding 150 ms. Multiple available deaths or a FATE packet (2353 or 2357) in that window prevent ownership.
This includes chain 0, which has no row 549 chain notice and no ledger link. The lookup changes neither
ledger links nor notice pairings. A record with no owner under this rule keeps its previous chain value.

The Debug light table, local light text and CSV continue to use a display copy with the linked kill's packet
chain, including chain 0. FATE-only gains have no display chain. Display lookup itself does not change the
observation supplied to enqueue; upload stamping applies the same ownership fallback independently.

Absent chain packets and an off packet path retain the existing chain value. If the path fails after a correction
but before upload, an in-memory, non-serialized fallback restores that value. No extra upload delay is added and
records already sent are not rewritten. Each differing numeric replacement writes `chain old=<n> pkt=<n>` to the
development light-gains log and increments `chainDiffs`; an unknown old number is not a numeric disagreement.
The release build writes no diagnostic files. Pure helper tests cover late loot/defeat ordering, same-owner and
grouped rewards, missing packets, path failure and loot tier boundaries. Native hook timing and multi-client
ownership still require the documented in-game validation.

A visit, territory or recording-version change resets the journal and its baselines. Hook-entry scope checks run
before appending, so the next signal tick cannot clear a first packet already received in the new visit.
Off-thread packet loss or an observer queue drop marks a gap, clears baselines and turns the packet path off
until the next scope reset. An exception guard or unavailable hook turns it off until plugin reload, logs one
warning without values, and cannot escape into the game handler. Every later observation carries path 0.
When off or unpaired, existing sampled fallback values continue with path 0 or 2 and no `pktAmountKind`.
Fallback values survive packet replacement in an internal, non-serialized per-record carrier until enqueue.
Under the ledger lock, the final enqueue boundary decides once: On retains packet values; any other state
restores light amount and bound, kettle before/after/delta/source/forge fields, replaced kill identity and
candidate tracks, chain and loot tier, and EXP totals, requirements, levels and flags. It strips every packet
evidence field, including ticks, FATE keys, balance and amount kind, while retaining path and reason.
This decision and queue insertion share the lock, so an off-thread gap cannot occur between them.
The local development observer file keeps raw runtime IDs from packet capture as before, including death,
killer and target identifiers. For this packet path it is the only place they are written: local, development
builds only, never uploaded. Release builds exclude the observer writer. These runtime identity values are
never added to the observation wire fields; existing treasure/object capture is described separately above.

Validation boundary: pure synthetic tests cover values, pairing, fallback, bounds, resets and guard behavior.
The opt-in replay test reads `session-NN.log` files only when `XIVFORAYS_REPLAY_DIR` is set and writes the numeric
light TSV only when `XIVFORAYS_REPLAY_OUT` is set. It settles every second of replay tick time and forces a final
settle. `XIVFORAYS_REPLAY_OUTDIR` independently selects a directory for `links.tsv` and `stats.tsv`. The first
contains every chain, EXP and non-forge kettle reward and every supported notice, including level up/down
(`n_level_up`, `n_level_down`). The second contains final per-session numeric statistics. Runtime entities are
excluded from both. Native hook behavior and the documented two-client zone-hook check still require in-game evidence.

### Ledger ownership and settlement (pure logic)

Ownership and notice pairing are derived from retained entries ordered by hook-entry tick, then capture sequence.
The in-order append path derives immediately; an entry delivered later that sorts before retained evidence
(earlier tick, or equal tick with lower sequence) rederives links, per-kind
consumption, pairings and kettle baselines. Already emitted records remain snapshots and are not rewritten.
Eligible deaths precede the reward by at most 150 ms and have not already been linked to that reward kind. Exactly one death without FATE evidence links; several
deaths stay grouped and consume none. A death plus FATE evidence stays grouped, except for an item award of a kill drop (kind 4): exactly one death in the 150 ms links it even with FATE evidence in the span (the FATE packets stay listed), and a kind 4 award never consumes the death. Only FATE evidence gives
FATE-associated; neither gives open. Both FATE categories 2353 and 2357 use the same 150 ms window. Candidate
death capture sequences are oldest first and capped at 8. No group chooses a runtime entity as owner.

Chain notices match positive chain numbers and EXP notices match parameter 1 against the packet amount.
Defeat notices take the oldest available death within 60 ms. Chain, EXP, light and forge use 500 ms, including
both endpoints. A packet pairs once. Multiple equal candidates mark ambiguity. An earlier-tick packet, or an
equal-tick packet with a lower sequence, delivered
after its notice can repair that notice in the retained journal; a packet whose tick is after the notice cannot
pair backwards. Standalone pair methods append a numeric notice when the caller has not already supplied one. `PacketLedger.NoticePairing` is nested because the
existing loot notice matcher already uses the top-level name `NoticePairing`. `LightPairing` retains its
existing amount interface and derives from the ledger pairing result.

`Settle` reconciles entries older than 750 ms once, or all entries when forced, preserving the force reason.
The existing 1 s framework signal tick drives it before finishing due records. Visit, territory and recording-version
resets, recording off, disposal and capacity overflow force settlement before clearing or trimming. Every alarm-bearing
report writes one development observer line with counts and packet sequences. The Dalamud warning has counts only
and is throttled to one per 60 s. These diagnostics introduce no new release file writes or hooks.
Unmatched reward and forge packets are alarms; deaths without notices have their own count and never enter the
alarm or quiet packet counters. Quiet packets do not trigger or change the packet alarm line.

Bag containers 0 to 3 keep the last received item and quantity per slot in a map bounded to 2048 slots and cleared on scope reset. A baseline older than 30 s is not trusted. A same-item decrease, or item 0 or quantity 0 emptying an observed stack, is quiet even near a loot notice. Entries save the previous stack at arrival, independent of settlement order, and every update advances the baseline. An unmatched update with a slot, a nonzero item and no trusted earlier value is also quiet when an own item-use action (action type Item, source the local player) matches that item within 1 s in either order, each use excusing at most one such update (the nearest unclaimed one), regardless of quantity. The action id equals the item id; HQ adds 1000000, which the ledger removes before matching. Own uses stay outside the journal in a separate list capped at 256, expire after 30 s relative to the newest use or ledger tick, and clear on scope reset. Only the local player's actions feed this development-only hook route, under the normal framework-thread, sharing, territory, scope and packet-path gates. A known baseline, including an empty slot or a different item, cannot use this route to hide a gain. The move rule was removed: an increase is never quiet because of a matching decrease in another slot. A real move keeps its decrease quiet and raises the alarm once for its unmatched increase.

Known upload limitation: a reward or death packet without a notice creates no observation record. The ledger
counts the missing notice as unmatched (deaths in the separate deaths-without-notice counter). Uploads therefore
cannot reconstruct all packet evidence. For FATE evidence associated with an uploaded reward, the capture keys,
ticks, categories, game-defined IDs and raw states distinguish the retained FATE inputs without decoding them.
FATE packets without an associated uploaded reward remain local to the journal.
Associated FATE sequence, tick, category, ID and state are retained with the reward link so history eviction cannot remove its stamping ingredients or misalign the parallel arrays.
Connected death candidate lists define books over retained history, so a settle cutoff inside a burst does not discard the earlier totals.
Exact kettle amounts are compared with the first baseline and last value. Forge, a continuity gap, unknown
amounts, saturation or different directors make that light book not checkable.
A zero EXP requirement in the book or a preceding packet used for crossing arithmetic makes the EXP book NotCheckable. EXP amounts are compared with
the total change. With a changed requirement and exactly one intervening level-up notice whose parameter 0
(level after) minus parameter 1 (level before) is exactly 1, the step is
previous requirement minus previous total plus next total. A single level-down requires before minus after
to be exactly 1 and uses next total minus next requirement minus previous total. Missing parameters,
multi-level jumps, wrong-direction or ambiguous crossing evidence, or an unexplained first total below
its gain, makes the EXP book not checkable. These book checks do not fill the record's missing `expBefore` at a
level change. Inventory deltas and loot use retained per-item windows joined by gaps of at most 500 ms,
independent of settle cutoffs. A window is checked only after every retained member settles, and is associated
with nearby reward groups without assigning item ownership. Truncated evidence makes a book not checkable.
Complete internal candidate sets connect books even when the uploaded candidate list is capped at 8.
Item award packets (director sub 1 and category 517) remain raw entries with no death links. `RecordLoot` supplies
numeric item/quantity notices to the ledger. A raw award or development inventory packet other than a bag decrease with a same-item loot
notice within 500 ms in either direction is matched and enters neither packet counter. Otherwise it is an alarm,
except for these quiet classes:

- Category 517 packets are quiet only for a1 rows 1946, 1948 and 3980 (exchange), 1258 and 1605 (gil),
  2173 (system error text), or 3743 with its own consumed 3743 notice. Loot rows 657, 3538 and 3599, item-gain
  rows 1232 and 1233, row 3783 and all other rows remain alarms without a matching same-item loot notice.
- Each 3743 carrier, ordered by tick and then sequence, consumes the nearest unused notice of row 3743 within
  500 ms in either direction, with notice sequence breaking equal-distance ties. A notice explains one carrier.
  New assignments use retained entries; counted reservations take precedence over later arrivals.
- Raw inventory updates in bags 0 to 3 can also be quiet when their item equals a category 517 packet's a2,
  that packet has a1 3743 and its own consumed notice, and the update is within 500 ms of the packet in either
  direction. Updates ordered by tick and sequence consume the nearest unused explained carrier, with carrier
  sequence breaking equal-distance ties. One carrier explains one bag update.
- Raw inventory updates in container 1000 (equipped gear) or 3200 to 3599 (armory) are quiet only when metadata-only:
  the same container slot already has the same item and quantity before observing the update (context ignored).
  Unknown baselines, item changes and quantity changes remain alarms.
- Container 2000 (currency) updates are quiet when metadata-only, or when the item is gil and explained by a category
  517 gil carrier (a1 1258 or 1605) within 500 ms in either direction. Non-metadata gil updates, ordered by tick and sequence,
  consume the nearest unused gil carrier, with carrier sequence breaking equal-distance ties. One gil carrier
  explains one gil update. Other currency items with a changed or unknown stack remain alarms.

Bag updates without a decrease, qualifying own item-use evidence or an explaining consumed 3743 carrier, unknown or missing containers, other containers, director sub 1
item awards, and reward or forge packets without a notice remain alarms. `UnmatchedPackets` counts only alarms;
`QuietPackets` counts quiet entries once per settled entry in session statistics and per settlement report.
The metadata-only test compares the stack with the last seen item and quantity of the same container slot, ignoring the update context (recordings show the context changes between updates of one stack). An observed login dump seeds that slot's baseline, so an identical update is metadata-only and quiet in the eligible containers above. An update to a slot never observed has no baseline and stays an alarm unless explained by qualifying own item-use evidence or a carrier under the rules above.
Raw inventory entries retain nullable container and slot numbers, the previous bag stack when known, and a metadata-only flag, which defaults to false;
older four-argument callers mean unknown container.
Stored settled classifications are corrected when retained evidence arrives, including in-order appends after
settlement and reordered entries. Alarm, quiet and matched transitions update counts and remove obsolete audit
rows without double counting on repeated settlement. Quiet explanations reserve specific notice and carrier entries
using stable capture sequence and tick keys, including across rederivation that replaces entry objects. Recipient
reservations outlive their evidence and are removed only when the recipient is evicted or the scope resets. They are
capped at the journal capacity of 2048; if full, the oldest recipient by tick and sequence loses its reservation and
must re-evaluate conservatively. A bag reservation also reserves its carrier's notice before the carrier settles.
Consumed evidence is tracked separately until that evidence itself is evicted, even if its recipient or reservation
has already gone. This set is bounded by retained history and prevents reuse by another recipient. Scope resets
clear both structures. Losing evidence or receiving an unrelated reordered entry cannot turn a reserved quiet entry
into an alarm. New evidence may change an unreserved recipient's classification; a matching loot notice still removes
an entry other than a bag decrease from both counters. No new quiet classification uses evidence already evicted. Expired history totals remain counted.

The replay preserves missing or non-numeric containers as unknown. Missing or invalid context or slot prevents
metadata baseline and delta feeds for that line; the ledger's bag comparison needs a valid container and slot but ignores context. Inventory dumps only seed metadata and delta baselines; updates check metadata before observing
the stack and also append the raw packet. Replay loot comes only from initial kind 9 receipts with source chat or
logmessage; the later observation copy without a source does not feed loot again.
Replay accepts own `hook=fx` item-use evidence only when `XIVFORAYS_REPLAY_PLAYER` supplies a decimal entity id matching
the line's `src`, or the helper receives an explicit player id for a synthetic test. An action must be present;
the ledger normalizes HQ action ids. With the environment variable unset and no explicit player, action lines do
not change ledger results. Damage replay separately accepts all action lines as described above. The player id is used only inside the replay helper and is never added to ledger entries.
Recordings have no visit or territory fields, so replay baselines are conservative only within one recording scope.
Every `hook=gap` line and every backward tick clears inventory baselines; the next update needs fresh evidence.

The existing development inventory probes snapshot packet numbers before
the handler and keep bounded per-slot baselines, cleared on scope changes and observation gaps. Only a known
preceding stack supplies a delta; unseen stacks stay raw. Release builds install no inventory probe for this work,
so their loot-versus-inventory book stays not checkable. Eureka loot links remain open under their existing rule, except item rows 1232 and 1233 linked by the award packet.
Any imbalance flags the book without changing ownership or amounts. A present but uncheckable book makes the
combined result not checkable unless another book is imbalanced. An absent book contributes no verdict.

Reordered entries and entries behind a settled time boundary count as late. Changed settled ownership,
pairings or kettle amounts flag affected groups imbalanced immediately. A late quantitative reward added to
an already checked group also flags that group imbalanced. Statistics retain session totals across visit
resets; raw history, links and baselines reset. Overflow forces settlement before dropping the oldest entry and increments Overflow.
Alarm, quiet and unmatched-notice audit lists are independently capped at 2048 and survive visit resets with
their session counters. Replay feeds raw recorded inventory updates, without synthesizing deltas or loot notices,
and appends `quiet_packets` as the last statistics TSV column. No disk queue, game operation or record delay is added.
