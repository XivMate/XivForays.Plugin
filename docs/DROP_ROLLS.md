# Loot rolls still needed (not shipped)

For the maintainer's own build only: "212 of 300 rolls" at an enemy whose drops need more kills, in the game, in the box on
the map and in the window. Compiled only with `-p:RouteOnMap=true`, the switch of the [walk on the map](ROUTE_ON_MAP.md), so
no type, setting or text of it is in the published build (`FriendsAssemblyTests`).

- **Switch:** General, **Show kills needed for drops**. On from the start. The line under it says how old the count is.
- **File:** `%LOCALAPPDATA%\XivForays\drop-rolls\drops-<zone>.json`, written by `tools/coverage/drop_rolls.py` of the site
  repo, which also holds the rule and the targets. The plugin only reads it, looks at once in a new zone and then every 20 seconds, reads it again only when it changed, and sends nothing of it.
- **Own kills:** every own and party kill adds one roll at once. Its enemy track id is the one in the uploaded record, so
  it stops being added when the file has settled that kill, counted or not, or when the file is 15 minutes past it.
- **Nothing is shown** without a file, with a broken one, or with one older than an hour. A file that goes missing or breaks
  during a visit leaves the last good count in place until that is an hour old.
- **Known places:** the enemy gets a label in the game while rolls are missing. "Nothing to do here" is left out then.
  The map shows known places only with **Confirmed** ticked. The window lists the nearest known place of each such enemy.
