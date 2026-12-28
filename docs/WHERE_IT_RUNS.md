# Where the plugin runs

From capture revision 68. One switch (`Core/ZoneSwitch.cs`) turns every hook, listener and timer on and off.

**On:** when you enter a zone you ticked under **Record in**, with **Share what I see** ticked.

**Off:** when you go to another zone, untick the zone, turn sharing off or log out, and when the plugin closes.
A teleport inside the zone is not leaving: the zone stays the same, and rewards that arrive during its loading screen are kept.

| What | Runs in |
|---|---|
| Hook on actor messages (deaths, rewards, FATE steps) | ticked zones; Gangos for a thrown away appraisal |
| Hook on action hits (who hit an enemy, and the number of the game server) | ticked zones |
| Two hooks for appraisals (bag slot, result) | ticked Bozja zones, and Gangos with Bozja ticked |
| Game lines | ticked zones, Gangos with Bozja ticked, Kugane with its lockbox tick |
| Chat lines (rewards and system) | ticked zones, Kugane with its lockbox tick |
| FATE reward window | ticked zones |
| Bag comparison for lockboxes | ticked Eureka and Bozja zones, Kugane with its lockbox tick |
| Quest windows and NPC speech | ticked Eureka zones; Kugane and Rhalgr's Reach with the quest tick |
| Timers for enemies, FATEs and rewards | ticked zones, and what of them Gangos and Kugane need |
| Saving the checklist | every place in this table; off at once when you leave |
| Collector overlay | ticked zones, when one of its displays is on |

The Bozja tick includes Delubrum Reginae. **Delubrum Reginae (Savage) is not in it** (from capture revision 76): it is treated like any
other duty, with no hook, listener, timer or overlay, whatever is ticked. Nothing is recorded there, also no appraisals.
No Savage, Unreal or Ultimate duty is in any tick.

These raids are inside a field zone, share its zone number and are on with its tick: the Baldesion Arsenal (Eureka Hydatos), Castrum
Lacus Litore (Southern Front), the Dalriada (Zadnor), the Forked Tower: Blood (South Horn), and the Forked Tower: Magic with its
Extreme version (North Horn).

The timers run 15 seconds longer after you leave, to finish rewards that were waiting. They hook and listen to nothing.

**What stays on everywhere:**

- three notices from Dalamud: zone changed, logged in, logged out. This is how the plugin knows that you entered a ticked zone;
- drawing of the plugin's own windows, with one look at the ticks;
- the `/xivforays` command;
- sending what is still waiting, while **Share what I see** is ticked, and one line about memory in the log every ten minutes. Neither runs on the game's thread;
- the "Data capturing" window reads your level once a second while it is open.

**Only in the maintainer's builds:** the [live tracker](LIVE_TRACKER.md) looks at the game's lists once a second in Eureka and the Horns, from coming
in until leaving, and keeps ids and times in memory. It sends nothing before you press its button. Everywhere else it only hears that the
zone changed or you logged out. It has no hook, and it doesn't depend on the ticks. The published build does not contain it.

**How a hook stays out of the way.** No hook is made before your first visit to a ticked zone. A hook that was made once cannot be taken
out completely before the game closes: Dalamud leaves a jump in place that leads past the plugin. Each hook also looks at one flag before
anything else and passes the message straight on when it is off.

`ZoneSwitchTests` goes through every zone number with every set of ticks, and reads the built plugin file: it fails when a hook, a listener or
a frame job is started without the switch, or when a hook does anything before it looks at its flag.

## Seeing it in dalamud.log

When the number of hooks, frame jobs or listeners on this switch changes, one Information line says so, for example `[hooks] on 2, frame jobs 6, listeners 4` on entering and `[hooks] on 0, frame jobs 0, listeners 0, 15 s after leaving` once the closing timers have ended. Parts added or taken out inside a zone (a tick, sharing, the map overlay) are in the line at the next frame. Hooks are counted by asking each hook whether it is enabled. Frame jobs and listeners are counted from the parts that are on: listeners are game chat, game lines, the reward window, bag changes, the quest windows, and in a developer build the observer's. Not counted, because they are not on the switch: the checklist window's own job while that window is open, noticing a change of zone and logging in or out, and drawing the plugin's windows.

## What the log gets

By default dalamud.log gets errors, warnings that matter, start, stop, the `[hooks]` line and the `[memory]` line once an hour.
If something was slow or the packet ledger raised alarms, one summary is added to the memory line. "Full notes in the log"
(Debug tab, under Details, off by default) brings back the rest. Nothing recorded or sent depends on it.

Tick it before using anything that reads the other lines: in the game repo `tools/fieldwork/check_log.py`, and
`--dalamud` of `observer_merge.py` and `compare_act.py`, and `replay_links.py` (its dalamud-dev-lines.log); the pose lines of
CAPTURE_DESIGN.md, the map view line of COLLECTOR_OVERLAY_TEST.md and the Debug tab check of RELEASE_CHECKLIST.md.
