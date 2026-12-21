# What the plugin collects

XivMate Foray Data Gathering only records while **Crowdsource data** is ticked, in Eureka, Bozja,
Zadnor, Delubrum and Occult Crescent, plus the separate opt-in activities below.
Under **Record in** you can untick Eureka, Bozja (incl. Zadnor, Delubrum) or Occult Crescent (all ticked by default); nothing is recorded or sent while you are in an unticked area.

## What it sends

- **Enemies you can see:** which monster it is (game ids), where it stands and how it is posed, its level, element,
  mutation/adaptation, when it appears, dies and respawns, and when it starts fighting.
  Defeat records use levels, form and position captured in the death callback when available, with numeric
  state confidence and age; otherwise they use the tracker cache or the read at resolution.
- **FATEs and critical engagements:** which one, where and its progress.
- **Damage to each defeated enemy:** how much damage came from you and your pets, your party and their pets,
  anyone else, and sources the plugin could not identify. Alliance members outside your party count as anyone
  else. The record can include the enemy's maximum HP, how much of its HP the recorded damage covers, whether
  an outsider acted on it (any action, including ones that do no damage, such as a taunt), whether an outsider hit
  or defeated it, who touched it first (you, your party or someone else, as a number), how many outsider actions
  there were, and a numeric capture-status code. Numbers only, never who dealt the damage.
  Damage-over-time ticks are not counted. Late visibility and missing capture are marked; missing totals stay empty.
  Kill and EXP records also carry a yes or no for whether the kill fell while your level was synced or soon after a level sync prompt. A defeat notice can still establish an outsider hit when damage totals are missing. Changed maximum HP clears
  first-hit confidence. Repeated action/target pairs are filtered within a bounded memory window. Missing casters
  remain unidentified; pet ownership is followed for at most eight links, including owners in your party who
  are temporarily out of view. Runtime identity changes and observed respawns clear old enemy totals.
- **Treasure sightings:** the positions, game IDs and runtime object IDs of coffers, Happy Bunnies, pots and carrots.
  Bunnies are recorded once while visible. Other treasure is recorded when first seen and when it moves at least
  two yalms from its last record.
- **Bunny coffers and carrot hints:** the plugin looks for Eureka and Occult Crescent bunny notices while recording
  in a foray. A coffer discovery can be matched to a nearby treasure object and the items you receive. The record
  includes when the notice and sighting happened, the coffer's IDs and grade when known, its position and yours at
  first sight, and a number for how the encounter
  ended. A discovery still counts when the object is missed. Openings are inferred from loot and timing, using
  distance and time limits that still need in-game verification. Carrot hints and related bunny notices carry the
  game message number, its first few integer values, your position and the hint's strength. The English hint can add
  a compass direction as a number. The layout of the raw direction parameter still needs verification. These records
  send numbers and game IDs only, with no player names or chat text.
- **Baldesion Arsenal portals (Hydatos):** when a blue (Unstable) or red (Stable) Aetherial Node appears or goes away on
  the Hydatos field map: its colour, where it stands, the time and the weather. Eorzea time is not recorded; it can be worked out from the time. It is a map object, not
  a player, and nothing about you is attached. It is collected so the website can show where the portals open.
- **Your own drops, EXP chains and kills:** read from game notices (item id and amount, chain number). Player chat is
  never read. From 0.0.0.23 your item pickups are recognised in any client language (before, only English text was
  understood, so other languages sent gil but no items); the notice is read on your machine and only the item id and
  amount leave it, as before. From capture revision 22 an English client whose Log Window "Name Display Type" is not
  Full Name is also understood: the game then writes your pickups with your name ("First L. obtains ...", "F. Last
  obtains ..." or "F. L. obtains ...") instead of "You obtain ..."; the full name form ("First Last obtains ...") is
  taken too. Only a line the game marks as your own is taken, so a party member with the same short name is not
  counted, and before this such a client sent gil but no
  items. Your name is only compared on your PC with the line the game marks as your own; it is never kept or sent. From capture revision 23, in Eureka, your item pickups are read first from the game's own message ids and numbers (the item id and amount), which are the same in every language and name setting, and the chat line is only the fallback; nothing new is collected. A kill drop is tied to the dying enemy and a FATE reward item to its FATE by the game's own packet numbers (kill and FATE end packets, as chain and EXP already are); a FATE reward item with no single FATE end packet beside it is not tied to any FATE, including the capture number of the death packet it directly followed (`pktOrderDeathSeq`, a number local to this recording, never a name or an id of a player or enemy). Kill notices give the monster when it can be identified. Drop and chain notices keep your chain at the
  time and any eligible defeat candidates. From capture revision 17, a drop linked to a kill can also carry the kill's
  chain number (`lootKillChainNumber`). If both chain numbers are known and the receipt and kill are in different
  tiers, the record includes `lootChainTierCrossed`. A drop with exactly one candidate defeat can also carry these
  fields when that defeat has a linked chain packet; its loot link stays open, except an item row 1232 or 1233 pickup whose award packet links to one death, which is tied to that enemy. Multiple candidates keep the existing
  value. The chain packet of the same kill also supplies the chain on Pagos/Pyros defeat and light records and on
  EXP records when both reward packets link to that kill. Missing or grouped packet evidence keeps the previous
  chain value. Raw chain number and timer values accompany packet-supported corrections. A recent FATE finish
  is a possible source for an item. The player's reward window can confirm the item.
- **Your own drops in the Bozjan Southern Front and Zadnor:** your item pickups (including key items, Forgotten Fragments, lockboxes and coins) and Bozjan
  Clusters, with the amount and what gave them: an enemy, a skirmish, a critical engagement you were in, or not known. These come
  from the game's own message ids and packet numbers. Only your own pickups are read, and nothing new about other players is kept.
  Pickups still waiting when you turn sharing off or untick the area are dropped, not sent.
  From capture revision 25, each recording check in these two areas includes the version of the recording rules
  alongside the check for whether the plugin is listening for drops. If the plugin cannot tell whether someone who
  acted on an enemy was in your party, it leaves the answer to “Did anyone outside the party take part?” blank
  on that kill. This includes actions that deal no damage, even after a party hit. A known NPC action does not
  affect the answer. No player names or identities are added.
- **Quest item drop rates in the Bozjan Southern Front and Zadnor:** with Bozja recording on, your pickups
  and kills by you or a party member include quest numbers and steps. Under **Bozja quests**, **Relic quests only**
  is the default. It includes accepted Resistance weapon quests. The plugin uses the game's Quest sheet,
  taking the weapon progression groups (`SortKey` 50 to 59, 150 to 159, 250 to 259 and 350 to 359) in the
  Resistance Weapons genre (`JournalGenre` 91). This leaves out the field story and weekly quests. If the plugin
  cannot build that list, it sends no quest details. Choose **Full journal** to include every accepted normal
  quest. These steps help us work out drop rates for items that only drop while a quest is active. On those
  kills the plugin also notes your current critical engagement when known. Kills by players outside your party
  include neither detail.
- **Your party's kills, as a category only:** when the game tells you a party member defeated a monster, the plugin
  records "a party member's kill" and which monster it was. It never records which party member. From the field work
  build: when another player outside your party defeats a monster near you, the plugin notes that the kill
  happened and which monster it was, as "someone else's kill", and nothing about who made it.
- **Your elemental EXP (Eureka, field work build):** every elemental EXP message (EXP gained or lost, level up or
  down, and the "far below the recommended level" warning) is recorded as numbers: the amount and bonus shown, your
  elemental EXP before and after the gain from its paired packet, level changes from the event's level notices,
  your chain, your party size and levels, and the
  recent defeat candidates. From capture revision 16, gains and chain notices keep separate histories of nearby
  own, party and outside-party defeats. A timing-only EXP match stays open and can retain a proposed defeat. FATE
  and ambiguous gains leave defeats available for later gains and may carry nearby defeat context.
  The record uses numeric codes to say whether a positive gain fits a kill or
  a FATE reward, or whether the source is uncertain. From capture revision 10, a unique match to the elemental EXP
  recorded in a successful FATE's reward window identifies that FATE as the source. Reason 14 marks an ambiguous gain
  near a successful Eureka FATE when the only candidate FATE amounts are zero or unknown. The record keeps the
  candidate FATE game IDs.
  When no usable packet is paired, EXP and levels keep the existing timer reads with a numeric reason.
  A level change or a gain larger than the packet total leaves packet EXP before empty with a reason.
  No names or text are sent.
- **Your deaths (field work build):** when your character is knocked out in a foray zone, one record with when you went
  down and when you got back up, whether a Raise, Reraise or Spirit of the Remembered status was seen, and your elemental level and EXP just before
  and just after. No names and nothing about other players. It is used to check rules such as "raised within 10
  minutes means no EXP loss".
- **Chain ends (field work build):** when your EXP chain ends, when it ended, its last number, and whether it timed
  out, ran out after reaching the maximum, or ended because you changed zone.
- **Field marks (field work build):** if you type `/xivforays mark` followed by two numbers, those two numbers are
  recorded with the time and your zone, so a field test can be lined up with the data around it. No text you type is
  recorded.
- **Data capturing checklist:** the window is local and its ticks stay in your plugin settings. While recording,
  **Done** and **Noted** send a normal numbers-only field mark for the level and task you selected.
- **Lockbox openings (field work build):** when a Eureka lockbox (Anemos, Pagos, Cold-warped, Pyros, Heat-warped,
  Hydatos, Moisture-warped) leaves your inventory and the game confirms its exchange within a few seconds, the plugin
  records which lockbox it was, the item and amount received, when the notice appeared, and whether it happened in
  a Eureka zone or in Kugane. If the result was discarded because the inventory was full, the record carries a flag.
  Game ids and numbers only. A box moved between bags, a discarded box, and logogram appraisals are excluded.
- **Kugane lockboxes, only if you tick it:** **Record lockbox openings in Kugane** in the General tab starts off.
  This setting sends the lockbox, the items received or the full-inventory flag, the time, and the zone and map
  numbers for an opening.
- **Eureka quest activity:** the plugin records NPC and event object interactions, short NPC dialogue lines,
  changes in your active normal quests (including the quest's six progress numbers and the "challenge log category unlocked" notice, recorded as a game message number only), and cutscene starts and ends. These records include your location and up to
  eight active quest steps. NPC speech comes from the game's dialogue window, battle talk banners and NPC chat channels.
  The plugin substitutes `<player>` for your name and `<other player>` for detected names of other visible players.
  It drops lines containing player links and skips player speakers. If the interaction target is a player,
  the interaction carries only the target category.
- **Quest notes, only when you type one:** `/xivforays quest <short note>` records your note text (capped at 200
  characters) with your position, zone, map, active quest steps and the current target (a player target is only a
  category). Your name becomes `<player>` and other visible player names become `<other player>`, but a name nobody
  can see cannot be matched, so keep notes to route text and never type player names. If you type `<t>` the record
  also says whether the game replaced it before the plugin saw it.
- **Quest activity in Kugane and Rhalgr's Reach, only if you tick it:** **Record quest activity outside Eureka** in the General tab
  starts off and covers Kugane and Rhalgr's Reach. It sends the same quest activity and your position there, with
  time, visit, zone, map and active quest steps. There is no heartbeat in either zone. The Kugane lockbox setting
  controls its own records independently.
- **Eurekan kettle light (Pagos and Pyros only, under the Eureka recording toggle):** when your kettle gets light, the
  plugin records the game's message number for that notice (which grade of light, or "full", or a forge conversion; the
  message text is not read), the kettle's counter and light bar (numbers) before and after when the game exposes them, and the light gained, which monster kill or FATE
  completion just before it most likely caused it (monster id, level, whether it was mutated or adapted, your chain at
  the kill, kill by you or a party member as a category), and how many people are in your party. If several kills could
  have caused it, the record says so instead of guessing. Numbers only.
  Release builds read game builds `2026.11.03.0000.0000` and `2026.11.25.0000.0000`; any other build reads nothing.
  Development builds also write local diagnostics with the director and kettle block addresses and raw yield/bar
  values on each notice and 1 s tick. Addresses stay local and are not uploaded.
- **Your FATE rewards (kind 24):** each time a FATE finishes and you were in it, the FATE's game id and
  level, your participation rank (gold, silver or bronze) and the rewards the game's own reward window lists (item ids,
  amounts, experience, and elemental experience from capture revision 10), every item you actually received after it
  (item id and amount, read from the same game notices as your other drops), which listed items did not arrive with a
  reason code (at its cap, inventory full, unique already owned or unknown, taken from
  the game's "cannot carry any more", inventory full and unique notices; only the item id and a number are kept), the
  window's left-hand currency rows (such as tomestones, paid straight in with no notice, counted as received unless the
  cap notice names that currency), whether you stood
  inside the FATE circle when it ended, your own job and level, your elemental level, your party size, the zone and the
  time, and whether the FATE was in Eureka, Bozja or the Occult Crescent. Items you received that the window does not list are kept and marked. It exists so rare FATE drop rates can be measured from many players, each of whom rolls separately.
  Numbers only: no FATE name, no chat text, no player names. The plugin reads the reward window's data from game
  memory (read only); it does not click, close or change the window, and it looks only when the game opens the window or for a few seconds after a FATE you were in has ended, never constantly. Nothing about it is written to your PC by the released plugin (from 0.0.0.20; developer builds keep a numbers-only
  copy in `fate-rewards.log`, including the elemental EXP amount on the window line). Developer builds also keep one
  local line of raw numeric words for each accepted reward window. These words skip the name and pointer bytes and are
  never sent.
- **Whether drop recording is on:** the 30 second position record says whether the plugin is listening for drops, so
  "nothing dropped" can be told apart from "not recording".
- **Your own foray state:** your position every 30 seconds, job and level, elemental/knowledge level, the magia board,
  the chain timer, whether you are dead or mounted, and a short list of foray buffs (sprint, sneak, logos/lost/phantom
  actions, food, raise/weakness) and, from 0.0.0.18, your Eureka EXP buffs (Elemental EXP Up,
  Elemental Blessing, Elemental Harmony).
- **Eureka light gains (Pagos, Pyros):** each time the kettle gets light, the kind of light message, the kettle's
  value before and after (from paired packets, with read-only memory readings as fallback), the kill that caused it,
  your chain, your party as numbers, your EXP buffs and your EXP before and after. From 0.0.0.20 a gain from completing a FATE is
  recorded as coming from that FATE (its id and your reward tier, gold, silver or bronze) instead of from a kill, and a gain
  that rolls over into the next kettle yield is worked out exactly (one that fills the kettle records the least it can have been). Plus, in Eureka zones, a small throttled list of other game
  message numbers (ids and numbers only, never text).
  While sharing is on in a recorded zone, the existing packet hook now keeps a bounded in-memory journal of
  death, chain, elemental EXP, kettle, FATE packets and the listed numeric notices. Kettle notices pair with the
  preceding kettle update so separate gains in a burst retain separate amounts. Light records additionally send
  the paired packet sequence, raw kettle yield/bar/a5, the baseline, an amount kind/reason and packet-path status.
  Unknown amounts have no number. Full-kettle steps are bounds. A forge retains its residual bar as the next
  baseline. If the hook is unavailable, continuity is lost or a packet is missing, sampled fallback values continue
  with an explicit path status. No runtime actor or killer identifier is uploaded. Paired light packets supply linked
  enemy identity or keep several possible deaths grouped. Other assignment fields keep their existing rules.
  The development light log compares packet and sampled amounts and old kill choices; release builds write neither log.
  See [packet ledger and kettle amounts](CAPTURE_SPEC.md#packet-ledger-and-kettle-amounts) for exact fields and limits.
- **Your group, as numbers only:** how many are in your party, and each member's job, level and role, plus their
  foray level as the party list shows it: in Eureka their elemental level, the level they are synced to and whether
  they are synced; in Bozja and Zadnor their resistance rank; in the Occult Crescent their knowledge level and the
  level they are synced to.
- **Context:** zone, map, weather, game version, plugin version and times. Weather is sent as two numbers: the weather worked out from the time and the zone's weather table (`weatherId`), and the weather your game is showing (`shownWeatherId`). They normally match; they differ when the game overrides the sky, for example while a Hydatos notorious monster is up. The one exception is the record that describes your own situation (kind 19, on a change at most every 5 seconds, otherwise once a minute), which also carries the number of the world your character is on right now (`currentWorldId`; this is your home world unless you have travelled to another world) and the number of the zone's content (`directorRowId`, the same for everyone in that zone). The world number is used only as a hint when telling whether two people's records could come from the same instance: an instance holds players from many worlds (a whole data centre, and since same-region matching in patch 7.58 possibly a whole region), so it does not identify an instance. Two more instance numbers the game has (`instanceStartTs`, `publicInstanceId`) are sent only when the game fills them in, which it has not done in foray zones (none of the stored kind 19 records has them). The light gain records (kind 22) carry the same situation without the world. The older FATE upload has a field called `instanceId`: it is a random number made by the plugin for each zone entry (the same as `visitId`), not a game instance. Other players' worlds are never sent.

Developer builds only (not in the released plugin): the number of the game server your zone runs on, read once
at each zone change from the game's zone-in message, to test whether two players are in the same instance. It is a
server number, not a person.

## What it never sends

- No character names: not yours, not your party's, not anyone else's.
- No content ids, account ids, object ids or home worlds of other players.
- No player chat, tells, party chat or free company messages.
- No other players' positions, jobs or statuses (only your own party members' job, level, role and foray level).
- Outside the foray zones, only the two independently enabled activities described above can record.

## How it is sent

- Uploads go over HTTPS to web.xivforays.com with your personal API key. The key identifies the uploads as yours, so
  they can be removed on request.
- The plugin only reads game memory. It does not change the game, send game packets or automate anything.
- Records waiting to be sent are kept in memory only. If the server cannot be reached they are retried, and they are
  lost if the game or the plugin closes first.
- Files on your PC (from 0.0.0.20): the released plugin writes only its settings and, while the collector overlay
  is on, the last public coverage files, in its own folder. The local log files `fate-rewards.log`,
  `light-gains.log` and `light-gains.csv` exist only in developer builds; the released plugin has no code that
  writes them. None of these files are uploaded.

## Collector overlay (optional, off by default)

The collector overlay (General, **Collector overlay**, from 0.0.0.16) **downloads public coverage only and sends
nothing**:

- While it is on and you are in Anemos, Pagos, Pyros or Hydatos (not the Baldesion Arsenal), it downloads that zone's
  public coverage file from beta.xivforays.com about every 3 minutes. The request carries no API key, no cookies and
  nothing about you: no name, world, position or visit. Like any web request, the site sees your IP address and which
  zone file was asked for.
- The last good file is saved in the plugin's own folder (public data only) so the overlay also works offline.
- What it shows (timers, distances, "Confirmed locally") is worked out on your PC and kept in memory only. It is not
  uploaded, and it does not change what the plugin records.
- With the master switch off there are no downloads at all.

## Dev-only observer (local file, never uploaded, absent from release builds)

The dev observer correlates ActorControl, action effects, inventory item and update handlers, NPC and treasure spawns, event play and existing capture records. Generic packet receive is disabled pending verification of its header. The observer switch starts on in dev builds and follows the recording opt-ins. Use `/xivforays observer off` to pause it.

Field-work recorder (dev builds only, local, never uploaded): also records every LogMessage row with its integer parameters, system, loot, progress and NPC chat with the local player replaced by `<player>`, other players by `<other>` and party members by an index, party snapshots (job, level, position, distance, HP percent, target id), enemy, treasure and event object appear and disappear edges, and local target changes. Unknown free text is withheld. Files rotate per plugin load and closed files are gzip compressed. Release builds do none of this.

Local files start with `# observer v1 build=<version> utc=<iso>`. Each event line begins `seq=<n> tick=<us> wall=<unix-ms> hook=<name> th=<managed-thread-id>`, followed by key=value fields. Read events in sequence order. Event fields contain numbers and IDs only, including runtime actor, killer and target IDs. The local development observer file is the only place the packet
path writes these raw runtime identity values; they are never uploaded. They contain no names, worlds or raw packet payloads; sanitised chat text appears only in the field-work lines described below. The files are never uploaded and native capture still requires in-game verification.

The plugin writes `observer-YYYYMMDD.log` for each UTC day and starts a numbered segment at 20 MB or on a same-day plugin restart. It removes the oldest observer files to keep the total at 100 MB. The background queue drops new lines past 50,000 pending entries.

## Only one copy records

If two copies of this plugin are loaded in the same game, only one of them records; the other waits and takes over if the first is unloaded. Two game clients each record on their own. To do this the plugin keeps two plain numbers in the game's memory (a random number and a clock reading). Nothing about your character or account is used, and nothing new is sent.

## Turning it off

Untick **Crowdsource data** in `/xivforays config`. Uploads stop at once, and anything not yet sent is dropped.

## Packet link evidence

Chain, elemental EXP, defeat and light records can include numeric packet capture sequences, ownership verdicts,
candidate death capture sequences with their hook-entry ticks in microseconds, the paired packet's hook-entry
tick, FATE packet capture sequences in the ownership window with their hook-entry ticks, numeric packet
categories (2353 or 2357), game-defined FATE IDs and raw, undecoded states, and a balance flag when settlement has completed
before the record leaves.
Chain records can include the packet chain number and duration; EXP records can include the packet total after,
next-level requirement, amount and bonus. Linked light records can include the anonymous enemy track and the
existing monster identity, form and level fields. Grouped rewards never choose one enemy; kind 20 can list the
anonymous candidate tracks. Runtime death, killer and inventory object identifiers are never uploaded.

The journal holds at most 2048 entries and removes settled history older than 30 seconds. Links and notice
pairings are derived again when earlier evidence arrives late; already uploaded records are not rewritten.
Unclassified kettle a5 values stay raw with no gain amount or death ownership. Supported single-level EXP
crossings use the requirement and level notices for balance checks. Per-item windows retain evidence across
settles. Defeat records and loot with candidate death keys can carry the known group balance.
A reward or death packet without its notice has no upload record; the journal counts it as unmatched. The
parallel FATE arrays describe evidence associated with an uploaded reward, in capture-sequence order. FATE
packets without an associated uploaded reward remain in the local journal only.

Immediately before enqueue, an off packet path restores the retained fallback light, kettle, identity, chain
and EXP values and removes packet metadata. The path decision and enqueue share the ledger lock.

Item award packets and development inventory changes are kept in the bounded, in-memory ledger for unmatched
and quantity checks only. They add no death links, upload queue, release inventory hook or release diagnostic file.
The existing chain, EXP and loot assignment fields keep their previous meaning. See [capture specification](CAPTURE_SPEC.md)
for field codes, fallback behavior and validation limits.
