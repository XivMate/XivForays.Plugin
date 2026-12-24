# Collector overlay in-game checklist

These are manual checks for the release candidate. Pure-logic tests cannot establish that the game draws
the window, reads the area map correctly or projects a marker to the right place.

## 0. Settings and upgrades

Open `/xivforays config` and check that **General** appears before **Advanced**. Hover a collector checkbox
on each tab. Check that the help appears and disappears when you move away. Return to **General**.
Use an ordinary Anemos or Pagos camp with several needed points.
The section numbers below refer to checks, not numbered options.

Drag an Advanced slider and check the live display. Release it and check the value survives a reload.
Repeat while leaving the tab or closing settings during a drag. Checkboxes should still save immediately.

1. On a fresh install, **Enable Collector Game Overlay** and **Enable Collector Map Overlay** start on.
   **Enable Collector Window** and sharing start off. Check that the three **Record in** choices are on,
   with Kugane lockboxes and outside-Eureka quest activity off. Changing displays must never change recording.
2. Turn off all three displays. Expect no drawing, public downloads or extra scan work. Enable each by itself.
   Game draws only in the scene. Map draws only on the current area map. Window shows nearby points, range,
   readiness, spawn conditions and status. Any one starts the feed on a supported field.
3. Enable all three. **Close window** must turn off just the window and stay closed through reload.
   Check the map and game markers remain. Reopen the window in General. Collapse and expand it and repeat
   while toggling Pack watch between updates. No pass should interrupt another.
4. For live checks use an opted-in recording client with **Crowdsource data** and the matching area on.
   Check that a paused scan leaves downloaded points available and the window explains the recording requirement.
   Confirmations are automatic whenever at least one display is on.
5. On upgrade from overlay settings version 0 or 1, an old master switch set to off leaves all displays off.
   Otherwise Game follows the former world features, including pointing to a nearby row and local flashes.
   Map follows the old map box. Window follows list, range, respawn, local feedback, pack or map panels.
   The two needs-data choices combine into one if either was on. The old **Hide overlay** is cleared once.
   With all old boxes ticked expect all three displays outside combat. Combat hiding, sliders and filters
   survive. This includes **Pending respawn only**, so turn it off to see points before a death.
   Only version 0 gets the earlier one-time repair that hides what is not up on the map. Change a switch and
   reload to check that version 3 keeps the choice.
6. Upgrade from version 2 with the single-point rings enabled. Verify that the three display choices,
   filters, Pack watch and its ring setting survive. In versions 0 to 2 the upgrade turns off the
   single-point rings once. Check that Advanced has no checkbox for them on upgrade or fresh install.

**Only show what's up now** is one switch at the top of **Collector overlay** for the map, the game and the window. It starts
on. A known unmet time, weather or FATE excludes a point. Off, such a point shows fainter. A profile where the three were set
apart shows the mixed mark and a line saying which is on; nothing changes until the switch is pressed, which turns on all three.
Unknown conditions and the picked point pass the filter. For checks 1 to 9 enable Game and Window together.

## Debug summary

- Open Debug on a fresh load. Expect **Summary** above a closed **Details**, with no tables visible.
  Check the zone name or **not a recorded zone**, **Recording: on** or a short reason for off,
  **Last upload: nothing sent yet**, record counts and **Errors: none**.
- Check sharing off, an unticked area, standby during loading and another copy recording. Check that the
  displayed reason changes when recording starts again.
- Compare **Records** with Details. Waiting includes batches in flight and retries. Dropped includes invalid
  records, whose count appears separately only when nonzero. Check local times on successful and failed
  uploads. A later success should leave the last error and its time visible. Expect no raw messages or stacks.
- In Bozja compare **Bozja drops counted** with the source totals under **Details** and **Technical details**.
  Count once per pickup, even for a stack. Check a cluster, a Forgotten Fragment and another item.
- Expand both headers. Check the existing controls and diagnostics. The light gains heading and table
  should appear in Anemos, Pagos, Pyros and Hydatos only.

## If nothing draws

Read **World** and **Map** at the top of Window or in **Advanced**. Advanced shows them even with all
displays off. Both places share the same readings, refreshed at most twice a second.

- **World** reports zone support, player availability, label candidates sent for projection and labels drawn.
  Turn away from the camp. Candidates can remain while drawn falls to zero. Expect a reason such as
  **behind camera** or **off screen**. Rings, the pointer and Pack watch shapes do not count as labels.
- **Map** reports whether the pass found an open map, whether it matches the current field, prepared points
  and markers in view. The calibration cross does not count. Pan away from all points, switch to another
  map and close it. Check for **outside view**, **another map** and **closed** respectively.
- When a pass cannot run, check its reason first. A skipped pass reports no detections, even if the map
  is physically open. Disable each display in turn and check that its counts clear. Check combat hiding
  in Advanced. With all three off expect **displays off** and no scan or download work for the overlay.

1. Check the relevant switches in General. Open Window for status. Check that it is expanded and the game
   UI is visible. Leave GPose and cutscenes. In **Advanced**, check **Hide while in combat**.
2. Wait for the field to finish loading. Try Anemos or Pagos first. Outside a foray there is no window.
   In an unsupported foray or the Arsenal, only Window can show an unavailable message.
3. Check for a download, cached coverage, a missing catalogue or a paused scan. Public coverage needs no
   recording key. Live feedback needs an active recording scan in this area. If feedback stopped after an
   error, turn all three off, then re-enable the displays you want.
4. Check the display distance and the enemy marker box. Try a camp with unconfirmed points, turn off
   **Only show what's up now** and **Pending respawn only**, and check the map types. Open the current area map,
   centre on yourself and look for the magenta cross. An unreadable map should retry without a zone change.
5. Repeated draw errors should log the failing stage and exception type once, then at most one summary
   per 10 seconds with the suppressed count. Check that no exception message appears.

## Eureka with and without coverage

1. Enter Pagos (territory 763, map 467) from Anemos. With the correct field selected and the map centred,
   check that the cross and markers appear even if the map agent still reports the previous field.
   Repeat in Pyros and Anemos. Browsing another field must hide the layer. In Hydatos, check that entering
   the Arsenal clears it. A closed map must never stop game labels.
2. On a test profile without cached coverage, check a failed download and an empty catalogue. With an
   active Eureka recording scan, **Show what to do at each enemy** on and **Pending respawn only** off,
   expect **Kill it once and stay until it comes back.** or
   **Nothing to do here, we know this place.** as in the Bozja checks below. Check that the
   window reports the coverage problem and lists only observed nearby enemies, nearest first.
   There should be no invented empty points or global status. Pause recording and expect the live dots,
   rows and labels to clear. Repeat with only Game, only Map and only Window enabled.
3. With the scan active again, pull an ordinary enemy away from home and kill it. Check the countdown at
   home and the ring at the observed death spot on the map. Turn on **Pending respawn only** and check
   that the ring remains and live dots disappear. FATE enemies have no countdown or pending ring.
4. Let a populated catalogue load. Check that status labels and filters return without duplicate dots.
   A later failed download should keep the good cached points, including when recording is paused.

## Southern Front and Zadnor with coverage

Run these checks on the Southern Front field (920, map 606) and Zadnor field (975, map 665).

1. In a development build, use a valid `coverage-bozja.json` or `coverage-zadnor.json` in
   `%LOCALAPPDATA%\XivForays\dev-coverage`. Expect **Coverage: local dev file** in the collector window
   and no network request for that field. The preview must leave the public cache alone. A missing,
   invalid, oversized or wrong-zone file should allow the normal download. With the same file in place,
   a friends build must use the normal feed and never show the development line.
2. Open the field map with **Pending respawn only** off. At zoom 0.25 or lower, pan away from nearby
   enemies. Check for up to 60 visible camps nearest to you, within **Max map markers**. Points within
   60 y of a camp's first point share a marker at their average position. Check the count and the
   least complete status, in order of priority from Never seen (lavender question mark) to Walk-past
   only (hollow blue circle) to To confirm (filled amber diamond).
3. Look for the one thing to do beside the count where space allows. Hover even a crowded camp
   and check enemy names, levels when known and tasks, up to eight entries followed by **and N more**.
   Check a 64 y area is identified as an area. Its centre must never get a world marker or pointer.
   A Never seen enemy without a position belongs only in the window under **Never seen without a location**.
4. Toggle each type and check that the centre, count and task reflect only the remaining points.
   **Confirmed** starts off. Turn it on and look for faint teal checks with
   **Nothing to do here, we know this place.** on hover.
   **Only show what's up now** keeps rows without conditions. Zoom above 0.25 and check that camps split into
   single markers, including hollow area circles. Zoom out to restore camps. Repeat in Eureka and check
   that its individual markers stay at every zoom.
5. Check that nearby live enemies, pending rings, the picked point and Pack watch stay separate from
   camps. Verify matched live labels against the catalogue and check that unlisted enemies and their
   death spots remain visible. Try **Pending respawn only**. Confirm that the field overlay clears
   in Castrum and the Dalriada.

## Southern Front and Zadnor without a catalogue

- Use the Southern Front field (920, map 606) or Zadnor field (975, map 665). The public file names are
  `coverage-bozja.json` and `coverage-zadnor.json`. A missing file (404) should produce no error and no
  rapid retries. Expect another check after 180 to 195 seconds. A good cached copy remains usable.
- With no copy, Window shows **Bozja: live markers only (no spawn catalogue yet)**. Close Window and check
  that the message disappears while game markers continue. The window lists observed enemies only.
  Check the nearest rows respect the list limit and cannot be picked as catalogue points.
- With Bozja recording active, look for lavender question marks with names and levels where known and
  **Kill it once and stay until it comes back.** Expect the same words in map tooltips and window rows.
  Check a tight group and a moving enemy. Separate enemies keep separate markers up to the chosen cap.
  Check the display distance. Turn the camera away and check that off-screen enemies leave room for visible ones.
- Open the field map with **Pending respawn only** off. Check the magenta cross and the nearby markers.
  Hover a dot, move and zoom the map and check the image edges as in section 9. Repeat with only Map enabled.
  The catalogue status boxes and spawn conditions do not classify live observations.
- Pull an enemy away from home and kill it. Check the ring at the observed death spot on the map. The
  world clock uses the known home, falling back to the death spot. Both clock and hover text say
  **back in 0:35**, or **died 2:15 ago** for an enemy without a known time. With **Pending respawn only** on, expect death spots alone.
  Watch a qualifying respawn. Check the clock and ring clear, one **Confirmed locally** flash appears
  and then the label in the game goes. The tooltip and row say **Nothing to do here, we know this place.** With
  **Show confirmed enemies too** on, a teal check with those words stays in the game. Repeat with enemy markers off. Only the flash
  should appear in the world. Check that unrelated enemies keep their own labels.
- With a populated Bozja catalogue, check an occupied To confirm point uses an amber diamond and
  **Kill it once and stay until it comes back.** A live Confirmed point has no label in the game;
  **Show confirmed enemies too** brings back **Nothing to do here, we know this place.** Enable the Confirmed map filter to check its tooltip.
- With live recording paused and no catalogue, check that the counts clear and **scan paused** appears.
  Check an empty catalogue behaves like a missing one. Repeat the Eureka checks with catalogue rows.
- Check that entering Castrum (616), the Dalriada (673 to 675), Delubrum (936 or 937) or the Arsenal
  (520 to 527) clears field markers. No catalogue download runs there. Check that returning to the field
  starts with a clean visit.

## Occult Crescent

1. Enable the collector on South Horn (territory 1252, map 967) and North Horn (territory 1346, map 1135).
   Check that it requests `coverage-southhorn.json` or `coverage-northhorn.json`. A development build can use a
   valid local file as in the Southern Front checks. Other map layers remain unsupported.
   While the server has no file, expect live markers only, no error text and one request on entering, after 45 and
   90 seconds, and then about every three minutes.
2. Check that **Seen in ACT** areas appear as 64 y areas in camp tooltips and hollow circles when
   zoomed in. Their centres must never get a pointer or world marker. Live enemies remain visible.
3. Check a missing or empty catalogue, a failed refresh and a cached file awaiting validation.
   Expect live records from the current session only. Also check this fallback when more than
   195 seconds have passed since the last successful check. A valid download or a 304 validating
   the cached file should restore the catalogue without clearing live tracks.

## 1. Nearby needed list and the pointer

What to do: enable **Collector Window** (its sub-option **Point to the picked row** is on
by default). Stand in a camp, then walk 100 y or so in one direction. Click a row, turn the camera away from that
point, then walk to it. By day near night-only enemies (or a sprite spot outside its weather), untick and tick
**Only show what's up now**.

What you should see:

- A "Collector overlay" window, first time at the left of the screen about 480 x 340. Move and resize it: after a
  plugin reload or a game restart it opens where you left it.
- A **Close window** button and "Coverage checked just now, data through 2026-11-13T15:00:00Z" (first time:
  "Coverage: downloading..." for a moment).
- The list has fixed columns (name, status, distance, condition) and always the same number of rows (List rows
  option, 5 to 10; blank rows when fewer points are needed). Nothing in the window jumps or changes width as rows
  update or a timer comes and goes.
- Each row: enemy name, the one thing to do in its colour (To confirm amber, Walk-past sky blue, Never seen lavender), a
  qualifier such as (FATE), "(height uncertain)" on points whose height is not trusted, and the distance with a world
  compass direction ("42 y NE", north is up on the map). Confirmed points are not in the list.
- Clicking a row picks it: the row is highlighted and starts with ">", and the line under the list says "Picked: the
  game points to it". Clicking it again lets go (Unpin in section 3 does the same).
- **Only show what's up now** on: no rows for points whose condition is unmet now (night-only by day, sprites outside their
  weather, FATE-only points while the FATE is not up); "any time" and unknown conditions stay. Off: those rows come
  back greyed. A picked row stays in the list even when its condition goes unmet.
- For the picked point, in the game view: a cyan beacon (vertical line) over the spot with a small ring at its foot
  and "<name>  42 y" above it, and a dashed cyan guide on the ground from your feet to the spot.
- When the spot is off screen (behind you or beyond the screen edge): a cyan arrow at the screen edge pointing the way
  to turn, with "<name>  142 y NE". It moves round the edge as you turn the camera and disappears when the spot is on
  screen again.
- Unplug the network (or block the site) and wait 3 minutes: the line changes to "Coverage: offline / cached" and the
  list stays. Reload the plugin while offline: the list stays empty until the site can be reached (nothing is saved).

Fail if:

- The list shows Confirmed points, or points from another zone.
- With Only show what's up now on, a row whose condition is unmet now is listed (other than the picked one), or an "any time"
  row is missing.
- Directions are mirrored (a point to the north of you on the map shows S), or the edge arrow points away from the
  spot.
- The guide or beacon is drawn while no row is picked, or for a row other than the picked one.
- Lines are drawn across the whole screen when the spot is behind the camera.
- Without any coverage (first run, offline) enemies are called "Never seen". It must say "Global coverage
  unavailable".

## 2. Respawn countdown

What to do: tick **Show respawn countdown** under Game. Kill one ordinary enemy at a needed point and stay near it. Then kill a
night-only enemy (an Ashkin or another night enemy) at night, and a sprite in its weather. If you can, be there when
the night or the weather ends.

What you should see:

- In the window, at the bottom: "Your kill  <name>  ~50 s  12 y N", counting down in whole seconds. Party
  kills say "Party kill", deaths you only saw say "Observed death". Your kills are listed first.
- Ordinary enemies start at ~50 s, night-only enemies at ~146 s and weather-only enemies at ~191 s
  where those timers are available. No counts appear beside the timer.
- A clock marker with the same text at the respawn spot, never where the corpse fell if you pulled it. The spot is,
  in this order: the matched coverage row; else the enemy's home (where the game created it, read when it first
  appeared); only when neither exists, the death spot. A walk-past row or the death spot is approximate: the window
  row and the marker then say "approximate (walk-past spot)" or "approximate (death spot)" in amber.
- Pull an enemy about 40 y and kill it there: the clock and the distance in the window ("12 y N") point at its spawn,
  not at the corpse.
- When the enemy's condition is not met now, no countdown: "Back at night (ET 18:00, in ~12 min)" for a night enemy by
  day, "Needs Blizzard/Snow (next in ~40 min)" for a sprite out of its weather (the same forecast as the site).
- Night and weather enemies despawn within about 2 s of the change (ET 06:00, or the 8 ET hour weather change), and
  the respawn waits for the condition. When the condition comes back, the countdown starts again from that moment.
- In Hydatos a night-only enemy counts 146 s and a weather-only enemy 191 s, the same class values as the other zones
  (plugin records: Ashkin 146.0 s, n 123; sprites 190.6 s, n 170). An enemy that needs night and weather together still says
  "timer unknown (night and weather)".
- In the Southern Front and Zadnor: "back in 0:41" (night 1:41, weather 2:11, a star 30:10), in South Horn "back in 1:11" (night 2:11).
  "back in about 0:41" when only its kind is measured. By day "Only at night.", at zero "back any moment". "died 0:20 ago" stays for
  weather enemies of both Horns, night enemies of North Horn, enemies of events and any whose time of day or weather is not known.
- At zero the text reads **Awaiting spawn** in Eureka. It never says Confirmed. When the enemy respawns, its row disappears.
- A FATE enemy shows "FATE enemy: no timer" instead of a countdown.

Fail if:

- An Ashkin or a sprite shows "~50 s".
- A night enemy by day, or a sprite out of its weather, shows a countdown.
- The "in ~N min" is clearly off from the site's weather page for the same zone.
- The timer anchors on the corpse after a pull (without the "approximate (death spot)" note), or shows exact seconds
  without the "~".
- A timer turns into "Confirmed" or keeps counting after the enemy is back.
- An enemy that only walked out of view (did not die) gets a timer.

## 3. Range and readiness

What to do: open **Collector Window**. Use the point of your latest kill (or pin one in the list). Walk
inside 80 y of it, run around inside that radius, then walk out to 90 y and then beyond 100 y, and come back.

What you should see:

- Name and status of the selected point, then "62 / 80 y" (your 3D distance to the point; "(horizontal, height
  uncertain)" when the point's height is not trusted).
- A "5 s history" bar that fills over 5 seconds inside 80 y, then **Ready to watch**. While it fills: Watching.
  Moving around inside 80 y does not reset it.
- Beyond 80 y: **Move closer** (amber) and the bar empties.
- After going beyond 100 y while a death of that point is pending: "| Respawn-watch continuity lost". Coming back
  does not remove it for that death (the capture rule keeps the furthest distance), but a new clean spawn seen from
  within 80 y can still count.
- "Respawn ~N s" under it while that point's enemy is dead; "Photo still needed: get within 70 y" on points that still
  need a photo.

Fail if:

- Ready to watch shows while you are beyond 80 y, or after less than about 4.5 s inside.
- Continuity lost does not appear after you went beyond 100 y.

## 4. Confirmed locally

What to do: keep Game and Window on. Try the enemy marker box both ways.
Stay within 80 y of a needed point (To confirm, Walk-past or Never seen) for at least 5 s, kill its enemy, and stay
within 100 y until it respawns. Then do the same at another point but go beyond 100 y while waiting and come back
before it respawns, watching it appear from more than 80 y away.

What you should see:

- First point: within half a second of the respawn appearing, **one** teal **Confirmed locally** label over the
  spawn for about 3 seconds. With enemy markers on it is the enemy's own marker. Otherwise it is the flash. Never
  two labels over the same spawn.
- The window shows **1 confirmed locally, uploading**. A failed or unrelated upload must leave this in place.
  After the batch containing the confirmation succeeds, check **1 confirmed locally, uploaded. Shows as
  Confirmed after the next coverage update** in Eureka. Coverage updates run once a day. The point leaves
  the Eureka list and the count falls when the public catalogue confirms it.
  In either Bozja field check **1 confirmed locally, uploaded; no Bozja site
  map yet, so they stay Confirmed locally**. In South Horn and North Horn, while the server has no file, check
  **1 confirmed locally, uploaded; no spawn map for this field yet, so they stay Confirmed locally**. Check that a new confirmation returns the line to **uploading**.
  When confirmations span batches, wait for all of them. Leaving the visit clears the count.
- Without a layout id the label reads "Spawn watched locally; server match uncertain"; far from any known row it reads
  "Confirmed locally (new point)".
- Second point (you left 100 y and it appeared far away): **no** confirmation.

Fail if:

- "Confirmed" or "Confirmed locally" appears twice over one enemy, even for a moment right after it respawns.
- A respawn watched from beyond 100 y, or an enemy that was already there when you zoned in, shows Confirmed locally.
- The confirmation waits for the 3 minute refresh or for a photo.
- Switching off enemy markers silences the confirmation flash.

## 5. Status markers over visible enemies

What to do: tick **Show what to do at each enemy** under Game. Look at a camp with mixed statuses.
Then tick **Show confirmed enemies too** in Advanced. Pull an enemy away from its spawn.

What you should see:

- In Eureka with a catalogue, green circles with the one thing to do over enemies needing confirmation. Confirmed enemies get a teal check
  when enabled in Advanced.
  Enemies the overlay cannot tie to a row say why: "FATE enemy: no fixed point" (FATE enemies without a layout id),
  "Not on our map yet: watch a respawn" (a spawn point the map does not have yet), "Not on our map yet" (a new spot
  of a known layout), "Confirmed locally (new point)" (its spawn was watched: the next refresh adds it),
  "Unmatched: point in use" (two of one layout up at once), "Unmatched: other form", "Unmatched: no layout id", or
  "Ambiguous" when two rows tie. The respawn panel of an unmatched kill shows the same reason.
- A pulled enemy keeps its marker and status while it walks away.
- Markers only within the display distance (default 100 y) and at most 64 in total.
- **Only show what's up now** on: no marker over an enemy tied to a point whose condition is known to be unmet now
  (the picked point and the 3 s Confirmed locally flash still show). Unmatched enemies keep their marker.

Fail if:

- An enemy is labelled with the status of a different spot (several spots of one layout recoloured together).
- In Eureka with a catalogue, Show confirmed off still marks Confirmed enemies (other than the 3 s flash after a local confirmation).
- Markers flicker or jump as the camera turns. (Moving enemies are followed in small steps, twice a second; that is
  expected.)

## 6. Markers on empty needed points

What to do: leave the same enemy marker box ticked. Clear a camp and look at the empty spawn points.

What you should see:

- A marker with the one thing to do on needed points that have no live enemy bound to them. Walk-past (approximate)
  points are hollow circles.
- Points with an uncertain height get no marker (they stay in the list with ", height uncertain"). Nothing is drawn
  far under the ground.
- When the enemy respawns, the empty marker goes and the enemy marker takes its place.
- **Only show what's up now** on: no empty marker on points whose condition is unmet now (night-only by day, sprites
  outside their weather, FATE-only outside their FATE); the picked point keeps its marker. Off: they come back faded.

Fail if:

- A marker sits deep underground or high in the air.
- An occupied point also shows an empty marker at the same time.
- With Only show what's up now on, an empty marker shows on a point whose condition is unmet now (other than the picked one).

## 7. Pack watch

1. Tick **Pack watch helper** in General. In Advanced check that **Count kills from** starts at **Me and my party**
   on a new install and on upgrade. Keep within defaults to 60 y and allows 50 to 80 y.
2. Kill 4 or 5 enemies at needed points, including a party kill. Walk away and follow the advice until all have
   respawned. Check that another player's kill and a death with no known killer leave the best spot alone.
3. Choose **Everyone nearby** and reopen settings to check the choice sticks. Other players' linked kills now
   count. Deaths with no known killer count only at matched points that still need a spawn check. Switch back
   during a pack and check that only your own and party kills remain.
4. In both modes, kill at a Confirmed point and at a point your own plugin just confirmed.
   Neither moves the best spot. Only own and party kills can count as already done.
5. In the Southern Front without a spawn map, kill Earth Sprites and watch them return. Repeat in Zadnor or
   Eureka without coverage. Each new sighting of the same enemy type within 1.5 y horizontally of a waiting
   anchor clears one point. A different enemy type, a more distant spawn or an enemy already alive beside it
   leaves it waiting. Check that the last respawn clears the area and cross on the ground and map on the same
   update as the window count, without waiting for an upload. The next own or party kill starts a fresh pack.
6. Try a pack with points more than 2 x 60 y apart and a night-only or weather enemy near a condition change.

What you should see:

- ONE area on the ground: an outline with a faint fill, the area you can walk in and still be within the radius of
  every respawn spot still waiting (where all their circles overlap). Amber while you are outside it, green inside.
  It shrinks or grows as points respawn or drop out. No ring per enemy by default.
- The area is built from where the enemies will respawn, not where you killed them: pull a pack 30 to 40 y and kill
  it there, and the area stays round the spawn points. The spot of each enemy is the same as the section 2 clock: the
  matched coverage row, else the enemy's home, else (no row and no home) the death spot. Your or party kills with no
  matched row join the pack too, anchored at their home when known.
- A "Best spot" cross in the area (the centre of the smallest circle round the waiting points).
- In range means the chosen distance less 9 yalms, because some enemies come back up to 9 yalms beside their last spot.
  Such an enemy still takes its circle away as soon as it is up.
- The fill is drawn ahead of you when you stand inside the area too (a part behind the camera is left out, never
  stretched across the screen).
- **Ring at each spawn point** (off by default, in Advanced): also a small ring at each waiting spot, green and thick
  while you are in range, yellow and thin while you are too far, changing within half a second as you walk. It is drawn
  with a filled centre dot for a row or home spot, hollow (no dot) when approximate (a walk-past row or the death spot).
  Without the rings, the second line still says "1 approximate (death spot)".
- One status line, in the window and at the top of the screen:
  - "Pack watch: in range of 4/5, move 12 y NE" while you are outside the area (walk that far towards the best spot);
  - "In range of all 5, waiting: next in ~0:20" inside it (the soonest estimated respawn of the waiting points, from the
    same estimates as section 2);
  - "All good: 5 of 5 respawned, 5 confirmed, 1 already done. Move on." when all five waiting points are back
    and confirmed. The respawn count can rise without a local confirmation. The spot still clears.
- A second line "1 missed: <name>" when a point respawned without a confirmation (usually because you were out of
  range). Then the "Move on." is left out. In the 3 seconds before, the line ends with "Checking."
- "the rest is too far above or below" when you stand at the best spot and only height keeps a point out of range.
- A point whose condition ends (a night enemy such as Ashkin when day comes, a weather enemy such as a sprite when the
  weather is over) leaves the pack at once, on the next update: the area grows to the remaining points and the second
  line names it once, "dropped: Ashkin (day)" ("dropped: Sprite (weather over)", "dropped: Ashkin x2 (day)" for two of
  the same). It is never counted as missed. A point also drops after 5 minutes: "dropped: <name> (5 min)". FATE
  enemies are not part of the pack.
- Too far apart (no spot covers all): the fewest stops that cover all, the one with the most points first, then the
  shortest way. The area of the first is drawn and the line says "Stop 1 of 2: 7 of 10", with ", move 12 y NE" while
  you are outside that area. The second stop is a fainter cross. While you wait at a stop it stays the first until its
  points are back.
- When the last point respawns, expires or loses its condition, the cross, area and optional rings all disappear.
  The next eligible kill after "All good" starts a new pack.
- Select a point. The blue 80 y watch and amber 70 y photo circles should be absent. Check the best-spot
  area and **Ring at each spawn point** independently.

Fail if:

- You stand inside the drawn area and the line does not say "In range of all" (or, with several stops, still says
  "move").
- More than one area is drawn, or a ring per enemy shows while **Ring at each spawn point** is off.
- A respawn you watched from inside the area counts as missed, or a dropped point (condition ended) counts as missed.
- A night or weather enemy stays in the pack (and in the area) for more than a second or two after its condition ends.
- The line says "All good" while the area is still drawn.
- The fill or outline is drawn across the whole screen, flickers in stripes, or shows seams between its pieces.
- The area sits round a corpse after a pull while that enemy has a coverage row or a home.

## 8. Spawn conditions

What to do: open **Collector Window**. Look at the list during a weather that some enemies need, at night and
during the day, and while a FATE is up.

What you should see:

- A fourth column with the condition text ("any time", "night", "weather Snow", "during its FATE (1346)").
- Rows greyed when the condition is known to be unmet now, with the reason: "Needs Snow", "Night only", "FATE
  inactive". Empty markers of such points are faded.
- Night is Eorzea 18:00 to 06:00, in South Horn and North Horn 22:00 to 04:00.
- Weather in Eureka and both Horns is the forecast, not what the sky shows: an event can lay its own weather over it.
- Unknown conditions are never greyed.

Fail if:

- A point is greyed while its weather, time or FATE is active.
- A point is greyed only because the condition text is unknown.

## 9. Show on the in-game map

How it works (approach): the points are drawn with ImGui over the game's own area map window, not added as game map
markers. Game markers (the map agent's marker list) are a short fixed list that the game rebuilds itself, which does
not fit 1,200 points per zone; drawing over the window keeps the plugin read-only (nothing in the game is
changed). Every frame the map image node's on-screen rectangle (window position, window resize and UI scale), the
map's zoom and pan are read fresh; the image node is only a window onto the 2048 pixel texture, so zoom and pan
decide which part of the texture it shows. The agent identifies the map. The Map sheet gives the size factor and
signed offsets for `(world + offset) * sizeFactor / 100 + 1024`. The map centre, zoom and pan place the texture.
The player arrow checks that placement and can correct a gap above 3 px and up to 40 px. Panning the arrow
out of sight should still leave the markers in place. Everything is clipped to the map image. Markers are culled to the map view,
the nearest to you are drawn first, at most **Max map markers** (400 by default, 50 to 1,500). The minimap is not
covered yet: it draws from a rotating render texture whose scale needs its own check in game, so it comes later.

What to do: enable **Collector Map Overlay**. Its status boxes start as To confirm, Walk-past only and Never seen
on, Confirmed off, and **Only show what's up now** on. Open the area map (default M) in Anemos or Pagos. Zoom in and out, drag the map, move and resize
the map window. Hover a few markers. Then try each status box, **Only show what's up now** off and on again (at night or in a weather some
enemies need, use the window to compare) and **Pending respawn only** (kill two or three enemies at needed points
first). Click a row in the list and look for it on the map. With Pack watch on, kill a pack.

What you should see:

- Small map markers by status, diamond To confirm, hollow circle Walk-past, circle with "?" Never
  seen, check mark Confirmed. With **Only show what's up now** off, points whose condition is unmet now are drawn faded; with it
  on (the default) they are hidden.
- A small magenta cross where the overlay's maths puts you. It sits on the game's own player arrow.
- The markers stay glued to their spots while you: resize the map window (small and large), zoom in and out (buttons,
  slider and mouse wheel), drag (pan) the map, and move the window. Nothing is drawn outside the map image, over the
  map's buttons or over the game view.
- The window line "Map: N markers in view (M match the filters), map check K px". K is how far the magenta cross is
  from the game's player arrow; a few pixels is fine. "(aligned)" after it means a small gap was shifted away. "map
  check: player arrow not in view" when you have panned away from yourself.
- "Map: showing another map ..." when you look at a different zone, a world or region map, or another map layer.
  Nothing is drawn there. The Barren Arena belongs to the Pagos field map. "Map: the map image is hidden." when the map is collapsed
  or faded out.
- Hover: a tooltip with the enemy name, its level on a line of its own (below), the one thing to do
  and behind it when ("Only at night.", "Only in rain."; nothing for any time or unknown), and for a pending respawn "Respawn ~32 s" (or "Back at night
  ...").
- Level: Occult Crescent "Knowledge level 45", Eureka "Elemental level 29", Bozja and Zadnor "Rank III" or "Star rank".
  It comes from the zone file, else from an enemy of that kind seen this session. "Knowledge level: missing, walk past it"
  only when the file carries levels and nobody has recorded this one. Event enemies without a level say nothing. "Lv 80"
  or "Lv 100" must never show, on the map, on a camp's tooltip, in the game or in the window.
- Persistent Pots, freed Happy Bunnies and Striking Dummies: no mark anywhere, also with **FATE and engagement enemies**
  ticked. Their records go on.
- **Only show what's up now**: night-only points vanish by day, weather points vanish outside their weather, FATE points while
  the FATE is not up; "any time" and unknown conditions stay.
- **Pending respawn only**: only the points of enemies that died recently and are waiting to respawn, each with a green
  ring; a point leaves as soon as its enemy is back. FATE enemies are not included.
- The picked row: a large cyan ring with a cross, shown even when its status box is off or the cap is reached.
- Pack watch: the same ONE area as on the ground (faint fill and outline, amber outside, green inside; that of the
  first stop when no spot covers all) and the best spot cross, with a fainter one for the second stop. No ring per enemy unless **Ring at each spawn
  point** is on.
- Closing the map removes everything at once and stops point preparation. Reopen it and check that markers
  return on the next 500 ms update. Check that the frame rate stays steady with the map open.

Fail if:

- The magenta cross is not on the player arrow, or markers are offset from where the enemies stand (say so with the
  "map check" number and the zoom level), or drift when you resize, zoom, drag or move the window.
- Markers are drawn outside the map image, over the map's buttons, or stay after the map closes.
- Anything is drawn on a sub-map or another zone's map.
- A filter hides a point it should keep (for example an "any time" point with Only show what's up now).
- The framerate drops noticeably with the map open.

Each time the map opens, `dalamud.log` gets one line starting "Collector overlay map view" with the map numbers, the
model used, the map check and the gap of every model. If the markers are offset, please send those lines (one with a
small window and one after resizing it larger).

## Advanced

- **Display distance**, **Marker scale**, **Marker opacity**, **Max markers**, **List rows**: each takes effect at
  once. Marker scale and opacity also apply to the map markers (section 9).
- **Hide while in combat**: window and markers vanish when you enter combat and return when it ends.
- Check the defaults of 100 y, scale 1.0, opacity 0.9, 64 markers, 10 rows and 400 map markers.
  Confirmed enemies, both ring options and combat hiding start off. Pack watch starts at 60 y with **Me and my party**.
- Check that **Capture pass** is available and starts off on new installs. The Debug control reflects
  the same Capture pass preference. There is no Bozja quest sharing selector.

## Report back

For each failed item: the section number, the zone, roughly where, and what you saw. A screenshot helps. Lines from
`dalamud.log` that start with "Collector overlay" are useful too.
