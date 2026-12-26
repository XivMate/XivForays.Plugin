# Live tracker

One press, and a page shows what is up in this instance: for a second screen, a phone, or friends on a console. In the maintainer's builds
only (`XIVFORAYS_LIVE`: a development build or `-p:RouteOnMap=true`). The published build has no type, text or address of it.

`/xivforays tracker`, or **Live tracker** in the plugin's main window.

## What it does

1. **Open live tracker** starts it. It looks at the game's FATE list once a second.
2. It asks our tracker service for the tracker of this instance, or for a new one, by the FATEs it sees. Their start second comes from the game
   server, so everybody inside has the same one. One FATE can agree by chance, so two must.
   - Bozja and the Occult Crescent: it asks at the first FATE. If a tracker has that one, its page opens as "checking", and nothing is written into it. The second
     FATE settles it. If it was another instance, the window and the page say so.
   - Eureka: it asks when it knows two.
3. The page opens, if that took less than 15 seconds. Otherwise press **Open live tracker** again. The code can be read out, **Copy link**
   copies the address.
4. It sends changes until you press **Stop** or leave the instance. After that it is off until pressed again.

The page and the link carry only the short code, which can look and not write.

## What is sent

| | |
|---|---|
| To find the tracker | your data center, the zone, and the number and start second of the last 1 to 8 FATEs |
| While it is on | the zone, and for each FATE or critical engagement that changed: its number, state, start, end, and when its step runs out |
| Once a minute without a change | the same message with no event in it, so the page knows somebody is still there |
| In Eureka, once, if you put one in | the six characters of your ffxiv-eureka tracker |
| When you press **Show public trackers** | your data center and the zone |

**Never:** names, character or account numbers, worlds, places, chat, how many people are there, passwords, the upload key,
the plugin's version. Like any website, the service sees the internet address of the connection.

It is separate from **Share what I see**: neither switches the other on or off.

## A ffxiv-eureka tracker

In Eureka you can paste the link of a tracker, for example the one the Eureka Linker made (its copy button), or press **Use the one I copied**.
The clipboard is read at that press only, and anything but a tracker link is dropped. **Open it on our site** opens our page with that tracker.

While the live tracker is on, the ID also goes to others with this plugin in the same instance, who can then open it without copying anything.
It only lets them look: a password is never read, asked for or sent. If somebody else uses another tracker, both are shown, and yours stays
yours. While the live tracker is off, nothing is sent. The plugin forgets all of it when you leave the zone.

### Public ones

**Show public trackers** asks our service for the trackers that somebody made public for your data center and zone. Our service asks ffxiv-eureka: one press, one
question, at most one a minute for everybody together. Nothing is asked by itself. ffxiv-eureka sees our service and the data center, not you.

The site doesn't know which instance a tracker is for. **Looks like yours** is said only when two NMs in it popped within two minutes of when your plugin saw
them start. The comparing is done on your PC. Otherwise you pick, by its age and its NMs.

## When something goes wrong

- No answer: it tries again after 2, 4, 8 and so on up to 60 seconds, and then sends the latest state, not everything in between.
- During a loading screen, and for 5 seconds after it, a missing FATE is not reported as over. In a raid inside the zone it pauses.
- The service says this is another instance: it stops.
- One request at a time, never on the game's thread, 10 seconds at most, no answer over 64 KB. https only, except for a service on this PC.

## Not tried in the game yet

Everything here is tested against a made-up service (`LiveTrackerTests`). Still open in the game: the buttons, the steps of critical
engagements, the pause in raids, two players in one instance.
