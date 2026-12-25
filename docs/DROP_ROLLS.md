# Loot rolls still needed (not shipped)

For the maintainer's own build only, and only in the Bozjan Southern Front and Zadnor (Eureka and the Occult Crescent have no count
plan yet): "212/300" beside the yellow diamond over an enemy whose drops need more kills, and in the
collector window. Not on the map. Compiled only with `-p:RouteOnMap=true`, the switch of the [walk on the map](ROUTE_ON_MAP.md), so
no type, setting or text of it is in the published build (`FriendsAssemblyTests`).

- **Switch:** General, **Show kills needed for drops**. On from the start. The line under it says how old the count is.
- **File:** `%LOCALAPPDATA%\XivForays\drop-rolls\drops-<zone>.json`, written by `tools/coverage/drop_rolls.py` of the site
  repo, which also holds the rule and the targets. The plugin only reads it, looks at once in a new zone and then every 20 seconds, reads it again only when it changed, and sends nothing of it.
- **Own kills:** every own and party kill adds one roll at once. Its enemy track id is the one in the uploaded record, so
  it stops being added when the file has settled that kill, counted or not, or when the file is 15 minutes past it.
- **Eureka:** a kill below the synced level, more than 7 above the own level, or with a level missing adds nothing. That is the
  rule of `_pays` in `drop_rolls.py`. No number is shown in Eureka or the Occult Crescent for now. In Bozja every kill adds.
- **No number is shown** without a file, with a broken one, or with one older than an hour. A file that goes missing or breaks
  during a visit leaves the last good count in place until that is an hour old.
- **The tick** needs a fresh count that is full. Without a count, or with an old one, a known place has a diamond without a number.
  The map shows known places only with **Confirmed** ticked. The window lists the nearest known place of each such enemy.
