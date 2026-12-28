# Capture specification

## Baseline before Friends release

Source audited at plugin `864a94d` and ingest `5658449`. This describes the checked-in code, not production records. The data flow is plugin → `web.xivforays.com/api/forays/` → MongoDB → BestiaryGeneration.

Both uploads require **Share what I see** (off on a fresh config) and game collection requires a loaded local player in a matching territory and map. The baseline uses localized place-name substring checks for Eureka, Zadnor, Bozjan Southern Front and South Horn. The base URL is configurable. Every POST uses JSON (camelCase on the wire), `X-Api-Key` and `User-Agent: XivForays/<assembly version>`. No durable upload spool exists.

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

Recording remains opt-in. The zone gate (`Core/ForayZones.cs`, 0.0.0.12) uses territory IDs for the four Eureka zones (732, 763, 795, 827), Bozjan Southern Front (920), Zadnor (975), Delubrum Reginae (936) and both Occult Crescent Horns (1252, 1346). Any map layer owned by the zone is accepted: the Baldesion Arsenal (maps 520-527 in 827), Castrum Lacus Litore (616 in 920), the Dalriada (673-675 in 975), the Delubrum floors (641-647) and the Forked Tower (Tower of Blood 968-990 in 1252, Tower of Magic 1136-1191 in 1346). Eureka Orthos (1099-1108, 1124) is excluded, and from capture revision 76 Delubrum Reginae (Savage) (937). A loaded character outside zone transitions is required. `XivForays.Plugin.Tests/GameSheetTerritoryTests.cs` checks the IDs against the local game sheets. A shared random visit ID resets at territory changes. It identifies one recorder's visit, never a shared server instance. No transition synthesizes a kill or event end.

The original two POST routes retain their JSON shape and collection layout. Live enemy rows refresh the native foray level at each sample and drop stale dead rows. Zero still means the native value is unavailable. Mutation and adaptation are checked independently against status IDs resolved from the English game sheet. The legacy FATE endpoint still accepts observed disappearance as a completion and uses the initial centre and radius for compatibility.

The legacy POST roots are `Fate` at `fateended` and a list of `EnemyPosition` at `enemyposition`. Both include
visit, map, territory, coordinates and timing. FATE includes the game name, level and radius. The optional
reward child (including item names) is left null. Optional legacy enemy snapshots include monster names,
element, level, adaptation, mutation and combat. These routes use web JSON defaults, including nulls.

The destination is configurable in settings, which also store the API key. POST requests accept HTTPS or
loopback HTTP without redirects or cookies. Only the canonical host `web.xivforays.com` and loopback get
the key. Other HTTPS hosts can receive unauthenticated payloads, with one warning per client and no URL.
The user agent includes the plugin version. The destination can associate requests by network origin,
credential, time and capture session.

The Dalamud settings are the only file the friends build saves (`NoFilesTests` checks the built plugin). Its log lines go to Dalamud's own log.
The separate public coverage request includes the version and can send If-None-Match or If-Modified-Since,
without the key. The overlay can read position before returning on unsupported maps. Release host logs
include upload status and errors, performance counters, pose and distance summaries, and context summaries
(job, levels, board, chain, group and status counts, death state and instance timing).

### One recorder per game process (single-instance lease)

Two copies of the plugin loaded in one game (a development and a release copy, or a reload leftover) used to record the same visit twice. One copy now records; the others stand by. Two game clients are two processes and both keep recording.

- Store: a process-wide slot, an AppDomain data entry holding two 64-bit numbers: owner token (random, 0 means free) and last renew (clock milliseconds). Changed with Interlocked compare-and-swap. No kernel objects, no names, nothing about the character or account is stored.
- Timings: acquire at load; the holder renews every 1 s from the frame update (in any territory); a standby copy retries every 2 s; a lease is stale at 10 s without a renew.
- Stale takeover guard: a copy takes over a stale lease only if its own previous tick was under 5 s ago (a longer gap is a hitch that paused every copy, not a death; this is separate from the 2 s retry interval) and only after 2 consecutive stale checks.
- Release: Dispose marks the copy disposed first (a leaked frame handler can never take the lease again), then sets the token to 0 only if it is its own, so a reload hands over at once. A leaked copy that stops ticking is taken over after the stale limit.
- Fail open: if the slot cannot be created or has an unexpected shape, the copy records as before and logs one warning.
- Gated while in standby: IsInRecordableTerritory, IsInQuestRecordingTerritory, IsInKuganeOptIn and LockboxPlace (so the enemy, FATE, signal, quest, lockbox, death and action hooks all stop), plus a backstop in ObservationService.TryRecord. Records already queued stay queued and keep uploading; nothing is cleared.
- Eligibility: a copy contends for the lease, and keeps it, only where it would record: data sharing on and the current territory is one of its recorded scopes (its content ticked, its quest opt-in, the Kugane lockbox opt-in, or Gangos with Bozja ticked). Otherwise it gives the lease up at once, so a copy with Eureka off cannot block a copy with Eureka on. A plugin that is being disposed admits nothing, whatever its lease says. Standby means another live copy owns the slot: a copy that gave the lease up (it left its recorded zones) still admits the flush of the visit it just left, because the slot is free; with two copies this can at worst duplicate, never lose. Taking its own free lease back is not a takeover and starts no extra visit. The gate also checks the slot at the moment of capture, not a cached state, so a copy taken over stops recording immediately.
- Handover loss: after a stale takeover (10 s without a renew) state the displaced holder had open (an open death, pending EXP, a burst) is dropped, not handed on; the new holder records from its own view. When a copy gives the lease up itself (it left the zones it records), the visit-end flush of the visits it recorded in is still queued, even if the other copy took the lease within the second before the flush (a bounded list of visit ids; fresh capture is never authorized this way). A copy displaced by a takeover before it could release gets no such authorization. A lone copy never loses that flush (a free slot admits). A plugin reload still clears the records not yet sent and the capture state held in memory, exactly as before this change; the lease only makes the hand-over to the other copy immediate.
- Free slot (decided limit, 9 Dec): while nobody holds the lease (both copies outside their scopes), both may admit for up to about 2 s until one acquires; the worst result is a short duplicate, never a loss, and a lone copy needs this so it can flush the visit it leaves. A grace hold before a free slot admits was considered and not built: it would trade a rare short duplicate for a possible short loss.
- Slow frames (decided limit, 9 Dec): a standby copy takes over a dead holder only if its own ticks are under 5 s apart; with frames 5 s or more apart (a frozen game) it never does. This is pathological and accepted.
- Visit id: taking the lease over, or losing it, starts a new visit id, so modules close what they hold as on a zone change. A visit started this way is not a zone entry.
- Debug tab: "Recording: standby, another copy of XivForays is recording in this game", and a lease line (holder, standby or fail-open, takeovers).
- No upload format change. Consumers that merge world events across one sender's concurrent visits need instance evidence (same FATE start time, same NM spawn time), not sender, zone and time alone.
- Evidence: pure logic and tests (`RecorderLeaseTests`). Not yet validated in game with two loaded copies.

### Versioned observations

Kettle validation: release and development builds allow game builds `2026.11.03.0000.0000` and
`2026.11.25.0000.0000` in Pagos and Pyros. Development address logging (director, block, yield and bar)
requires the unverified-build gate. Neither listed version activates that path. Addresses stay local.
See [kettle light](KETTLE_LIGHT.md) for checks.

Capture revision 90 (in published builds from 0.0.0.31, revision 92; before that in the maintainer's own builds only): in the Occult Crescent, when an enemy in view carries Fire, Ice, Lightning or Wind Weakness (statuses 5322 to 5325, put there by Occult Libra), kind 1 or a kind 2 record carries `weakness` (bits 1 fire, 2 ice, 4 lightning, 8 wind), once per visit for each enemy type, knowledge level and element. Read from the status list the client holds; no hook, and not who cast it.

Capture revision 40 adds [Occult Crescent payouts and award order](#occult-crescent-payouts-and-award-order-capture-revision-40) and `deathPacketSecondBy` on kind 36.

Capture revision 39 adds [Occult Crescent collector capture](#occult-crescent-collector-capture-capture-revision-39).

Capture revision 36 limits quest activity to the four Eureka quests (see
[Eureka quest activity](#eureka-quest-activity-kinds-32-to-35)) and tightens `link-v3` in the Bozja fields: a death that
already paid blocks older deaths, the memory quest excuses only its own three items, a defeat name shared by two enemy
types stays unbound, and every linked pickup carries `defeatAgeMs`. `mettleBuffs` is read only when the reward arrives:
in the item or mettle row's callback for kind 9, with the reward window for kind 24. A failed read, or a kind 24 record
without a window, leaves it absent.

Capture revision 73 is 72 with another `[hooks]` line in dalamud.log (docs/WHERE_IT_RUNS.md). No record or field changes.

Capture revision 87 also adds quest 69565 (Let Me Holster That for You) to the open quests of the Bozja fields (`activeRelicQuests`): Garlean Synthetic Fabric
(32201) only drops with it, so without it a clear could not count. An older record without it does not say that it was closed.

Capture revision 89 is 88 with no sign and no count at a known place in Eureka and the Occult Crescent. No record or field changes.

Capture revision 88 is 87 with other signs in the game and on the map. No record or field changes.

Capture revision 87. The game's line "You gain N experience points" (LogMessage rows 588, 589 and 7300, `noticeParams` = job, amount, bonus percent, kind 23)
names the engagement, duel or encounter that paid it, with `lootSource=3` and `encounterId`. The amount itself was already kept since revision 56, but without its event, and
it was lost during a loading screen. The line is held for 1.25 s in the Bozja fields and 1.5 s in the Occult Crescent. A kill and a FATE print the same line, so it
stays open unless all of this holds:

- Southern Front and Zadnor: its mettle line, lockbox or coin is within 20 ms, exactly one engagement ended within 1 s after battle, no skirmish ended in that time.
- Occult Crescent: silver or tomestones were awarded within 50 ms, exactly one engagement ended within 1.5 s after battle, no paying FATE within 150 ms and no FATE end within 1.5 s.
- Both: no enemy died in the 150 ms before it, and no second such line, or in the Bozja fields a chain line, stands in the same 20 ms (50 ms in the Occult Crescent).

At the level cap the game prints no line. Then everything the engagement paid (kinds 9 and 23, `lootSource=3`) has `expAtCap` true: the job stood at the highest level the
account can reach and no such line had come in the last 5 s. Absent means not known. The server message behind the line is not known, because nobody below the cap was recorded yet. No hook is new.

Capture revision 86. An enemy that gives up and is whole again starts a new fight, in the sums of the death record, in the `dmg` fields and in `hitProof`:
who hit it only before that has no part in a later death. So it can leave a pickup open that 85 would have linked by an earlier attempt; every other link stays. `fightAgainMs` says when.
`fightMissing` no longer hides behind a last blow that was bigger than the health left. `fightRoster` is 0 whenever the party could not be read during the fight,
and notices a member who leaves while others are in another zone. A member who joins counts as party at once, not after up to a second. A drain by the enemy's own attack is in
`fightHeals`. `recordsLost` counts a record that is too large as too large, not as refused. `pktGapMs` stays on an open pickup when the journal was cleared. No hook is new.

Capture revision 85. The death record (kind 36) also has [every single hit](#the-single-hits), healing apart, and the player's own place
(`playerX`, `playerY`, `playerZ`). Kind 14 has `partyKey`, `partyTotal` (1 solo) and `serverOffsetMs` every 30 seconds, and `recordsLost`: records the plugin had
to drop since it was started, `[memory full, enemy samples for the same reason, refused by the server, too large, unreadable, deaths over the
limit of a visit]`. The `dmg` fields and `hitProof` no longer take a heal on an enemy, or an enemy that drains health, for damage. No hook is new, and nothing here decides a link.

Capture revision 84. The death record (kind 36) of every enemy that dies in sight, in every ticked zone, says how the whole fight went
([fight fields](#the-whole-fight-on-the-death-record)). A pickup (kind 9) keeps the measured time between the kill and its reward in `pktGapMs`:
milliseconds with three decimals from the death message to the award message, for the kill in `pktOwnerSeq`, else for the one in
`pktOrderDeathSeq`, so also when the link stayed open. `defeatAgeMs` stays as it was, rounded up. No hook is new, and no link or `dmg` field changes. 82 and 83 had a
gap of 150 ms and were never used.

Capture revision 81. Bozja and Zadnor loot up to 20 ms behind a death counts as straight behind it ([step 8](#bozja-field-attribution)), 2 ms before.
With the damage by side of 79. No field, hook or reading is new.

Capture revision 79. In the Southern Front and Zadnor a kill (kind 13) carries the [damage by side](#per-kill-damage-by-side) again, which
revisions 26 to 78 left out. Only a kill tied to its own death message (`enemyMatch` 6, `pktSeq`) has it, from the hits on that very enemy;
when the tie is lost before the record leaves, the numbers go too. The death record (kind 36) carries the same fields there when the player or the
party damaged the enemy (`hitProof` 1), so a kill that a stranger finished has them as well. When the killer's side in the hits is another one
than in the record, because the party has just changed, both stay empty. No hook, reading, name or id is new, and the numbers decide no link.

Capture revision 78. A Bozja or Zadnor fragment straight behind its kill is linked also when the drop table lists other fragments
for that enemy, and says so with `linkTable` 3 ([step 7](#bozja-field-attribution)). The defeat notice of that kill is tied the same way.
The table now holds Compassion for Zadnor Wivre, Golem and Gagana (12969 to 12971; it said Desperation) and Preparation for Zadnor
Bhoot and Dullahan (12925, 12928; they were missing). Up to revision 77 the pickups of the first three were answer 3 with their
death in `pktOrderDeathSeq`, so processing can restore them. No field, hook or reading is new.

Capture revision 77. Kind 37 has a [fact 8](#what-the-game-said-kind-37): the number, category and arrival of every message of a
payout run, of the one in front and of the one right behind (`Core/PayoutOrder.cs`). No other record changes and none waits for it. No new hook
and no new reading.

Capture revision 76. Southern Front and Zadnor pickups, which leave by their own route, now carry `bundleStartSeq`, `frontSeq`,
`frontCategory`, `frontAgeUs` and `purseFull` of revision 75 too. A record that loses its packet number loses these order fields with it.
Delubrum Reginae (Savage) (937) is no longer recorded: no hook, listener or timer is on there.

Capture revision 75. Kind 23 is written for every "not received" row (`Core/NotReceivedRows.cs`), in every recorded zone, live
or while loading, own messages only, never deduped, with the `pktSeq` of its actor control 517 award when one is there (same row
and item). Kinds 9 and 23 take `bundleStartSeq`, `frontSeq`, `frontCategory`, `frontAgeUs` from `Core/RewardBundles.cs`: a run is
the own controls 12, 109, 378, 517, 523, 2101, 2650 with no other control between them (and under 0.1 s apart); the front is the
control before it, under 0.1 s old. Kind 9 takes `purseFull` [stock, limit] when control 378 [255, item, limit, stock] just
before it left the stock at the limit. No new hook.

Capture revision 74 adds no field. A pot coffer's items wait up to 100 ms for its use message. When the silver or gold purse
is full the game sends "you cannot carry any more" (message 4577, with the item) in place of that award: it holds the
award's place when the coffer's block is recognised, and is never an amount received. An amount of which only part fits is
recorded as that part; no message says so. The heartbeat's `awards` counts as recorded only pickups that an award message
came for.

Capture revision 71 leaves `appraisalDiscarded` (kind 38) out when the discard message was not being read at the moment of the result. In 67 to 70
it could say false (kept) then. No other field changes.

Capture revision 70 is 69 with one more condition on that read: only inside the memory page the game itself just read. No field changes.

Capture revision 69 reads `zoneServerId` (kinds 14 and 19) inside the ticked zone, from the 16 bytes in front of an action message, and needs no hook
of its own for it. Two messages have to agree. It is absent until the first actions near the player, so take it from any record of the visit.
Revision 68 never has it.

Capture revision 68 turns every hook, listener and timer on and off with the ticked zones: see [where the plugin runs](WHERE_IT_RUNS.md). No other
field changes.

Capture revision 67 adds [kind 38](#appraisal-of-a-forgotten-fragment-kind-38), one record for every appraisal of a forgotten fragment, also in Gangos
(territory 915), and `appraisals` on kind 14. A LogMessage 3980 about a fragment is no longer sent as kind 23, because it is part of kind 38.

Capture revisions 65 and 66 change the overlay only (Pack watch). No field changes.

Capture revision 64 marks the extra kind 14 that leaves when a visit ends: `sinceHeartbeatMs` is the time since the regular one before it, 0 to
about 30,000. Every other kind 14 has no such field. A reader that counts a kind 14 as 30 seconds of watching leaves the marked one out, because
the regular one before it already stands for that time. The extra one is not sent when the plugin closes, when sharing is turned off or when
its area is unticked, so counts of the last half minute are missing then.

Capture revision 63 keeps more of what comes while the screen loads inside a zone, with the usual kinds: chain (10), defeats (8), elemental EXP
(25), "inventory full" and the mettle of Delubrum Reginae (23). None has a position. A defeat of such a moment outside the two Bozja fields has no
enemy (`enemyMatch` none), because the enemies in view afterwards are others; its packet number still joins kind 36. An EXP gain of such a moment is
never put down to a kill (`expSource` 0), because a FATE's end is not seen then. A kind 36 of such a moment has no `deathDistance`, and an own kill
is no longer written as a party member's when the own character can't be read for a moment. Other lines of such a moment are only counted
(kind 37, fact 7).
Kind 14 carries `gains`: own mettle gains (Bozja) and own elemental EXP gains (Eureka), counted like `awards`. The message is control 109 with step
0x80000010 and an amount. When a visit ends, one more kind 14 leaves with its last counts, at the time and place of the last reading (at most about a second
before the end or the loading screen). It has no `lootSilent` or `defeatSilent`.

Capture revision 62 expects no chat line for an award or own kill that comes while the screen loads. In 61 such a moment could set
`lootSilent` or `defeatSilent` to 1 although the messages were on. No other field changes.

Capture revision 61 keeps rewards that come while the screen loads inside a zone, for example during a teleport. Kinds 9, 36 and 37 are
then written as usual. Up to revision 60 such a reward left no record at all, and the pickup held at that moment and the first one after it
had no packet fields (`packetPath`, `pktSeq`, `dropAnswer`). A kind 9 of such a moment has no `playerX`/`Y`/`Z` and no party distances, and outside
the two Bozja fields `lootSource` 0. Chain, EXP and defeat lines of such a moment have no record of their own; the packet is in kind 37 (fact 1).
Kind 14 carries `awards`: own item and currency awards of this visit (control 517, rows 1232 and 1233, 4576 in the Bozja fields, the Occult
Crescent's pay rows) as [came, stored, line never read, record not taken]. The rest of the sum is still held, for a second or two. A rest that
stays, or a number in the last two places, is a loss.

Capture revision 60 narrows one certainty of 58 ([drop rule, step 6](#bozja-field-attribution)): while a member is away, an own
item that came from another kill stands between a death and its award, so the award is answer 2 again. No field changes.

Capture revision 59 stops taking a redraw for births. When at least two enemies, and at least half of the living ones in view,
are gone in the scan in which new ones come, the game replaced what it shows. Kinds 1, 15 and 16 then have `seenSpawning` false
and kind 1 has no `respawn`. The sighting itself is sent as before. Every kind 1 carries `arrival`: `appeared` (enemies that came
in this scan, this one included), `inViewBefore` (living ones in the scan before), `gone` (how many of those were missing) and
`sinceDeathMs` (since the last seen death of this enemy at this place, absent without one). `isInCombat` was there already. In 55,480 stored births
the rule takes 701 at 59 moments, none of them 20 to 60 s after a death there. Neither the number at once nor combat is used: of the
births without such a death, those in combat and those that came nine or ten at once lie on a spawn known from another visit as often as others.

Capture revision 58 changes one link rule: one death in the Southern Front or Zadnor can own two different items
([drop rule, step 3](#bozja-field-attribution)). No field changes. Both items name the same death in `pktOwnerSeq`.

Capture revision 57 changes three details of 56. A number of 0x10000000 or more in a kind 23 line could be an actor's and becomes
-1, as in kind 37. A loading screen writes no path record. Counts of one visit never include messages of another. Reading the
game's texts for kind 33 is also tried again after a failure (after 1, 2, 4 and up to 30 minutes), with one warning in the log.

Capture revision 56 adds [kind 37](#what-the-game-said-kind-37), gives kind 36 `hitProof` and `enemyTrackId`, keeps the counter
channel (LogMessage `LogKind` 64) raw in kind 23 where no other route reads a row, and stores the text of kind 33 only when the
game's own files hold the line. No link rule changes and no field is removed or renamed.

Capture revision 55 gives the items of Castrum Lacus Litore and the Dalriada [the fight whose coffer paid them](#raid-rewards-capture-revisions-52-to-55),
and Delubrum Reginae follows the same rule. The two field zones outside those raids, Eureka and the Occult Crescent are unchanged.

Capture revision 54 stores the [mettle of Delubrum Reginae](#raid-rewards-capture-revisions-52-to-55), which was not recorded
before. Nothing else changes. Revision 53 was a test build on 52 with one more field, which 54 does not have.

Capture revision 52 changes [Delubrum Reginae](#raid-rewards-capture-revisions-52-to-55) (936, 937) only: an item is never tied to a
kill by the time since it.

Capture revision 51 adds numbers for lining up the records of two players in one instance. No rule changes.

- `serverOffsetMs` (kinds 9, 13 and 36): milliseconds to add to `observedAtMs` to get close to the server's time. It comes from the
  game's Eorzea time, which follows the server in steps of about 50 ms. **It lags the server's packet time by about 470 ms, don't
  read it as exact.** Measured on one PC on 22 and 23 December 2026: the middle value of ten minutes was 434 to 519 ms behind in 21
  of 21 windows, while that PC's own clock error went from 1.4 to 0.3 s; 159 single values were 292 to 579 ms behind (middle 460).
  Not known: whether ping or frame rate changes the lag, because both evenings had the same connection and no other PC has packet
  times. To compare two PCs, use the middle value of about ten minutes for each. The common lag then cancels, so add nothing;
  allow 1 s either way, and never decide the order of two events from it. Tested on one pair of PCs only: 13 FATE ends seen by
  both, 1.9 to 2.8 s apart raw, were 0.62 s or less apart after lining up. `frameworkUtc` on kind 19 is no substitute: it is the
  PC's own clock. Checked on 26,458 packets of 21 to 23 December: the second worked out this way was the one in the packet's
  header or the one before it, while the PC's clock was one or two seconds behind. When the game stalls, a single value can be
  off by the length of the stall, so use the middle value of several records.
- `partyKey` (kinds 9, 13 and 36, from capture revision 72): a whole number below 2^53, the first 53 bits of the SHA-256 of a fixed
  label, the server's day (UTC), the party number the game holds for the own party (`PartyId`) and the party size. The raw party
  number is not sent and no member's id or name is read for it. Read from the game's memory when the record is made: no hook and
  nothing that runs outside the ticked zones. Absent when solo, when the party number is 0, or when the server's time is unknown.
  It is meant to be the same for all members; this and what `PartyId` does when members change are not yet checked in game.
- `partyFarthest` (kinds 9 and 13): 3D distance in whole yalms, rounded up, to the farthest other party member. Absent when
  solo or when the position of any member is unknown.
- `recordsLost`, `partyKey`, `partyTotal`, `serverOffsetMs` (kind 14): see capture revision 85. The extra one of a visit that ended has none of them.
- `sinceHeartbeatMs` (kind 14): only on the extra one of a visit that ended, see capture revision 64.
- `gains` (kind 14): the same for own mettle and elemental EXP gains, see capture revision 63.
- `appraisals` (kind 14): forgotten fragments of this visit, `[gone from the bags, results shown, stored, record not taken]`, see [kind 38](#appraisal-of-a-forgotten-fragment-kind-38). Absent before the first one.
- `awards` (kind 14): own awards of this visit and what became of them, see capture revision 61. Absent before the first one.
- `deathPackets` (kind 14): enemy death packets that reached the plugin so far in this visit, whoever made the kill, counted
  before any is recorded. Absent when deaths are not being read. If as many kind 36 records of the visit arrived up to that
  heartbeat, none is missing, and only then does the absence of a death prove anything.

Capture revision 35 adds `mettleBuffs` to Bozjan Southern Front and Zadnor rewards: kind 9 with
`lootSource` 2 (skirmish) or 3 (critical engagement) and kind 24. It holds the recorder's own
mettle buffs when the reward arrived as `[[statusId, param, timeLeftDs]]`. The only one known is
High Morale (status 2365). An empty array means the status list was read and none was active.
An absent field means unknown, including every record before revision 35. The first pickup of a
skirmish or critical engagement block also carries `mettleGain`, the amount from LogMessage row 9635.

Capture revision 34 includes the recorder in `partyTotal`. In the Bozja fields it matches own
and party defeat notices to death packets by enemy type and killer category, and lets cluster
pickups link to either kind of kill.

Capture revision 33 introduced `link-v3` for [Bozja field enemy links](#bozja-field-attribution).
Linked kind 9 records distinguish own kills (`linkKind=1`) from party kills (`linkKind=2`).

Capture revision 32 adds kind 36, recorder position and party counts on kinds 9 and 13, and
the zone server number in both builds. In every recordable foray the plugin takes the following
readings on the framework thread while sharing is enabled.

- A battle NPC death packet produces one kind 36 even without a defeat notice. A corresponding
  kind 13 is a separate notice. Count the death once. The live ledger and the Bozja pickup route
  both restrict category 6 candidates to the battle NPC entity range. Player deaths cannot be candidates.
  Join `pktOrderDeathSeq`, each `pktCandidates` entry and `pktOwnerSeq` to kind 36 `pktSeq` within
  the same `captureSession` and `visitId`. This identifies a packet, without assigning drop credit.
  The record keeps its key even if the notice linker goes offline.
- Kind 36 takes `gameId` from the visible combatant's BNpcBase or, after disappearance, the last
  live type for the entity in this visit. A cache hit cannot establish the object generation.
  Missing types stay absent. `deathPacketDefeatBy` uses the kind 13 classifier, including pet owner
  lookup, with 0 unknown, 1 self, 2 party and 3 other player. `deathDistance` is the 3D distance
  in yalms from the recorder to the visible enemy, absent without two finite positions.
  No positions, runtime identifiers, player details, notice text or reward links enter kind 36.
- The in-memory upload queue admits up to 5,000 kind 36 rows per visit. At the limit the newest
  replaces the oldest pending death of that visit. If none remains pending, the new death is dropped.
  Batches already sent or awaiting retry retain their contents. Debug technical details count both
  kinds of limit drops since load. This limit, capture gaps, opt-out and ordinary upload loss can
  leave missing join targets. A missing target gives no evidence of who made the kill.
- Kind 9 receipts and kind 13 defeats, including open notices, keep `playerX`, `playerY`, `playerZ`
  at notice time, before any matching hold. Kind 13 `x`, `y`, `z` still describe the enemy.
  From revision 34, `partyTotal` includes the recorder and unloaded members (1 solo, 2 in a duo).
  Revisions 32 and 33 excluded the recorder (0 solo). `partyWithin30` counts only other members
  with a visible position at most 30 yalms away in 3D (0 solo).
  A changing or unreadable roster omits both counts. Invalid recorder coordinates omit the position
  and near count. Only counts and, from revision 51, the farthest distance leave the callback. No party positions or
  identifiers are sent.

Capture revision 31 uses numeric defeat and chain notices in every foray. An English system
line can no longer count an extra kill, suppress a chain row or clear the defeat warning.
Personal pickup rows 1232, 1233, 2071 and 2072 now also feed both Horns and Delubrum Reginae.
The item fallback uses the same local-source and link checks in every language. Known coffer
event objects use their base IDs first. The light table selects EXP buffs by status ID before
looking up local labels. The upload schema is unchanged.

Capture revision 30 added two optional numbers to the kind 14 heartbeat. API 15 exposes no
documented channel mapping for the log tab settings. The check uses existing callbacks while
recording in a foray. It never reads chat tab contents or changes filters.

- `lootSilent` checks local item and cluster awards (ActorControl 517, rows 1232, 1233 and 4576)
  against local loot channel lines. A numbered pickup row can still record a drop without that line.
- `defeatSilent` checks battle NPC death packets (category 6) naming the local killer against
  own defeat notices (row 557 only from revision 31). A visible death or an English line cannot clear it.
- Each is 1 after three seconds without a notice following the first outstanding packet,
  0 once a notice arrives, omitted until either happens. Further packets do not extend the wait.
  A notice clears the whole channel's warning. Visit and recording changes reset the check.
  Loot checks the local channel tag before parsing, even when a line is refused. Defeat checks
  structured source and target information. Either callback can arrive while printing is hidden.
  A missing callback can also cause silence. The warning in the main window and Debug tab
  prompts a filter check and does not change capture or establish whether a specific drop was lost.

Capture revision 29 binds [Bozja field pack kills](#bozja-field-attribution) by death packet
and pairs complete groups of repeated awards and pickup rows in order.

Capture revision 28 uses packet order for [Bozja field enemy links](#bozja-field-attribution)
(`link-v2`). The two-second limit is a sanity check on the selected death.

Capture revision 27 limits [Bozja field quest context](#quest-context) to open relic quest IDs.

Capture revision 26 drops dialogue from unknown named speakers across all NPC channels and removes
queued records when their recording scope is turned off. The notice formats for kinds 23 and 34 are unchanged.

Both chat callbacks check the channel through `NoticeGate` before reading sender or text. Private channels
(tells, party, alliance, FC, linkshells, cross-world linkshells, say, shout, yell, novice network, emotes
and echo) stop at the type check. System, error and loot fallbacks use source and place checks. NPC
channels have a separate source check. The plugin does not read friend lists or retainer inventories.
Defeat source and party names and home worlds are compared locally for attribution.

`LogMessage` rows are game system templates. `NoticeGate.Log` admits every row. For unlisted rows the
only parameter access is `TryGetIntParameter`. Neither the capture handler nor the development observer
reads string parameters or text from those rows. The observer records integers and marks other slots
with a dash. Defeat attribution uses entity metadata. Only the exchange handler reads item links from string
parameters, using the item expressions in the listed exchange templates.

`POST /api/forays/observations` carries an object with `schemaVersion: 1`, a random `batchId` GUID, `captureRevision` and an `observations` array of 1 to 256 typed records. JSON property names use camelCase. Omitted optional fields mean unavailable or inapplicable. Every record carries numeric `kind`, `observedAtMs` (UTC Unix milliseconds), `visitId`, `territoryId`, `mapId` and optional `weatherId` and `shownWeatherId`. `weatherId` is the CALCULATED weather: the standard Eorzea weather hash of the UTC time (8 Eorzea hour periods) against the zone's weather rate table (TerritoryType.WeatherRate, read from the game sheets at runtime; cumulative rates), so it is correct even when the client shows a different weather (for example while the Ovni NM is up in Hydatos). `shownWeatherId` is the weather row the client is showing; it is absent when none, and differs from `weatherId` when the game overrides the display. Before this change `weatherId` was the live client weather row. In Eureka, player context includes current and effective elemental levels and a synced flag when available. In Occult Crescent, it includes current and effective Knowledge Levels. Both values come from the game's content-value keys. No generic job level substitutes for an unavailable elemental or Knowledge Level.

| Kind | Trigger and specific fields |
| --- | --- |
| 1–4 enemy appeared / sampled / died / disappeared | Scan every 500 ms (local). A sample is recorded only when elemental/Knowledge Level, mutation/adaptation, model ID or scale changes, when the enemy moved 15 yalms since its last record, and once every 30 seconds per live enemy (0.0.0.12; was every 5 s). Includes base ID (`gameId`), random `enemyTrackId`, XYZ, `modelCharaId` and `modelScale` (0.0.0.12), applicable elemental/Knowledge Level and element ID, combat level, mutation/adaptation flags and current combat heuristic. A visible transition to zero HP produces a death. Disappearance uses the last observed XYZ and the time/weather when loss was noticed. Visits do not share enemy IDs. |
| 5–8 FATE first seen running / updated / terminal / disappeared | Poll every second (0.0.0.19; was every 500 ms). Includes FATE ID, observed centre/radius, game start epoch seconds, progress and state. Emits an update on progress or geometry changes. Ended/Failed is terminal. A missing or replaced entry is a separate observation. |
| 9 loot | For 920 and 975 use the [field rules](#bozja-field-attribution). Other zones follow these rules. Item and quantity come from LogMessage rows 657, 3538 and 3599 (quantity first), 1232, 1233, 2071 and 2072 (item first), or 1258 and 1605 (gil). The local loot fallback requires one nonzero item link or an exact English gil receipt. All clients use the same rule. An English pickup can start with the second person or an own-name form checked locally. Other English subjects with the pickup verb and lines starting with "You " or "Your " that fail that check are rejected. Other formats take the first number outside the localized item name or default to one. Unrecognized lines with one link can be misclassified. No text is sent. Records carry `noticeRow` when structured, and the receiver's `chainNumber` and `chainAgeMs` at receipt. A FATE finish within the 5 s window supplies `fateRewardCandidateId` and leaves the item source open. The player reward window can support the item in kind 24. For Eureka loot from the chat line or other rows, keep the source open even when there is only one local kill, since a party drop outside view can produce the same receipt; a pickup from row 1232 or 1233 whose award packet links to one death is tied to that enemy (a Linked row carries `defeatTrackId` and the `pkt*` fields but not `defeatBy`, and keeps `expLinkMethod` open; verdicts 3 and 4, GroupedDeathAndFate and FateAssociated, leave `defeatTrackId` empty; `pktCandidates` lists at most 8 deaths, oldest first). In Eureka, when the chat line comes before its row, the row enriches the record the chat made while it is still in the 1 s burst hold (row id, item, quantity, row tick and packet evidence). If that record already left the hold the row is counted in Debug as "row after chat, record gone" and the record stays chat-only with its open link. Elsewhere a single local defeat within 5 s can supply `defeatTrackId`, `defeatBy` and `defeatAgeMs`. Multiple candidates leave the source open. An accepted link can wait up to 1.5 s for the enemy lookup and retains the receipt's original `observedAtMs`. Capture revision 17 adds `lootKillChainNumber` and `lootChainTierCrossed` for loot with a defeat track. See [Defeat, EXP, chain and loot notice linking](#defeat-exp-chain-and-loot-notice-linking). |
| 10 chain | For 920 and 975 use the [field rules](#bozja-field-attribution). Other zones follow these rules. The EXP chain notice (LogMessage row 549) contributes the chain number and current context. From 0.0.0.15 it carries `defeatTrackId` / `defeatAgeMs` / `defeatBy` when linked. Capture revision 15 uses an independent newest-first queue and keeps uncertain matches open. See [EXP and chain defeat pairing](#defeat-exp-chain-and-loot-notice-linking). From the field work build: `chainEvent` 1 = an "EXP chain #n" notice (absent before), 2 = chain end. A chain end has `chainNumber` = the last notice number this visit (absent if none was seen), no `chainSecondsLeft`, no defeat link, and `chainEndCause`: 1 timed out, 2 the maximum chain (a notice with 0 seconds left; never the number alone) was reached and then expired, 3 the visit changed while the chain could still run (a chain whose timer had already run out when the change was seen ends as 1 or 2 at its estimated expiry). A notice whose seconds parameter is missing has no `chainSecondsLeft`. Its time is the latest evidence (a running timer sample, UIState.Chain on the 1 s signal tick, or a chain notice) plus its remaining seconds, capped at the sample or notice that saw the end; for cause 3 the last running sample, with the old visit's context. A notice that starts a new chain between two samples ends the old chain first; a chain seen only on the timer that ran out before a new chain's notice ends at its estimated expiry with no `chainNumber`. Unticking the zone's content clears a followed chain without a record. An end clears the sampled chain number and age for its current visit. Until the next notice, chain readings (including kinds 9, 13 and 25) are 0 with no age even if the timer is running. An end from a departed visit does not clear the current visit's chain. An end clears eligible defeats through the supported expiry. With an uncertain boundary, nearby defeats stay eligible as open proposals. Earlier chain notices awaiting enemy resolution keep their saved evidence. |
| 11 treasure | Poll every second. Reports recognized coffers, Happy Bunnies, pots and carrots by base ID and world XYZ. From capture revision 11, every record includes `objectId` (unsigned 64-bit runtime treasure object ID). Bunnies report only their first sighting while present in the object table and report again if they leave and return. Coffers, pots and carrots report on first visibility or movement of at least two world units from the last record. `treasureKind` 1/2/3/4 means coffer/bunny/pot/carrot. `treasureGrade` 1/2/3 means bronze/silver/gold where the model or static name identifies it. Missing grade means unknown or inapplicable. |
| 12 Critical Encounter | Poll native dynamic events every second in the Horns and, from 0.0.0.12, in Bozjan Southern Front and Zadnor (the Bozja director's `DynamicEventContainer`; verify in game). Emits first visibility, changed state/start/progress/geometry and an inactive edge if an entry disappears. Includes dynamic event ID, native start timestamp, seconds left when present, progress, state and marker centre/radius when populated. State values 0/1/2/3 mean inactive/register/warmup/battle. In these records `startedAt` is the game's `StartTimestamp`, which is the END of the present phase, not its beginning (26 Dec 2026: joining +3 min, warmup +10 s, battle +20 min with `secondsLeft` 1200, event 64 +60 min). It is kept as the game gives it. An ordinary battle began at `startedAt` minus the sheet's `DynamicEvent.Duration` (minutes). Castrum, the Dalriada and the towers can get more time on the way, so there that sum is too late. |
| 13 self defeat | For 920 and 975 use the [field rules](#bozja-field-attribution). Other zones follow these rules. LogMessage row 557 supplies the defeat notice. The plugin adds player levels and weather. `defeatBy` is 1 for own, 2 for party and 3 for another player. `noticeDefeatBy` preserves the notice category. An ActorControl death supplies the enemy entity and, when recognised, `deathPacketDefeatBy`. For overlapping windows with the same name row, notices pair with tracked deaths in arrival order only when counts agree, every pair fits its window, every known killer category agrees and no evidence was lost to capacity. An unresolved burst keeps the original notice categories and omits enemy tracks. The resolved fields are `enemyTrackId`, `gameId`, `layoutId`, `form` (bits 1 mutated, 2 adapted), `isMutated`, `isAdapted`, levels, XYZ and `fateId`. `enemyMatch` is 0 none, 1 historical single-name match, 2 nearest name match, 3 unique fresh corpse without a name match, 4 nearest fresh corpse without a name match, 5 weak single-name corpse, 6 ActorControl death, or 7 open ActorControl evidence. `enemyCandidates` counts visible candidates, including zero on a packet match with no visible candidate. The visible-corpse fallback samples for up to 1.5 s when the hook is installed and preserves any ambiguity found during retries. Named notices require a name match. Nearest and unnamed fallback matches keep the match evidence without claiming an enemy track. In Pagos and Pyros, the defeat uses its death's chain packet when linked or supported by the display ownership fallback below, with the receiver chain otherwise retained and the notice-based age unchanged. |
| 14 recording active (0.0.0.12) | Includes numeric game version when available. Every 30 seconds while recording: the local player's own XYZ plus the shared context (zone, map, weather, EL/KL, visit ID). No name, content ID, job or world. `lootListening` indicates hook attachment only. From revision 30, `lootSilent` and `defeatSilent` independently report 1 for silence or 0 for notices received, omitted when unknown. Hook attachment alone cannot establish a no-drop kill. |
| 20 kettle light (0.0.0.18, Pagos and Pyros only) | LogMessage rows 9020 to 9027 (grade of light, 9027 = kettle full), 3743 (forge converted the light) and, when the value source can be read, a change or a drop (forge) of the kettle yield or bar. `noticeRow`, `lightTier` (1 feeble to 7 exploding star), `lightFull`, `forgeEmptied`, `lightYieldBefore`, `lightBarBefore`, `lightYieldAfter`, `lightBarAfter` (the game's kettle yield counter and light bar, raw), `lightDelta` (light gained: (yieldAfter - yieldBefore) * cap + barAfter - barBefore; absent when the cap is unknown or the yield dropped), `lightCap` (bar points per yield: 100, from 0.0.0.20; a forge drop gives no `lightDelta`), `lightSource` (1 notice, 2 value, 3 both). Link, 3.5 s window (a FATE completion noted up to 2 s after the change still counts, from 0.0.0.20): `lightLink` 0 none, 1 one kill, 2 one FATE completion, 3 ambiguous, with `lightCandidates` (and `lightCandidateTracks` when ambiguous), `lightLinkAgeMs`. Kill link: `gameId` (bnpc), `enemyCombatLevel`, `enemyElementalLevel`, `form`, `isMutated`, `isAdapted`, `defeatBy`, `defeatTrackId`, `chainNumber` and `chainAgeMs` (chain at the kill). FATE link: `fateRewardId`, `lightFateCredit` (1 inside the FATE radius at completion). `groupSize` (1 = solo). Ambiguous and unlinked records carry the chain at the light message. Kind 13 records in Pagos and Pyros use the same-kill packet chain when available and retain the notice-based `chainAgeMs`. The record is finished 1.6 s after the notice so late-resolved kills can link; its `observedAtMs` is the notice time. |
| 21 Baldesion Arsenal portal | Scanned every 5 seconds (0.0.0.19; was every second), so the appear time can be up to 5 seconds late. Only on the Hydatos field map (territory 827, map 515), only while Eureka recording is ticked. An event object with base ID 2009726 ("Unstable Aetherial Node", blue) or 2009727 ("Stable Aetherial Node", red) entering the object table records `state` 1 once per object per visit, with `gameId` (the base ID), `portalColour` (1 blue, 2 red), world XYZ, `objectTrackId` (a random id for that object in this visit, never the game's object id) and the shared context (`weatherId`, `visitId`, `observedAtMs`). An object that is out of the table for 7.5 seconds (more than one scan; was 5 seconds) records `state` 0 with its last position, `observedAtMs` set to the last time it was seen, and `visibleMs` (first to last sighting). The same object back at the same spot (within 1 yalm) is the same appearance and is not recorded again, so a draw-range flicker adds nothing; the same object id at another spot is a new appearance. Leaving the field map closes any open portal. Out of draw range also removes an object from the table, so a gone record means "no longer visible", not "closed". |
| 22 light gain (0.0.0.18) | Eureka light, Pagos and Pyros. On each light LogMessage row (9020 to 9026 feeble to exploding star = `gainType` 1 to 7, 9027 kettle full = 8, 3743 forge converted = 9; row ids only, no text) the amount is captured at the notice; the existing 1800 ms hold still finishes the other context fields. Carries `noticeRow`, `noticeParams` (integer parameters), the linked kill when one came 0 to 3000 ms before (`gameId`, `isMutated`, `isAdapted`, `form`, `defeatBy`, `defeatTrackId`, `gainKillGapMs`), `chainNumber` / `chainAgeMs`, `gainYieldBefore` / `gainBarBefore` / `gainYieldAfter` / `gainBarAfter` (the kettle value read from game memory, read only, on the two listed game builds; absent when off), elemental level, effective level, synced flag, EXP and EXP needed before (`gain*Before`) and after (`gain*After`), and `situation` (the kind 19 context at the notice: chain timer, last chain number, party rows as numbers, level, allow-listed statuses including the EXP buffs). No world, name or id. From 0.0.0.20 it also carries the source of the light: `gainSource` 0 nothing linked, 1 a kill, 2 a FATE completion, 3 a kill and a FATE close together (not guessed); for a FATE, `fateRewardId` (the FATE id), `gainFateRank` (the kind 24 reward window tier: 1 gold, 2 silver, 3 bronze, 4 critical engagement; absent until the window has opened) and `gainFateGapMs` (ms from the FATE completion being noted to the light notice, negative when it was noted after; the window is 3.5 s before to 3 s after). A FATE-only gain has no `gameId` and no `chainNumber`. `gainAmount` is the light the gain added: (yieldAfter - yieldBefore) * 100 + barAfter - barBefore, exact when the value was read and the kettle did not fill (the bar runs 0 to 100 and carries into the next yield, so a gain that crosses the max is computed exactly); when the gain filled the kettle (yield 9, the bar is then set to 100) `gainAmount` is absent and `gainAtLeast` is the least it can have been. These sample-based values are the fallback only. With a paired kettle packet, the amount is fixed at the notice as described below. |
| 23 notice net (0.0.0.18) | Eureka, plus three [Occult Crescent payout rows](#occult-crescent-payouts-and-award-order-capture-revision-40) from revision 40, which are not limited or suppressed. The rest of this row is Eureka only. To help identify missed light notices, the fallback records a nonzero `noticeRow` and up to six consecutive integers in `noticeParams`, stopping at the first missing or non-integer slot. No text. Light and elemental EXP rows are excluded. From revision 36 the 19 rows that print a quest or New Game+ chapter (such as 1601 accepted, 1602 complete, 1603 objective fulfilled, 1604 abandoned) are excluded too, because a parameter is the quest ID. Handled item pickups use kind 9. From revision 47, in all five zones and without limit or suppression: a row that no other route reads and that is in the game's loot channel (LogMessage `LogKind` 62) or whose English sheet template says that the player got something ("You obtain", "You receive", "You gain ... experience points" and the like, not the printed line), and a container exchange whose container is not known. There a parameter that is not an integer is 0 and up to six are kept. Such a line is no pickup and is never added to one: a chat copy or another row can hold the same item in kind 9. Row 11395 (item, amount) repeats a payout of row 4592 in the Occult Crescent; it carries the `pktSeq` of that award when there is one. In Bozja and Zadnor also row 9635 (mettle) as `[0, amount, 0]` when no pickup or engagement took the gain; it then has no `mettleGain` and no `lootSource`. Identical rows and parameters are suppressed for 60 seconds, with at most 12 records per 60-second window. |

| 24 FATE reward (0.0.0.19, captureRevision 6) | For 920 and 975 use the [field rules](#bozja-field-attribution). Other zones follow these rules. One record per FATE completion of the local player, finished 11.5 s after the first sign of the FATE finishing (the 10 s reward period, the 1 s loot hold and a 0.5 s grace) (the FATE table end or the reward window, whichever is first) or at once when the visit changes. Sources: (1) the FATE reward window: the front entry of the game's reward queue (FFXIVClientStructs `AgentFateReward.Rewards[0]`, read only, no hook, no call), read when the `FateReward` addon sets up or refreshes, and by polling at most once a second only while a FATE the player stood inside has ended and its window has not been read yet (inside the reward period); there is no constant polling; only entries of reward type FATE with a nonzero FATE id and at most 5 item rows are used; (2) the FATE table (`FateEnded`, kind 7, same time): FATE level, outcome, centre, radius, start; (3) the loot notices (kind 9: the item rows 2071 and 2072 by FATE id, LogMessage rows 657, 3538, 3599 and the loot chat notice, local source and a single item link in any language): every item received. Loot records linked to a kill are never used, and the item rows 1232 and 1233 (kill and coffer drops) are never FATE reward items. Fields: `gameId` (FATE id), `fateLevel`, `outcome` (from the window when seen, else the end), `outcomeInferred`, `startedAt`, `x` `y` `z` `radius` (FATE centre and radius, only when the end was seen), `rewardEndSeen`, `rewardWindowSeen`, `windowAfterEndMs` (negative when the window came first), `insideFateRadius`, `rewardRank` (1 gold, 2 silver, 3 bronze, 4 critical engagement, from the window medal value 0 to 3; absent for any other value), `rewardMedalRaw` (the window's medal field as held, to re-derive the rank), `rewardExperience`, `rewardElementalExperience` (from capture revision 10, the window's elemental EXP, absent when the window was missed), `rewardExperienceFlags`, `rewardCurrency`, `rewardItems` (`[[itemId, amount, flags]]`), `rewardExtraItems` (`[[itemId, amount]]`), `receivedItems` (`[[itemId, total quantity, notices]]`, empty when none), `notReceived` (`[[itemId, missing quantity, reason]]`, only when the window was seen: listed item rows minus received; reason 1 capped, 2 inventory full, 3 unique already owned, 4 unknown. Capped = a "You cannot carry any more [item]." chat notice naming that item in the reward period (real sample: "You cannot carry any more Allagan tomestones of poetics.", chat code 083C; the sheet rows with that text are 1958, 2173, 2175, 3539, 4512, 4575, 4577, 5236, 5254 and which one the FATE window uses is NOT sourced, so the English text is matched; from capture revision 18 the item is the link when present, else the currency name in the text (poetics, item 28), else the English item name). Inventory full = any inventory-full row in the period. Unique = English text "Unable to obtain ... You already possess one of that unique item." (sheet rows 461, 1235, 1241, 1268, 1269; wording from the sheet, no live sample). Reasons are chosen per item in that order: capped for that item, then inventory full, then unique, else unknown), `currencyPaid` (`[[itemId, amount]]`: the window's left-hand currency rows, identified by flag bit 64 in `rewardItems` (item 28 tomestones had flags 64 in two live windows); the game pays them straight into the currency with no "You obtain" line, so they are counted as received unless a capped notice names that currency, in which case they appear in `notReceived` with reason 1 instead. All other rows (`rewardItems` without the flag, and `rewardExtraItems`) are items and need a notice), `receivedNotInWindow` (`[[itemId, quantity]]`: items the notices gave that the window does not list; only when the window was read), `rewardZone` (1 Eureka, 2 Bozja or Zadnor, 3 Occult Crescent, 0 other), `inventoryFullNotices` (LogMessage rows 460, 1288, 1289, 1872, 4406, 4658, 7970, 10823, 11596 in the reward period, row ids only), `overlapCount` (other FATE completions with an overlapping reward period), `playerClassJobId` and `playerJobLevel` (own job at the end), `groupSize` (party size, 1 = solo) and the shared context (`playerElementalLevel`, `playerEffectiveElementalLevel`, `playerElementalSynced`, zone, map, weather, visit). Loot notices are considered from 3 s before to 10 s after the first sign. Items are assigned by one policy. A kind 9 record with a packet FATE id (`fateRewardId`) is credited only to the completion with exactly that FATE id; when none is pending, or its period does not fit, the item stays unassigned (never another FATE, never the nearest by time). A reward row (2071, 2072) without a unique FATE id is never credited to any completion; the reward window's item list is never used for row loot. A record from the loot chat line alone (no row, the fallback when rows never came) keeps the earlier rule: an open receipt is credited only when one overlapping player reward window lists the item and supports its quantity. A finishing FATE by itself supplies no item credit. A record is sent when the window shows a success or any item, or any item was received, or the FATE ended successfully with the player inside the radius; a failed FATE with an empty window, or a FATE watched from outside the circle with nothing received, produces nothing. The window must be read in the zone: leaving before the window arrives loses the window and keeps the end and the notices. Numbers only; the FATE name in the window entry is never read. In dev builds only (from 0.0.0.20), a local copy of each window read and each record (numbers only) goes to `fate-rewards.log` in the plugin config folder; This diagnostic file is development-only. |
| 25 elemental EXP (field work; Eureka only) | One record for every LogMessage row 9051 (gain), 9052 (loss), 9053 (level up), 9054 (level down) and 9061 (far below the recommended level) while recording. `noticeRow` and `noticeParams` are raw. `expAmount` and `expBonusPercent` use parameter indexes 1 and 2 for 9051 and 9052. `expLevelFrom` and `expLevelTo` use indexes 1 and 0 for 9053 and 9054. Capture revision 16 keeps timing-based kill gains open. A settled defeat, when independently supported, supplies `defeatTrackId`, `defeatAgeMs`, `defeatBy`, `gameId`, `enemyElementalLevel` and `form` where available. See [EXP and chain defeat pairing](#defeat-exp-chain-and-loot-notice-linking). The record also carries `chainNumber`, `chainAgeMs`, `groupSize` and `situation` (the kind 19 snapshot at the notice, with the current world omitted). The last 1 s sample before the notice supplies `expBefore`, `expNeededBefore` and `expLevelBefore`. The first sample of the same visit at or after the notice plus 1000 ms supplies `expAfter`, `expNeededAfter` and `expLevelAfter`. `expFlags` describe the existing context and samples. 1 at the zone's top level, 2 printed gain but memory EXP did not move, 4 chain at maximum, 8 party level spread over 8, 16 synced, 32 level changed, 64 a read missing, 128 shared sample window (bits 2 and 32 are omitted in that case). From capture revision 8, read `expSource` and `expSourceReason` before using the defeat or chain evidence. See [Elemental EXP source](#elemental-exp-source-kind-25) below for the fields, rules and bounds. |
| 26 container opened (field work) | A tracked Eureka or Bozja lockbox (Item ids 22508 Anemos, 23142 Pagos, 23379 Cold-warped, 24141 Pyros, 24142 Heat-warped, 24848 Hydatos, 24849 Moisture-warped, 31357 Southern Front, 33797 Zadnor) whose inventory count drops by exactly one in one frame (Dalamud IGameInventory.InventoryChangedRaw, net over main bags 0 to 3 only. The live place check precedes bag diagnostics and item reads. Any non-bag container in the batch suppresses the opening, including transfers to retainers, saddlebags or armoury. No storage item details are read). An exchange of that lockbox in the same visit must occur within 3 s before or after the inventory change. Each notice is used once and the nearer opening of the same lockbox wins. LogMessage rows 1946 and 1948 say "[quantity] [item] exchanged for [quantity] [item]." Row 3980 adds "[item] was discarded due to lack of inventory space." The English system-message fallback uses the source item link or name and the result item link or unambiguous Item sheet name. It ignores a leading private-use icon on either item name. The routes are paired by visit, source, result and quantity within 3 s. Ordinary loot, logogram appraisals and forgotten fragment appraisals are excluded. A tracked lockbox as the result, even a different box, is never matched to an opening. Getting one or two of the same box back gives a net change of zero or plus one. These missing self-rewards bias rates calculated from recorded openings. `containerKind` 1 (lockbox), `containerItemId`, `place` (1 Eureka zone, 2 Kugane, 3 Bozja zone), `receivedItems` [[itemId, quantity]] in notice order, `containerNoticeMs` (ms from the opening to each received item's notice, negative when the notice came first), `containerFlags` (1 exchange inside two matching openings' windows, 2 defeat inside the opening's window, 4 exchange within 3 s of a defeat, 8 exchange result discarded for full inventory). A separate discard line can mark the preceding exchange of that item in the same visit within 3 s. Discarded results are omitted from the received lists. An opening with only a discarded result has both lists empty and flag 8 set, which represents the same inventory-full reason as kind 24's `notReceived` reason 2. From capture revision 38, all nine boxes are eligible in recorded Eureka and Bozja zones and in opted-in Kugane. Eureka and Bozja records use shared context and the respective Record in setting. Bozja includes the Southern Front, Zadnor and both versions of Delubrum Reginae. In the two Bozja fields, own, party and other player defeat notices set flags 2 and 4 using the same timing rules as Eureka. Kugane (TerritoryType 628) requires **Record lockbox openings in Kugane**, off by default. Its record fields are kind, observedAtMs, visitId, territoryId, mapId, place, containerKind, containerItemId, receivedItems, containerNoticeMs and containerFlags before capture and packet stamps. Quest records at 628 pass their own gate, described below. |
| 27 field mark (field work) | Typed as `/xivforays mark <experiment> <step>`: two whole numbers 0 to 9999, no free text. The shared context (time, visitId, territory, map, weather, elemental or knowledge levels) plus `markExperiment` and `markStep`. Recorded only while recording (sharing on, in a ticked and recordable zone with a loaded local player). The command replies in local chat. The checklist buttons use experiment `40` and step `level * 100 + task id`. See the [checklist task ids](#data-capturing-checklist-version-1). |
| 28 death (field work) | One record per death of the local player seen by the 2 s player context read while recording in a foray zone (a KO and revive between two reads is not seen; the tracker arms only after an alive read in the visit). `koAtMs` (first read with dead true; also `observedAtMs`), `reviveAtMs` (first read after with dead false; absent when the visit ended while dead), `raiseSeen` (0 none, 1 Raise, 2 Reraise, Reraiser, Lost Reraise or Spirit of the Remembered seen while dead or on the revive read. The allow-listed IDs are resolved by English name from the Status sheet, where Spirit of the Remembered is row 1641), `deathLevelBefore` / `deathExpBefore` (last alive read before the KO), `deathLevelAfter` / `deathExpAfter` (the read after the revive read when it has both level and EXP, else the revive read), `expLost` (before minus after from level and EXP pairs taken from one read each, same level; 0 when none; absent when no complete pair or the level changed), `groupSize`, the shared context at the KO. A death open at a visit change is recorded at once with the old visit's context. Unticking the zone's content clears an open death, pending kind 25 notices and a followed chain without a record; records finished before stay queued. |
| 29 bunny coffer (capture revision 11) | One record per coffer-found notice (LogMessage row 9002 or 10985, or the matching English system text). Links a nearby coffer's first sighting to the notice and to local loot when the timing fits. Includes the notice's shared context and `noticeAtMs`, with `objectId`, `gameId` (base ID), `treasureGrade` when known, coffer `x`, `y`, `z`, `playerX`, `playerY`, `playerZ`, `pairDistance` and the timing fields when paired. See [Bunny coffers](#bunny-coffers-kind-29) for outcomes, flags and attribution limits. |
| 30 carrot hint (capture revision 11) | One record per carrot hint or related bunny notice in a recorded foray. Includes shared context at the notice, the player's `x`, `y`, `z`, `noticeRow` and up to four integer `noticeParams` when the row is seen, and numeric `hintLevel`. The four English hint texts also give `direction` when seen. See [Carrot hints](#carrot-hints-kind-30). |
| 31 quest note | **The maintainer's own builds only from 0.0.0.27: a release build has no such command and never sends this kind,** because a typed name the plugin does not know would be sent. Command `/xivforays quest <note>` (capture revision 12), only while recording (same gate as kinds 32 to 35; Kugane and Rhalgr's Reach need the quest opt-in). Fields: `noteText` (the text exactly as the plugin received it, capped at 200 characters; the local player name becomes `<player>`, any other player name the client can see, and the player target's name, becomes `<other player>`), `noteHadTargetToken` (true when the received text still contains the literal `<t>`), the target if any (`targetKind`, `objectId`, `gameId` base id, XYZ; a player target is only `targetKind` 1, the Pc category), player XYZ, shared quest context (visit, territory, map, elemental level and sync, `activeQuests` [[questId, sequence]] up to 30). Whether the game expands `<t>` in plugin command arguments is not known without a live test: test with `/xivforays quest Going to speak to <t>`, and `noteHadTargetToken` false with a name in the text means it was expanded. A player name typed by hand that is not visible to the client cannot be matched and is sent as typed; the note is meant for short route text only. |
| 32 NPC interaction (capture revision 12) | An interaction addon opens or an active event starts against a recognized object. See [Eureka quest activity](#eureka-quest-activity-kinds-32-to-35) for targets, triggers and event fields. |
| 33 dialogue (capture revision 12) | A new NPC dialogue line in Talk, a battle talk banner or an NPC chat channel. Includes the NPC name or question marks when present, redacted line, channel code and optional NPC or event object target ID. |
| 34 quest state (capture revision 12; changed in 19) | Normal quest accepted, sequence changed, or removed with newly confirmed completion. Includes `questId`, `questSequence` and `questChange`. From capture revision 20 it also records a change of the quest's six variable bytes inside one sequence (`questChange` 4, with `questVariables`, six numbers 0 to 255, on every quest change), and a progress system line by LogMessage row (`questChange` 5, `noticeRow`, integer `noticeParams`, no `questId`). |
| 35 cutscene (capture revision 12) | Cutscene flags start or finish. Includes `cutsceneState`, `eventId` when identifiable, and `cutsceneDurationMs` on an observed end. |
| 36 battle NPC death packet (capture revision 32) | ActorControl category 6 before the original handler. UTC `observedAtMs`, visit, territory, map, `captureSession`, `captureSeq` = `pktSeq`, `captureTickUs` = `pktTickUs`, `deathPacketDefeatBy`, optional `gameId` and `deathDistance`. From revision 40 `deathPacketSecondBy` gives the category of the second killer field (1 own, 2 party, 3 another player, 0 not resolved), only when the first is empty and the second names a player. It never makes a link. In the Bozja fields it can veto one, when it names another side than the notice. Uses the hook's sequence and tick, independent of visible death (3) and defeat notice (13). From revision 56 `hitProof` says whether this enemy can have paid the player (codes 1 to 7 as on pickups) and `enemyTrackId` is the track of the enemy as last seen with the same `gameId`. |
| 37 what the game said (capture revision 56) | See [kind 37](#what-the-game-said-kind-37). |
| 38 appraisal (capture revision 67) | See [kind 38](#appraisal-of-a-forgotten-fragment-kind-38). |

The observations worker runs every two seconds and sends at most two batches, up to 256 records or a 400 KiB
target each. A single larger record can be attempted alone. Legacy FATE reports (32 entries) and optional enemy
snapshots (10 entries, 15 s capture interval) use separate in-memory queues and backoff. Their routes cannot
recognise a repeat, so they are cleared when the key or address changes. A refused key keeps them.

### Unsent records

`Core.UnsentQueue` keeps every observation batch in memory until the server has it. Nothing is written to disk, so what
was not sent is lost when the game closes or crashes. A folder `unsent-records` of an earlier test build is not read.

- **Form:** the finished request body. The same bytes are sent on every try. `owner` is the first 8 bytes of a SHA-256
  over address and key, all zeros when no usable key was set.
- **When:** each worker round while uploads work, else every 10 s or at 256 records.
- **Consent:** switching sharing off clears everything at once. A batch taken before that is not added or sent any
  more. An unticked area is removed from every waiting batch by the worker before anything else is sent, also when it
  is ticked again before that.
- **Limits:** 64 MB of bodies, oldest deleted first (counted as queue full). A warning at 75%, and
  one when data is deleted, repeated every 10 minutes while more is deleted.
- **Outage:** a red chat line after 5 minutes without success, one more line when the server is back.

How the server recognises a repeat: a raw record's `_id` is the first 16 characters of the key's hash, the batch id and the record's
index, and the typed batch's `_id` is the key's hash and the batch id. The first insert wins. So the same batch under the same
key is stored once, and the same batch under another key would be stored twice.

- **Tried:** a batch is marked before it is sent. The mark is removed only when the server certainly stored nothing: no
  connection was made, or the answer was 401, 403, 404, 405, 410, 413, 429 or a redirect. The server checks the key before
  it stores anything.
- **Which key:** a batch goes out only under its owner. A batch that is not marked also goes to the current key when its
  owner is "no key", or a key that was refused and never accepted since the plugin started. For other earlier keys the
  player can release the unmarked batches in the System tab. Once a key works, the batches it may send belong to it. A marked batch never goes out under another key.

Answers:

| Answer | What happens to the batch |
|---|---|
| 2xx | Deleted. |
| 401, 403 | Kept. Pause of five minutes, ended by a changed key. Red chat line once. |
| 404, 405, 410, redirect, unusable address | Kept. Pause of five minutes. Red chat line once. |
| 408, 429, timeout, network error (`Unreachable`), 5xx (`Retry`) | Kept, backoff 2 s doubling to 60 s. |
| 5xx five times, each while the server accepted another batch in between | Dropped and counted. Red chat line once. |
| 413 | Split in two, each half with a new id. A single record is dropped and counted. |
| Other 4xx | Dropped and counted, never sent again. Red chat line once. |

New and waiting batches take turns. After two different batches in a row get no answer, 502, 503 or 504, one batch is
tried again, so an outage marks few batches. After every fifth failure another batch gets a turn, new ones first,
so batches that always fail never block the rest.

Known boundary: if an attempt was stored but its answer was lost, and a later attempt of the same batch gets 413, the
two halves have new ids and can duplicate those records.

The consent check follows the recorded area. Previously enabled visits can finish and upload in another
zone. Area opt-out removes that area's records from every waiting batch (same batch id) and from the legacy queues, and
ticking the area again does not bring them back. Changing any **Record in** box also forgets, in the same frame, what
was seen before it and is not a record yet (held FATE rewards, running FATEs and encounters, enemies and their deaths,
portals, treasure, light, open notices), so ticking the area again starts fresh. The two town options remain independent. Global opt-out clears
everything that waits. A started request cannot be
recalled, but a later failure cannot restore revoked records. A new API URL turns sharing off. A new key does not.

Before they are packed, enemy samples (kind 2) wait in their own queue of at most 4,096, and everything held is at most 20,480
records (16,384 plus 4,096). Over that limit waiting enemy samples are dropped first, then the oldest records, each
counted. Every batch carries
`captureRevision` (Core.ContextRules.CaptureRevision) in the envelope next to `schemaVersion`; the server keeps it in RawIngest
`Envelope` on the batch's first document. The Debug tab shows the queue, the last result and the next try.
MongoDB also stores one document per batch in `MongoForayObservationBatch`. Fields use PascalCase.

During batch sizing, a record that cannot be serialized as strict JSON is removed individually and counted
in `DroppedInvalid`. Valid records on either side keep their order. An all-invalid queue produces no request.
Unexpected send faults follow the existing backoff unless the worker was cancelled.

### Local buffers and shutdown

- The development log writer keeps up to 4,096 waiting lines in memory, in addition to the write in progress. Release builds omit this writer.
- Kind 25 keeps up to 128 unresolved defeat keys. The linker normally holds up to 64 defeats and gets its retry before cleanup. Keys still waiting after 60 seconds expire, including after a failed retry. A late callback for a removed key has no effect. Leaving a visit clears its remaining keys.
- Kind 22 keeps up to 256 pending light gains. The 1,800 ms hold and duplicate checks are unchanged.
- Each of these three buffers drops its oldest entry on overflow. They share one warning limit of one per minute. Overflow and expiry leave the upload queues unchanged.
- Kind 24 prunes loot, inventory-full, capped-item and unique-item notices older than 40 seconds after each reward tick, even when assignment or emission fails. Delayed ticks still try to assign the notices before pruning.
- A failed plugin load or module restart releases the recorder lease and unwinds registered callbacks, hooks and workers. Shutdown continues after individual cleanup failures. The expanded Debug enemy table caches formatted rows for one second and refreshes when the visit, map or recording eligibility changes. This does not change the capture scan rate.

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
integer values. Automatic increments appear immediately and save together at the end of the frame.
Disabling recording or unloading flushes pending changes. Manual edits save immediately.
Undo and reset only change those local counts.

In later builds the automatic kill ticks follow the packet verdict while the packet path is on: a kind 25 kill EXP record counts when its `pktVerdict` is 1 (linked, one owner death) and the owner death's enemy track matches the paired own defeat record; the uploaded `expLinkMethod` (5, open) is not used then. With the packet path off the old rule (`expLinkMethod` 1 or 2) applies. The runtime owner track is never uploaded.

### Occult Crescent payouts and award order (capture revision 40)

Untested in game with this version. Checked by replaying South Horn recordings of 8, 19, 21 and 22 Dec 2026, made by
earlier builds. No North Horn recording was available.

- **Payout rows (kind 9).** Both Horns also read LogMessage rows 4592 and 4593 (enlightenment silver pieces, item 45043,
  and gold pieces, item 45044; the North's obols are items 51975 and 51976, row not recorded yet) and 2164 and 2165 (tomestones). Their layout is amount first, item second. 4593 and
  2165 follow the game sheet and have not been seen. No other zone reads these four rows.
- **Game order.** Rows 1232, 1233, 4592, 4593, 2164 and 2165 pair with their award packet (ActorControl 517, same row
  and item). `pktSeq` and `pktTickUs` are that packet's, and `pktVerdict`, `pktOwnerSeq`, `pktOrderDeathSeq`,
  `pktCandidates` and the FATE fields list what lay within its 150 ms span. An item row without an award packet, such as
  one taken from a coffer, has no `pktSeq` (`packetPath` 2, `packetPathWhy` unpaired). FATE reward lines 2071 and 2072
  and chat-only records have none either. No enemy track is taken from the packets.
- **Source of a payout.** Gold gives `lootSource=1` only when the award packet links to one death and that is
  the death of the only defeat in the preceding 5 s, or of exactly one of several (capture revision 44). They give `lootSource=2` and `fateRewardId` when exactly one FATE
  pays out in the span (packet 2353 with state 7, or 2357) and no death is in it. Silver and tomestones never go to a
  kill (capture revision 42). Two paying FATEs, another FATE's end within 250 ms or an engagement's
  end within 1.5 s leave the payout open (capture revision 42). Otherwise the end rules in
  [notice linking](#defeat-exp-chain-and-loot-notice-linking) apply. A kill is never credited by time alone.
- **Critical engagement payouts (capture revision 42).** An engagement's end is read about once a
  second, so it is often seen late (32 to 986 ms after the payout in five recordings). An award packet with no death and
  no paying FATE in its span therefore waits 1.5 s and takes `lootSource=3` and `encounterId` when exactly one engagement
  ended within 1.5 s either side, after battle. A death packet in the span keeps an item from an engagement, also when
  its notice is missing. Silver and tomestones awarded that way cannot come from a kill, so kills
  in the preceding 5 s do not block them or the items awarded within 20 ms of them. Gold never takes an engagement. Two
  engagement ends, or a FATE end, in the window leave it open.
- **FATE items (capture revision 42).** An item on row 1232 or 1233 with an award packet, no death and exactly one
  paying FATE in its span takes `lootSource=2`, `fateRewardId`, and joins that FATE's `receivedItems`. Assumed: no
  recording holds one.
- **Coffer pickups (capture revision 42).** `lootSource=4` with `objectId`, the coffer's kind 11 ID. Needs an item or
  payout row without an award packet while the packet path is on, exactly one field coffer in reach (capture revision 48, see
  below), and 5 s without an own or party defeat (capture revision 44; any defeat before). Gil never gets it. An item or payout row without an award packet while the path is on
  is never credited to a kill, FATE or engagement: all 146 recorded items within 5 s of a kill had one. In the recordings no ordinary coffer's item had an award
  packet and 13 of 18 openings still had the coffer targeted; the others stay unknown. Kind 29 `receivedItems` also list
  silver and gold when the source is 4, never an item with an award packet, and a pickup that names a coffer goes to that
  coffer's record or to none. They repeat kind 9: do not add the two.
- **Items of a kill (capture revision 44).** An Occult item with an award packet goes to a kill only when that packet links to
  one death. With none or several in its span it is no longer given to the only defeat of the preceding 5 s.
- **Pot and carrot coffers (capture revision 44).** Their items, silver and gold do have award packets, so the rule above
  leaves them out. The server then sends the coffer's opening (ActorControl 413, 16, 32), which names the coffer object:
  items, silver, gold, opening, all within 6.6 ms in the captured one. The combat logs show that opening in the same
  message as the coffer's gil for 62 of 62 coffers in both Horns. Such a pickup takes `lootSource=4` and `objectId` when the opening
  follows within 20 ms, the player opened it (next entry) and it is a pot or carrot coffer, no other
  object opens and no other payout lies in those 20 ms, and the award's 150 ms span holds no death and no paying FATE.
  Its packet fields stay. A pickup of such a block that misses one of these keeps `lootSource=0` and goes to no kill, FATE
  or engagement. A kill's gold awarded before or after the block is not part of it. Kind 29 lists the pickups that name
  its coffer, and the gil, which still gets no source.
- **Coffers no longer need the target (capture revision 48).** Up to revision 47 the coffer had to be the player's target at the
  pickup line. On 23 Dec 2026 five coffers in a row stayed without a source (one pot, three bronze, one silver), with every
  other condition met; the target itself was not stored. It is no longer read.
  - *Pot and carrot coffers:* ActorControl 3 with values 0 and 21 has the player as its entity and the used object as its
    target. In the captures since 1 Dec 2026 it came with 168 of 168 own openings that gave loot (nearly all Eureka bunny
    coffers; one pot coffer, no carrot coffer), at most 58 ms from the opening. In 167 it came before the first item line. Once,
    on 24 Dec 2026, it came 77.5 ms after the opening and after the items: from capture revision 74 the items wait for it, at
    most 100 ms from the opening, and leave at once when the visit ends or the plugin closes. It named another player for all 40 strangers' openings that carried it. Only a
    message that names the player names the coffer.
  - *Field coffers:* the captures hold no opening and no use message for one. A pickup takes the coffer when it is the only field
    coffer within 10 yalms, no player from outside the party stands within 5 yalms of it, and no FATE or engagement end lies
    within 1.5 s either side. All eight field coffers recorded on 23 Dec 2026 were 1.4 to 3.3 yalms away, and no second one was
    nearer than 78. This is by exclusion, not a message that names the coffer.
  - `cofferProof` keeps the reason: 1 used by the player, 2 the only one in reach, and left open: 3 used by somebody else or a
    stranger stands at it, 4 nothing shows the player at a coffer, 5 another opening or payout in the same moment, 6 the line fits
    several awards, 7 a kill, FATE or engagement can have paid, 8 several in reach. `cofferCandidates` lists the coffers in
    question when the source stays open.
- **Field coffers with award packets (capture revision 46).** Recorded on 23 Dec 2026 in the North Horn: a silver field coffer
  paid 160, 160 and 100 obols with award packets. No packet names a field coffer. A pickup takes `lootSource=4` and
  `objectId` when exactly one field coffer is in reach at the row (capture revision 48, see below) and nothing else can have paid: silver or
  gold is awarded within 20 ms, no death and no paying FATE in the 150 ms before, no phantom job EXP, tomestones or object
  opening within 20 ms, and no FATE or engagement end within 1.5 s either side. If one of these fails, the source stays
  open for everybody. An awarded item without silver or gold beside it stays open too. A kill's own gold (at most 5 ms after its
  death, the first gold after it) and an event's own silver keep their source.
- **Marks of an event payout (capture revision 46).** Every captured FATE and engagement payout has a phantom job EXP message
  or tomestones within 20 ms, in front of its one silver. An award with neither is no longer given to a FATE or an engagement
  by its end, and not to a paying FATE unless that FATE's packet lies at most 5 ms before it.
- **EXP in the FATE window (capture revision 42).** Items 45041 (knowledge) and 45042 (phantom job EXP) stay in
  `rewardItems` but are left out of `notReceived` and `currencyPaid`: their flag byte changes from window to window. Rows 10952 and
  10953 (kind 23) prove the gain.
- **Counted once.** A payout is one kind 9 record. It is never repeated in `receivedItems` of kind 24, and kind 12
  carries no rewards. The FATE window's `rewardItems` can still list what the FATE offered, so do not add the two.
- **Raw notices (kind 23).** Rows 10953 (phantom job EXP: job, amount, bonus percent), 10952 (knowledge points: second
  value amount, third bonus percent) and 2175 ("cannot carry any more": item, nothing received) keep their numbers in
  `noticeParams`. For a FATE, the 10953 amount is the same EXP the window lists as item 45042. Count one of them.
- **Phantom job EXP of an engagement (capture revision 45).** Its server message (ActorControl 109, second value 3) carries
  the same job, amount and bonus as row 10953, one for each of the 32 recorded rows. The notice takes `lootSource=3`,
  `encounterId`, `pktSeq` and `pktTickUs` when silver or tomestones were awarded within 20 ms after that message, no death
  lies in the 150 ms before it, no paying FATE near it, and exactly one engagement ended within 1.5 s either side, after
  battle, with no FATE end in that time. Otherwise it is recorded as before. A FATE's and a kill's never name anything here.
  Knowledge points (row 10952) are unchanged. First recorded on 23 Dec 2026, for a North Horn FATE: `[0, 85938, 0]`, and the
  FATE's window lists the same amount as item 45041.
- **Item lines of a FATE (capture revision 47).** Rows 2071 and 2072 come from FATEs only and have no award packet. They take
  `lootSource=2` and `fateRewardId` by the FATE id rule for these rows below, whatever died before them. They stay open
  when two FATEs have an end packet in the span, or when `fateRewardCandidateId` or the FATE table names another FATE. Recorded:
  North Horn FATE 2073, end packet 129 ms before the line, another player's kill 1.3 s before it. From capture revision 48 the
  FATEs of an open line with several end packets are in `pktFateIds`.

### Only an enemy that was hit can pay (capture revision 48)

In every zone a pickup (kind 9) names a dead enemy only with proof that the player or the party had a part in that very enemy's
death. `hitProof` holds it:

| Value | Meaning |
|---|---|
| 1 | The player, a party member or a pet of theirs damaged it |
| 2 | Its own attack on one of them came back to it as damage (`Param4 & 0x80`). Such damage stays out of `dmgOwn` and `dmgParty` |
| 3 | Its death packet names one of them as the killer, or their pet, or, without packets, the defeat line does |
| 4 | Open: the whole fight was seen and only others hit it |
| 5 | Open: it was first seen hit after its fight had begun, or no hit on it was seen |
| 6 | Open: the party list or the maker of a hit was not readable, or one of them acted on it without visible damage |
| 7 | Open: hits or packets were not being read |

The first that fits is written. With 4 to 7 the pickup keeps `pktCandidates` and `pktOrderDeathSeq`, has verdict 5 and no owner.
The value is absent when no single death was in question. EXP, chain and light records keep their own rules. Replayed over
758 recorded links since 1 Dec 2026 with the party list rebuilt from the logs: 475 hit, 268 reflected, 14 killer, 1 refused
(a stranger's kill 94 ms before the player's own coffer). The reflected marker is blanked in the captures, so there it was read
from the attack's own reflect effect.

### Occult Crescent collector capture (capture revision 39)

Untested in game: the South Horn records up to 22 Dec 2026 hold no coffer notice, treasure buff, carrot or Demiatma.

- **Pot coffers.** The South Horn pot coffers are event objects 2014741 (gold), 2014742 (silver) and 2014743 (bronze).
  Before revision 39 they were listed as treasure (kind 11) but never offered to the coffer matcher, so a kind 29
  record could not pair with them. The recorded coffers appear 37 to 370 seconds after a pot FATE ends.
- **Pot FATE link (`potFateId`, kinds 29 and 30).** Set to 1976 (Persistent Pots) or 1977 (Pleading Pots) when the
  treasure buff (status 1531) was seen starting and exactly one pot FATE ended from 30 s before to 10 s after it, and
  the notice arrived while the buff was up (10 s grace). Otherwise absent, including when the buff was already up at
  the first look. The bounds are assumed. `potContinuation` is true on records after notice 10994 (a second coffer
  offer) in the same hunt. From capture revision 42: 2072 and 2073 in the North Horn, where the buff
  started in one of the two in all 37 logged hunts. Before, North Horn hunts were never linked. Notice 10996 (carrot bunny) and Eureka notices are never linked.
- **Carrots.** Event object 2010139 is treasure kind 4. The game names it only "destination"; the id comes from the
  third-party BOCCHI plugin and its model path is in the Occult Crescent asset folder.
- **Joined engagements (`joinedEncounter`, kind 12).** From capture revision 87 also in the Southern Front and Zadnor, from the
  same field of the game, but not seen there yet. If payouts come without the mark, the game does not fill that field there. True on the end record of a South or North Horn critical
  engagement when the game named it as the player's own event while it was being fought. Absent otherwise.
- **Listed quests (`activeRelicQuests`).** On Occult Crescent item receipts (kind 9), FATE rewards (kind 24) and
  joined engagement ends, the open quests from the list below. Empty when none is open, absent when the journal is
  unreadable. No other quest id and no quest step is sent. A FATE reward or joined engagement with 70855 open and no
  Demiatma is what makes a per FATE or per engagement drop rate countable.

| Quest ids | Quests | Source |
|---|---|---|
| 70845 to 70854, 71047 to 71054 | The Occult Crescent story quests of both Horns | Game Quest sheet, journal category "The Occult Crescent" (genre 111) |
| 70855 | Arcane Artistry (Demiatma) | Game Quest sheet; wiki pages Arcane_Artistry and Azurite_Demiatma (must be active) |
| 70991 | In Pursuit of Perfection (Crystal Paste) | Game Quest sheet; wiki pages Phantom_Weapons and The_Occult_Crescent:_South_Horn |
| 71039 | Phantoms to Fillet (Phantom Dispellers, North Horn) | Game Quest sheet; wiki page Phantom_Weapons |

Wiki means ffxiv.consolegameswiki.com, read 22 Dec 2026.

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
| `CofferDefeatNearMs` | 3000 ms on either side of a loot notice, using kind 26's near-defeat rule. A defeat candidate or FATE reward link from kind 9 also excludes the loot. Kind 9 retains the five-second defeat lookback for candidate evidence and the existing FATE reward window. From capture revision 44 a defeat no longer excludes a pickup that names its coffer, a Eureka item whose award packet has no death and no FATE packet in its 150 ms span, or 10,000, 25,000 or 100,000 gil at most 50 ms behind such an item. |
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
available only from the other path are omitted. Kind 30 records each notice independently. No free text is retained or sent.

### Eureka quest activity (kinds 32 to 35)

All four routes are available in release source. Each record has `observedAtMs`, `visitId`, `territoryId`,
`mapId`, `playerX`, `playerY`, `playerZ` and `activeQuests`. It is stored as `[[questId, sequence]]`, in slot order.
Quest IDs are the full Quest sheet row IDs. From revision 36 only the quests in `EurekaQuests.Ids` are read into a record:
68614 And We Shall Call It Eureka (journal genre 90, script StmBdy401), 68478 And We Shall Call It Pagos (StmBdy402),
68148 And We Shall Call It Pyros (StmBdy403) and 68149 And We Shall Call It Hydatos (StmBdy404). A search of the whole
Quest sheet of game version 2026.11.25.0000.0000 found no others. The zone stories run on NPC events, without a journal
quest. Every other quest is dropped before it is queued, in all quest zones and all of kinds 31 to 35: its `activeQuests`
entry, its kind 34 record, and `eventId` with `eventScene` when the event is that quest (`EurekaQuests.Keep`). The same
check covers `eventId` in pose records. Up to revision 35 the list held every occupied slot, at most 30.
A readable journal with none of them is sent as `[]`. If the manager is unavailable, the field is omitted. Eureka records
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
  From revision 26 the same speaker check applies to all four channels. After trimming, an empty speaker
  is omitted and a speaker made entirely of ASCII or full-width question marks is allowed. Other speakers
  must match a localized ENpcResident or BNpcName singular using `StringComparer.OrdinalIgnoreCase` and
  fit in 300 UTF-16 units. Unknown names, player speakers and lines containing a player link are dropped.
  From revision 56 `dialogueText` is stored only when the line is found in the game's own sheets of the client language: `NpcYell`,
  `InstanceContentTextData`, `PublicContentTextData`, `DefaultTalk`, every `custom/` sheet and the sheets of the four Eureka quests.
  Spaces, line breaks and soft hyphens are ignored. They are read once per load off the game thread; only 64-bit hashes stay in
  memory. A line that is found is stored as it is. Otherwise plain-text matches for the local name and its parts become `<player>`, and the
  rest of the line must be found. Any other line has no `dialogueText`. Until the sheets are read (under a second), no line is
  recorded. A match may touch letters that are not Latin
  (Japanese, Chinese, Korean), and the local name also matches with a following `s`. Neither player channels nor their
  message fields are used. Redaction of intentional command notes (the maintainer's builds) can miss unseen or abbreviated
  names and unrelated private text. The note also checks a player target and is capped at 200 UTF-16 units.
  `dialogueSpeaker` and `dialogueText` are capped at 300 UTF-16 units after redaction.
  `dialogueChannel` identifies the route, and `objectId` is included only for a current NPC or event object
  target. Identical speaker, redacted text and channel within five seconds are suppressed.
- **34, quest state.** Framework polling at most once per second reads `QuestManager.Instance()->NormalQuests`
  and each `QuestWork.QuestId` and `Sequence`. The first readable snapshot is a quiet baseline after login
  or entering scope. Later snapshots emit `questChange` 1 for a new entry, 2 for changed sequence and 3 for
  a removed entry when `QuestManager.IsQuestComplete` changes from false to true. A completion uses its last
  observed `questSequence`. A repeatable quest with a previously set completion flag or a change between
  samples can be missed. Abandoned quests do not produce a completion.
  From capture revision 20: every quest change carries `questVariables` (the six `QuestWork.Variables`
  bytes as numbers), and a change of those bytes with the same sequence is `questChange` 4. Reason: a quest can stay
  at one sequence while its steps are done, so a sequence-only poll sees nothing; the variable bytes are where a step's sub-progress lives. Not yet confirmed live. A sequence change in the same poll wins (`questChange` 2). `questChange` 5 is a progress system line,
  recorded by the LogMessage handler as `noticeRow` and `noticeParams`. Each parameter slot holds its
  integer value or zero if unavailable as an integer. No text is read. It needs the quest gate plus
  the shared log gate (recorded foray or opted-in Kugane lockboxes). Quest opt-in alone therefore misses
  this notice in both towns. Only Kugane with both options can receive it outside Eureka. There is no
  `questId` for rows in `FieldworkRows.QuestProgressNoticeRows`: 3781, "A new challenge log category has been
  unlocked" (row inferred from its place after row 3780, challenge completed, and its timing; its text was
  not read). The active help entry row is not known yet and is not recorded. Chat type 57 (system message) lines are
  not used for quest records: the earlier uploaded tutorial boxes (magia melder, expedition provisioner) came through
  the Talk window (kind 33 channel 1), not the chat.
- **35, cutscene.** The framework update reads the union of the `ICondition` flags `OccupiedInCutSceneEvent`,
  `WatchingCutscene` and `WatchingCutscene78`. `cutsceneState` 1 marks a rising edge and 2 a falling edge.
  The end carries elapsed monotonic time in `cutsceneDurationMs` when both edges were observed in scope.
  `eventId` is taken at the start from an active `EventFramework.EventState1` or `EventState2` whose
  `OccupiedConditionId` matches a cutscene flag. It is omitted when unavailable or ambiguous and retained
  unchanged through the end. From capture revision 94 `cutsceneId` is the game's own number of the running cutscene
  (`ScheduleManagement`, `CutSceneController.CutsceneId` of FFXIVClientStructs), the first non-zero one seen while the flags
  are set; a start record can lack it when the game loads the cutscene later. Not yet checked in game.
  Entering scope mid-cutscene establishes a baseline.

The dedupe window is five seconds, with at most 256 keys per route. The local game-sheet test selects the four
`StmBdy401` to `StmBdy404` unlock quests and joins issuer and script actor IDs to Level placements.
Territory intended use 41 identifies the playable Anemos, Pagos, Pyros and Hydatos instances.
The actor join gives four distinct NPC rows in Kugane and one in Rhalgr's Reach. No actor rows in the four
Eureka territories were resolved by this Quest sheet join. Eureka story steps can use other game scripts.
Addon timing, event and scene attribution, and cutscene edges still need in-game verification.

### Reward window diagnostics (kind 24)

From capture revision 10, `rewardElementalExperience` reads four bytes at byte offset 148 of the reward entry as an unsigned little-endian integer. In two live Eureka FATEs the values at offset 148 matched the gain notices (456,160 and 31,545). The existing `rewardExperience` at offset 128 was 0 in both samples and is recorded separately.

In dev builds, the local `fate-rewards.log` window line includes the amount as `elementalExp`. The first accepted read also adds a `raw fate=<id> base=112 w=<space separated uint values>` line. The 62 unsigned 32-bit words cover byte offsets 112 to 359, with elemental EXP at word index 9 (counting from 0). Offsets 280 to 287 hold a pointer and are represented by two zero words without reading those bytes. The dump excludes the name bytes, is never sent, and is absent from release builds.

### Raid rewards (capture revisions 52 to 55)

One rule for Castrum Lacus Litore (920, map 616), the Dalriada (975, maps 672 to 675) and Delubrum Reginae (936, 937). The items
come from the coffers that a won fight leaves, never from the kill that happens to be near in time.

- **6, a raid coffer:** `lootSource=6` with `fightPlaceId` (PlaceName row of the arena), `fightEndAgeMs`, and the coffer: `objectId`
  when one is in reach, `cofferCandidates` when several are. The coffer's kind 11 record has the same `objectId`. All of this must hold:
  1. The item row is 1232 or 1233, the packets are read, and no award packet (ActorControl 517) of the item came in the 5 s before it.
     A kill's item has one. The recorder files of 23 December hold 66 such awards outside the raids and no message 773 there. The 8
     items from raid coffers had no award: the server sends message 773 with the item instead, straight behind the opening of the coffer (message 256).
     The plugin does not read those two messages, so the missing 517 stands in for them.
  2. At least one coffer stands within 10 yalms, and every coffer in reach belongs to the same fight.
  3. A coffer belongs to the fight won last when it was first seen: before the next arena was sealed, and within 30 s of the end or
     on another map than the end. It keeps that fight however late it is opened.
  4. A fight ends with LogMessage 2014 (place), "no longer sealed". It was won if a director message ActorControl 109 marks the step as
     done within 1 s: 0x80000016 (step, 1) in Delubrum, 7 (step, 0) in the other two. Without the mark it was a wipe.
- **1, an enemy:** in Delubrum only straight behind the enemy's death, at most 2 ms, with `hitProof`. In the other two the rules of the
  field apply to items with an award packet. No such packet has been recorded in a raid.
- **0, open:** everything else.

**Mettle:** a gain (LogMessage 9635) at most 1 s behind a won end is a kind 23 record of row 9635 with `mettleGain`, `mettleBuffs`,
`lootSource=6`, `fightPlaceId` and `fightEndAgeMs`. Any other gain in Delubrum is kept without a source, and in the other two it takes the
field's route. Mettle lost on a defeat (row 9607) is not recorded.

| Raid | Arenas (`fightPlaceId`) | Real capture |
|---|---|---|
| Castrum Lacus Litore | 3544 with 3545 (sent as 3544), 3541 (no coffer), 3546, 3547 | 20 Dec, one run with a wipe, 13 items |
| The Dalriada | 3675 with 3676 (sent as 3675), 3678, 3679 (no coffer), 3680, 3681 | 16 Dec, one run, 9 items; 23 Dec, 6 items |
| Delubrum Reginae | 3611, 3613, 3614, 3615, 3616, 3619 | 19 Dec, one run, 6 items |
| Delubrum Reginae (Savage), not recorded from revision 76 | also 3612, 3618 | none: same rows in the ACT logs, the win mark is assumed to be the same |
| The Baldesion Arsenal | 2895 with 2896, 2897, 2898, 2899 (ACT only) | none: Eureka's rules apply unchanged |
| The Forked Tower | 5491 to 5494 (ACT only, one run of the Tower of Magic) | none: the Horns' rules apply unchanged |

Replayed, all 34 captured items name their fight. The logs of 16 to 20 December have no player position, so there the coffers around the
newest one count as in reach. In the ACT logs 59 fights ended in a wipe, and no item followed any of them. Twice the 10 coins of Castrum's
first coffer were taken after the next fight, which is why the coffer decides and not the last fight. The Baldesion Arsenal also has
coffers that no fight left, so a won fight alone would prove nothing there.

### Defeat, EXP, chain and loot notice linking

In Occult Crescent, kind 9 loot uses `lootSource=1` for one defeat in the preceding 5 s with no competing event.
FATE and critical engagement ends count within 250 ms before or after the item (1.5 s for an engagement when the [award packet](#occult-crescent-payouts-and-award-order-capture-revision-40) rules out a kill and a FATE). With no defeat, one FATE end alone gives `lootSource=2` and `fateRewardId`.
One critical engagement end alone after battle gives `lootSource=3` and `encounterId`. A pending FATE candidate blocks enemy and engagement credit.
Missing, competing or incomplete evidence, gil and poetics give `lootSource=0` with an open link and the observed defeat count.
Silver, gold and tomestone payouts follow [their own rule](#occult-crescent-payouts-and-award-order-capture-revision-40) for kills and FATEs.
From revision 31, rows 1232 and 1233 cannot claim a FATE. Rows 2071 and 2072 can only claim an
uncontested FATE end. They cannot be linked to an enemy or a critical engagement. The Occult Crescent
does not use the Eureka packet ownership rule. A matching row replaces a pending chat copy's item,
quantity and row number during the Occult end window or while an enemy is resolving. A copy
already sent cannot be revised. Different known quantities do not pair. Verify callback order
and delivery with each filter setting before using these data for drop rates.

- Each recorded defeat, EXP, chain or loot notice has a monotonically increasing `noticeOrdinal` within the plugin load. Callback order is preserved even when the records finish in a different order. Alternate routes for the same notice still deduplicate. A derived chain end has no notice ordinal.
- EXP and chain have independent defeat queues. Each looks back 0 to 3000 ms in the same visit at notice arrival. The newest eligible defeat no more than 1000 ms earlier is the proposal, with callback order breaking a timestamp tie. The resolved category supplies priority for own and party defeats. An open choice keeps every competing candidate as evidence until expiry. A proposed or skipped candidate cannot be proposed again. Each queue holds up to 32 defeats across all categories. Overflow leaves affected links open. Changing a recording toggle discards the pending link state.
- `expLinkMethod` is 1 for a sole own or party candidate, 3 for a sole other-player candidate, or 5 for an open link. Historical values are 2 for FIFO and 4 for newest of several. `expLinkCandidates` counts observed candidates and `expLinkCandidateOrdinals` lists their notice ordinals. `expLinkProposedOrdinal` records the newest eligible proposal when available. Timing-only EXP, multiple candidates, skipped candidates, overflow, older candidates without current credit evidence and chain gaps (including a first number above 1) leave the link open. Open records retain their receiver fields and omit the assigned enemy link. An enemy track is usable for per-enemy analysis only with the corresponding kind 13 match evidence.
- A verified chain end clears the queue for that visit through the supported expiry. A timer sampled after expiry preserves defeats after that expiry. An uncertain restart preserves defeats near the boundary as open candidates. Only a numbered chain notice can trigger restart detection. Held notices keep their original evidence.
- With the packet path on, `lootKillChainNumber` uses the linked chain packet of a loot record's sole candidate defeat, or its linked defeat. The module retains at most 128 defeat-ordinal to death-packet-sequence mappings, cleared on visit or recording changes and sharing off. The death must still exist in the ledger and the chain packet must be Linked to it, or pass the display ownership rule when no linked chain exists (including chain 0, which has no chain notice). Lookup happens when the existing hold finishes, so a chain notice or packet after the loot callback can supply the number. Other Eureka loot stays open and gains no assigned defeat or enemy track. The exception is the item rows 1232 and 1233 when the packet link is Linked: the award packet ties the drop to one dying enemy, which gives the record its `defeatTrackId` (see Item pickup rows). Without that packet evidence, loot with a `defeatTrackId` keeps the paired chain notice or receiver chain sampled at defeat. The receipt's `chainNumber` and `chainAgeMs` still describe receipt time. `lootChainTierCrossed` is present only as `true` when both numbers are known and in different tiers: 0 to 9, 10 to 19, 20 to 29, and 30 or above. Packet-supported sole-candidate loot can carry these two fields without a defeat track.
- Eureka notice records can carry `burstLevelChanged`, `burstUnsynced`, `burstOwnKo`, `burstIncompleteRoster` and `burstIncompleteWindow`. A flag is present only when true. A complete window covers evidence from the same visit within 1 s before or after the notice. The roster flag covers incomplete group counts or a missing effective elemental member level (from 0.0.0.23 the member's own foray level column is not used, since it is 0 in group rows). The incomplete window flag covers an early send or lost markers, including overflow of the 256 held records or 128 history markers. Keep flagged records in receiver totals. Exclude them from per-enemy fits, along with EXP records whose memory samples are shared (`expFlags` bit 128).

### ActorControl defeat evidence

The matching rules here and in the damage section exclude the [two Bozja fields](#bozja-field-attribution).

The release and development builds share one read-only ActorControl hook. While sharing is enabled in a recorded foray, category 6 supplies the defeated entity and the killer from argument 1. Outside the two Bozja fields the capture code retains the first time for a packet and waits at least 72 ms after the last overlapping same-name notice before assigning packets. Each packet must fall within 60 ms before or 12 ms after its paired notice. Several visible candidates do not override an exact packet match. A single visible candidate on a different track, a competing unnamed notice or an already claimed track leaves the match open. The notice ordinal and original category identify the notice whose packet evidence was evaluated. Packet and visible matches share a track claim. Runtime actor identifiers remain in memory. An unavailable address or failed installation logs once and leaves visible-enemy matching active. The local recorder and its files remain development-only. The generated binding, callback order and category mapping still require an in-game check on the supported client.

Kind 13 uses the matched death's numeric state snapshot when available. `stateConfidence` is 1 for
that callback snapshot, 2 for tracker cache, or 3 for a read at resolution. `stateAgeMs` is 0 for a
snapshot, cache age for 2, or time since the death packet for 3 (absent without packet timing).
These fields describe state separately from `enemyMatch`. See [enemy state capture](DEATH_STATE_CAPTURE.md)
for provider guards, failure isolation, coherent fallback state and validation boundaries.

### The whole fight on the death record

Kind 36, from revision 84. The arrays have six places: own, party, alliance outside the party, other players, NPCs, unknown. Pets, chocobos and
other summons count for their owner.

| Field | Meaning |
| --- | --- |
| `fightDamage` | All damage on the enemy by side: attacks, attacks that came back to it, damage over time |
| `fightShares` | The same as parts of its full health (3 decimals). The last blow counts whole, so the sum is often a little above 1 |
| `fightBack` | The part of `fightDamage` that came back: the enemy's own attack hurt the enemy (Reflect, thorns, counters). It belongs to the one the attack was meant for. Absent: none |
| `fightTicks` | The part of `fightDamage` that was damage over time, for the one the game names as its maker. Absent: none |
| `fightMaxHp`, `fightHpFirst` | Full health, and health right before the first damage we saw |
| `fightHealed` | Health it got back since then, summed over every rise seen. From 86 without what it got back by giving up |
| `fightMissing` | Health it lost since then that no damage explains: a fall, or a hit the game did not report to this PC. Nobody's. Up to revision 85 it was too low by what the last blow was too big |
| `fightAgainMs` | From 86: the enemy gave up, and was whole again this many ms after the first hit in `fightHits`. The fields above and `fightOthers` hold only what came later. Absent: it never gave up |
| `fightOthers` | Different players outside the party who damaged it, 48 at most |
| `fightSeen` | 1 seen from full health, 2 first seen later, 0 no damage seen (then no other fight field). Absent: hits were not being read |
| `fightRoster` | 1 the party list was whole and stayed the same, 2 somebody came or went during the fight, 0 it could not be read whole |

- A returned attack is an effect with bit 7 of its flags set, inside the enemy's own action and in the group of the player it was meant for. The game does
  not say whether Reflect or thorns did it.
- One tick is control message 1541 on the enemy: status, amount, source. Several makers come as several messages.
- When the party list can't be read whole, a player who is not on it is unknown, never "other". A member without an id who is in another zone is no gap.
- An alliance member is told apart only while loaded and marked as such by the game. Else they are "other".
- The `dmg` fields keep their meaning (attacks only) and leave out parried hits. Up to revision 84 they also counted the rare heal on an enemy as
  damage, and `hitProof` 2 could come from an enemy that drained health. The fight fields never did.
- **Given up** means: it was below full health, is full again, has no target, and nobody hurt it for 3 seconds. In doubt (a target, a hit just before) the fight goes on.
  In 14 ACT logs of December (18,168 deaths) that ended the proof "we hit it" on 4 enemies. Two of them our side killed, which is proof by itself; the other two were a stranger's kill of a fresh enemy.
- The fight fields decide no link.

### The single hits

Kind 36, from revision 85. Every hit behind the sums, so that a rule about damage can be worked out again from old records.

| Field | Meaning |
| --- | --- |
| `fightHits` | One flat list, three numbers a hit, in order: milliseconds since the first hit, who and how, amount |
| `fightHitsCut` | Hits after the last one listed: 600 are kept. The sums in `fightDamage`, `fightBack` and `fightTicks` hold them all. Absent: none |
| `fightHeals`, `fightHealsCut` | Healing in the same form, 60 are kept. `fightHealed` is the whole sum of the rises (since `fightAgainMs`). Absent: none |
| `fightEndMs` | Milliseconds from the first hit to the death message. The first hit was at `captureTickUs` / 1000 - `fightEndMs` |

- With `fightAgainMs` the lists also hold the hits and heals before the enemy gave up: those with a smaller time. The sums don't.
- Who and how is attacker * 100 + side * 10 + how. 231 is attacker 2, another player, came back.
- **Attacker:** 1, 2, 3 in the order they came, for this one enemy only. The same number on another enemy is somebody else. A pet has its owner's number. 0:
  nobody named, or more than 100 attackers. Never an id.
- **Side:** the place in `fightDamage`: 0 own, 1 party, 2 alliance, 3 other players, 4 NPCs, 5 unknown. It is the side at the moment of the hit.
- **How:** 0 attack, 1 came back (Reflect, thorns), 2 over time, 3 to 5 the same three by a pet or chocobo. In `fightHeals` 6 is a heal the game
  reported, with its maker (the enemy itself when it drained somebody, from 86), and 7 a rise of the enemy's health. One heal can be there as both, so never add 6 and 7.
- Several effects of one action on one enemy are one hit. An action without damage (a miss, a debuff) is no hit.
- Memory: 2 MB, taken once when the plugin starts. Adding a hit allocates nothing.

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
In the [two Bozja fields](#bozja-field-attribution) only kind 13 tied to its own death message and, from revision 79, kind 36 with damage by the
player or the party carry them. Every other record there has none of these fields, not even `dmgPath`. A tied kill without readable hits has
`dmgPath` 0 and the reason. `outsiderTouched` there is absent when any action, the killer or the claim could not be put to a side, which is
usual in a party: read `outsiderActions`, `firstTouch` and `dmgCoverage` with it.

| Field | Meaning |
| --- | --- |
| `dmgOwn`, `dmgParty`, `dmgOther`, `dmgUnknown` | Nonnegative integer damage, each clamped to the signed int maximum |
| `dmgMaxHp` | Latest nonzero maximum HP read on a hit, clamped to the signed int maximum; absent if unknown. A changed maximum clears first-hit confidence |
| `outsiderTouched` | An outsider is a player outside the party or that player's pet or chocobo. Evidence includes any outsider action targeting the enemy (even Provoke, a debuff or a heal), an outsider killer or combat claim at death, or defeat or notice category 3. Outside the [two Bozja fields](#bozja-field-attribution), positive `dmgOther` or a killer classified as other also sets this flag, including NPC sources. |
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
per-source breakdown. The damage test pins the added wire fields and their scalar types and checks that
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

### Capture context and privacy coverage

A random `captureSession` spans visits until reload. `captureSeq` and monotonic `captureTickUs` share the
local event stream. These and the per-visit GUID allow linkage. Kind 19 includes clocks and instance hints,
job, level and sync, HP and MP percentages, death, mount and combat flags, chain timing, selected statuses
with parameters and durations, alliance and sorted party rows. Area fields include elemental EXP, magia
board, magicite and charge, Bozja progress, knowledge and support job levels, silver and gold.
Kinds 22 and 25 can copy that snapshot without `currentWorldId`. This local player's current world in
kind 19 is weak matching evidence. Kind 14 can hold `zoneServerId` and kind 19
`situation.zoneServerId`, except in revision 68: see [instance matching](INSTANCE_MATCHING.md).

`PayloadPrivacyTests` lists reviewed JSON paths by kind, including nested arrays, the batch envelope and
both legacy models. A fully populated model checks the union even for normally absent fields. Fixtures
check selected producers and player-target omissions. These tests cannot establish the provenance of
numeric values, verify native tagging or guarantee that a command note contains no names. The reviewed text
exceptions are command notes and NPC dialogue that the game's files hold, plus game names and element strings on legacy routes.

`NobodyElsesNameOrChatIsSentTests` runs the record builders of every kind, and of the two older routes, over a made-up
world with another player's name, ids, job and a chat line, and searches what would be sent. The game reads themselves
are not run. Waiting records stay in memory, so there is no upload file. A few values are sent exactly as handed in and
are listed by name in the test: the FATE's name on the older route, numbers of fixed game messages and packets, and in
the maintainer's builds the maintainer's own typed note. None is a place where the game hands over a player or a chat line.
On 26 Dec 2026 the maintainer's own records held no number in the player id range in these number fields.

### What the game said (kind 37)

From capture revision 56, in every recorded zone. One record per message, written before the original handler runs and never held
for a link. `fact` says what it is, `factValues` are its numbers with zeros at the end left out. A value of 0x10000000 or more could be
an actor's number and becomes -1, except a director's step code (0x80000000 or 0x40000000 plus at most 255). `captureSeq` and
`captureTickUs` are the packet's own, so the order against kind 36 holds. `serverOffsetMs` as on kinds 9, 13 and 36.

| `fact` | Source | `factValues` |
|---|---|---|
| 1 own award | ActorControl 517 on the local player, for a reward line, an exchange, or a line that something did not fit | LogMessage row, then its numbers |
| 2 FATE message | ActorControl 2353 or 2357 | category, FATE, state, number |
| 3 director step | ActorControl 109 with a director id 0x8004xxxx. In Eureka step 4, about seven a minute, is only counted | content id, step code, numbers |
| 4 coffer opened | ActorControl 413 (16, 32) | none; `objectId` is the coffer. Who opened it is not in it |
| 5 object used | ActorControl 3 (0, 21) of the local player | none; `objectId` when it is an object of the zone |
| 6 path changed | a change of the packet path within a visit, or a visit that begins with it off. Nothing during a loading screen, where the path is not known | `packetPath`, `packetPathWhy` |
| 8 payout run (revision 77) | the ActorControls 12, 109, 378, 517, 523, 2101 and 2650 to the local player that follow each other, the runs of `bundleStartSeq` | none; see below |
| 7 counts | every other ActorControl category and every LogMessage row that no record holds, once a minute | none; `unreadControls` and `unreadLines` as [number, count], `unreadForMs`. At most 64 different numbers each, the rest under 0 |

**Fact 8.** `payouts` holds each message of the run, `payFront` the one in front of the run, `payBehind` the one right behind it, each as
[number, ActorControl category, arrival]. Number and arrival are the `captureSeq` and `captureTickUs` the same message has in any other
record, so they join kinds 9, 23 and 25 by `pktSeq`, facts 1 and 3 and kind 36 by `captureSeq`. The record's own `captureSeq` is a new number;
its time and place are those of the run's first message. A run ends at any other message or a pause of 0.1 s. In front and behind
are looked for within 2 s and are absent after that, and `payBehind` also when the visit ends first. A run of director
steps (109) alone is written only when one of them pays: step 1, 3 or 6, or 0x80000010 with an amount. A run of more than 64 messages is
cut. It is sent at the next tick after the message behind, at the latest about 2 s after the last payout, also after leaving the
zone. Not included: the server's own step number or time of a message, which the game does not hand to this
function, and messages that are not ActorControls. About 100 to 250 records and 50 to 120 KB an hour while killing, from recordings.

An ActorControl 517 for another player is only counted under 517, without its row. Rows that can print a quest are left out.
Not included, by decision: awards to other players, and bag changes without a line. Open: a mark that joins the records of one
party. Measured on 103 hours of recordings: 139 to 547 records and 36 to 140 KB an hour, depending on the zone. The
kind 23 lines about EXP, mettle and ranks add at most about 5 records an hour in Bozja and 30 in the Horns for a player at the level
cap (from 85 hours of play). A player who still gains class EXP gets about one more per kill, some 330 bytes each. The
counts were made from recordings that hold only part of the unknown categories, so a live visit can have up to 60 count records an hour.

### Appraisal of a forgotten fragment (kind 38)

From capture revision 68 changing a **Record in** tick no longer starts `appraisalNumber` and the counts again within a visit.

From capture revision 67, in the Bozjan Southern Front, Zadnor, Delubrum Reginae and Gangos (915), with **Bozja** ticked. In Gangos this is the
only kind: no heartbeat, no position, and the upload queue takes nothing else from there. One record per fragment:

| Field | Meaning |
|---|---|
| `fragmentId` | the fragment handed in. Absent when only the result was seen |
| `appraisalResultId`, `quantity` | what came out. Absent when the fragment went and no result was seen |
| `appraisalDiscarded` | true: the game threw it away. False: kept. Absent: no result seen, or the discard message was not being read when the result came (from revision 71; before, false) |
| `fragmentsLeft` | how many of that fragment the four main bags hold afterwards |
| `appraisalNumber` | running number within the visit, from 1 |

Per appraisal the game sends, in this order and within 2 ms: ActorControl 517 with row 3980 (only for a discarded result: fragment, 1, result, 1),
the inventory update of the slot (the last of a stack comes as an empty slot, so the plugin compares the slot before and after), and the
event scene 2000 of the appraiser (handler type 0x34, 11 numbers, the first two are result and amount). The last of those 11 numbers is the
position of the result in the fragment's list, not whether it was kept. Checked on 170 appraisals of 24 December 2026, 18 of them discarded.

- **Counting:** count kind 38 only. Kind 37 (fact 1, row 3980) is the same discard once more, and before revision 67 kind 23 (row 3980) was.
  Records before 67 hold discarded results only, so they give no rates.
- **Missing ones:** `appraisalNumber` without gaps means that every record arrived. `fragmentsLeft` of one fragment falls by one from record to
  record; a bigger step is an appraisal that was not seen, or fragments that left in another way. In the field zones the first number of
  `appraisals` on kind 14 comes from comparing the bags and not from the messages. It also counts fragments that were thrown away.
- **Rates:** use only records with a `quantity`. When the plugin cannot read the bag and result messages, a discarded result still makes a
  record, without `quantity` and `fragmentsLeft`, and a kept one makes none. Such a visit looks as if everything was thrown away.
- Rare: a reward of the same fragment within the 2 ms between taking and showing leaves a result without `fragmentId`. An appraisal of the
  last 1.5 seconds before the plugin closes is lost.
- A record without `appraisalResultId` can be one fragment that was put into a saddlebag or thrown away. It is no result for a rate.
- Logogram appraisals in Eureka use the same scene and are not recorded.

### Dev-only observer (local file, never uploaded, absent from release builds)

The observer switch starts off in dev builds. Use `/xivforays observer [on|off]` and check the Debug tab for hook availability, counts, dropped lines and the current filename. Native records use the existing opt-in and recorded foray gate. The observer keeps its existing lockbox route in Kugane. The automatic quest routes do not use the observer.

Field-work recorder (dev only, same XIVFORAYS_DEV flag, nothing uploaded, release builds unchanged). New lines in the same file, all with the usual seq, tick and wall fields: `hook=lm` (system row number, integer parameters and optional enemy name ID for defeat), `hook=chat` (system, loot, progress and NPC channels, numeric chat type, text sanitised), `hook=party` (index, job id, level, X Y Z, distance, loaded flag, HP percent, non-player target id; on own or party defeat or knockout, loot and EXP notices with a 100 ms throttle per trigger, and every 1 s in a party), `hook=obj` (enemy, treasure and event object appear and disappear edges with object id, base id, name id, X Y Z, level, HP; polled at 100 ms), `hook=tgt` (local target changes) and `hook=gap` (one line per unavailable hook). Privacy: the local name is written as `<player>`, visible other players as `<other>`, party members as `<party:N>` (N resets on scope change, local player is 0); unknown templates yield only `<redacted>`, with no retained digit runs. No dedicated player name, content ID or world field is written.
The treasure spawn hook was removed: it recorded zero calls in field use and no coffer route could be verified, so coffer visibility comes from `hook=obj` edges and one `hook=gap` line says so. Raw packet logging stays off: the receive binding takes an untyped pointer with no verified header layout. Files start a new segment per plugin load (`# observer v2 ... session=<id>`), capped at 1 GB each and 20 GB in total, queue 250,000 lines, and closed files are gzip compressed to `.log.gz` off the hot path.

Each line is `seq=<n> tick=<us> wall=<unix-ms> hook=<name> th=<managed-thread-id> key=value ...`. Sort by `seq` to recover entry order, including nested callbacks that publish after the original returns. `tick` is monotonic and `wall` is UTC. Neither is packet time.

- `ac` retains the category, eight raw arguments and target from the shared hook for local diagnostics.
- `fx` logs the action, action sequences and up to 32 targets with up to 8 effect type and value pairs per target. Damage (3, 5, 6) and heals (4) have their whole amount. What comes back to the one who acted (Reflect, thorns, a drain) has 128 added to its type, `131:500`, so replay does not charge it to the listed target. Up to revision 85 it was `0:0`, and a heal was `4:0` in 85. Other values retain their effect-specific meanings. This observer uses the shared damage hook.
- `inv` and `invu` check main bags 0 to 3 before both reads. They log context, slot, item, quantity, flags, condition, bond or collectability, glamour, materia, grades and stains, omitting the routing target and crafter account identifier. Quantity is the reported slot quantity.
- `npc` logs numeric NPC spawn fields. There is no active treasure spawn hook. `evp` logs event and scene fields with up to 32 numeric scene parameters. Capped lists report `trunc=1`.
- `pkt` stays off while the installed packet binding lacks a verified header exposing opcode, size and sequence.
- `rec` logs existing numeric notice, inventory and sample evidence and emitted kinds 9, 10, 13, 25, 26 and 28. `src` distinguishes original signals from emitted records. Chain time and HP percent samples store the raw float bit patterns as decimal integers. Revision 15 adds the notice ordinal, per-attempt resolve count and elapsed ms, numeric enemy name and base rows, claim state, actual and effective elemental level and sync state. HP crossing zero in either direction is logged as a numeric `rec` transition. Kind 9 lines include `defeatTrackId`, `defeatBy` and `defeatAgeMs` when assigned.

Observer files use the load's UTC date in `observer-YYYYMMDD.log`, adding numbered suffixes before
`.log` on rotation or restart. The oldest files are removed at the total limit. Overflow drops new
lines. Unload drains the queue. Raw runtime actor, killer and target IDs and numeric scene arguments
are sensitive local evidence. Native coverage and attribution still need in-game verification.

The observer switch does not control separate development host traces or `fate-rewards.log`,
`light-gains.log` and `light-gains.csv`. Each of these three files rotates before exceeding 10,000,000
UTF-8 bytes and retains one `.1` backup. The optional local `DevScanner` build can save UI text, addresses
and memory snapshots in separate developer results. CI and friends builds reject that option.
Release tests exclude scanner, observer, local writer and raw dump types.

### Remaining evidence gaps

- An enemy with zero native foray level remains unknown. Check late-loaded, mutated and adapted enemies in game before treating reported levels as complete.
- Brief visibility between polls, deaths outside view, and IDs recycled between polls can be missed. Appearance/disappearance can mean draw range or a visibility change. A visible death does not prove recorder or party credit.
- A controlled run is still needed to establish all credited kills, per-species no-drop denominators and exact kill/loot/chain joins. A missing numeric row can lose a defeat, chain or pickup even when its packet arrived. Translated or hidden system messages can lose cap and unique reasons, standalone discards and compass directions. A missed cap can leave a currency counted as paid. Treasure sightings do not establish a specific hunt, owner, opening or award.
- Confirm treasure recognition, CE marker geometry and knowledge/elemental sync values in the client. CE samples distinguish registration from battle. An inactive edge records disappearance, which may have other causes than successful completion.

[Native weather API](https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/Game/WeatherManager.cs) · [Player content levels](https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/Game/UI/PlayerState.cs) · [Dynamic event structure](https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/Game/InstanceContent/DynamicEventContainer.cs) · [Coffer model extraction](https://github.com/Sansflaire/LimLoToolkit/blob/main/docs/occult-crescent.md)

Status allow-list (0.0.0.18): `Elemental EXP Up` (id 1732), `Elemental Blessing: EXP` (1461) and `Elemental Harmony` (1587) are added, so they appear in every kind 19 and kind 22 `situation.statuses` as `[id, param, timeLeftDs]`. Kinds 20 to 23 are described in the table above.

Rates (0.0.0.19): the kind 19 player context is read every 2 seconds (was every second); it is still recorded on a change at most every 5 seconds and every 60 seconds otherwise, so a change can be recorded up to 2 seconds later than before. What is recorded does not change.

Weather fields (0.0.0.18): every record that carries the shared context has `weatherId`, the weather calculated from the UTC time and the zone's weather rate table (the game's TerritoryType and WeatherRate sheets), and `shownWeatherId`, the weather the client is showing (the native `GetCurrentWeather`). Each is a numeric game weather id, omitted when unknown (0). They differ when the game overrides the displayed weather, for example while a Hydatos notorious monster is up. No world, name or other player data is attached.


### Item pickup rows (capture revision 23)

Kind 9 item loot in Eureka comes first from LogMessage rows, which are the same in every client language and in every Name
Display Type: 1232 `[item, 0]` and 1233 `[item, quantity]` (your own pickups, quantity 1 when the quantity is absent or 0),
2071 `[item]` and 2072 `[item, quantity]` (FATE reward lines). The local loot line stays as the fallback, paired
with the row by visit, item and quantity so one pickup is one record whichever comes first. Rows 657, 3538 and 3599 keep their
layout (quantity first). The four item rows are no longer kind 23. The packet rules below link drops in Eureka only. From revision 40 the Occult Crescent [records the award packet](#occult-crescent-payouts-and-award-order-capture-revision-40) and keeps its own source rules. See [Occult and Delubrum](#defeat-exp-chain-and-loot-notice-linking) and the [Bozja fields](#bozja-field-attribution) for the other routes.

- **Kill link by packet (1232, 1233):** the ledger pairs the row with the item award packet (ActorControl 517, same row, same
  item) 6 ms or so before it. The award has its own kind 4 link: exactly one death packet in the 150 ms before is
  linked to that death, also when a FATE broadcast (2353, 2357) is in the span (those FATE packets stay listed in `pktFateSeqs`; chain, EXP and kettle awards keep verdict 3 in that case) (`defeatTrackId` from the dying enemy, `pktVerdict` 1); several deaths are grouped with every candidate
  (verdict 2) and never guessed; kind 4 does not consume the death, so several award lines of one kill (a crystal and a logogram)
  all link to it. The twin director packet (109 sub 1) gets no link and no record. The record carries the `pkt*` link fields chain
  and EXP records carry, and `pktOrderDeathSeq`. An unlinked record keeps the open link of earlier revisions.
- **Order rule (Eureka, revision 50):** with several deaths in the span the award goes to the death straight before it
  (`pktVerdict` 1, `pktOwnerSeq`; `pktCandidates` still lists all of them) when it comes at most 2 ms behind that death or behind
  that death's previous item, no FATE pays out in between, and the hit check does not rule the enemy out. A death that already
  has its item behind it no longer competes. One without an item keeps the award open (verdict 2) when it died within 12 ms of
  that death, and keeps a second item open. With one death in the span a first item may come late, as before (recorded: up to
  125 ms). A further item more than 2 ms behind the last one stays open: once, in Bozja, such an item was from a kill the game
  did not send. In the recordings since 26 Nov 2026 this links 81 more items; none is lost and none changes its enemy.
- **Challenge Log gil (Eureka, Bozja and Zadnor, revision 50):** the server names the entry in ActorControl 523 (entry, 0, gil) and
  sends the gil's award (517, row 1258) behind it (62 of 62 in recordings, at most 11 ms). Both can stand between a death and that
  kill's item. The row 1258 pickup then has `lootSource` 5 and `challengeLogEntry`, no kill candidates, and is never listed as a
  bunny coffer's contents. Two awards of the same amount with different sources, or a missing 523, leave the source open. No
  recording shows one in Bozja or Zadnor. The Occult Crescent keeps its own rules.
- **A stranger's kill in front of a coffer's item (Eureka, revision 50):** a sole candidate with `hitProof` 4 (hit by neither the
  player nor the party) no longer keeps the item out of the bunny coffer's record.
- **FATE id by packet (2071, 2072):** FATE rewards send no award packet. The FATE is the one distinct FATE id of the FATE end
  packets (2357) of the same visit within 250 ms before or after the row, decided when the record leaves the 1 s burst hold. The
  2357 packets are kept in a small separate list (the last 30 s, at most 64) that a visit or territory change does not clear. One
  id: `fateRewardId`. Two or more, or none: no id (never the nearest by time). From capture revision 47 a line with none in that
  span, after a stall of the game, takes the only id within 750 ms if it equals `fateRewardCandidateId` (recorded: 10 of 776
  lines, 285 to 519 ms). A line that stays open is left out of `notReceived` of every FATE whose reward period it lies in: it did arrive. A reward row with no FATE end packet in the span is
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

### Bozja field attribution

These rules override the general notice, packet and reward rules only in the Bozjan Southern Front (920)
and Zadnor (975). Delubrum Reginae, Eureka and the Occult Crescent keep their existing routes.
A receipt establishes a gain. A visible death establishes a death. Neither supplies the missing link
between the two, even if only one enemy died nearby. A party award can arrive from outside view.

- Kind 14 keeps `captureRevision` even without `lootListening`. The listening flags describe callback
  registration. They cannot establish that the game supplied every row.
- Kind 3 records visible deaths independently. Kind 13 requires row 557 with a player source and a
  non-player target. The notice keeps its ordinal, `noticeRow`, `noticeDefeatBy` and `defeatBy`.
  Both category fields describe the structured notice at arrival. An exact local match gives 1.
  A matching party entry with a complete roster gives 2. A positively identified visible player
  outside that roster gives 3. Missing or conflicting identity evidence gives 0. The comparison
  uses structured names and home information in memory only. Displayed chat names play no part.
- A kind 13 notice in any killer category can keep `gameId` while the individual track stays open.
  The plugin caches the last live base and name rows and anonymous track key for up to 1024 enemies per visit. With the ledger
  on and the full 60 ms window available, it checks every battle NPC death packet from that window
  through the notice tick. At least one must exist, all must resolve to the same base and name rows,
  and any name row in the notice must agree. This step sets only the base ID.
- Kinds 13 and 9 carry `partyTotal` (including the recorder) and `killerInParty`.
  `killerInParty` compares the category 6 packet's killer entity with the roster in memory.
  It is 1 for a listed member, including the recorder when listed, and 0 for a known nonmember.
  An empty solo roster has no members. An incomplete or changing roster gives no membership flag.
  Omit the flag for an unknown killer, missing packet or packet gap. Defeats use the bound death or
  the only battle NPC death in the notice window and the roster at notice time. Pickups use the
  roster at the death packet identified by `pktOrderDeathSeq`. Party counts still describe receipt time.
  An unlinked pickup with a party killer retains this evidence without assigning an owner.
  The development observer writes the same numbers. Neither field contains a roster or entity ID.
- `enemyMatch=7` leaves the individual track open. `enemyCandidates` is the visible count at notice time when
  readable. Outside an alliance, check category 6 packets in the preceding 60 ms including the
  notice tick, in the same visit, territory and recording version with the ledger on.
  From revision 34, take the highest unused packet sequence before the notice with the same
  enemy type and `deathPacketDefeatBy` as the notice (1 own, 2 party). Freeze the kind 36 killer
  category and the last live anonymous track, base and name rows at the packet. Check the target
  name row and base ID when available, requiring at least one. Reserve the track and packet once
  and set `enemyMatch=6`, `enemyTrackId`, `gameId`, `deathPacketDefeatBy`, `pktSeq` and `pktTickUs`.
  This match needs no pickup, visible corpse, tag or damage history. A packet gap before enqueue removes it.
- If a self notice stays open, retain the earlier matching routes. First try one unclaimed
  visible death within 3 seconds with the exact target name row and a single death packet for that track.
  From revision 29, if the notice stays open, read unused battle NPC deaths in packet order.
  Skip a tracked enemy of a different name row when the notice supplies one. An unresolved
  track or a matching death credited to another or unknown killer blocks the search.
  The first matching death must identify an unclaimed track and the local killer. Never
  skip a failed match to try a later one. Both routes reserve the death sequence once per
  recording scope and share the same track claim. These two fallback routes reject outside, party or unknown damage,
  outsider or unresolved touches and conflicting killer evidence.
  A match reserves the track and adds `enemyTrackId`,
  `gameId`, `deathPacketDefeatBy=1` and the packet sequence and tick. A packet gap before enqueue removes the link.
  - Solo uses `claim=1` and `claimType=1` on the visible route. The packet fallback can use a
    tracked entity before its death scan supplies these fields. The packet must name the
    recorder as killer. Damage totals can be absent. An unresolved tagger in the action
    evidence still blocks the link.
  - A party of 2 to 8 requires a complete local roster including the recorder. Require raw `claimType=2`
    and a self, party or unresolved tagger (1, 2 or 7). Require the first observed action to be
    the recorder's, including actions with zero damage, and the action hook to classify the killer
    as self. A tagger lookup can fail independently of action ownership. An unresolved action or
    killer still blocks the link. A positive outsider claim, action or kill always blocks it.
- If a self notice still has `enemyMatch=7`, keep its local death candidates from the same 60 ms window
  for the next numeric row 1232, 1233 or 4576 in callback order, up to 500 ms. Require a complete
  roster outside an alliance. Snapshot the anonymous track and numeric actor type from the last live
  rows for each death entity. The actor must match the notice's numeric target row and `gameId`
  where available. At least one of these type checks is required.
  When the row's award pairing settles, use only the death at its `pktOrderDeathSeq` in the 150 ms
  diagnostic span. Require the same tick and unused sequence, the recorder as both packet killer
  and award recipient, no competing event and no conflicting drop table entry. This fallback needs
  no visible corpse, live track lookup, combat tag, first touch or damage evidence. It can therefore
  identify a shared kill. Enqueue the resolved defeat before linking its pickup. Without a match,
  release the original open notice once. Opting out drops held observations.
- Rows 557 and 549 bypass ordered ledger pairing here. A chain row describes only the notice. Field notices
  carry no inferred kill chain, and damage, first touch and outsider flag only from revision 79 and only when tied to their death. A missing hit or an outdated party snapshot cannot establish
  a negative result. `syncWindow` is 1 for positive sync or party prompt evidence and otherwise absent.
  A live unsynced reading overrides an old sync row. The party prompt window remains 60 seconds.

#### Quest context

- From capture revision 27, **`activeRelicQuests`** is the only quest field on own and party defeat
  notices (1 or 2) and local kind 9 observations in the Bozjan Southern Front and Zadnor. Each notice
  reads the accepted normal quests in memory and keeps only the open quest IDs from the fixed
  Resistance weapon list, in journal slot order. The plugin no longer sends `journalQuests`.
  Older rows can contain that field as `[0x10000 | QuestId, Sequence]` pairs.
  - On the first eligible notice the framework thread checks JournalGenre row 91 (Resistance Weapons)
    and caches the `Quest.RowId` values with `Quest.JournalGenre.RowId == 91` and `Quest.SortKey` in
    50 to 59, 150 to 159, 250 to 259 or 350 to 359. These groups include one-time weapon steps and
    exclude field story and weekly quests in the same genre. The check uses numeric fields in every
    client language.
  - A readable journal with a known list and no matching quests gives `[]`. An unreadable journal
    or unknown list gives null in memory and omits the field on the wire. A missing sheet or genre,
    failed lookup or empty list leaves the list unknown for the rest of the module's lifetime.
- No kill or pickup inherits a current engagement. Kind 12 still captures dynamic event state.
  Director 109 start and end markers cannot identify the run responsible for a receipt.

#### Pickups and reward outcomes

- Count each local numeric kind 9 row once. Rows 1232 and 2071 imply one item. Rows 1233 and
  2072 carry item then quantity. Row 4576 (clusters), 657, 3538 and 3599 carry quantity then item.
  Gil uses 1258 or 1605. A missing or nonpositive required amount leaves `quantity` absent.
  EventItem numbers at or above 2,000,000 stay intact and skip bag checks.
- **Analysis rule** Use `noticeRow` presence to count field receipts. Its absence on field kind 9
  explicitly marks chat-only evidence. Exclude these lines from pickup totals, inventory checks
  and reward credit. A line can overlap a numeric receipt. No chat text or player identity is sent.
- The numeric row keeps its time, ordinal, item, quantity and relic quest IDs in either callback order.
  A local line keeps its raw item link and waits 3 seconds of running time, with each clock step capped at 1 second.
  Suppress a redundant line for one matching row and one line with the same raw item, known
  amount and the same set of open relic quest IDs. Order and quest steps do not affect the match.
  An unknown set matches only another unknown set. Check uniqueness in both directions within 10 ms first,
  so a later identical stack cannot invalidate a distinct callback pair. Repeat the check within 50 ms for delayed chat,
  then within 3 seconds, including on a forced flush. Equal stacks also pair in callback order
  when row and line counts agree and each identical line follows its row within the window. Ambiguity in all
  windows, uncertain amounts or lost evidence leave separate line evidence. No data passes
  between records. Debug counts numeric rows only.
- Default to `lootSource=0` with an open defeat link. Rows 1232, 1233 and 4576 can retain the
  sequence and tick of a matching 517 award in the preceding 500 ms. From revision 29,
  follow overlapping matches in both directions for the same row, item and amount. Pair
  awards in packet order with rows in callback order only when counts agree and every
  pair fits its window. Equal row ticks retain callback order. Each award must precede
  its row strictly. Raw items and positive amounts must agree. Normalized variants and
  missing amounts compete but cannot win. An unresolved group keeps `pktAmbiguous=true`,
  `packetPath=2` and `packetPathWhy=5` without an award sequence or owner.
  The diagnostic arrays retain up to eight death sequences with ticks, oldest first, from
  the 150 ms before the selected award or any possible award if unresolved. `pktOrderDeathSeq` alone gives no ownership. `pktAmbiguous` flags
  an unresolved award match or multiple deaths when the link stays open. Both source rules require a unique award, intact evidence for
  one second either side of the row and the packet path on. A skirmish end (2357) within 250 ms either side
  blocks the critical engagement rule and cluster row 4576. Up to revision 40 it also blocked enemy links on rows
  1232 and 1233, wherever in the zone the skirmish was, and left own drops open. Skirmish items use rows 2071 and
  2072, never those two. Processing can restore such own awards from `pktOrderDeathSeq`, `pktCandidates` and the
  death's kind 36 record.
  Neither rule adds damage or chain fields.
- **Drop rule version 2** (`link-v4`, revision 41) decides Southern Front (920) and, from revision 49, Zadnor (975) fragments (30884 to 30899 without 30892, 33768 to 33776),
  memories (31573 to 31575) and clusters. The maintainer has not signed it off yet. It is a port of the frozen
  2027R rule and its scorer. All other items, and Zadnor up to revision 48, keep `link-v3`, described under **Enemy**.
  - Input: battle NPC deaths and 517 awards in packet order, their hook ticks, the enemy type, the killer entity
    (compared in memory only), `partyTotal` and `partyWithin30`. All of it exists in a release build. The item gives only the sort. It
    never chooses between kills. An enemy type pays fragments or, for the 4th Legion, clusters. An unseen type can pay either.
  1. Awards of any player at most 20 ms apart that include a lockbox or coin are an engagement payout: answer 5.
  2. An award belongs to the last death before it when it comes at most 12 ms after that death or that death's previous award.
     The enemy must pay that sort. A memory can follow any of them.
  3. Answer 3 instead if that death already has a fragment or cluster (for a memory: a memory), which opens both awards. Also
     if another death that could pay came at most 12 ms before with no award between, or for a fragment while an own
     kill of an always-paying type from the last 100 ms still has none.
     From revision 58 different items keep their link to one death when each came at most 2 ms after it, none comes twice and
     the drop table lists each of them for that enemy. In December 2026 every pair recorded was one of each, less than 0.5 ms
     after the death. Up to revision 57 both are answer 3, with that death in `pktOrderDeathSeq`, so processing can restore them.
  4. An award not placed by step 2 looks back 100 ms at deaths not yet paid that sort. A fragment goes to the recorder's own
     always-paying kill if that is the only one and it is the only loose fragment in its 100 ms. Otherwise answer 3.
  5. No such death: answer 4, a kill out of sight.
  6. Unless `partyWithin30` accounts for every other member, a placed award is only answer 2 when the kill might have paid nothing: a cluster, a
     fragment of a type outside the always-paying list, or a memory without a sure fragment. Unknown party numbers count as away.
     From revision 49 an award straight behind its death is answer 1 there too: at most 2 ms after it, no other death, award or
     event end between, and the player or the party hit or killed that enemy (`hitProof` 1 to 3). Items that share a death under step 3 count as one block;
     from revision 60 no other own item does.
     In the captures since 25 Nov 2026, 832 fragments and clusters came that close behind a death, and the drop table spoke against
     none. A later award stays answer 2: nothing in the packets tells it from one of a kill out of sight (one came 59 ms behind another kill).
  - `dropAnswer`: 1 linked, 2 likely, 3 open, 4 out of sight, 5 event payout. Absent when the packet evidence is
    incomplete. Only 1 sets `lootSource=1`, `pktOwnerSeq`, `defeatTrackId` and `linkRule=link-v4`. Answer 2 is never a link:
    the kill that fits is in `pktOrderDeathSeq`. Never count answers 2 to 4 as "no drop".
  - `linkKind`: 1 own, 2 party, 3 another player's, 4 not named. An empty killer field takes 1 or 2 from the single defeat
    notice under the conditions below (`killerFromNotice=1`), else 4. The notice never moves or removes the link.
  7. The drop table lists other fragments for that enemy: answer 3. From revision 78 not for an award straight behind its death as
     in step 6 (at most 2 ms, nothing between, hit by the player or the party): the order of the messages proves it and the table can be old.
     So the table only decides where the order leaves a doubt: two different items behind one death, and later awards. Measured on
     812 pickups of one evening whose kill was known from three plugins: 649 linked, none wrong, with the old and the new table alike.
  8. How long "straight behind" in steps 6 and 7 lasts is one number, `directUs` in `Core/Resources/loot-gap.json` (microseconds, 2000 up to revision 79, 20000 in revision 81,
     150000 at most; an unusable file counts as 0). A larger number links an award that comes later than 2 ms only when it stands right behind
     the death of an enemy that was hit, no other death of the last 100 ms (or of the number, if larger) still without such an award could have
     paid it, it is the only such award behind that death, and the drop table does not speak against it. Else it keeps the answer it had.
     The 2 ms of step 3 for two items of one kill stay, and so do those of Eureka and Delubrum: a longer gap was never measured there.
  - The plugin answers 3 instead of 1 or 2 when the enemy was never seen or has two identities. An engagement's own reward block (below) keeps its credit, with answer 5.
- **Enemy** (`lootSource=1`) on cluster row 4576 requires no kind 12 end in that second on either side. On rows
  1232 and 1233 an end blocks it only when the item is in that engagement's reward block (below). Up to revision 40
  any end in the zone blocked it.
  From revision 33, `link-v3` applies the following checks in solo and party play.
  - Use the last category 6 battle NPC death (entity prefix `0x4`) in packet order before
    the award. Choose the highest death sequence strictly below the award
    sequence across all killers. If that death fails any check, leave the link open. A defeat notice
    has a separate claim. From revision 36 a death already used for a linked pickup stays in this
    order. It can own another award only within 100 ms of the death. A later award stays open and
    never moves to an older death. Revisions 34 and 35 skipped used deaths.
  - The award must be local. Killer and recipient must both be present (neither `0` nor
    `0xE0000000`). Compare numeric entities in memory only. Receipt group size plays no role.
  - Own (`linkKind=1`): the killer equals the recipient. The accepted self notice for that exact
    sequence and tick supplies the track.
  - Party (`linkKind=2`): for rows 1232 and 1233 and, from revision 34, cluster row 4576
    (item 31135), the killer can instead be another member of the
    complete party roster at the death packet. Freeze membership and look up the dying entity's
    anonymous track and base `gameId` in the current visit's last live enemy cache at that packet.
    A missing track or base, incomplete roster or outside killer leaves the link open. Later roster
    changes and entity reuse cannot establish credit. A party defeat notice binds independently.
  - No killer in the packet (revision 41): a damage-over-time kill leaves the first killer field empty
    (`0` or `0xE0000000`). The defeat notice then decides. The death must be the award's only candidate. One notice of
    any player follows it within 60 ms, says own or party, names the same enemy type and is not bound. No other death
    lies within 60 ms before that notice. The award comes between the death and the notice. `partyTotal` and
    `partyWithin30` show every member near. A fragment must be on the enemy's drop table. In a party, a memory or cluster
    needs a linked fragment of the same kill at most 100 ms before it. No skirmish end, engagement end or mettle within
    one second. The pickup carries `killerFromNotice=1`. The kind 13 notice stays unbound. These are the conditions of
    processing rule D74. The packet's second killer field never links a drop: it only vetoes when it names another
    side than the notice.
  - A killer that is a summoned creature counts as its owner, read at the death packet, for the link, `linkKind` and
    `killerInParty` of kinds 9 and 13. This is the lookup `deathPacketDefeatBy` uses. Up to revision 40 these compared
    the creature's own id: `killerInParty` was 0 and the drop stayed open. An unreadable owner omits `killerInParty`.
  - The death tick must be at or before the award tick and at most 2,000,000 microseconds
    earlier, inclusive. The retained packet history covers this check even when the death
    falls outside the diagnostic arrays.
  - Look up the defeat's `gameId` in the embedded `bozja-drops-v1.json`. An exact item match
    gives `linkTable=1`. An unknown or unlisted enemy base or unavailable table gives `linkTable=2`.
    For an unlisted item on a listed base, Bozjan Clusters (31135) and key items get `linkTable=2`.
    So do the three items of quest 69506 (31573, 31574 and 31575, arguments RITEM0 to RITEM2 in its Quest
    row) while it is in `activeRelicQuests`. Before revision 36 that quest excused every item. Other mismatches leave the reward open,
    except under step 7 above, which gives `linkTable=3` (revision 78).
  - Set `defeatAgeMs` to the time from the death packet to the award packet, in ms, rounded up (from
    revision 36). The 2 s limit admits rewards whose own death was never seen, so consumers should leave
    links above 150 ms out of drop rates. Earlier records: `pktTickUs` minus the owner's kind 36 tick.
  - Set `defeatTrackId`, `pktVerdict=1` and `expLinkMethod=1`. Both `pktOrderDeathSeq` and
    `pktOwnerSeq` must equal the defeat's packet sequence. At enqueue recheck the version,
    link kind, sequence order, tick limit, track and table verdict. Only a surviving enemy link
    carries `linkRule`, `linkKind` and `linkTable`. The development observer also reports `linkKind`.
- **Critical engagement** (`lootSource=3`) requires row 1232 or 1233, no death in the 150 ms
  diagnostic span and exactly one kind 12 inactive edge within one second either side of the row.
  The edge must also be within one second of the award and follow battle (state 3) in the
  same recording scope. From revision 41 the item must also be in the engagement's reward block: its run of
  1232 and 1233 awards, each at most 20 ms after the one before, holds a lockbox (31357, 33797) or coin (31351,
  33886, 33796), or a mettle row 9635 is within 20 ms of the item row. A mettle cap therefore changes nothing.
  An engagement that pays mettle and no item (capture revision 45) is a kind 23 record of row 9635 with `mettleGain`,
  `mettleBuffs`, `lootSource=3` and `encounterId`: exactly one engagement ended within one second either side, after
  battle, no skirmish end and no other mettle in that time and no item row beside it. Any other mettle without an item is
  still not recorded. No recording holds such an engagement.
  Up to revision 40 the end alone was enough, so a party member's distant kill could be credited to it. Processing
  removes those. Set
  `encounterId` to the kind 12 `gameId`. The defeat link and packet verdict stay open (5).
  This time association cannot establish participation or a successful outcome. Multiple awards
  can share one end. Neither an active engagement nor a director marker supplies credit.
- Rows 2071 and 2072 retain up to eight nearby 2357 packets in the parallel `pktFate*` arrays
  within 250 ms either side. A map completion and a listed item cannot identify the run for that
  receipt. No `fateRewardId` is assigned. Kind 24 keeps window, listed rewards, end, overlap and
  numeric inventory-full notice counts. Omitted `receivedItems`, `receivedNotInWindow`,
  `currencyPaid` and `notReceived` mean delivery and item-specific failure are unknown.
- Numeric rows wait 1 second. The hold is bounded to 256 records, evidence to 512 entries per list.
  Forced sends and visit or recording changes release eligible rows without packet decisions.
  Reversal, a gap, a stall over 250 ms across an award or in the held window or relevant eviction invalidates packet
  diagnostics. A disabled ledger clears packet fields under the enqueue lock. Sharing off or area
  opt-out drops held records, including a rapid untick and retick. A recording change within a
  visit can preserve the redundant-line check.

#### Appendix | Chat dependencies and joint checks

| Path | Current evidence | What remains to check |
| --- | --- | --- |
| Defeats and chains | Numeric 557 and 549 only. English system lines cannot replace missing rows. | Compare structured rows, independent deaths and packet callbacks with initials, translated clients and each filter setting. |
| Items, gil and clusters | Numeric rows work without a printed line. A local LootNotice alone uses the shared item-link fallback and is marked by absent `noticeRow`. | Compare row and 517 counts with bag and currency changes in both sectors. A packet or bag move alone creates no receipt. Test use, exchange and caps separately. |
| Relic items | Full EventItem number from a row or raw link. Localized sheet text can affect line quantity. Plain text cannot identify a key item. | Verify actual row parameters, packet locality, journal step and key-item change together before adding a trigger. |
| Skirmishes and engagements | Numeric end and window facts survive without chat. English cap and unique lines supply no field outcome. | Compare currency changes with visible and hidden failure notices and overlapping completions. Check late and remote payouts. |
| Other signals | Live sync and numeric sync rows remain. Coffer and carrot notice handlers skip these fields. Labels and the English fragment counter do not choose sources. | Check prompt delivery separately from live sync, and compare local observer counts with capture enabled. |

Hiding a tab, suppressing printing and suppressing a queued row are separate trials. Pure replay checks
cannot establish native callback delivery, packet locality or exactly-once coverage when triggers are lost.
The two-contributor split-sector trial remains required.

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
| `pktSeq`, `pktTickUs`, `pktAmbiguous` | The paired packet capture sequence and hook-entry tick in microseconds, plus ambiguity at pairing. Kind 13 can reference a death. Kind 36 carries the death itself and omits pairing ambiguity. |
| `pktVerdict`, `pktOwnerSeq`, `pktCandidates` | Verdict 0 none, 1 linked, 2 several deaths, 3 death and FATE, 4 FATE associated, 5 open; owner death capture sequence only for linked; candidate death capture sequences, up to 8, oldest first. In Eureka from revision 50, verdict 1 can come with several candidates. |
| `killerInParty` | [Bozja field](#bozja-field-attribution) kinds 9 and 13. Death packet killer on the roster (1 yes, 0 no). The accompanying `partyTotal` includes the recorder from revision 34. Unknown values omitted. |
| `linkRule`, `linkKind`, `linkTable` | Kind 9 [Bozja field enemy links](#bozja-field-attribution) only. From revision 33 the plugin writes `link-v3`, kill kind (1 own, 2 party) and drop table verdict (1 agrees, 2 unknown, from revision 78 also 3: lists other fragments, but the award came straight behind the kill). Older records can carry `link-v1` or `link-v2` without a kill kind. From revision 41 Southern Front fragments, memories and clusters carry `link-v4`, which adds kinds 3 (another player's) and 4 (not named). |
| `dropAnswer` | Kind 9, fragments, memories and clusters of the Southern Front from revision 41 and of Zadnor from revision 49: 1 linked, 2 likely, 3 open, 4 out of sight, 5 event payout. Only 1 is a link. From revision 49 an item straight behind its death is 1 also while a member is away, and answer 2 carries `hitProof`. From revision 58 two different items right behind one death can both be 1. |
| `dropMixed` | Kind 9, Southern Front and Zadnor: 1 when the kill the reward would have gone to had a kill of another killer (an unnamed killer counts as another) within 20 ms before or behind it. Then nothing links it: `dropAnswer` is 3 where that rule runs, and `pktOrderDeathSeq` names that kill. Absent otherwise. Builds before 26 Dec 2026 never send it. |
| `hitProof` | Kind 9 from revision 48: whether the dead enemy in question [can have paid](#only-an-enemy-that-was-hit-can-pay-capture-revision-48). 1 to 3 allow a link, 4 to 7 leave it open. |
| `cofferProof`, `cofferCandidates` | Kind 9, Occult Crescent, from revision 48: why a coffer was named (1, 2) or not (3 to 8), and the coffers it can have been when the source stays open. |
| `pktCandidateTicksUs`, `pktFateSeqs` | Candidate death hook-entry ticks in microseconds, in exactly the order of `pktCandidates`; capture sequences of FATE packets in the ownership window. These are numbers and capture keys, never runtime entities |
| `pktFateTicksUs`, `pktFateCategories`, `pktFateIds`, `pktFateStates` | Parallel numeric arrays in exactly the order of `pktFateSeqs`: hook-entry ticks in microseconds (`long`), packet categories 2353 or 2357 (`ushort`), game-defined FATE IDs from a1 (`uint`) and raw, undecoded states from a2 (`uint`). Absent when there is no FATE evidence; never runtime entities or FATE names |
| `activeRelicQuests` | [Open relic quest IDs](#quest-context) on own and party defeat notices and local pickups. The only quest field on these records from revision 27. Older rows can also contain `journalQuests` with steps. |
| `lootSource`, `encounterId`, `encounterNumber`, `encounterGapUs` | See [Bozja field pickups](#bozja-field-attribution) and [Occult Crescent loot](#defeat-exp-chain-and-loot-notice-linking). Only source 3 carries `encounterId`. The number and gap fields are historical. Source 5 (revision 50) is gil from the Challenge Log entry `challengeLogEntry`, see [Eureka loot by packet](#defeat-exp-chain-and-loot-notice-linking). |
| `captureRevision` | Kind 14 in those two zones from revision 25, integer capture rules version on every heartbeat |
| `bozjaLootRows` | Kind 14 in those two zones: true when this build reads their pickup rows and the notice hook is attached, without a guarantee of row delivery |
| `pktOrderDeathSeq` | Kind 9 from rows 1232 and 1233, plus 4576 in the Bozjan Southern Front and Zadnor and, from revision 40, the Occult Crescent payout rows. Capture sequence of the last death before the award in packet order, absent when there is none in the 150 ms diagnostic span. From revision 34 Bozja field awards skip deaths used for earlier pickups. A Bozja field link can also supply this sequence from up to 2 seconds earlier. Equal to `pktOwnerSeq` when linked. For verdict 2 the owner stays absent and `pktCandidates` retains up to 8 deaths. A capture sequence, never a runtime entity |
| `pktBalance` | Balance known at emission: 1 balanced, 2 imbalanced, 3 not checkable. Kind 13 queries its death capture sequence; kind 9 queries the retained candidate death sequences without selecting an owner. Omitted while unsettled or unavailable; no later upload rewrite |
| `pktChainNumber`, `pktChainSecondsX100` | Kind 10 paired chain packet number and duration in hundredths of a second; kinds 9, 13, 20, 22 and 25 use the same death's linked chain packet or the display ownership fallback described below |
| `pktExpTotalAfter`, `pktExpToNext`, `pktExpAmount`, `pktExpBonus` | Kind 25 packet EXP total after, requirement for the next level, gain amount and bonus percent |
| `packetPath`, `packetPathWhy` | Path 1 on, 0 off, 2 degraded or unpaired. Reason 0 none, 1 hook unavailable/failure, 2 continuity gap, 3 unpaired, 4 exception guard, 5 ambiguous Bozja field award pairing (`PairedAmbiguous`, from revision 29). Path 2 with reason 3 includes notices without a packet by design. For example, a level-up row 9053 or 9054 is always path 2 reason 3 (its level change is attached to the preceding 9051 record) |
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
excluded from both. Native hook behavior still requires in-game evidence.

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
Outside the two Bozja fields, defeat notices take the oldest available death within 60 ms. Chain, EXP, light and forge use 500 ms, including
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

An unmatched reward packet creates no reward observation. From revision 32 an unmatched battle NPC death
still creates kind 36 and counts in the separate deaths-without-notice counter. Uploads therefore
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

### Capture revision 95

For how a party shares EXP. On in every build, no new hook and no new packet. Numbers only for every member; never a name, id, world or place.

- **Which character** (kind 14): `characterNumber`, which of this PC's characters recorded the visit, 1 the first one seen, never reused; and `characterNumbering`, a random number from 1 to 999999 made once for this PC's list. Both on the first regular heartbeat of a visit that can read the character, not on the others and not on the extra one of a visit that ended; again if the character changes within a visit (logging in again in the same zone keeps the visit ID). The game gives no character: both left out.
  - In the plugin's settings file, and nowhere else: `Characters`, with the random salt (16 bytes), one SHA-256 of salt and content ID for each character in the order first seen, and the number itself. None of this is sent, logged or shown. No name is stored.
  - Numbers stay over reloads and updates. A lost or reset settings file starts again at 1 with a new `characterNumbering`; so does going back to an older version, which drops the list when it saves. `characterNumbering` is there for that and for two PCs under one upload key: the visit order shows neither.
- **Own tank stance:** Iron Will (79), Defiance (91), Grit (743) and Royal Guard (1833) are on the status allow-list, so they appear in `situation.statuses`.
- **Members' tank stance:** a `situation.group` row has a 7th number, 1 one of those four is on the member's party list statuses, 0 none. The row stays at six numbers when that is not known: no stance listed, and the member is in another zone, or out of sight with no status listed. Rows of older revisions have six or three. A stance change records a new context, like any group change. About 2 bytes for each member in each record with a situation.
- **`partyNear`** (kind 13, in a party, with a readable roster): each other member as `[classJobId, level, distance]`: the level EXP goes by (effective elemental or knowledge level, resistance rank; 0 not loaded) and whole yalms, rounded up, from the recorder, `null` when not in sight. Sorted by those three. `partyWithin30`, `partyTotal` and `partyFarthest` stay.
- **`partyDamage`** (kind 13, with the damage fields): each other member as `[classJobId, level, damage]`, level as in `partyNear`, job and level taken at the death. The same hits as `dmgParty`, pets and chocobos counted to their owner. Party damage that no present member dealt (one who has left since) is one row `[0, 0, damage]`, so the rows add up to `dmgParty`. The player's own damage stays in `dmgOwn` only. Sorted by job, level, damage, so a row can't be tied to a `partyNear` row when two members share job and level.
- **Size** of `partyNear` and `partyDamage` as JSON on a kind 13 record: nothing solo, about 25 bytes plus 27 for each other member, about 200 to 220 in a full party of eight.

### Capture revision 94

Two new kinds, on in every build (switch `OwnUses` in `Core/ExtraRecording.cs`). No new hook: the action effect hook the plugin already has is read. Only the player's own use of action 23914 (Lost Assassination), 20719 (Lost Death), 12971 (Death L) or 13007 (Eagle Eye Shot L), only in ticked zones, only on enemies that belong to nobody (at most 8 per use).

**44 OwnUse**, made while the result message is handled: `actionId`; `useSequence` (the message's running number); `gameId`, the enemy's levels, `enemyHp`, `enemyMaxHp`, `x` `y` `z`, `enemyRotation`; the player's `playerX` `playerY` `playerZ` `playerRotation`; `essenceStatusId` and `essenceParam` (own status 2311 to 2325 or 2434 to 2439); `useDamage`; `useEffects` (the effect types on the enemy, those applied to the user left out) and `useResult` from them: 1 killed (type 57), else 2 no effect (2 or 7), else 3 miss (1), else 4 damage only. An enemy already gone from view leaves out its state.

**45 OwnUseEnd**, joined by `useSequence`: `useEnd` 1 died (health 0 or the death message), 2 alive after 5 s, 3 left view first; `useEndMs` since the use; `useHpNext` and `useHpNextMs`, the first other health seen.

Two records rather than one held for 5 s: the use is queued at once, so leaving the zone can lose only the follow-up.

Health: the game applies health with a later message than the action effect, so `enemyHp` should be from before the hit. To check: on a use with no other hits, `useHpNext` = `enemyHp` - `useDamage`. Not checked in game yet. The state at the button press is not read (that would need another hook).

### Capture revision 93

Kind 14 says whether the zone's list from our server (`pack-<zone>.json`) reached the plugin. One of the two, on the regular heartbeat of every zone that has a list (the four Eureka zones, the Southern Front, Zadnor, South and North Horn); the extra one of a visit that ended has neither.

- `listAsOfMs`: the date (`asOf`) of the list the plugin holds, milliseconds since 1970 UTC. It stays when a later check fails, because that list is still in use.
- `listNone`: one word when it holds none: `notAsked` (overlay off, or not asked for this zone yet; also a developer setting that reads the list from the own PC), `waiting` (asked, no answer yet), `404` (not there), `failed` (no connection or another server answer), `unreadable` (a file that cannot be read).

No address, no error text and no file content is sent. No hook is new.

### Capture revision 92

- `playerResistanceRank`: the player's own resistance rank in Bozja, Zadnor and Delubrum Reginae, content value 5, the key a party member's rank already comes from. On every record but the quest kinds; left out when the game has no value. A new rank is a level change of kind 19. A plain read, no hook.
- `dropMixed` and `dropAnswer` 3 on kind 9 in the Southern Front and Zadnor: see the field table.

### Extra records (capture revision 91)

Each has its own switch in `Core/ExtraRecording.cs`, on in every build. A switch that is off adds no record and no field. All are read from what the client already holds; no new hook. "Once per visit" also starts again when a Record in box is changed. Only enemies that are hostile, targetable and belong to nobody count.

#### 39 EnemyCast

Switch `EnemyCasts`. When a scan (every 500 ms) sees an enemy casting: `gameId` (enemy type), `actionId`, `actionType`, `castMs` (the whole cast time). Once per visit for each enemy type and skill, at most 600 a visit. The target is not read. No place, no enemy instance. Skills without a cast bar, and casts shorter than the scan, are missed.

#### 40 EnemyEffect

Switch `EnemyEffects`. When a scan sees an effect on an enemy whose source is that same enemy: `gameId` (enemy type) and `statusId`. Once per visit for each enemy type and effect, at most 600 a visit. An effect from a player, from another enemy or from no known source is not recorded and not counted. No place, no enemy instance, no strength or time left.

#### 41 EnemyLetGo

Switch `LetGo`. A field enemy (no FATE) that had a target, got at least 10 yalms (flat) from where it stood when the fight was first seen, and then had no target in two scans while alive: `gameId`, `enemyTrackId`, `layoutId`, `x` `y` `z` (where it gave up, the first scan without a target), `homePosition` and `homeDistance` when the game gives a spawn place, `pullDistance` (from where the fight was first seen), `chaseMs`. One per chase, at most 300 a visit. Whether there is a target is read; who it is, is not. Why it gave up is not recorded. An enemy that dies or leaves view gives none.

#### 42 ChestPlaceEmpty

Switch `EmptyChestPlaces`. South and North Horn, on the field map. When the player stayed 3 seconds within 30 yalms (flat) of one of the 68 chest places of the zone and no coffer was within 6 yalms of it: `chestPlace`, the place's number in `Core/Resources/occult-chest-places.csv` (numbers are never given to another place). Once per place and visit. A coffer seen on an approach silences that place until the player has been 45 yalms away. No player position, no path; the list is part of the build, without it nothing is recorded.

#### 43 LibraNothing

Switch `LibraNothing`. In the Horns, when the player's own Occult Libra (action 49094, seen in the action hook the plugin already has) hit an enemy that 3 seconds later is alive, in view and carries none of the statuses 5322 to 5325: `gameId` and `enemyKnowledgeLevel`. A weakness at any scan in between, a death or the enemy leaving view gives nothing. Other players' casts are not looked at. Once per visit for each type and level, at most 100 a visit. Which entity was hit stays in memory.

#### Stars respawning

Switch `StarsComingBack`. No new record or field. A death of one of the 18 Bozja and Zadnor stars waits 35 minutes, not 30, for its `respawn` (they take 30:10); a full list of 512 deaths drops another death before a star's. `maxPlayerDistance` is kept up over the whole wait. Everything else waits 30 minutes as before. The waiting deaths are forgotten on leaving, as before.
