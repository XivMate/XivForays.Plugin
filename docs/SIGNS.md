# The signs

One set of signs, the same over the enemy, on the map and in the settings. `Core/HudBoard.cs` decides, `Services/CollectorOverlayService.HudSigns.cs` draws.

**A ring means: something is missing here, go and get it. Without a ring it is something we know. What is finished has no sign.**

| Sign | Means | Where |
|---|---|---|
| Blue X in a ring | Spawn not known | everywhere |
| Yellow diamond in a ring, `118/300` | More kills for drop statistics: counted, needed | Bozja, Zadnor |
| Question mark in a ring | Weakness not known: cast Occult Libra | South and North Horn |
| Hourglass in a ring, `dead 2:10` | Respawn time not known. It counts up from the death | a dead enemy |
| White square in a ring, `kill at night` | Something new, always with its words. No words, no sign | as the list says |
| Clock face, `Respawn 0:25` | Respawns in 25 seconds | a dead enemy |
| Moon, sun or cloud, `Respawns at night, 12 min` | It can't respawn yet. Its night, day or weather begins in 12 minutes | a dead enemy |
| Flame, star, bolt, three lines | Weak to fire, ice, lightning, wind | South and North Horn |
| Green tick, for three seconds | This one just got finished | in the game |

## Rules

- At most two over one enemy, the order comes from the list. Two weaknesses of one enemy count as one.
- With "FATE and engagement enemies" off, the only signs over living enemies of FATEs, skirmishes and critical engagements are their known weaknesses. These follow the same settings and distance as for field enemies. If the weakness is unknown for this level, nothing shows. Enemies hidden by the coverage file stay hidden.
- Further away than 40 yalms a sign has no text, and a white square isn't there.
- Over a living enemy the signs stand at the middle of its body: halfway between the lowest and the highest point of what the game draws. That height is measured ten times in two seconds per model and size and then kept, so nothing bobs. Not measurable: half the height the game has for it, else 2.5 yalms. Middle outside the screen: no sign (`Core/BodyMiddle.cs`). The game's name and target arrow have no part in it.
- A dead enemy has one sign: its clock. It never covers the signs of a living one.
- On the map each place has its most important sign. Where nothing is missing there is nothing. Point at it for the rest.
- Every Knowledge level of a name is its own enemy. One Occult Libra is enough for all of one level, so the map has its question mark once, at the place nearest to you.
- A level nobody has cast on, of a name that showed a weakness on another level, says "probably": the element's icon with that word beside it, and the question mark's words name it. Two other levels that disagree give no "probably". A cast on this level replaces it.
- What isn't up now is smaller and paler, unless "Only what's up now" leaves it out.
- "Help us collect" off hides the pack helper too. Its own tick stays saved.
- "Show me what's known" off: no known time, no weakness, no forecast, in the game, on the map, in the list and in the helper for packs.
- The signs have no part in what is recorded or sent.

## The clock

The time comes from the list, else from the times built in (`Core/RespawnTable.cs`). When an enemy can be up comes from the list, else from the coverage file. Night is 18:00 to 6:00 Eorzea time, in South and North Horn 22:00 to 4:00. The weather is reckoned from the clock and the zone's table in the game's own sheets (`Core/HudClock.cs`).

- Its night or weather lasts until it respawns: a countdown.
- It is over by then: at once the time until the next one, no countdown.
- The next one has begun: `Respawn soon` for four minutes. The first ones came after 44 to 228 seconds.
- Time not known: it counts up for ten minutes at most, and only while you stayed within 100 yalms.
- It ends when the enemy stands there again, or a minute after `Respawn now`, and at once when its night or weather ends. Who killed it makes no difference.
- Enemies of FATEs have no clock.

## The list

`https://beta.xivforays.com/live/pack-<zone>.json`, beside the coverage files, for every build (`Core/PackFeed.cs`). Asked for on entering the zone and then about every minute, with the last file's tag. After a failure again after 15, 30, 60, 120 and 180 seconds; the last good list stays. Without a list no weakness and no kill is asked for. No key, name or position is in the request.

Two optional fields, which versions before 0.0.0.32 ignore:

- `"pollSeconds"`: the wait between two checks of this list and of the coverage file, 30 to 600. Missing or no number: 60.
- `"leash"`: where enemies of the zone give up, for "Reset line in fights" (`Core/LeashRules.cs`, fallback `Core/Tether.cs`):
  `{"v":1,"rules":[{"ids":[BNpc ids],"from":level,"to":level,"yalms":150,"close":105,"about":120},{"yalms":"none"}],"areas":[{"x1":0,"z1":0,"x2":1,"z2":1},{"x":0,"z":0,"r":40,"id":BNpc id}]}`.
  The first rule that fits an enemy counts (`ids`, `from` and `to` are optional; a level rule needs a known level). `yalms` is held to 20 to 300, `"none"` draws no line.
  An enemy no rule names, a missing block, another `v` or anything unreadable: the plugin's own table. `areas` (places with no line), when given, replaces the plugin's.

```json
{"format":1,"zone":"bozja","territoryId":920,"asOf":"2026-12-26T05:41:00Z",
 "kinds":{"drops":{"at":"alive","order":20,"add":"kill"},"night":{"at":"alive","order":40,"word":"kill at night"}},
 "enemies":[{"id":11837,"nameId":9545,"known":{"respawn":41,"when":{"hours":[18,6]}},"want":[{"kind":"drops","have":28,"need":300}]}],
 "places":[{"x":1,"y":2,"z":3,"kind":"night"}],"unlisted":[]}
```

- `known.when`: missing is not known, `{}` is any time. `hours` and `weather` (rows of the game's Weather sheet, any of them): both must hold.
- `known.weak`: `[]` means Occult Libra was cast and it has none.
- A kind this version doesn't know is a white square with its `word`: 1 to 16 letters, digits, spaces and `/ : + -`.
- `"add":"kill"`: your own and your party's kills after `asOf` are added at once. The next list has them, so none counts twice.
- A number older than 24 hours is left out. The sign stays.
- Limits: 256 KB, 1,000 enemies, 16 kinds, 4 wants for each enemy, 500 places, respawn 1 to 7200 seconds, order 0 to 999, 8 weathers.
- One broken entry: the whole file is refused and the last good one stays. An enemy that is left out would look finished.
- No number is shown in the Occult Crescent, whatever the list says.
- The maintainer's own build can read `pack-test-<zone>.json`, else `pack-<zone>.json`, from `%LOCALAPPDATA%\XivForays\drop-rolls` instead: "Use the lists on this PC", off.

## Every setting, and where it is

Saved names never change, so an older version finds its settings as they were.

| Saved as | Was | Is now |
|---|---|---|
| `CanCrowdsourceData` | General: Crowdsource data | General: Share what I see |
| `RecordEureka` | General: Eureka | Recording: Eureka |
| `RecordBozja` | General: Bozja | Recording: Bozja |
| `RecordOccultCrescent` | General: Occult Crescent | Recording: Occult Crescent |
| `RecordLockboxesInKugane` | General: Record lockbox openings in Kugane | Recording, the same |
| `RecordQuestNpcsOutsideEureka` | General: Record quest activity outside Eureka | Recording, the same |
| `CapturePass` | Advanced: Capture pass | Recording, the same |
| `HudCollect` | new | General: Help us collect |
| `HudPlaces` | new | General: Spawns we don't know |
| `OverlayDropRolls` | General: Show kills needed for drops | General: More kills for drop statistics |
| `OverlayWeaknessMissing` | General: Sign for missing weakness | General: Weakness not known |
| `HudAskRespawn` | part of Show respawn countdown | General: Respawn time not known |
| `HudAskedNew` | new | General: Anything new we ask for |
| `HudKnown` | new | General: Show me what's known |
| `OverlayRespawn` | General: Show respawn countdown | General: Respawn timer |
| `OverlayWeaknessKnown` | General: Show known weakness | General: Weakness |
| `OverlayResetTether` | General: Reset line in fights | General, the same, under Show me what's known; in the published build its own box, off until ticked |
| `FullLogNotes` | new | Debug, under Details: Full notes in the log |
| `OverlayGameEnabled` | General: Enable Collector Game Overlay | General: In the game |
| `OverlayMapEnabled` | General: Enable Collector Map Overlay | General: On the map |
| `OverlayWindowEnabled` | General: Enable Collector Window | General: In a list |
| `OverlayMapSpawnsNow` | General: Only show what's up now | General: Only what's up now |
| `OverlayWorldSpawnsNow` | General: Only show what's up now | General: Only what's up now |
| `OverlayListSpawnsNow` | General: Only show what's up now | General: Only what's up now |
| `OverlayPackWatch` | General: Pack watch helper | General: Where to stand to see a pack respawn |
| `OverlayEnemyMarkers` | General: Show what to do at each enemy | Advanced: Signs at living enemies in the game |
| `OverlayEventEnemies` | General: FATE and engagement enemies | Advanced, the same |
| `OverlayPointer` | General: Point to the picked row | Advanced, the same |
| `OverlayMapToConfirm` | General: To confirm | Advanced, the same |
| `OverlayMapWalkPast` | General: Walk-past only | Advanced, the same |
| `OverlayMapNeverSeen` | General: Never seen | Advanced, the same |
| `OverlayMapConfirmed` | General: Confirmed | Advanced: Finished places too |
| `OverlayMapPendingOnly` | General: Pending respawn only | Advanced: Only places with a clock |
| `OverlayHideInCombat` | Advanced: Hide while in combat | Advanced, the same |
| `OverlayDisplayYalms` | Advanced: Display distance | Advanced, the same |
| `OverlayMarkerScale` | Advanced: Marker scale | Advanced: Marker size on the map |
| `HudSignScale` | new | General: Sign size in the game (Small, Medium, Large). Starts between Small and Medium. Under Weakness: a key with the game's six element icons |
| `OverlayOpacity` | Advanced: Marker opacity | Advanced, the same |
| `OverlayMaxMarkers` | Advanced: Max markers | Advanced, the same |
| `OverlayListRows` | Advanced: List rows | Advanced, the same |
| `OverlayMapMaxMarkers` | Advanced: Max map markers | Advanced, the same |
| `OverlayPackRadius` | Advanced: Pack watch: keep within | Advanced: Keep within |
| `OverlayPackRings` | Advanced: Pack watch: ring at each spawn point | Advanced: Ring at each spawn point |
| `HudTestList` | new | Advanced: Use the lists on this PC. Not in a published build |
| `OverlayShowConfirmed` | Advanced: Show confirmed enemies too | Gone: what is finished has no sign. The saved value stays |
| `ShowChecklist` | new | General: Show the Eureka checklist. On by default |

Without a box, before and now: `ChecklistCounts`, `WeaknessSeen`, `WeaknessSeenByEnemy`, `WeaknessNameOfEnemy`, `BozjaOptOuts`, `RecordingVersion`, `LegacyEnemySnapshots`, `Characters` (which number each of your characters has, docs/CAPTURE_SPEC.md revision 95), `Version`, `OverlaySettingsVersion`, `HudSettingsVersion`, `OverlayRings`. Read only from very old profiles: `OverlayEnabled`, `OverlayNearbyList`, `OverlayRange`, `OverlayLocalConfirm`, `OverlayMap`, `OverlayConditions`, `OverlayHidden`, `OverlayEmptyPoints`. `SystemConfiguration` is on the System page as before.

Not about signs, in the live tracker's own window ([LIVE_TRACKER.md](LIVE_TRACKER.md)): `LiveTrackerService`, `LiveTrackerSite`.

The first start with this version: "Show me what's known" is on where the respawn countdown, the known weakness or the reset line was ticked, off in a published build. "Respawn time not known" takes over the countdown's tick. Everything else stays as it was.

## Which map signs are shown

More signs than **Max map markers**: the ones nearest to you. A shown sign stays until another is 15 yalms nearer.
