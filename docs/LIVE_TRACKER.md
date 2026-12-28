# Live tracker

A page shows what is up in this instance: for a second screen, a phone, or friends on a console. In every build, behind its own tick box,
**Live tracker**, in the home window. It is off until ticked (on in the maintainer's own build). Off, the game's lists are not read for it, and
nothing is sent; unticking ends a running tracker at once.

`/xivforays tracker`, or **Open live tracker** in the home window (`/xivforays`), where the whole tracker stands: its line with the code and **Start** / **Stop**, **Open live tracker** (with edit whenever the service gives the pass; a page that opens while it is still being checked only looks), **Copy link**, **Copy link with edit**, in Eureka the public ffxiv-eureka tracker, and **Use another tracker**. The addresses are under **Debug**.

Ticked, it runs by itself while **Share what I see** is ticked, and is off while it is not. **Stop** holds until **Start** is pressed, also over visits and restarts.

## What it does

1. In Eureka, the Southern Front, Zadnor and the Horns it looks at the game's FATE and engagement lists once a second, from coming in until leaving, and keeps what it
   saw in memory. **Open live tracker** starts the sending, with everything seen in this visit. Before the press nothing is sent.
   - By itself: while sharing is ticked the same happens once per visit, without opening the page. Unticking sharing stops it, and ticking it again starts it. After a refusal nothing starts again until the zone is left or **Start** is pressed. After a plugin reload it presses again, so the own last tracker comes back with one matching FATE (below).
   - In the Southern Front and Zadnor the same look also notes a star enemy that lies dead in view: its number and the second.
     The game shows a death only near the player, so one that falls out of sight is not told. It is sent only to a service that says
     it takes star enemies (`"stars":true`); an older one would refuse the whole message.
2. It asks our tracker service for the tracker of this instance, or for a new one, by the FATEs it sees. Their start second comes from the game
   server, so everybody inside has the same one. One FATE can agree by chance, so two must.
   - Bozja and the Occult Crescent: it asks at the first FATE. If a tracker has that one, its page opens as "checking", and nothing is written into it. The second
     FATE settles it, and is asked about as soon as it appears. If it was another instance, the window and the page say so.
   - Eureka: it asks when it knows two. In the first visit since the plugin was loaded it asks with one, because it may have been
     reloaded in the middle of it (next point).
   - After a reload it knows only what is running. The service knows the same upload key again for 10 minutes: one FATE that agrees
     shows its own last tracker, and if the service allows it, the plugin goes on writing there. If a later FATE shows that it is another
     instance, the service takes back what was written and the plugin looks again. Nothing is kept on this PC for it.
3. The page opens, if that took less than 15 seconds. Otherwise press **Open live tracker** again. The code can be read out, **Copy link**
   copies the address.
4. It sends changes until you press **Stop** or leave the instance. After that it is off until pressed again.

**Copy link** carries only the short code, which can look and not write. When the service gives this plugin the tracker's pass, **Open live tracker**
opens the page with it, so its player can press Pop and Done and correct a time there, and **Copy link with edit** copies the same address: whoever has it can
change times. The pass stands behind the `#`, which no browser sends to a server, is kept in memory only, and is in no log, record or setting. A
service that gives none: everything as before. While the page opens as "checking" there is no pass; press the button again once the window says "On."

**Addresses.** Nothing has to be typed: an empty tracker setting means our service (https://tracker.xivforays.com), and an empty
page setting means, in this order: the page the build was given (`-p:TrackerPage=<address>`, the maintainer's build), else the one named by
`https://beta.xivforays.com/live/tracker-page.json` (`{"v":1,"page":"https://..."}`; asked once after loading, only https on beta.xivforays.com
or xivforays.com, at most 200 characters). The page's address is not written in the source, so it can move without a release. Without an answer
the window says "The page isn't open to friends yet"; the tracker still runs and shows its code. Both can be changed under **Addresses**. The Southern Front and Zadnor work like
the Horns. It runs on inside Castrum Lacus Litore and the Dalriada: the zone's skirmishes go on appearing while you are in there.
Delubrum Reginae has no tracker.

## The visit before the press

- Kept: number, state, start and end of each FATE and engagement, and when a star enemy was seen dead, in memory only. Leaving, logging out or closing the plugin forgets it.
- At the press all of it goes to the tracker, at most 32 events a message. A FATE that began more than 2 hours 55 minutes ago is left out:
  the service takes none older than three hours, and would refuse the whole message.
- An end is said only when it was seen. What ended during a raid or a loading screen is "over" without an end.
- An engagement that ran twice is told as two runs. After Stop and a new press the ended ones are not told again.
- With an earlier pot in the tracker the page works out the next one by itself: the start of the last one plus 30:04.
- **The plugin loaded during a visit:** it knows what is running then (FATEs with their start, a battle with its beginning) and what comes after.
  What was over before stays unknown. The recording gets a new visit number with each load and leaves nothing on this PC in a build without
  the capture files, so there is nothing to fill it from.

## Times of a critical engagement

What the game calls `StartTimestamp` is the end of the present step, not its beginning (seen 26 Dec 2026: joining ends 3 minutes ahead, the
warmup 10 seconds, the battle 20 minutes, the tower's 60). It is sent as `until` in every step. `start` is only the beginning of the fight:
that end minus the engagement's length from the game's sheet, and only during and after the battle. While it can be joined or warms up there
is no start. The same when the length doesn't fit the time left. A battle can get more time on the way (Castrum, the Dalriada, the towers): it
keeps the beginning it had, and gets none when the plugin did not see it begin.

## What is sent

| | |
|---|---|
| To find the tracker | your data center, the zone, and the number and start second of the last 1 to 8 FATEs |
| While it is on | the zone, and for each FATE or critical engagement that changed: its number, state, start, end, and when its step runs out; for a star enemy that died, its number and when. The first time also those since you came in |
| Once a minute without a change | the same message with no event in it, so the page knows somebody is still there |
| In Eureka, once, if you put one in | the six characters of your ffxiv-eureka tracker |
| When you press **Make a ffxiv-eureka tracker** | that you pressed, and the zone. Our service then asks ffxiv-eureka for a tracker for that zone and writes the NMs and their pop times there. Anybody with its link can see them |
| When you press **Show public trackers** | your data center and the zone |

**Only to https://tracker.xivforays.com:** for now that service lets only listed players fill a tracker, so each of these
messages also carries a fingerprint made from your upload key (`X-XivForays-Tracker`). It cannot be turned back into the key
and cannot be used for uploads. Any other tracker address gets nothing of the key.

**Never:** names, character or account numbers, worlds, places, chat, how many people are there, the upload key
itself, the plugin's version. Like any website, the service sees the internet address of the connection.

It is separate from **Share what I see**: neither switches the other on or off.

## Make a ffxiv-eureka tracker (Eureka only)

**Make a ffxiv-eureka tracker** asks our service to make a real one for this instance. Our service fills it with every NM seen so far that popped
in the last two hours, and writes each new one there once, by itself, for as long as somebody with this plugin is in the instance. The plugin
itself never talks to ffxiv-eureka.

- **Copy link** gives the address everybody knows, `https://ffxiv-eureka.com/ID`: whoever has only that can look. **Copy password** gives the right to change it.
- **Open tracker** then opens our own page following that tracker with its password. ID and password stand behind the `#`, which no browser sends to a server.
  Before there is one, the button opens the live view as always.
- One instance has one, whoever presses and however often. All with this plugin in the instance get its ID and password.
- What somebody sets by hand stays: the service looks first and writes only where nothing stands or an older pop does. A reset stays too.
- When the answer is unclear nothing is tried again by itself: the window says so, and another press makes one.
- After leaving, the last one stays in the window to share, in memory only, until the next one is made or the plugin closes. Its password is in no
  log, record or setting.
- The button is there only when the service offers it.

## A ffxiv-eureka tracker of your own

In Eureka you can paste the link of a tracker, for example the one the Eureka Linker made (its copy button), or press **Use the one I copied**.
The clipboard is read at that press only, and anything but a tracker link is dropped. **Open it on our site** opens our page with that tracker.

While the live tracker is on, the ID also goes to others with this plugin in the same instance, who can then open it without copying anything.
The ID only lets them look: the password of a tracker you put in is never read, asked for or sent. If somebody else uses another tracker, both are shown, and yours stays
yours. While the live tracker is off, nothing is sent. The plugin forgets all of it when you leave the zone.

### Public ones

**Show public trackers** asks our service for the trackers that somebody made public for your data center and zone. Our service asks ffxiv-eureka: one press, one
question, at most one a minute for everybody together. Nothing is asked by itself. ffxiv-eureka sees our service and the data center, not you.

The site doesn't know which instance a tracker is for. **Looks like yours** is said only when two NMs in it popped within two minutes of when your plugin saw
them start. The comparing is done on your PC. Otherwise you pick, by its age and its NMs.

## When something goes wrong

- No answer: it tries again after 2, 4, 8 and so on up to 60 seconds, and then sends the latest state, not everything in between.
- During a loading screen, and for 5 seconds after it, a missing FATE is not reported as over. In the Baldesion Arsenal and the Forked Tower it pauses (not in Castrum or the Dalriada).
- The service doesn't know the upload key (403 `closed`; a tracker is filled by listed players only): the window says "Your key isn't on our tracker
  list yet. Ask us.", the log gets one line without key or code, and it asks again after 30 seconds, 1, 2 and then every 5 minutes. It stays on
  and goes on by itself once the key is accepted; a tracker it already had is kept. A tracker that is gone (404) is looked for again, and no
  answer keeps its own words.
- The service says this is another instance: it stops.
- One request at a time, never on the game's thread, 10 seconds at most, no answer over 64 KB. https only, except for a service on this PC.

## Not tried in the game yet

Everything here is tested against a made-up service (`LiveTrackerTests`). Still open in the game: the buttons, the steps of critical
engagements, the pause in raids, two players in one instance.
