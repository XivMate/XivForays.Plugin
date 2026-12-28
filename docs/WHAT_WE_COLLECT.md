# What the plugin collects

XivMate Foray Data Gathering only records while **Share what I see** is ticked, in Eureka, Bozja,
Zadnor, Delubrum and Occult Crescent, plus the separate opt-in activities below.
In Gangos it records your forgotten fragment appraisals and nothing else, while Bozja is ticked.
In Delubrum Reginae (Savage) it records nothing.
In **Recording**, under **Record in**, you can untick Eureka, Bozja (incl. Zadnor, Delubrum) or Occult Crescent (all ticked by default); unticking an area stops new recording there and deletes its records that wait to be sent.
Records from an earlier visit to an enabled area can finish and upload after you leave, including while you are in an unticked area.
A request already on its way cannot be recalled.

## Live tracker (off until you tick it)

The home window has a [live tracker](LIVE_TRACKER.md) for your instance. It is **off** until you tick **Live tracker**. Off, nothing of it is read,
kept or sent. Ticked, and while **Share what I see** is ticked too, it starts by itself in each visit to a zone with a tracker (**Stop** holds it, and
unticking ends it at once). It sends to our tracker service, https://tracker.xivforays.com, not to the upload server: your data center, the zone, the
numbers of its FATEs and critical engagements with their state and times, a star enemy seen dead, a "still here" once a minute, and a fingerprint made
from your upload key, which only lets listed players fill a tracker and cannot be turned back into the key. No names, no places. It is the only part that
sends your data center. [LIVE_TRACKER.md](LIVE_TRACKER.md#what-is-sent) has the whole list, with what the buttons send (making a public
ffxiv-eureka tracker is one press and makes a real one). **Use the one I copied** reads your clipboard at that press only.
Once after the plugin loads, a ticked tracker also reads the page's address from `https://beta.xivforays.com/live/tracker-page.json`; nothing about you goes with it.

## What it sends

- **Enemies you can see:** which monster it is (game ids), where it stands and how it is posed, its level, element,
  mutation/adaptation, when it appears, dies and respawns, how many enemies came and went at that moment, and when it
  starts fighting.
  Defeat records use levels, form and position captured in the death callback when available, with numeric
  state confidence and age; otherwise they use the tracker cache or the read at resolution.
- **FATEs and critical engagements:** which one, where and its progress.
  From capture revision 87 the end of a critical engagement in Bozja and Zadnor also says whether you took part, as in the Occult Crescent.
- **Reward counts**: how many item, currency, mettle and experience rewards the game announced to you in this visit and how many were
  recorded, and the same for forgotten fragments and their appraisals, so that a loss shows. Numbers only.
- **Enemy deaths** in enabled forays include those the game reports without a defeat notice,
  including kills by other players. The record gives the time, a local packet number, the enemy
  type and distance from you when available, and a number for who made the kill (you, your party,
  someone else or unknown). From capture revision 40, when the game leaves the killer empty and names a player in a
  second field, a number for that player's category is added in the same way. It carries no player identity or position. A defeat notice can refer to
  the same packet. The plugin sends at most 5,000 of these packet records per visit. From capture revision 56 the record
  also says as a number whether that enemy can have paid you (you, your party or a pet of yours hit it, only others did,
  or it could not be seen), and carries the plugin's own number for that enemy, the same as in its other records.
- **What the game says, as it comes (from capture revision 56):** each message is one record of numbers with the time and its order.
  These are your own reward messages, the messages a FATE sends, the steps of the zone or duty (such as a boss arena opening),
  a coffer near you being opened (which coffer, **never by whom**), and objects you use. A number that could belong to a player
  is replaced by -1. A reward message for someone else is not kept.
- **Messages the plugin does not know (from capture revision 56), in every recorded zone:** once a minute, how often each one came:
  its number and a count, nothing of what it said. A further record says when the plugin could not read the game's messages.
- **Your position at defeat and pickup notices** is recorded with your party size including you
  and how many other members the game shows within 30 yalms of you. People outside view count only
  toward the total. The plugin sends no party member positions.
- **Damage on a defeated enemy** includes damage from you and your pets, your party and their pets,
  anyone else, and sources the plugin could not identify. Alliance members outside your party count as anyone
  else. The record can include the enemy's maximum HP, how much of its HP the recorded damage covers, whether
  an outsider acted on it (any action, including ones that do no damage, such as a taunt), whether an outsider hit
  or defeated it, who touched it first (you, your party or someone else, as a number), how many outsider actions
  there were, and a numeric capture-status code. Numbers only, never who dealt the damage.
  In the Southern Front and Zadnor these numbers are on a defeat only when the game's own death message for that very enemy was
  found, and on the enemy death record when you or your party damaged the enemy. In doubt they are left out.
- **The fight on every enemy death near you:** how much damage you, your party, your alliance, other players and NPCs did to it, as amounts and as parts of
  its health, including damage over time and attacks that came back to it (such as Reflect). Also its health when we first saw it hurt, how much it healed,
  how much nobody could be named for, how many different players outside your party damaged it, and whether your party list could be read. Numbers only:
  no names, no ids, never who.
- **The single hits of that fight:** for each hit the time since the first one, the amount, the side (you, party, alliance, other player, NPC, unknown),
  whether it was an attack, over time, reflected or by a pet, and a number that tells the attackers of this one enemy apart (1, 2, 3 in the order they
  came). The numbers start again with every enemy, so nobody can be followed from one to the next. 600 hits per enemy at most. Healing of the enemy is listed the same way,
  60 heals at most. When the enemy gave up in between and was whole again, the time of that too.
- **Your own position at each enemy death near you.**
- **The time between a kill and its reward**, in milliseconds, on your pickups.
- **More on the damage of a defeat:** its damage-over-time ticks are not counted. Late visibility and missing capture are marked; missing totals stay empty.
  Kill and EXP records also carry a yes or no for whether the kill fell while your level was synced or soon after a level sync prompt. A defeat notice can still establish an outsider hit when damage totals are missing. Changed maximum HP clears
  first-hit confidence. Repeated action/target pairs are filtered within a bounded memory window. Missing casters
  remain unidentified; pet ownership is followed for at most eight links, including owners in your party who
  are temporarily out of view. Runtime identity changes and observed respawns clear old enemy totals.
- **Treasure sightings:** the positions, game IDs and runtime object IDs of coffers, Happy Bunnies, pots and carrots.
  Bunnies are recorded once while visible. Other treasure is recorded when first seen and when it moves at least
  two yalms from its last record.
- **Occult Crescent collecting:** pot coffer and carrot hint records say which pot FATE started the hunt when that is
  certain. A critical engagement's end record says when it was your own. Item receipts, FATE rewards and those end
  records list which of a fixed set of Occult Crescent quests you have open (the story quests, Arcane Artistry, In
  Pursuit of Perfection and Phantoms to Fillet), so Demiatma drop rates can be counted. No other quest is sent.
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
- **Your own drops, EXP chains and kills** come from the game's numbered notices.
  A reward notice of yours that the plugin does not know yet is kept as its number and its values, without text. From
  capture revision 56 this includes lines about mettle you lose, ranks, levels and experience.
  From capture revision 87 the experience for your job's level names the engagement, duel or encounter that paid it. When your
  job is at the highest level there is none, and the record says that instead.
  From capture revision 31, the plugin reads pickup numbers in Occult Crescent and Delubrum
  Reginae as well as Eureka and the Bozja fields. These numbers work in every client language.
  A local loot line can fill in a missing pickup. The plugin uses the item link and reads the
  amount on your PC. It checks your own name locally when the game uses it in an English
  receipt. No player chat, names or loot text are sent. A matching numbered receipt can
  correct the item and amount while the pickup is waiting. Once sent it cannot be corrected.
  In Occult Crescent the plugin compares nearby kills, FATEs and critical engagements.
  From capture revision 40 it also records there your silver, gold and tomestone payouts, your phantom job experience and
  knowledge points, and an item refused because you cannot carry more. Payouts and drops carry the game's own order
  number when the game sends one. This part has not been tested in game yet.
  From capture revision 42, a pickup there can also say that it came from a coffer, with the number of that coffer. It does
  not look at your target. For a pot or carrot coffer it uses the game's own message that you opened it. For other coffers it
  checks that exactly one is in reach and whether a player from outside your party stands at it (only a yes or no, never who).
  When it cannot tell what gave a pickup, it says so, with the reason as a number and
  the coffers it could have been.
  A pickup also carries a number for why the enemy that died could have given it: hit by you or your party, hurt by its
  own attack, defeated by one of you, or none of these. Never who.
  In Eureka it can match a drop to one death or a reward to one FATE using game packets.
  When several enemies die together, a drop goes to the one that died straight before it.
  Gil that a Challenge Log entry paid in Eureka, Bozja or Zadnor carries the number of that entry.
  It can include the order of the death packet (`pktOrderDeathSeq`), a number local to this recording.
  Chains and kill notices now require numbered game messages. If one is missing, the plugin
  can still see an enemy die or a chain timer run, but can miss who made the kill or the chain number.
  Kill notices give the monster when it can be identified. Drop and chain notices keep your chain at the
  time and any eligible defeat candidates. From capture revision 17, a drop linked to a kill can also carry the kill's
  chain number (`lootKillChainNumber`). If both chain numbers are known and the receipt and kill are in different
  tiers, the record includes `lootChainTierCrossed`. A drop with exactly one candidate defeat can also carry these
  fields when that defeat has a linked chain packet; its loot link stays open, except an item row 1232 or 1233 pickup whose award packet links to one death, which is tied to that enemy. Multiple candidates keep the existing
  value. The chain packet of the same kill also supplies the chain on Pagos/Pyros defeat and light records and on
  EXP records when both reward packets link to that kill. Missing or grouped packet evidence keeps the previous
  chain value. Raw chain number and timer values accompany packet-supported corrections. A recent FATE finish
  is a possible source for an item. The player's reward window can confirm the item.
- **Your items in Castrum Lacus Litore, the Dalriada and Delubrum Reginae** name the fight whose coffer they came from: the
  arena's number, the time since the fight ended and the coffer's number. An item that fits no such coffer and no kill stays
  without a source.
- **Your mettle at the end of a fight there** is recorded with its amount, your mettle buffs and the fight that paid it.
- **Your drops in the Bozjan Southern Front and Zadnor** include fragments, coins, clusters,
  lockboxes and key items. We keep the game's item number and the amount when supplied.
  We keep nearby packet numbers as clues. The plugin checks the last unused enemy death before
  the award in the game's message order. The death must be within two seconds of the award.
  The award must be yours. Under `link-v3`, a linked pickup records `linkKind` as 1 for your
  kill or 2 for a party member's kill. Both can give credit for Bozjan Clusters.
  The plugin checks your party list on your PC when the enemy dies. A missing or incomplete
  list, an unidentified enemy or a kill outside your party cannot establish party credit.
  Each death can supply one pickup. An intervening unused death blocks earlier kills. Pickups without an
  enemy link omit `linkKind`. A linked pickup includes the rule version and whether the drop table lists the item for that
  enemy, lists something else or lacks a matching entry. A missing cluster entry leaves the link intact. A reward can carry
  the engagement number when a single battle ends
  within one second of both the award and the item notice and the battle's own lockbox, coin or mettle came with it. Competing sources stay unknown.
  Each numbered pickup counts once, even for repeated stacks of the same size. When repeated
  awards and notices match in full, we pair them in order. We drop a matching
  chat copy. A local loot line without a clear matching game notice stays separate and marked as coming
  from chat. We exclude it from drop totals. No chat text leaves your PC.
  Turning off sharing or unticking the area drops pickups still waiting to be sent.
- **How sure a Southern Front or Zadnor drop is:** for fragments, memories and clusters the plugin adds one number: linked to a kill,
  likely, open, out of sight, or part of an engagement reward. It works this out on your PC from the order and
  time of deaths and rewards, and whether your party was near. Only "linked" names the enemy, and it can also
  say the kill was another player's or that the game named no killer.
- **Mettle in these two areas:** the first pickup of a skirmish or critical engagement reward carries
  the mettle amount from the game's numbered message when seen. Those pickups and FATE reward records
  also say whether you had the High Morale buff (status number, its stack value and the time left).
  No other player's buffs are read for this.
- **Defeats in these two areas** come from numbered game notices. The plugin records whether
  the notice names you, your party, another player or someone it cannot identify. For your kills
  and your party's kills, the plugin checks the most recent unused death packet matching the
  enemy type and killer category. This works even without a pickup. If your own notice still
  leaves the enemy unclear, your next pickup can identify
  the exact death by packet order and enemy type, even when you shared the damage.
  The death must credit you and the award must be yours. The notice leaves out which
  engagement was active.
- **Party numbers on defeats and pickups in these two areas** include your party size (1 solo, 2 in a duo)
  and whether the killer in the death packet appears on your party list (1 yes, 0 no).
  When a damage-over-time effect kills, the packet's main killer field is empty. We then record the side in its
  second field (you, your party, another player or unknown), and mark a pickup whose side came from the defeat notice.
  The check includes you when listed. Unknown values are left out. A pickup from a party
  member's kill can carry this evidence without counting as your kill. The comparison happens
  on your PC. Neither player names nor player IDs are recorded in these fields.
- **The server's clock and your party's spread (every area):** defeats, pickups and enemy deaths carry the difference between your PC's
  clock and the game server's, so that records of two players can be lined up. Defeats and pickups also carry one distance: how far
  away your farthest party member was. It does not say who that was or where they stood. The regular "recording is on" record carries
  how many enemy deaths your game was told about, so that a lost record is noticed.
- **Your party as one number** (with your pickups, kills and enemy deaths): In a party, one number for your party is sent too. It is the same for everyone in the party and new each day. Party members without the plugin are part of it. No names are sent.
- **Quest item drop rates in the Bozjan Southern Front and Zadnor:** with Bozja recording on, your pickups
  and defeat notices for you or your party include only the IDs of your open Resistance weapon quests
  and, from capture revision 87, of the holster quest (Let Me Holster That for You).
  These notices omit quest steps. The plugin uses the game's Quest sheet,
  taking the weapon progression groups (`SortKey` 50 to 59, 150 to 159, 250 to 259 and 350 to 359) in the
  Resistance Weapons genre (`JournalGenre` 91). This leaves out the field story and weekly quests. If the plugin
  cannot build that list or read the journal, it sends no quest details. A readable journal with no matching
  quests gives an empty list. Defeat notices for players outside your party carry no quest details.
- **Your party's kills, as a category only:** when the game tells you a party member defeated a monster, the plugin
  records "a party member's kill" and the monster when identified. It never records which party member. From the field work
  build: when another player outside your party defeats a monster near you, the plugin notes that the kill
  happened and the monster when identified, as "someone else's kill", and nothing about who made it.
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
- **Lockbox openings (field work build):** the plugin tracks Eureka lockboxes (Anemos, Pagos, Cold-warped, Pyros,
  Heat-warped, Hydatos, Moisture-warped) and Bozja lockboxes (Southern Front and Zadnor). When one box leaves your
  inventory and the game confirms its exchange within a few seconds, the plugin records the box, the item and
  amount received, the time of the notice and where you opened it. Flags indicate nearby defeats, overlapping
  openings and results discarded because your inventory was full. The **Record in** settings apply in Eureka
  and Bozja. The plugin reads changes to items and amounts in your four main bags only for these areas or opted-in
  Kugane openings. It checks which bags changed first. If storage such as a retainer, saddlebag or armoury chest
  takes part in the same update, the plugin skips that opening. It never reads those storage items or sends bag slots.
  It skips boxes moved between bags, discarded boxes, logogram appraisals, and exchanges
  that give a tracked lockbox. This leaves out openings that return the same box and biases reward rates.
- **Forgotten fragment appraisals (from capture revision 67),** in the Bozja zones, Delubrum Reginae and Gangos while **Bozja** is ticked:
  one record for each fragment, with the fragment, the result and its amount, whether the game threw the result away, how many of that
  fragment your four main bags hold afterwards, a running number, the time, the zone and the map. No position and nothing about you. If the
  plugin saw only a part of it, the record says only that part. One fragment that leaves your bags in another way, for example into a
  saddlebag or thrown away, can make a record without a result. For the reward counts above it also counts how many fragments
  left your bags.
- **Kugane lockboxes, only if you tick it:** **Record lockbox openings in Kugane** in the General tab starts off.
  This setting sends the lockbox, the items received or the full-inventory flag, the time, and the zone and map
  numbers for an opening.
- **Eureka quest activity:** the plugin records NPC and event object interactions, short NPC dialogue lines,
  changes in your Eureka quests and cutscene starts and ends, with the game's number of the cutscene that ran. Quest changes include six progress numbers. This activity
  names only four quests: And We Shall Call It Eureka, Pagos, Pyros and Hydatos.
  For the "challenge log category unlocked" notice, the plugin records the game message number and its integer
  parameters, using zero for any non-numeric slot. It skips the notice text. These records include your location and your
  step in those four quests. NPC speech comes from the game's dialogue window, battle talk banners and NPC chat channels.
  From capture revision 56 a line keeps its text only when the game's own files on your PC hold it word for word. Your own name
  may be the only difference, and `<player>` takes its place. Any other line is recorded without its text.
  It drops lines containing player links or known player speakers. From capture revision 26, the speaker must
  match a game NPC name on every dialogue channel. Capitalization does not matter. Blank speakers and speakers
  shown only as question marks (including full-width ones) are allowed. If the interaction target is a player,
  the interaction carries only the target category.
- **Quest activity in Kugane and Rhalgr's Reach, only if you tick it:** **Record quest activity outside Eureka** in the General tab
  starts off and covers Kugane and Rhalgr's Reach. It sends the same quest activity and your position there, with
  time, visit, zone, map and Eureka quest steps. There is no heartbeat in either zone. The Kugane lockbox setting
  controls its own records independently. The challenge log unlock notice has an extra restriction. It can be
  recorded in Kugane only with both options on, and is skipped in Rhalgr's Reach.
- **Eurekan kettle light (Pagos and Pyros only, under the Eureka recording toggle):** when your kettle gets light, the
  plugin records the game's message number for that notice (which grade of light, or "full", or a forge conversion; the
  message text is not read), the kettle's counter and light bar (numbers) before and after when the game exposes them, and the light gained, which monster kill or FATE
  completion just before it most likely caused it (monster id, level, whether it was mutated or adapted, your chain at
  the kill, kill by you or a party member as a category), and how many people are in your party. If several kills could
  have caused it, the record says so instead of guessing. Numbers only.
  Release builds read game builds `2026.11.03.0000.0000` and `2026.11.25.0000.0000`; any other build reads nothing.
  Development builds can log memory addresses locally for a game version marked for extra checks.
  Neither listed version triggers this. These addresses are never uploaded.
- **Rewards you could not take:** when the game says your bag is full, that you already have a unique item, or that you
  cannot carry any more, the plugin records that message's number and the item. When a payment fills a purse, the pickup
  says so, with the stock and the limit. Pickups and these lines also carry the plugin's own numbers for the game
  messages around them (where the run of reward messages starts and which message came just before), so the kill can be
  told afterwards. Numbers only.
- **The order of your reward messages:** for each run of reward messages to you (items, currency, experience, chain,
  mettle), also when a kill pays only experience, the plugin sends for every message its running number, the game's
  number for that type of message and when it arrived, and the same for the message just before and right after.
  Nothing about what the messages said or about other players. It lets us check later whether a reward was given to the right kill.
- **Your FATE rewards (kind 24):** each time a FATE finishes and you were in it, the FATE's game id and
  level, your participation rank (gold, silver or bronze) and the rewards the game's own reward window lists (item ids,
  amounts, experience, and elemental experience from capture revision 10). In the Southern Front
  and Zadnor, we keep the list and the event details. We leave payment and missing items unknown.
  In other areas, we also record every item you received after it
  (item id and amount, read from the same game notices as your other drops), which listed items did not arrive with a
  reason code (at its cap, inventory full, unique already owned or unknown, taken from
  the game's inventory full notices and English cap and unique messages). Hidden or translated
  messages can leave the reason unknown or a capped currency counted as paid. The plugin also records the
  window's left-hand currency rows (such as tomestones, paid straight in with no notice, counted as received unless the
  cap notice names that currency), whether you stood
  inside the FATE circle when it ended, your own job and level, your elemental level, your party size, the zone and the
  time, and whether the FATE was in Eureka or the Occult Crescent. In those areas, items you received that the window does not list are kept and marked. It exists so rare FATE drop rates can be measured from many players, each of whom rolls separately.
  Numbers only: no FATE name, no chat text, no player names. The plugin reads the reward window's data from game
  memory (read only); it does not click, close or change the window, and it looks only when the game opens the window or for a few seconds after a FATE you were in has ended, never constantly. Nothing about it is written to your PC by the released plugin (from 0.0.0.20; developer builds keep a numbers-only
  copy in `fate-rewards.log`, including the elemental EXP amount on the window line). Developer builds also keep one
  local line of raw numeric words for each accepted reward window. These words skip the name and pointer bytes and are
  never sent.
- **Whether drop recording is on:** the 30 second position record says whether the plugin is listening for drops, so
  "nothing dropped" can be told apart from "not recording".
- **Missing loot and defeat lines** can trigger a warning in the main window and Debug tab.
  While recording, the plugin checks for a local loot line after an item award and a numbered
  defeat notice after your kill. It uses the channel and the game numbers in every language.
  A pickup can still be recorded when its line is hidden. A hidden line can also reach the
  plugin, so a quiet warning panel cannot prove the filters are on. The 30-second heartbeat sends two optional numbers, `lootSilent` and
  `defeatSilent`. Each is 1 when the warning is on after three seconds of silence or 0 when a
  notice has arrived. Unknown values are left out. No chat text, names or filter settings are sent.
  A missed notice can have other causes. Check Log Filters in Character Configuration.
- **Every 30 seconds also:** the number of your party (the same daily number as on defeats, made without names), its size, the difference between your clock and
  the server's, and how many records the plugin had to throw away since it was started.
- **Whether our list arrived** (from capture revision 93): with the same record, the date of the zone's list from our server that your plugin holds, or in one word
  why it holds none (not asked, waiting, 404, failed, unreadable). No address and no name.
- **Your own foray state:** your position every 30 seconds, job and level, elemental/knowledge level, resistance rank in Bozja and Zadnor (from capture revision 92), the magia board,
  the chain timer, whether you are dead or mounted, and a short list of foray buffs (sprint, sneak, logos/lost/phantom
  actions, food, raise/weakness) and, from 0.0.0.18, your Eureka EXP buffs (Elemental EXP Up,
  Elemental Blessing, Elemental Harmony). The plugin also sends your level sync, HP and MP percentages, combat
  state, party size, alliance flag, buff strength and time left, the game clock and local timing information.
  Depending on the area it includes EXP and the next requirement, magicite and magia charge, resistance progress,
  knowledge and the next requirement, support job and levels, and your silver and gold counts.
- **Eureka light gains (Pagos, Pyros):** each time the kettle gets light, the kind of light message, the kettle's
  value before and after (from paired packets, with read-only memory readings as fallback), the kill that caused it,
  your chain, your party as numbers, your EXP buffs and your EXP before and after. From 0.0.0.20 a gain from completing a FATE is
  recorded as coming from that FATE (its id and your reward tier, gold, silver or bronze) instead of from a kill, and a gain
  that rolls over into the next kettle yield is worked out exactly (one that fills the kettle records the least it can have been).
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
- **Other Eureka game notices** help us find missed light messages. The plugin records the game message
  number and up to six integer values, without text or player chat. It skips repeats with the same numbers
  for 60 seconds and sends at most 12 of these records per minute.
- **Your group, as numbers only:** how many are in your party, and each member's job, level and role, plus their
  foray level as the party list shows it: in Eureka their elemental level, the level they are synced to and whether
  they are synced; in Bozja and Zadnor their resistance rank; in the Occult Crescent their knowledge level and the
  level they are synced to.
- **Context:** zone, map, weather, game version, plugin version and times. Weather is sent as two numbers: the weather worked out from the time and the zone's weather table (`weatherId`), and the weather your game is showing (`shownWeatherId`). They normally match; they differ when the game overrides the sky, for example while a Hydatos notorious monster is up. The one exception is the record that describes your own situation (kind 19, on a change at most every 5 seconds, otherwise once a minute), which also carries the number of the world your character is on right now (`currentWorldId`; this is your home world unless you have travelled to another world) and the number of the zone's content (`directorRowId`, the same for everyone in that zone). The world number is used only as a hint when telling whether two people's records could come from the same instance: an instance holds players from many worlds (a whole data centre, and since same-region matching in patch 7.58 possibly a whole region), so it does not identify an instance. Two more instance numbers the game has (`instanceStartTs`, `publicInstanceId`) are sent only when the game fills them in, which it has not done in foray zones (none of the stored kind 19 records has them). Light and elemental EXP records can include the same details without the world number. The older FATE upload has a field called `instanceId`: it is a random number made by the plugin for each zone entry (the same as `visitId`), not a game instance. Other players' worlds are never sent.

Position, situation, light and EXP records can include the number of the game server your zone runs on. It is read
only inside the zones you ticked, while sharing is on, from the action messages the plugin looks at there anyway. It tells
whether two people's records are from different instances. It does not identify a player.

## What stays private

- **No player chat is sent; NPC speech is sent only when the game's own files hold the line.** NPC speech is recorded only with quest activity: in Eureka, and in Kugane
  and Rhalgr's Reach if you tick that setting. Your own name is replaced in it: whole, first or last name, in every
  client language. A line that the game's files do not hold, for example because an NPC says another player's name, goes out
  without its text. You cannot type any text into a record.
- The plugin checks the channel first. It never reads senders or text from tells, party, alliance, free company,
  linkshells, cross-world linkshells, say, shout, yell, novice network, emotes or echo.
- It never reads your friend list, free company roster or retainer contents. It compares names on your PC to
  recognise your own loot, work out who defeated an enemy and remove known names from quest text.
- Uploads have no fields for player names, player object or account numbers, or other players' home worlds.
  The only text of NPC speech that is sent is text the game's own files hold.
- Other players' positions and statuses stay out of uploads. Party details are limited to the group information above.
  A combination of jobs, levels, locations and times may still make a small group recognisable.
- The older FATE report includes the event name. Optional older enemy reports include monster names and elements.

## How it is sent

- Uploads normally go to web.xivforays.com over HTTPS. The address is configurable. Your personal API key
  is saved in the plugin settings and is sent only to that host or a service on your own computer. Local
  connections can also use HTTP. Other HTTPS destinations can receive records without the key. The plugin
  warns once without printing the address. Keep settings private.
- The server sees your network address and plugin version. Your key links uploads to you for removal on request.
  A random session number lasts until the plugin reloads. Visit numbers, times, sequence numbers and exact
  positions also help link records, even across zone changes.
- The plugin reads game information without sending game commands or automating play.
- Records wait in memory until the server has them, normally a few seconds. See "Records that wait to be sent" below. The older FATE reports (up to 32)
  and optional enemy snapshots (up to 10) wait in memory only: closing the game or changing the key loses
  them. Turning sharing off or unticking their area removes them at once. The main records cover the same events. The plugin skips individual
  records it cannot encode for upload. The Debug summary includes those records in the dropped total
  and shows an invalid count when it is nonzero. It shows local upload and error times, short reasons and,
  in Bozja, pickup counts by item type from numbered game notices. These diagnostics stay in memory and add nothing to uploads.
  The Debug summary also shows who got the last kill and where the last pickup came from this visit. Both lines stay on your computer.
- Dalamud saves the plugin settings. Its own log can contain upload results, errors, timing, memory use,
  monster numbers, poses and distances, and summaries of your job, levels, board, chain, group size, buffs
  and deaths. The plugin does not upload these files. It writes no files of its own.

## Records that wait to be sent

The plugin writes no files of its own. Dalamud saves its settings and keeps its own log, see above. Records that
wait are only in the game's memory.

- **Closing the game, or a crash, loses what was not sent yet.** Normally that is the last few seconds. When the
  server is down or your key does not work, it is everything since then. Nothing is sent later or after a restart.
- **Server down:** the plugin tries again about once a minute. After five minutes a red line in chat says so, and
  another line says when the server is back.
- **Missing, wrong or switched-off key:** nothing is sent, everything is kept while the game runs, and a red line in
  chat says what to do. A refused key is tried again every five minutes, and at once when you change it.
- **Changing the key:** records go only to the key they were recorded with, so two people never mix. The
  exception is a key the server refused and never accepted since the game started, such as a typing mistake, or no key
  at all: those records go to the first key that works. Records from an earlier key that did work wait until that key is
  back, or until you press the button in the System tab that says they are yours. Records the server may already
  have under the earlier key are never sent with another one, so nothing is counted twice.
- **Records the server cannot read** are lost. A red line in chat says so.
- **Limit:** 64 MB of memory for waiting records, many hours of play, and before that at most 20,480 records that are
  not packed yet, including up to 4,096 enemy updates. A red line in chat warns when the memory is almost
  full and again when the oldest records start being deleted.
- **Turning sharing off** deletes everything that waits at once. **Unticking an area** deletes that area's records
  before anything else is sent, and forgets what the plugin had seen there. Ticking it again starts fresh. Entering a new API URL turns sharing off. A new key does not.
- With two game clients, each keeps its own settings until it restarts, so turn sharing off in both.
- A folder `unsent-records` from a test version of the plugin is not read, sent or changed. You can delete it.

## Collector overlay (optional; on in the game and on the map unless you switch it off)

The signs (General) download public coverage. They send no recording data of their own.

- While it is on in Anemos, Pagos, Pyros, Hydatos (excluding the Baldesion Arsenal), the Bozjan Southern
  Front, Zadnor, South Horn or North Horn (field maps only), it downloads the field's public coverage file from beta.xivforays.com when you enter it, after 45 and 90 seconds, and then about every minute (the zone's list can set 30 seconds to 10 minutes).
  At the same pace it downloads the zone's public list `pack-<zone>.json` from the same address: what is known about each enemy, what is still asked for, and where enemies give up a chase. After a failed try it asks again after 15 seconds, then less and less often.
  The coverage file also carries each enemy's level as a player knows it, and which actors get no mark. A place the file marks as doubtful says "may be wrong", and places the file has given up are not drawn. This changes nothing in what is recorded.
  A field without a coverage file yet shows only what your own plugin sees. In development builds a valid local file skips the download.
  The request includes the plugin version and can include the previous file's tag or date to check for updates.
  The site sees the zone requested and your network address. The request contains no key, cookies,
  name, world, position or visit.
- The last good file and its tag and date are kept in memory only. Versions up to 0.0.0.26 saved them in the folder
  `coverage-cache` in the plugin's settings folder. That folder is not used any more and you can delete it. The overlay can read your position locally even on a
  map where it has no coverage.
- What it shows (timers, distances, "Confirmed locally") is worked out on your PC and kept in memory only. It is not
  uploaded, and it does not change what the plugin records.
- **FATE and engagement enemies** (off by default) only chooses what is shown. Those enemies are recorded either way.
- With its game, map and window switches off there are no downloads at all.

## Dev-only observer (local file, never uploaded, absent from release builds)

The observer starts off. Use `/xivforays observer on` to enable it while recording. It can keep combat and
action details, temporary actor, killer and target numbers, NPC spawns, event and scene arguments, changes
to visible objects and targets, and detailed updates to the four main bags. It sees treasure through visible
objects. It does not record a general stream of packets. Party entries can include a temporary number, job,
level, position, distance, HP and a non-player target. Party numbering resets when recording scope changes.

The observer can record any game system notice by number with its integer parameters. It reads chat only
from selected system, loot, progress and NPC channels. Known formats use
placeholders for players. Unknown text becomes `<redacted>`, including any digits. The observer can also
record opted-in Kugane exchanges. These local files contain sensitive details. Treat them as private.

Version 2 observer files use the date the plugin loaded in UTC, starting with `observer-YYYYMMDD.log`.
Another load or a full file starts a new segment. Closed files are compressed. Limits are 1 GB per file,
20 GB in total and 250,000 waiting lines. New lines can be lost if the queue fills.

Development builds can still write to the host log and independently keep `fate-rewards.log`, `light-gains.log`
and `light-gains.csv` with the observer off. Each rotates at 10 MB with one previous copy. The separate local
developer scanner can read and save interface text and memory details. Friends builds exclude the scanner,
observer and these development file writers.

## Only one copy records

If two copies of this plugin are loaded in the same game, only one of them records; the other waits and takes over if the first is unloaded. Two game clients each record on their own. To do this the plugin keeps two plain numbers in the game's memory (a random number and a clock reading). Nothing about your character or account is used, and nothing new is sent.

## Your key and your data on the web

The settings show your API key as plain text, so anybody who sees your screen (a stream, a screenshot) can read it.

**Your data on the web** in the home window and **Browse on web** in the settings open `https://web.xivforays.com/mine` in your own browser, only when you press. The plugin makes no request for it and writes the address into no log. Your key stands behind the `#` of the address, which a browser does not send along with the page request. The page then takes it out of the address bar and sends it to our server to fetch your own data. Your browser may keep the address you opened in its history.

## Turning it off

Untick **Share what I see** in `/xivforays config`. New collection and sending stop at once, and all unsent
records are deleted. Ticking it again does not bring them back.
This cannot recall a request that has already started or erase records the server has received.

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
A reward packet without its notice stays local. Enemy death packets have their own records even
when the journal counts a missing defeat notice. The parallel FATE arrays describe evidence
associated with an uploaded reward, in capture-sequence order. FATE
packets without an associated uploaded reward remain in the local journal only.

Immediately before enqueue, an off packet path restores the retained fallback light, kettle, identity, chain
and EXP values and removes pairing metadata. The death packet itself keeps its number.
The path decision and enqueue share the ledger lock.

Item award packets and development inventory changes are kept in the bounded, in-memory ledger for unmatched
and quantity checks. Award packets also support the item links above. Inventory changes add no death links,
upload queue, release inventory hook or release diagnostic file.
The existing chain, EXP and loot assignment fields keep their previous meaning. See [capture specification](CAPTURE_SPEC.md)
for field codes, fallback behavior and validation limits.

## Rewards from kills at the same moment (from capture revision 92)

In the Southern Front and Zadnor, when two different players kill an enemy within 20 milliseconds, the plugin does not guess which kill gave you the reward. The record says so with a plain yes. It does not say who the other player was.

## Extra records (from capture revision 91)

Each of these can be left out on its own, and its paragraph goes with it. None of them holds a name, a number or a place of another player, and none holds anything from chat.

### Skills enemies cast

When an enemy near you casts a skill, the plugin notes the enemy type, the skill and how long the cast takes, once per visit for each. It never notes who the skill is aimed at or what it does to anyone.

### Effects enemies put on themselves

When an enemy near you has an effect it put on itself, the plugin notes the enemy type and the effect, once per visit for each. Effects that players put on enemies, or whose origin is not known, are left out completely.

### Where an enemy gives up

When an enemy stops chasing, the plugin notes the enemy type, where it gave up, how far that is from its own place and how long the chase took. It never notes who it was chasing or why it stopped.

### Empty chest places

When you pass a known chest place in South or North Horn and no chest is there, the plugin notes the number of that place, once per visit. It records no route and does not send your position any more often than it already does.

### Weakness of an enemy

From 0.0.0.31. In the Occult Crescent, when an enemy near you carries the fire, ice, lightning or wind weakness that Occult Libra puts on it, the plugin notes that weakness with the enemy's own record, once per visit for each enemy type and level. This also happens when another player cast it. Who cast it is not read. What your plugin has seen is also kept in its settings on your PC, as enemy numbers and elements.

### Libra without a result

When you cast Occult Libra on an enemy and no weakness appears, the plugin notes the enemy type and its level, once per visit, so nobody keeps being asked to try it. Casts by other players are not looked at.

### Your own uses of a few finishing actions

When you use Lost Assassination, Lost Death, Death L or Eagle Eye Shot L, the plugin notes the action, the enemy type and level, its health before and its full health, the damage, whether the game said it was killed, had no effect or missed, where you and the enemy stood and which way both faced, and which essence you had. A few seconds later it notes whether that enemy died. Uses by other players are not looked at, and no name or number of another player is recorded. This is for working out how likely these actions are to work.

### Your tank stance

From capture revision 95: whether your Iron Will, Defiance, Grit or Royal Guard is on, with your other listed statuses. The code can also read your party members' stances, and their job, level, distance and damage at a kill; that is switched off in the published plugin and is not sent.

### Which of your characters

From capture revision 95: once per visit, a number for the character you are on (1 for the first one your PC saw, 2 for the next, and so on) and a random number for your PC's list, so levelling on several characters does not get mixed up; no name, no game ID and nothing made from them is sent. To know a character again, your settings file keeps a random number and, for each character, a scrambled mark made from it and the character's game ID. These stay on your PC.

### Stars respawning

Stars in Bozja and Zadnor take a little over 30 minutes to return. The plugin waits 35 minutes for them instead of 30, so the return is noted. It records nothing new.
