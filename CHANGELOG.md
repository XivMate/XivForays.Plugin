# Changelog

## Unreleased (capture revision 25)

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
