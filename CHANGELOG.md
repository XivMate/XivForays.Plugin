# Changelog

## Unreleased

- Uploads survive a server outage better: records are kept in memory and retried about once a minute until the server is back (before, a batch was given up after 8 tries and the queue held about 10 minutes of a busy session). The queue now holds about an hour, drops the frequent enemy position samples first, and nothing is written to your disk. The Debug tab shows the upload queue, and each upload says which capture revision made it.
- Eurekan light from a FATE: completing a FATE now records the light as coming from that FATE (its id and your gold, silver or bronze tier) instead of from nothing. It used to show no cause because only kills were looked at.
- Light that carries over into the next kettle yield is now worked out exactly (the bar runs 0 to 100), so those gains no longer show an unknown amount. A gain that fills the kettle shows the least it can have been.
- The local light table and light-gains.csv gain the source, FATE id, FATE tier and FATE name, and the least amount when the kettle filled.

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
