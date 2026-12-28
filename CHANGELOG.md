# Changelog

## 0.0.0.32 (capture revision 95)

What changes for you:

- **`/xivforays` opens a home window:** whether it is recording (and what to press if not), when the last upload was, and **Your data on the web**. You paste your API key there, so you do not need the settings to begin. What the old window said about your job and map is behind **Debug**.
- **Signs over a living enemy stand at the middle of its body,** and the box behind their words is darker, so they can be read on a bright floor.
- **A known weakness also shows over a living FATE, skirmish or critical engagement enemy** when **FATE and engagement enemies** is unticked.
- **A place only old logs have** says "may be wrong" when our server doubts it. Once the server gives it up, it is not drawn.
- **Show the Eureka checklist** is a new tick box in the settings under General, on by default.
- **Where to stand to see a pack respawn now counts everyone nearby.** The choice **Count kills from** is gone.
- **Your API key shows as you type it,** no dots. **Browse on web** beside it in Settings opens your own page in your browser.
- **The game's log is much quieter.** **Full notes in the log** (Debug tab, under Details) brings the rest back.
- **A wrong word after `/xivforays`** now gets one chat line with the commands there are. Before, it opened or closed the window without a word.

- **Reset line in fights:** a new tick box under General. A line from an enemy you fight back to where it came from, with the yalms; at the limit it gives up.
- **Live tracker:** a new tick box in the home window (`/xivforays tracker`). See what is up in your instance on a second screen or a phone.
- **What is still missing comes about every minute,** not every three.

Both new tick boxes are off until you tick them. Your settings stay as they are.

**What the live tracker sends** (only when you tick it, and only while **Share what I see** is ticked): your data center, the zone, its events and their times, to our tracker service, with a fingerprint of your upload key. No names, no places.

**What it sends that 0.0.0.31 did not** (only while **Share what I see** is ticked):

- **Whether our list arrived:** with the record every 30 seconds, the date of the zone's list from our server that your plugin holds, or in one word why it holds none. No address and no name.
- **Your own uses of Lost Assassination, Lost Death, Death L and Eagle Eye Shot L:** the enemy, its health, the damage, what the game said, where you both stood and faced, your essence, and whether the enemy died. Never anybody else's uses.
- **Which of your characters:** once a visit, a number (1, 2, 3...) and a random number for your PC's list. No name, no game ID, nothing made from them.
- **Your own tank stance,** with your other statuses, to work out how EXP is shared.
- **Which cutscene ran,** as the game's own number, with your Eureka quest activity.

## 0.0.0.31 (capture revision 92)

What changes for you:

- **What we know and what is still missing comes from our server.** What you all send is counted there, and the plugin gets the result when you enter a zone and every three minutes.
- **Weaknesses in South Horn and North Horn.** A **question mark** means that nobody has cast Occult Libra on that enemy yet: cast it, the plugin sees the answer. It is on, under **Help us collect**. Tick **Show me what's known** and each known weakness shows as the game's own element icon. With **probably** beside it, only another level of that enemy has been seen.
- **How many kills we still need in Bozja and Zadnor.** A **yellow diamond** with **118/300** means 118 kills counted, 300 needed. Your own and your party's kills count at once.
- **Anything new we ask for** is a white square with its words, for example **kill at night**.
- **Spawn places we worked out have no blue X any more.** In South Horn and North Horn many places have a spawn nobody has seen, worked out from where the enemy stands around. Once our data file lists them, they look like known places and say **Place worked out.** A spawn you watch there yourself goes first.
- **Three event places in the Horns no longer show a blue X.** They were known from the start of the critical engagement.
- **Two kills by different players at the same moment** in the Southern Front and Zadnor: the plugin no longer guesses which one gave you the reward.

Your settings stay as they are.

**What it sends that 0.0.0.30 did not** (only while **Share what I see** is ticked):

- **The weakness on an enemy near you in the Occult Crescent** (fire, ice, lightning or wind), once per visit for each enemy type and level, also when another player cast Occult Libra. Never who cast it.
- **Your own resistance rank** in Bozja, Zadnor and Delubrum Reginae, as your elemental or knowledge level already is elsewhere.
- **With a reward in the Southern Front or Zadnor:** that two kills by different players came at the same moment.

## 0.0.0.30 (capture revision 91)

There was no 0.0.0.29.

What changes for you:

- **Signs instead of sentences,** the same in the game, on the map and in the settings. A sign with a ring means that something is missing there: a blue **X** is a spawn we don't know, an **hourglass** over a dead enemy is a respawn time we don't know. What is done has no sign.
- **Two switches under General.** **Help us collect** shows what is still missing and is on. **Show me what's known** shows the respawn timer and is off until you want it.
- **If you had the respawn countdown on, tick Show me what's known once.** Everything else you have set stays as it was.
- **Respawn timers in Bozja, Zadnor and the Occult Crescent too,** for example **Respawn 0:25**, also at places nobody knows yet. When the night or the weather an enemy needs is over by then, a moon, a sun or a cloud says how long until the next one.
- **One switch for what is up now.** **Only what's up now** counts for the map, the game and the list.
- **You choose the size of the signs:** Small, Medium or Large. They get smaller with distance.
- **New spawn places come sooner after you enter a zone:** at once, after 45 and 90 seconds, then every three minutes. One failed check no longer hides them.
- **Enemies show the level you know:** Knowledge level 45, Elemental level 29 or Rank III instead of Lv 100.
- **Night in South Horn and North Horn is 22:00 to 4:00,** and their weather enemies go by the forecast.
- **No marks for what walks with a player,** such as Persistent Pots and freed Happy Bunnies.
- **With too many map markers, the nearest ones to you are shown.**
- **What is recorded has a page of its own:** **Recording**. **Crowdsource data** is now called **Share what I see**.
- **Fragments from the Zadnor Wivre, Golem and Gagana are sent with their enemy.**
- **A new install also shows where to stand to see a pack respawn.** If you update, it stays as you have it.

**What it sends that 0.0.0.28 did not** (only while **Share what I see** is ticked):

- **With each enemy death near you:** each hit on that enemy with its time, amount and kind, and whether it came from you, your party, your alliance, another player or an NPC; the enemy's health and healing; how many players outside your party hit it. Its attackers are numbered 1, 2, 3, and the numbers start again with the next enemy. No names, no ids.
- **Your own position at each enemy death near you,** and with your pickups the time between the kill and its reward.
- **Every 30 seconds:** your party's number for the day and its size, the difference between your clock and the server's, and how many records the plugin had to drop.
- **Which skills an enemy type casts,** never at whom, and **which effects it puts on itself.**
- **Where an enemy gives up a chase,** how far that is from its place and how long it took, never whom it chased.
- **A known chest place in South or North Horn with no chest,** as the number of that place.
- **Your own Occult Libra that showed no weakness:** the enemy type and its level.
- **Which engagement, duel or encounter paid your job experience,** or that your job is at the highest level. In Bozja and Zadnor also whether you took part, and whether the holster quest is open.

The full list is in [what we collect](docs/WHAT_WE_COLLECT.md).

## 0.0.0.28 (capture revision 77)

What changes for you:

- **The plugin stays out of everything you did not tick.** Its hooks into the game and everything that listens for messages now start when you enter a ticked zone and stop when you leave it, untick it, turn sharing off or log out. Until now they ran everywhere from the moment the plugin loaded, also in other duties, where they looked at each message and passed it on. Only a few things stay on: see [where it runs](docs/WHERE_IT_RUNS.md).
- **Nothing of the plugin is on in Delubrum Reginae (Savage),** also with **Bozja** ticked, and nothing is recorded there. Delubrum Reginae itself stays as it was.
- **The collector overlay shows only in the zones you ticked** under **Record in**.
- **A drop you could not take still counts.** When your bag is full, you already have a unique item or a purse is at its limit, the item is now recorded as not received. A payment cut off by a full purse is marked.
- **Which kill paid can be told better.** Pickups carry the order of the game's messages around them.
- **Occult Crescent pot coffers are named more often:** also when the game's message that you opened it comes a moment late, or when your silver or gold is full.
- **NPC speech can no longer carry another player's name.** What an NPC says is sent only when the game's own files on your PC hold that line word for word, with your own name replaced. Any other line is recorded without its text. No player chat is sent; NPC speech is sent only when the game's own files hold the line.
- **No more short stall at the first kill or FATE after the plugin loads.** It took up to a tenth of a second.
- **Rewards during a teleport are no longer lost.** An item or currency that came while the screen was loading inside the zone was not recorded, mostly from a party member's kill. Kills, chains, experience and mettle of those seconds are now kept too. The pickups right before and after it lost part of their data.
- **An enemy that drops two different fragments at once now gets both.** Until now both pickups were sent without their enemy. This happens in Zadnor.
- **Fewer wrong spawn places.** When the game redraws everything around you at once, those enemies are no longer taken for newly spawned, on the overlay or in what is sent.
- **Fewer enemies on the overlay that you cannot just go and find.** Enemies that only come with a FATE, a skirmish or a critical engagement are now left out on the map, in the game and in the window. Tick **FATE and engagement enemies** under **General** to see them. They are recorded either way.
- **Pack watch no longer waits for enemies that have already respawned.** Some, like the sprites of the Southern Front, respawn a few yalms beside their last spot. Their circle now goes as soon as they are up.
- **Pack watch shows what is in range and the fewest stops.** With **Pack watch: ring at each spawn point** on, a circle is green and thick when you are in range and yellow and thin when you are too far. When one spot cannot reach all, it says "Stop 1 of 2: 7 of 10" and shows the second stop fainter. In range now leaves 9 yalms to spare.
- **Every appraisal of a forgotten fragment is recorded,** kept or thrown away. Until now only the thrown away ones were. This also works in Gangos, where nothing else is recorded. It follows the **Bozja** tick under **Record in**.
- **The collector overlay keeps getting new data** when the server stops in the middle of a download. Until now it could stay old until you changed zone.

**What it sends that 0.0.0.27 did not** (only while **Crowdsource data** is ticked):

- rewards you could not take (bag full, unique already owned, at the limit): the message's number and the item, and on a pickup that filled a purse its stock and limit;
- with your pickups: numbers for the order of the game's messages around the reward;
- for every run of reward messages to you, also a kill that pays only experience: each message's running number, type number and time of arrival, and the same for the message just before and right after;
- with your pickups, kills and enemy deaths: In a party, one number for your party is sent too. It is the same for everyone in the party and new each day. Party members without the plugin are part of it. No names are sent.
- what the game itself says at that moment, as numbers: your own reward messages, FATE messages, steps of the zone or duty, coffers near you being opened (never by whom), and objects you use;
- how often messages came that the plugin does not know, as their numbers and counts, without what they said;
- when the plugin could not read the game's messages for a while;
- with each enemy death: whether you, your party or a pet of yours hit that enemy, and the plugin's own number for it;
- lines about mettle you lose, ranks, levels and experience, as numbers;
- how many item, currency, mettle and experience rewards the game announced to you in this visit, and how many of them were recorded;
- with each forgotten fragment you have appraised in the Bozja zones and in Gangos: the fragment, the result and amount, whether the game threw it away, how many of that fragment you have left, the time, zone and map;
- how many forgotten fragments left your bags in this visit, and how many appraisals were recorded;
- with each enemy that comes into view: how many came and went at that moment, and how long ago you saw it die there.

**Read in another way:** the number of the game server your zone runs on. It used to come from the message that brings you into a zone, which needed a hook that is on everywhere. Now it is read inside a ticked zone, from the action messages the plugin looks at there anyway. It comes with the first actions near you.

Apart from two fragments at once, which drop goes to which enemy has not changed. The full list is in [what we collect](docs/WHAT_WE_COLLECT.md).

## 0.0.0.27 (capture revision 55; includes the changes made as 0.0.0.25 and 0.0.0.26, which had no release of their own)

What changes for you:

- **Your records are safer.** With a wrong or missing API key, or while the server is down, the plugin keeps your records in memory and sends them once it works again. A red line in chat tells you what to do. Records not sent when you close the game are lost, as before.
- **No files.** The plugin writes no files of its own on your PC. Dalamud saves its settings and keeps its own log.
- **No typed text.** The command `/xivforays quest <note>` is gone, because a player's name typed into a note could be sent. No player chat is sent; NPC speech can contain a name.
- **Bozja and Zadnor.** Pickups say which enemy, skirmish or critical engagement they came from when that is certain. Mettle from skirmishes and engagements is recorded, and so are lockboxes you open.
- **Occult Crescent.** Silver, gold and tomestones are recorded, and so is what you get from coffers, FATEs and critical engagements, with the source when it is certain.
- **Eureka.** Quest activity lists only the four Eureka quests.
- **Enemy deaths near you** are recorded with the enemy type and whether you, your party or someone else made the kill, never who.
- **Switching an area off** now also forgets what was seen there and was not sent yet. Switching it on again starts fresh.
- **Collector overlay.** The game markers, map markers and window each have their own switch under General. If you had hidden the overlay, it may show again once. Spawn places now show in the Bozjan Southern Front, Zadnor, South Horn and North Horn too.
- **After updating, the map overlay is off** unless you used the old one. Open `/xivforays config`, **General**, and tick **Enable Collector Map Overlay**. To see all known places, also tick **Confirmed** (off by default) and untick **Spawns now only** (on by default).

**What it sends that 0.0.0.24 did not** (only while **Crowdsource data** is ticked; if it was on, it stays on after the update):

- enemy deaths near you that the game tells your PC about, with the enemy type and whether you, your party or someone else made the kill;
- the difference between your PC's clock and the game server's, how many party members are within 30 yalms, and how far away the farthest one is (one distance, never who or where);
- mettle, the Bozja and Zadnor lockboxes you open and what came out of them, Challenge Log gil, and the fight a raid item came from;
- in the Occult Crescent: silver, gold, tomestones, phantom job experience, knowledge points, coffer contents, and which of a fixed set of Occult Crescent quests you have open;
- reward messages the plugin does not know yet, as numbers only.

As in 0.0.0.24, what quest NPCs say in Eureka is recorded. Your own name and the names of players you can see are replaced, but the name of a player out of view can remain if an NPC says it. The full list is in [what we collect](docs/WHAT_WE_COLLECT.md).

Most of the Occult Crescent changes were checked against recordings before release, with little play time in game.

### Details: added last (capture revision 41 to 55)

- In Castrum Lacus Litore, the Dalriada and Delubrum Reginae, items now name the fight whose coffer they came from. Until now they had no source, or in Delubrum could go to an enemy that happened to die a moment before. Items that fit neither stay without a source (capture revisions 52 to 55).
- Mettle paid at the end of a fight in these three raids is now recorded with that fight (capture revisions 54 and 55).
- Defeats, pickups and enemy deaths now carry the difference between your PC's clock and the server's, and defeats and pickups the distance to your farthest party member. This lets the records of two players who were in the same place be lined up later. Which drop goes to which enemy has not changed (capture revision 51).
- A drop names an enemy only when you, your party or a pet of yours hit that very enemy, its own attack came back to it, or the game names one of you as its killer. Any other kill near the drop is kept as a candidate, and the record says why (capture revision 48).
- In Eureka, when several enemies die within a moment, each drop now goes to the enemy that died straight before it. Until now those drops stayed open. Checked against recordings: 81 more drops named, none lost (capture revision 50).
- Gil from the Challenge Log in Eureka, Bozja and Zadnor now says so, with the number of the entry. It no longer counts as a possible kill reward or as part of a bunny coffer (capture revision 50).
- Zadnor fragments, memories and clusters follow the same rule as in the Southern Front. An item that comes long after a kill no longer goes to that kill (capture revision 49).
- Southern Front and Zadnor drops now name their enemy also while party members are away, when the item comes straight behind the death (at most 2 ms, nothing between) of an enemy that you or your party hit or killed. Until now those stayed at "likely" (capture revision 49).
- Coffers in the Occult Crescent no longer need to be your target when the items come. In the game that failed for several coffers in a row, and their contents stayed without a source. A pot or carrot coffer is now known by the game's own message that you opened it. For other coffers the game sends no such message: the plugin names the only one in reach, and leaves it open when two are in reach, a stranger stands at it, or a kill, a FATE or an encounter could have paid. The record says why. Checked against recordings only (capture revision 48).
- An item a FATE pays in the Occult Crescent, such as the field notes, now names its FATE also when something died just before. In Eureka the same goes for the few times the game stalled for a moment. A FATE's record no longer says that you did not get an item that did arrive. Checked against recordings only (capture revision 47).
- A reward line the plugin does not know yet is now kept as numbers, in every zone, so a new or rare item is not lost. So is mettle that cannot be tied to one engagement or skirmish (capture revision 47).
- In the Occult Crescent, silver, gold and items from a field coffer name that coffer also when the game sends them as an award, as in the North Horn. When a kill, a FATE or an encounter pays or ends in the same moment, they stay without a source (capture revision 46).
- The phantom job EXP of an Occult Crescent critical encounter now names that encounter (capture revision 45).
- A Bozja or Zadnor critical engagement that pays mettle and no item is recorded with its mettle. Not seen in a recording yet (capture revision 45).
- In the Occult Crescent, the items, silver and gold of a pot or carrot coffer now name that coffer. Before, only its gil was kept with it. When a kill, a FATE or another coffer pays in the same moment, they stay without a source. Checked against recordings only (capture revision 44).
- In the Occult Crescent, gold or an item after several quick kills goes to the kill the game names, instead of staying without a source (capture revision 44).
- In the Occult Crescent, a stranger's kill nearby no longer keeps a pickup from naming the coffer you opened (capture revision 44).
- In the Occult Crescent, an item is no longer given to your last kill when the game names no single kill for it (capture revision 44).
- A Eureka bunny coffer keeps its contents in its record when somebody kills an enemy nearby (capture revision 44).
- Opening a Southern Front or Zadnor lockbox is recorded, with what came out, under the same setting as the rest of the Bozja records. Kugane still has its own setting. An opening that gives another lockbox is left out, so the rates have a small bias. Not yet tested in game.
- In the Occult Crescent, payouts and items from a critical engagement now name the engagement when its end is seen up to 1.5 seconds before or after the payout, also when you had just killed something. Before, late ones stayed without a source. Checked against recordings only.
- In the Occult Crescent, a pickup taken from a coffer now says so and names the coffer it came from. Pot coffer records also list the silver and gold. Not yet tested in game.
- In the Occult Crescent, an item the game awards with a FATE's payout names that FATE. Not seen in a recording yet.
- Pot coffer and carrot hint records in the North Horn now name their pot FATE too. Only the South Horn's two were known before.
- In the Occult Crescent, FATE reward records no longer report phantom job experience as "not received".
- In the Occult Crescent, a pickup is left without a source when two things could have given it: a FATE and an engagement ending together, a kill whose notice is missing, or a coffer opened right after a kill.
- In the Occult Crescent, a FATE payout names its FATE also when you killed several enemies just before.
- Switching an area off now also forgets what was seen there and was not a record yet, such as a FATE reward that was still waiting, a running FATE, enemies and portals. Switching it on again starts fresh.

### Details: capture revision 27 to 40

- A wrong, missing or switched-off API key no longer throws records away while the game runs. A red line in chat says what to do, and the records are sent once the key works. A new key takes effect at once and no longer turns sharing off. Records from an earlier key that worked wait for that key, or for the button in the System tab.
- The memory for records that wait is larger: 64 MB, many hours of play. A red line in chat says when the server has been unreachable for five minutes and when the memory is full. Records that were not sent when you close the game are lost, as before.
- The plugin writes no files of its own any more. Dalamud saves its settings and keeps its own log. The public coverage files of the collector overlay are kept in memory; the old folder `coverage-cache` in the plugin's settings folder is not used any more and you can delete it.
- Your own name is now also removed from NPC speech when other letters follow it directly, as in Japanese, Chinese and Korean text or with a German genitive s. No player chat is sent; NPC speech can contain a name.
- In the Occult Crescent, silver, gold and tomestone payouts are recorded once each, and drops and payouts carry the game's own order number when the game sends one. Phantom job experience, knowledge points and items you cannot carry more of are recorded too. Not yet tested in game (capture revision 40).
- Enemy death records add a second killer category when the game leaves the first one empty. Drop links do not use it (capture revision 40).
- In the Occult Crescent, pot coffers and carrots are recognised, coffer and hint records name the pot FATE when certain, and receipts, FATE rewards and your own critical engagement ends list your open Occult Crescent quests from a fixed list. Not yet tested in game (capture revision 39).
- Quest activity names only the four Eureka quests. Every other quest is left out of it. Bozja pickups and defeats still list your open relic weapon quests. Earlier versions sent all active normal quests with their steps (capture revision 36).
- In the Bozjan Southern Front and Zadnor, a late second reward no longer moves to an older kill, For Want of a Memory no longer switches off the drop check for other items, and a defeat whose name fits two enemy types stays unknown. Each linked pickup records how long after the kill it came (capture revision 36).
- In the Bozjan Southern Front and Zadnor, rewards from skirmishes, critical engagements and FATEs record whether you had High Morale when the reward arrived (capture revision 35, read time fixed in 36). It raises the mettle you earn.
- Pickups from kills in your party now link for clusters too, your own kills in packs are matched to their death packets, and the party size counts you (capture revision 34).
- Capture revision 33 links item pickups in the Bozjan Southern Front and Zadnor to your own kills or a party member's kills. The link records the killer category without identifying the party member.
- Capture revision 32 records enemy death packets even without a defeat notice. Defeat and pickup notices include your position and party counts. Both builds can report the zone server number on entry. Instance matching still needs a two-client check.
- Kill, drop and chain notices no longer depend on the client language where the game gives a numbered message (capture revision 31).
- The main window and Debug tab warn when your loot or defeat lines go missing. Check Log Filters in Character Configuration and enable the affected messages. The recording heartbeat reports each channel's status as a number when known (capture revision 30).
- A stalled writer or failed capture tick can no longer build up unlimited diagnostic lines, unresolved EXP defeats or pending light gains. FATE reward notices now expire even if finishing a reward fails.
- Failed starts clean up workers and hooks. The expanded Debug enemy table reuses formatted rows between one-second refreshes.

## 0.0.0.26 (capture revision 26, no separate release; first published in 0.0.0.27)

- In the Bozjan Southern Front and Zadnor, we keep your pickups and skip the link rather than guess which enemy or event gave them. Debug counts numbered pickup notices. A loot line alone stays separate.
- In those two areas, defeat notices keep the killer category and can now identify the enemy type when all nearby enemy deaths agree, even after the enemy disappears. This leaves individual kill and drop links unchanged. Notices omit damage and chain. Reward windows show what was listed and leave payment unknown.
- Outside those two areas, when several enemies of the same name die together, defeat notices can now identify each enemy from matching death packets in order.
- Pack watch follows your kills and your party's kills by default. Choose **Everyone nearby** in Advanced to include other players.
- The best spot clears when the last enemy respawns, even without a spawn map. Confirmed points no longer move it.
- With coverage in the Southern Front and Zadnor, the area map groups nearby points into camps. Hover for enemy tasks or zoom in for individual points. Area sightings never guide you to an exact spawn. Development builds can preview a local coverage file.
- Live markers in Bozja and in Eureka without a spawn map distinguish a single spawn check from the many kills needed for drop rates. Map tooltips and window rows explain each task.
- The collector window shows when the server accepts local confirmations and explains when to expect a site map update.
- Overlay settings version 3 switches off the single-point watch and photo rings and hides their checkbox. Pack watch keeps its best spot and optional rings.
- Debug opens with a short summary including recording, uploads, errors and Bozja pickup counts. Expand Details for diagnostics. Light gains appear only in Eureka.
- The Debug summary shows who got the last kill and where the last pickup came from this visit, with local times.
- An active Eureka scan now shows nearby enemies in the game and on the area map even when the spawn catalogue is missing or empty. Respawn clocks keep counting down. In Anemos, Pagos and Pyros, a stale map agent value no longer hides the correct field map.
- Pending defeat notices share one visible enemy scan per retry tick. Unrelated notices skip extra processing outside Eureka and after the notice limit is reached.
- A record that cannot be encoded for upload is skipped and counted as invalid in Debug. Other records in the batch still go through.
- Advanced sliders apply live and save on release or when you leave the tab. Checkboxes still save immediately. Automatic checklist updates save together once per frame.
- The collector loads cached coverage in the background, skips marker preparation while the area map is closed and checks spawn conditions only when needed.
- Choose the Collector Game Overlay, Map Overlay and Window separately in General. New installs start with game and map on and the window off. Close window now leaves the other displays alone. Advanced holds display options, combat hiding, Capture pass and Bozja quests.
- Upgrading clears the old Hide overlay setting once. Previously hidden displays may return. An old master switch set to off keeps all three off. Saved filters, sizes and the combat preference carry over.
- Without a spawn catalogue, the Southern Front and Zadnor now show nearby enemies and local death spots on the area map. Game markers show enemy names and levels when known, time since death and local confirmations. Enemies standing close together keep separate markers. Missing catalogues are checked again on the normal slow schedule.
- The collector window and Advanced show how many markers reached each display and why a display is empty. The area map uses the Map sheet for scale even if the map agent has no scale yet.
- Fixed a Pack watch error that could interrupt drawing. The window, game and map now draw independently, repeated errors are limited and map data is retried after a failed lookup.
- Privacy (capture revision 26): chat and notice handlers check the message type before reading anything; private chat is never read. NPC dialogue from unrecognised named speakers is skipped. Numeric game notices and quest notes stay.
- Turning off an area drops its waiting uploads; turning off sharing drops all waiting uploads.
- Only the friends API and services on this computer receive the API key.
- Lockbox recording skips changes involving storage outside the four main bags.
- The development observer starts off and development logs rotate automatically.

## 0.0.0.24 (capture revision 25)

- In the Bozjan Southern Front and Zadnor, every recording heartbeat now includes the capture revision, even when loot listening is off.
- Kills in those two areas now omit `outsiderTouched` when player attribution is unclear, including a zero-damage action after a party hit. Known NPC actions do not affect the answer. An outsider's Provoke still counts. Eureka is unchanged.

- In the Bozjan Southern Front and Zadnor, your pickups and your own and party kills now include accepted Resistance weapon quest numbers and steps by default. Under **Bozja quests**, switch from **Relic quests only** to **Full journal** to include all accepted normal quests. These kills also include your current critical engagement when known.
- In both areas, key item pickups keep their full item numbers when matching game messages, chat links and awards. They skip the inventory check.
- Bozjan Southern Front and Zadnor: Bozjan Clusters are now recorded (message row 4576; no earlier build saved them), and Forgotten Fragments and other item pickups are read from the game's message rows.
- Every item record in those two zones says what gave it (`lootSource`): an enemy, a skirmish, a critical engagement you were in, or not known. It is decided once, when the pickup is complete, from packets only. An enemy is named only when exactly one died right before the award, and nothing is tied to a kill by time alone there any more. The Debug tab (Technical details) counts them on a "Bozja drops" line.
- Item loot (kind 9) in Eureka is now read from the game's own message rows 1232, 1233, 2071 and 2072 (item id and quantity), so it no longer depends on chat text, client language or the Name Display Type. The chat line stays as the fallback, paired so a pickup is one record. These four rows stop being kind 23 records.
- A kill drop is tied to the dying enemy through the game's item award packet, as chain and EXP already are: one death gives `defeatTrackId` and the `pkt*` link fields, several deaths stay grouped with every candidate. New field `pktOrderDeathSeq`: the death packet directly before the award packet. A FATE reward item takes its FATE id from the FATE end packet within 250 ms, and an item with a FATE id counts in the FATE reward record even when the reward window does not list it.
- The Debug tab (Technical details) shows a second loot line: rows taken, paired with chat, confirmed by inventory, and rows that came after their chat line left the hold. Display only, never uploaded.
- Item rows are assigned to FATE rewards by one rule: only by a FATE id taken from the FATE end packet within 250 ms. A row with a FATE id goes only to that FATE, a reward row without one is never given to any FATE, and kill and coffer rows (1232, 1233) never. A kill drop's enemy is resolved when its row arrives, and the FATE end packets are kept apart from the packet ledger, so a zone change inside the 1 s hold loses neither. A FATE reward record is sent 1 s later than before so an item at the very end of the reward period still reaches it. A chat line that comes before its row takes the row's kill link and FATE id while it is still held; a row more than 1 s after its chat line is only counted. One death owns a kill award even with a FATE broadcast nearby.

## 0.0.0.23 (capture revision 22)

- Item loot (kind 9) is now recorded in every client language. Before, an item pickup was only read from English chat text, so a game client in another language uploaded gil and no items. For a client that is not set to English, the loot channel from the local player with one item link is now an item pickup; only the item id and the quantity are kept, as before. An English client takes the line "You obtain ..." as before, and also your own name in place of "You" (see the next items). No new data is collected.
- The Debug tab (Technical details) shows three numbers for loot chat lines: seen, taken, refused. Display only, never uploaded.
- Item loot is also taken when the chat shows your own name instead of "You": with the Log Window "Name Display Type" set to anything but Full Name, the game writes "[your name] obtains ..." with the name as "First L.", "F. Last" or "F. L." (the full name form is taken too). Only lines the game marks as yours are taken, so a party member with the same short name is not counted. Before, such a client uploaded gil and no items. The name is compared on your PC only and never kept or sent. The Debug loot line also counts refused lines the game did not mark as yours ("not own").
- The level before and after on EXP records now come only from the local player's level-up notices: a level notice is used only when the gain wrapped the EXP bar (total after below the amount) or the level read from memory went up, and it must start at your own level. A party member at your level who levels up no longer leaks into them.
- A challenge log EXP gain (row 3780 in the same second, bonus 0) is labelled source 4 (challenge) instead of 3 (ambiguous), also when a kill gain with a chain bonus came within 60 ms. Two bonus 0 gains in the same second stay 3.
- The roster flag on EXP and chain records (`burstIncompleteRoster`) now looks at the member's effective level, so it is no longer always set in parties.
- The level sync window flag (`syncWindow`) is not reliable in Eureka yet; use `playerElementalSynced`. In Eureka the game's own level sync state reads synced all the time (the zone's job level sync), so from this build the flag ignores it there and follows rows 618 and 619 and the 60 s prompt window only. Kinds 13 and 25 now agree for the same kill in Eureka. Outside Eureka the rule is unchanged.

## 0.0.0.22 (capture revision 20)

- Any action by a player outside your party on an enemy (including a taunt or other action that does no damage, and their pets or chocobos) now marks the kill as touched by an outsider. New numeric fields: first touch (you, party, someone else) and the count of outsider actions.
- An outsider holding the enemy's combat claim at death also marks the kill.
- Kill and EXP records carry a level sync window flag (synced, or within 60 s of the level sync prompt in a party). A flag only.
- The level sync window flag clears on row 619 and on a zone change (the first build left it at 1 on every kill after one missed row 619). The 0.0.0.22 note that it also clears when the live level sync state reads not synced did not hold in Eureka, where that state is always synced; see 0.0.0.23.
- Quest variables: every quest change carries the quest's six variable bytes, and a change of those bytes inside one sequence is recorded (quest change 4).
- The challenge log notice (LogMessage row 3781) is recorded as a quest change (quest change 5).
- The checklist now ticks at the kill notice and the defeat resolve instead of after the FATE and burst holds, so counts update faster.

## 0.0.0.21

- Eurekan kettle light: the packet baseline is kept across zone changes in the same recording session for the same territory and director, so the first gain after returning can use it.
- Full-kettle 0/0 updates no longer become the baseline. They use amount kind 5 (full, no change) with no gain amount when the known kettle value is full.
- Defeat and linked reward records now carry damage totals for you, your party, outsiders and unknown sources, plus enemy maximum HP, coverage and capture status. Numbers only, never who dealt the damage. The read-only action-effect hook is shared with development diagnostics; damage-over-time ticks are not counted. Local replay adds per-kill damage rows.
- Light and EXP records of the first kill of a chain (chain number 0) now carry the chain number from that kill's own chain packet, as the defeat record does.
- The Debug tab light table now shows the chain number from the kill's own chain packet when the packet path is on, and the unmatched packets alarm no longer counts item use (your own item-use action seen within one second) or a bag stack decrease as a loot gap. A stack that moves between slots still raises the alarm once.
- Eurekan kettle light: the kettle value reading is now switched on for game version 2026.11.25, which was checked against the screen (bar, yield, rollover and feeble amounts).
- Every record now carries a session key, sequence and monotonic tick. Paired light uses packet amounts, ownership follows packet order with conservative grouping, and a settle step reports unmatched evidence and balance alarms. EXP uses packet values and defeats retain the enemy state snapshot at death. Packet ticks and candidate/FATE keys accompany verdicts; an off path restores fallback values at enqueue.

- Capture revision 18 fixes three live finds: a bunny coffer first seen up to 40 yalms away (was 20) and bunny coffers served as event objects now pair with the found notice; gil received from a coffer ("You obtain N gil.") is recorded as item 1 in kind 9 and kind 29; and a capped currency notice without an item link (poetics) now moves that currency from paid to not received with reason 1 in FATE rewards.
- Capture revision 17 adds the kill's chain number to loot linked to a kill and marks receipts that arrived in a different chain tier.
- The Debug tab shows upload and recording status, queued and lost records, and capture problems at a glance. Developer builds also show the local recorder's status. Existing diagnostics are under **Technical details**.
- Capture revision 16 keeps timing-only EXP links open and preserves competing defeat and challenge candidates. Chain ends preserve defeats near an uncertain restart. A FATE finish supplies a loot candidate, and the player's reward window can confirm the item.
- Defeat notices keep conflicting death evidence open, and checklist ticks require a positively identified enemy and a confirmed EXP link. Eureka notices with an incomplete burst window keep their receiver totals and are excluded from per-enemy fits.
- Added `/xivforays checklist` to track Eureka samples at elemental levels 1 to 60, with automatic kill counts and manual field marks.
- New command `/xivforays quest <note>` records a short quest note (kind 31) with the quest context, your name redacted.
- Capture revision 12 records Eureka NPC interactions and dialogue, quest step changes and cutscene timing. Kugane and Rhalgr's Reach use a separate setting that starts off.
- Capture revision 11 records bunny coffer discoveries and matches them to nearby coffers and received loot when the timing fits. It also records carrot hints and related bunny notices as numbers.
- Treasure records now include the game's object ID. Bunnies are recorded on first sight and again if they leave view and return.
- Capture revision 10 records elemental EXP separately in FATE rewards. When an elemental EXP gain uniquely matches a successful Eureka FATE's reward amount, the gain is linked to that FATE. Gains near a successful FATE remain ambiguous when every candidate amount is zero or unknown.
- Developer builds include elemental EXP in the local FATE reward window line and keep a raw numeric snapshot. The snapshot skips name and pointer bytes and is never sent.
- Added a dev-only local observer for comparing kill, action, inventory, spawn and event order with existing fieldwork records.
- Dev-only field-work recorder: LogMessage rows, sanitised chat, party snapshots, object appear and disappear edges and target changes in the local observer file, per-load files with gzip of closed files. Never uploaded; release builds unchanged.

## 0.0.0.20

- Uploads survive a server outage: what the plugin has recorded is kept in memory and sent again about once a minute until the server is back, instead of being given up after a few tries. It holds about an hour of play. The frequent monster position updates are kept apart and dropped first, so kills, drops and FATE rewards last longer; if the server stays away even longer, the oldest records are dropped. Nothing is written to your disk for this. The Debug tab shows how many records are waiting and whether any were dropped.
- The plugin no longer writes its log files (fate-rewards.log, light-gains.log, light-gains.csv) to your PC. Only its settings, and the public coverage files while the collector overlay is on, are kept in its folder.
- Eurekan light from a FATE: completing a FATE now records the light as coming from that FATE (its id and your gold, silver or bronze tier) instead of from nothing. It used to show no cause because only kills were looked at.
- Light that carries over into the next kettle yield is now worked out exactly (the bar runs 0 to 100), so those gains no longer show an unknown amount. A gain that fills the kettle shows the least it can have been.
- The light table in the Debug tab shows the source, FATE id, FATE tier and FATE name, and the least amount when the kettle filled.
- Lighter on the game: the plugin times its own work every frame and warns in the log if any step takes longer than 2 ms, and shuts down more cleanly when it is unloaded.
- The collector overlay is hidden while you are in group pose.
- Each upload now says which version of the capture rules made it (capture revision 7).

## 0.0.0.19

- FATE rewards: for each FATE you complete, the plugin records the FATE's id and level, your participation rank (gold, silver or bronze), the rewards the game lists, every item you actually received (so rare drops can be counted per player), whether any listed item did not arrive (for example a full inventory), your job and level, your elemental level and your party size. Numbers only: no names, no chat text. Items you received that the reward window does not list are kept and marked as such, and each record notes whether the FATE was in Eureka, Bozja or the Occult Crescent. The reward window is only checked when the game opens it, or for a few seconds after a FATE you stood in has ended, never constantly. A numbers-only copy is also kept in `fate-rewards.log` in the plugin's own folder.
- Lighter on the game: the Baldesion Arsenal portal scan runs every 5 seconds instead of every second, the FATE scan every second instead of every half second, and your foray state is read every 2 seconds instead of every second. Treasure and monster scans reuse what they looked up and allocate less. Nothing new is recorded and nothing recorded is dropped; a portal that appears is noted up to 5 seconds later than before.

## 0.0.0.18

- Eurekan kettle light (Pagos and Pyros): the plugin now records each light you collect, how much it added to the kettle, and what caused it (a monster kill or a FATE). Numbers only, no chat text.
- Baldesion Arsenal portals (Hydatos): when a blue or red Aetherial Node appears or goes away, its colour, where it is and when.
- Weather is now recorded two ways: the weather worked out from the time and the zone's weather table, and the weather your game is showing. They can differ, for example while a Hydatos notorious monster changes the sky.
- Your Eureka EXP buffs (Elemental EXP Up, Elemental Blessing, Elemental Harmony) are included in your foray state.
- Baldesion Arsenal portals are now actually recorded: the portal sampler was never being called, so no portal records were produced before this fix.
- Collector overlay: weather conditions are judged against the calculated weather, not the weather shown on screen, so a Hydatos notorious monster changing the sky no longer hides or shows the wrong monsters.
- No change to what is never sent: no names, no other players, no chat, nothing outside foray zones. See docs/WHAT_WE_COLLECT.md.
