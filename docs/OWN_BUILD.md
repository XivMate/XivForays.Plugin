# What only the maintainer's own build has

Everything that is not on this list is in the friends' build too. `OwnBuildListTests` holds it: each `#if` of the plugin has a
line in [OWN_BUILD_PLACES.txt](OWN_BUILD_PLACES.txt) under one of these entries, or the tests fail. A new feature goes to friends
unless it is added here on purpose.

- **route**: a prepared walk on the game's map (`RouteOnMap`, [ROUTE_ON_MAP.md](ROUTE_ON_MAP.md)). It is made for the maintainer's own play.
- **local-lists**: "Use the lists on this PC". Only for trying a new list; the friends' build takes the list from the server.
- **party-kill-details**: what is read about the other party members: each one's job, level and distance at a kill, their damage on
  the enemy, and whether they have a tank stance on. One switch, `Core/PartyFields.cs`. Friends' builds don't send them until the
  owner says so.
- **quest-note**: `/xivforays quest <note>`, a typed note next to the quest records. In every build of the maintainer, never in the friends' one: a
  typed name the plugin does not know would be sent. The commands of each build stand in `Core/PluginCommands.cs`.
- **developer-notes** (`XivForaysDev`): local log files, raw recorders and extra debug lines and record fields,
  also a local coverage file and an unchecked game version for the light reading. They serve work on the plugin itself; the friends'
  build saves nothing on the PC but its settings.
- **built-in-weaknesses**: a weakness list inside the plugin itself. Friends get weaknesses from the server.
- **value-scanner** (`DevScanner`): searches the game's memory for where a value is kept. A tool for finding things out, not a feature.
- **starts-on**: two things every build has start on here and off for friends, each with its own tick box: the live tracker
  ([LIVE_TRACKER.md](LIVE_TRACKER.md)) and "Reset line in fights". In the owner's build the line also stays under "Show me what's known".
- **own-page-address**: the owner's build can be given the tracker page's address when it is built (`-p:TrackerPage=`). Other builds
  read it from a small file on our site.
