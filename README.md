# XivMate Foray Data Gathering

An opt-in, passive Dalamud plugin that contributes world observations from Eureka, Bozjan Southern Front, Zadnor, Delubrum Reginae and the Occult Crescent to the XivForays bestiary project. After install and opt-in it needs no clicks.


## Install in Dalamud

1. With XIVLauncher and Dalamud running, open `/xlsettings` and select **Experimental**.
2. Under **Custom Plugin Repositories**, add [the Friends repository URL](https://github.com/XivMate/XivForays/releases/latest/download/repo.json) by pasting this address, then save:

   ```text
   https://github.com/XivMate/XivForays/releases/latest/download/repo.json
   ```

3. Open `/xlplugins`, find **XivMate Foray Data Gathering** and choose **Install**. Use a Dalamud build that supports API 15 (version 0.0.0.18).
4. Get your own API key from the maintainer or the [Forays site](https://web.xivforays.com/). Enter it in the first-run window or under **System** in `/xivforays config`. Keep the default API URL `https://web.xivforays.com/api/forays/`. Enable **Crowdsource data** in **General** when you want to contribute.

To update, open `/xlplugins` and install the available update. Keep the same repository URL. If you previously loaded a developer copy or used an older repository entry for this plugin, remove that entry before installing from the Friends feed.

The URL becomes available once the maintainer publishes the first Friends release. Dalamud needs to be able to open it without signing in. [Custom repository documentation](https://dalamud.dev/plugin-publishing/custom-repositories/)

## Privacy: exactly what is sent

Sharing is off on a fresh install. The main recording areas are Eureka Anemos, Pagos, Pyros and Hydatos including the Baldesion Arsenal, Bozjan Southern Front including Castrum Lacus Litore, Zadnor including the Dalriada, Delubrum Reginae (normal and Savage), and the Occult Crescent South and North Horn including the Forked Tower. The three foray options under **Record in** start on. Kugane lockboxes and quest activity in Kugane and Rhalgr's Reach each require their own opt-in. The plugin sends the following while **Crowdsource data** is on and the relevant option is enabled.

| What | Fields |
| --- | --- |
| Every record | record kind, UTC time, a random visit ID (new on every zone entry), zone and map ID, and weather ID on applicable records. In Eureka your current/effective elemental level and sync flag, in the Occult Crescent your current/effective Knowledge Level |
| Coverage heartbeat (every 30 s) | your own position (x, y, z) and the game version. No name, job, world or character ID |
| Enemy poses | settled position, rotation, scale, model, skeleton, animation and raw state flags of enemies near you; form changes; the moment an enemy starts fighting (angles, distance, your movement/casting state). Other players appear only as a category (self, party, other player, pet, NPC) |
| Your foray context (on change, at most every 5 s, and every 60 s) | job and level, elemental/knowledge level, magia board, chain timer, dead/mounted/in combat, a short allow-list of foray buffs, your own current world (server), and your party's size plus each member's job, level, role and foray level (Eureka elemental level, synced level and sync flag; Bozja resistance rank; Occult knowledge level and synced level). No names, IDs or other players' worlds |
| Enemies near you | game NPC ID, a random per-enemy track ID, position, levels, element, mutated/adapted, in-combat, model ID and scale; when they appear, die in view, leave view, change, move 15+ yalms, and every 30 s. The legacy snapshot with the enemy's game-defined name is off by default since 0.0.0.13 |
| FATEs | FATE ID, game-defined FATE name (legacy route), centre, radius, start time, progress, state |
| Critical engagements (Bozja, Zadnor, Occult Crescent) | encounter ID, state, progress, start time, seconds left, marker position and radius |
| Quest item drops in the Bozjan Southern Front and Zadnor | With Bozja recording on, your pickups (including key items) and your own and party kills include quest numbers and steps. **Relic quests only** shares accepted Resistance weapon quests by default. Choose **Full journal** to share every accepted normal quest. These kills also include your current critical engagement when known. |
| Eurekan kettle light (Pagos, Pyros) | the game's message number for each light notice (grade, full, forge), the kettle value before and after when readable, the kill or FATE it followed (monster id, level, mutated/adapted, your chain, own or party kill as a category), your party size. Numbers only; the message text is not read |
| FATE rewards | FATE ID and level, your rank (gold, silver, bronze), the rewards the reward window lists and the items you received (item ids and amounts), which listed items did not arrive, whether you stood in the FATE circle, your job and level, your elemental level, your party size. Numbers only; no FATE name or chat text |
| Coffers, bunnies, pots, carrots | game object ID, kind, grade when known, position |
| Your own loot, EXP chain and defeat notices, and your party's defeat notices (any client language) | item ID and quantity, chain number, the monster when identified (game ids), the killer category, and possible sources for drops and chain credit. The plugin keeps only numbers from these notices |
| Field work capture (dev line, not released yet) | your elemental EXP messages as numbers (amount, bonus, EXP and level before and after, the kill before it), your deaths (KO and revive time, raise seen, EXP and level before and after), when your EXP chain ends and why, other players' kills near you as a category only (never who), the two numbers you type after `/xivforays mark` (the checklist buttons send the same kind of mark), and Eureka lockbox openings (which box and the items received). Kugane lockboxes have their own setting, off by default. No names or text |
| Eureka quest activity | NPC interactions, NPC names and dialogue, your active normal quest steps and quest changes, cutscene timing, and your position. Kugane and Rhalgr's Reach have a separate setting, **Record quest activity outside Eureka**, off by default. |

Every upload carries the plugin version and the API key you entered (to authenticate). The server stores the key with legacy enemy/FATE records and a SHA-256 of it with the newer records. The server also sees your IP address as part of normal web traffic.

**Never sent or logged:** player chat, player names, character/content/account IDs, other players' positions, names or IDs of your party members (only their job, level, role and foray level), inventory, retainers, screenshots, or files. The plugin reads NPC dialogue from the game's dialogue windows and NPC channels. It replaces the local character name with `<player>` in dialogue and filters other player references as described in [what we collect](docs/WHAT_WE_COLLECT.md). Local logs contain short status messages and exclude dialogue, request bodies and API keys.

Turn off **Crowdsource data** in `/xivforays config` under **General** to stop collecting and clear pending uploads (a request already in flight may still finish). See [what we collect](docs/WHAT_WE_COLLECT.md) for a plain summary and the [capture specification](docs/CAPTURE_SPEC.md) for field names and limits.

## Collector overlay (optional, from 0.0.0.16)

An optional helper for collectors in the four Eureka field zones (Anemos, Pagos, Pyros, Hydatos). It is **off by
default**, and each part has its own checkbox so it can be turned on one at a time. Find it in `/xivforays config`,
**General**, section **Collector overlay**:

- **Enable collector overlay** is the master switch. Off means no downloads, no window, no drawing and no extra work
  in the enemy scan.
- 1 nearby needed list (pick a row and the game points to it), 2 respawn countdown, 3 range and readiness,
  4 "Confirmed locally" feedback, 5 status markers over visible enemies (with **Show confirmed**), 6 markers on empty
  needed points, 7 pack watch (with optional single-point 80 y / 70 y rings), 8 spawn conditions. Options: display
  distance (default 100 y, up to 150 y), marker scale and opacity, max markers (64), list rows, hide while in combat,
  and a quick **Hide overlay**.

What it does and does not do:

- It downloads the public coverage file of the zone you are in (`https://beta.xivforays.com/live/coverage-<zone>.json`,
  the same data the site shows) about every 3 minutes, with a cache check so an unchanged file costs very little. The
  request is anonymous: no API key, no cookies, no character, world or position. The last good file is kept in the
  plugin's own folder so the overlay works offline. **It sends nothing.**
- It only reads. It never targets, moves, presses keys, sends game packets, changes the camera or places waymarks. The
  labels are drawn on screen at projected world positions; they are not occlusion aware.
- Live feedback (timers, readiness, "Confirmed locally") comes from the normal recording scan, so it needs
  **Crowdsource data** and **Record in Eureka**. The overlay never changes what is recorded (capture revision
  unchanged).
- "Confirmed locally" uses the same rule as the server: an enemy seen spawning with a valid home, or a respawn watched
  from within 100 y. A respawn timer is an estimate (about 50 s for ordinary enemies, 146 s for night-only and
  191 s for weather-only enemies, measured from collected data) and never confirms anything. Night and weather enemies
  say when they can be back ("Back at night (ET 18:00, in ~12 min)") while their condition is not met.
- Bozja, Zadnor, the Occult Crescent and the Baldesion Arsenal show "Coverage not available".

The in-game test checklist is [docs/COLLECTOR_OVERLAY_TEST.md](docs/COLLECTOR_OVERLAY_TEST.md).

## Documentation index

| Document | Read when |
|---|---|
| [docs/WHAT_WE_COLLECT.md](docs/WHAT_WE_COLLECT.md) | You want the full list of what the plugin records and sends. |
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
