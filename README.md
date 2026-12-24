# XivMate Foray Data Gathering

An opt-in, passive Dalamud plugin that contributes world observations from Eureka, Bozjan Southern Front, Zadnor, Delubrum Reginae and the Occult Crescent to the XivForays bestiary project. After install and opt-in it needs no clicks.


## Install in Dalamud

1. With XIVLauncher and Dalamud running, open `/xlsettings` and select **Experimental**.
2. Under **Custom Plugin Repositories**, add [the Friends repository URL](https://github.com/XivMate/XivForays.Plugin/releases/latest/download/repo.json) by pasting this address, then save:

   ```text
   https://github.com/XivMate/XivForays.Plugin/releases/latest/download/repo.json
   ```

3. Open `/xlplugins`, find **XivMate Foray Data Gathering** and choose **Install**. Version 0.0.0.28 needs a Dalamud build that supports API 15.
4. Get your own API key from the maintainer. Enter it in the first-run window or under **System** in `/xivforays config`. Keep the default API URL `https://web.xivforays.com/api/forays/`. Enable **Crowdsource data** in **General** when you want to contribute.

To update, open `/xlplugins` and install the available update. Keep the same repository URL; the older `XivMate/XivForays` address still works too. If you previously loaded a developer copy or used an older repository entry for this plugin, remove that entry before installing from the Friends feed.

The map overlay can be off after an update: see [Collector overlay](#collector-overlay). [Custom repository documentation](https://dalamud.dev/plugin-publishing/custom-repositories/)

## Privacy: exactly what is sent

Sharing is off on a fresh install. The main recording areas are Eureka Anemos, Pagos, Pyros and Hydatos including the Baldesion Arsenal, Bozjan Southern Front including Castrum Lacus Litore, Zadnor including the Dalriada, Delubrum Reginae (not Savage), and the Occult Crescent South and North Horn including the Forked Tower. The three foray options under **Record in** start on. With Bozja ticked, forgotten fragment appraisals are recorded in Gangos too, and nothing else there. Kugane lockboxes and quest activity in Kugane and Rhalgr's Reach each require their own opt-in. The plugin sends the following while **Crowdsource data** is on and the relevant option is enabled.

| What | Fields |
| --- | --- |
| Every record | record kind, UTC time, a random visit ID (new on every zone entry), zone and map ID, and weather ID on applicable records. In Eureka your current/effective elemental level and sync flag, in the Occult Crescent your current/effective Knowledge Level |
| Coverage heartbeat (every 30 s) | your own position (x, y, z), the game version and, when known, numeric flags for missing loot and defeat lines. No name, job, world or character ID |
| Enemy poses | settled position, rotation, scale, model, skeleton, animation and raw state flags of enemies near you; form changes; the moment an enemy starts fighting (angles, distance, your movement/casting state). Other players appear only as a category (self, party, other player, pet, NPC) |
| Your foray context (on change, at most every 5 s, and every 60 s) | job and level, elemental/knowledge level, magia board, chain timer, dead/mounted/in combat, a short allow-list of foray buffs, your own current world (server), and your party's size plus each member's job, level, role and foray level (Eureka elemental level, synced level and sync flag; Bozja resistance rank; Occult knowledge level and synced level). No names, IDs or other players' worlds |
| Enemies near you | game NPC ID, a random per-enemy track ID, position, levels, element, mutated/adapted, in-combat, model ID and scale; when they appear, die in view, leave view, change, move 15+ yalms, and every 30 s. The legacy snapshot with the enemy's game-defined name is off by default since 0.0.0.13 |
| FATEs | FATE ID, game-defined FATE name (legacy route), centre, radius, start time, progress, state |
| Critical engagements (Bozja, Zadnor, Occult Crescent) | encounter ID, state, progress, start time, seconds left, marker position and radius |
| Mettle rewards in the Bozjan Southern Front and Zadnor | the mettle amount of a skirmish or critical engagement reward, and whether you had the High Morale buff on those and on FATE rewards |
| Quest item drops in the Bozjan Southern Front and Zadnor | With Bozja recording on, your pickups (including key items) and your own and party kills include only the IDs of your open Resistance weapon quests. Quest steps stay on your PC. Item pickups can link to an enemy you or a party member killed, or to one ending critical engagement. Uncertain sources stay unknown. |
| Eurekan kettle light (Pagos, Pyros) | the game's message number for each light notice (grade, full, forge), the kettle value before and after when readable, the kill or FATE it followed (monster id, level, mutated/adapted, your chain, own or party kill as a category), your party size. Numbers only; the message text is not read |
| What the game says, as it comes | your own reward messages, FATE messages, steps of the zone or duty, coffers near you being opened (never by whom), objects you use, and how often unknown messages came. Numbers only |
| Rewards you could not take, and message order | the message number and item when your bag is full, a unique item is already yours or a purse is full; stock and limit when a payment fills a purse; numbers for the order of the game messages around a reward, and the number, type and arrival time of each reward message. Numbers only |
| FATE rewards | FATE ID and level, your rank (gold, silver, bronze), the rewards the reward window lists, received and missing items outside the Southern Front and Zadnor, whether you stood in the FATE circle, your job and level, your elemental level, your party size. Numbers only; no FATE name or chat text |
| Coffers, bunnies, pots, carrots | game object ID, kind, grade when known, position |
| Your own loot, EXP chain and defeat notices, and your party's defeat notices (any client language) | item ID and quantity, chain number, the monster when identified (game ids), the killer category, and possible sources for drops and chain credit. The plugin keeps only numbers from these notices |
| Defeat and pickup context | your position, your party size including you (1 solo) and how many other members are visible within 30 yalms. Enemy death packets have separate records with timing, killer category, enemy type and distance when known. The number of the game server your zone runs on is included, to tell instances apart. |
| Field work capture | your elemental EXP messages as numbers (amount, bonus, EXP and level before and after, the kill before it), your deaths (KO and revive time, raise seen, EXP and level before and after), when your EXP chain ends and why, other players' kills near you as a category only (never who), the two numbers you type after `/xivforays mark` (the checklist buttons send the same kind of mark), Eureka and Bozja lockbox openings (which box and the items received), and forgotten fragment appraisals (fragment, result, kept or not, how many are left). Kugane lockboxes have their own setting, off by default. No names or text |
| Occult Crescent quest progress | which of a fixed set of Occult Crescent quests you have open, on your item pickups, FATE rewards and the end of your critical engagements. No other quest |
| Eureka quest activity | NPC interactions, NPC names and dialogue lines that the game's own files hold, your steps and changes in the four Eureka quests (this activity names no other quest), cutscene timing, and your position. Kugane and Rhalgr's Reach have a separate setting, **Record quest activity outside Eureka**, off by default. |

Every upload carries the plugin version and the API key you entered (to authenticate). The server stores the key with legacy enemy/FATE records and a SHA-256 of it with the newer records. The server also sees your IP address as part of normal web traffic.

**No player chat is sent; NPC speech is sent only when the game's own files hold the line.** Your own name is replaced in it. A line that is not in those files, for example because it holds another player's name, is recorded without its text. NPC speech is recorded only with Eureka quest activity, and in Kugane and Rhalgr's Reach if you tick that setting. You cannot type any text into a record.

In a party, one number for your party is sent too. It is the same for everyone in the party and new each day. Party members without the plugin are part of it. No names are sent.

**Never sent or logged:** player chat, character/content/account IDs, other players' positions, IDs of your party members (only their job, level, role and foray level), inventory (except how many are left of a fragment you have just appraised), retainers, screenshots, or files. The plugin reads NPC dialogue from the game's dialogue windows and NPC channels. It replaces the local character name with `<player>` in dialogue and keeps the text only when the game's own files hold the line, as described in [what we collect](docs/WHAT_WE_COLLECT.md). Local logs contain short status messages and exclude dialogue, request bodies and API keys.

Turn off **Crowdsource data** in `/xivforays config` under **General** to stop collecting and clear pending uploads (a request already in flight may still finish). See [what we collect](docs/WHAT_WE_COLLECT.md) for a plain summary and the [capture specification](docs/CAPTURE_SPEC.md) for field names and limits.

## Collector overlay

Open `/xivforays config` and choose **General**. On a new install the game and map overlays are on, the
collector window is off and sharing is off. Choose any combination of the three switches.

- **Enable Collector Game Overlay** marks enemies and empty spawn points.
  **Show what each enemy still needs (spawn point or drop data)** controls the markers.
  **Show respawn countdown** adds a clock after a death. **Pack watch helper** shows where to stand to watch
  several respawns together. It follows your kills and your party's kills by default. The best spot disappears
  when the last point clears, even without a spawn map.
- **Enable Collector Map Overlay** adds points to your current area map. Choose which types to see or select
  **Pending respawn only**. Hover a point for details.
  With coverage in the Southern Front or Zadnor, hover a camp to see what enemies need or zoom in to see individual points and areas.
- **Enable Collector Window** lists nearby points, spawn conditions and how close you are to being ready to
  watch a spawn. Pick a row to get directions with the game overlay on. **Close window** leaves both overlays
  alone. Turn the window on again in General to reopen it.

**FATE and engagement enemies** is off by default and counts for all three displays: enemies that only come with a FATE,
a skirmish or a critical engagement are left out, live ones too. A point you picked stays. They are recorded either way.
In Eureka the spawn map alone decides, so notorious monsters stay.

**Only show what's up now**, at the top of **Collector overlay**, counts for the map, the game and the window. On: only what
can be there right now, by day or night, the weather and the FATEs that are up. Off: everything, and what isn't up now is
fainter. Places where the time or weather isn't known yet always show. If you had set the three displays apart before,
they stay that way until you press it. **Confirmed locally** appears automatically when you
watch a qualifying spawn. A clock reaching zero does not confirm a spawn. The window says **uploading**
until the server accepts the records for the local confirmations, then **uploaded**. In Eureka, the spawn
shows as **Confirmed** after the next coverage update. In Bozja, Zadnor and the Occult Crescent the spawn map is
updated separately, so a confirmation there can stay local for the visit.

The four Eureka fields, the Bozjan Southern Front, Zadnor, South Horn and North Horn have spawn maps. While a map is downloading, unavailable or empty, an active scan
still shows nearby enemies and respawn clocks. The usual Eureka labels return when coverage loads.
Every place says one thing to do, on the map, in the game and in the window, in the same words as the site:
**Nothing to do here, we know this place.** (teal check), **Kill it once and stay until it comes back.** (amber diamond, or a
lavender question mark over a live enemy we have no place for yet) or **Walk by and look if it stands here.** (circle or question
mark). Behind it stands when the enemy is up, where we know it: **Only at night.** or **Only in rain.** In the game
there is no label where there is nothing to do, unless **Show confirmed enemies too** is on in Advanced. Without a catalogue, window rows show observations only and cannot be picked.
In the Bozjan Southern Front, Zadnor and the Occult Crescent a dead enemy says when it returns, for example **back in 1:40**, also at
a place that is not known yet. **About** in front of the time means: measured on others of its kind in that zone. Outside its night or
weather it says **Only at night.** or **Only in rain.** Where nobody has measured it, it says how long ago it died: **died 2:15 ago**. In every supported field without a catalogue, the area map shows nearby enemies and the places
where you saw enemies die. **Pending respawn only** hides live enemies. The status boxes apply to catalogue rows.
There are no empty points to show until a spawn map is available. The helper skips Castrum Lacus Litore,
the Dalriada, Delubrum Reginae, the Baldesion Arsenal and the Forked Tower.

In South Horn and North Horn, a spawn map that could not be checked lately is hidden. Until the next check works, only what
your own plugin sees is shown.

**To see all known spawn places on the area map:** tick **Enable Collector Map Overlay** and **Confirmed**, and untick
**Only show what's up now**. **Confirmed** starts off and **Only show what's up now** starts on, because the overlay is made to show
what still needs watching.

Live markers, timers and local confirmations use the existing recording scan. They need **Crowdsource data**
and the matching **Record in** area. Choosing a display never turns on sharing. The overlay only draws on your
screen. It cannot move you, target enemies or change the game.

With any display on, the plugin checks for a public spawn map for your current supported field when you enter it,
after 45 and 90 seconds, and then every three minutes. It keeps the last good copy for offline use. The download is anonymous and includes no API key,
character, world or position. Switch off all three displays to stop downloads, drawing and extra scan work.
Your recording choices stay the same.

**Advanced** has display distance, marker size and opacity, marker and row limits, confirmed Eureka enemies,
Pack watch distance, **Count kills from**, **Pack watch: ring at each spawn point** and **Hide while in combat**.
For Pack watch, choose **Me and my party** or **Everyone nearby**. The second option includes other players' kills
and deaths with an unknown killer at mapped points that still need a spawn check. Confirmed points never move the best spot.
Advanced also has **Capture pass**.

**Upgrading** keeps the displays your old settings used, including the window if it showed map or timer
information. If you never used the old overlay, all three displays stay off after the update: tick
**Enable Collector Map Overlay** to see the spawn places. The old **Hide overlay** setting is cleared once, so previously hidden displays can reappear.
If you had the master switch off, all three stay off. Your combat setting still applies.
Overlay settings version 3 switches off the single-point watch and photo rings once and hides their
checkbox. Your Pack watch distance and separate ring setting carry over. **Count kills from** starts at **Me and my party**.

**Debug** opens with a **Summary** of the zone, recording status, last upload, records and last error.
In Bozja it also counts numeric pickup notices for clusters, fragments and other items. Counts are for this
plugin session. **Details** holds the previous controls and diagnostics. Light gains appear only in Eureka.

If nothing appears, check the **World** and **Map** counts and reasons in the collector window or in
**Advanced**, then see the [overlay checklist](docs/COLLECTOR_OVERLAY_TEST.md).

## Documentation index

| Document | Read when |
|---|---|
| [docs/WHAT_WE_COLLECT.md](docs/WHAT_WE_COLLECT.md) | You want the full list of what the plugin records and sends. |
| [docs/DATA_DICTIONARY.md](docs/DATA_DICTIONARY.md) | You use the records: each kind, its fields, since when, known faults, and what it is good for. |
| [docs/WHERE_IT_RUNS.md](docs/WHERE_IT_RUNS.md) | You want to know where the plugin is on and where it is off. |
| [docs/CAPTURE_SPEC.md](docs/CAPTURE_SPEC.md) | You need the exact capture rules and record formats. |
| [docs/CAPTURE_DESIGN.md](docs/CAPTURE_DESIGN.md) | You want the reasoning behind how capture is structured. |
| [docs/INSTANCE_MATCHING.md](docs/INSTANCE_MATCHING.md) | You are working on how observations are matched to an instance. |
| [docs/COLLECTOR_OVERLAY_TEST.md](docs/COLLECTOR_OVERLAY_TEST.md) | You are testing the collector overlay in game. |
| [docs/RELEASE_CHECKLIST.md](docs/RELEASE_CHECKLIST.md) | You are publishing a release. |

When behaviour, capture rules or what is sent changes, update the matching document in the same change.

## Build and release

**Server:** the web ingest at `web.xivforays.com` must accept `/observations`. If it returns 404 the plugin drops those batches and logs one warning saying so.

Use .NET 10, stable Dalamud API 15 references and the `XivForays.Plugin.sln` solution.

```powershell
dotnet build XivForays.Plugin.sln -c Release -p:Platform=x64 -p:RestoreLockedMode=true
dotnet test XivForays.Plugin.sln -c Release -p:Platform=x64 --no-build --no-restore
```

The Friends workflow builds on a `friends-v<assembly version>` tag. It publishes the DalamudPackager ZIP and a generated `repo.json` as assets, then makes that release current. The stable URL follows the latest release, while install and update links in the listing point at the exact tagged ZIP. The workflow uses GitHub's built-in token with release write access. There is no additional Actions secret for the plugin build. See the [release checklist](docs/RELEASE_CHECKLIST.md) for the publishing steps.

[AGPL-3.0-or-later](LICENSE.md)
