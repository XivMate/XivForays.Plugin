# A walk on the game's map (not shipped)

For the maintainer's own build only. It draws a prepared walk on the game's area map, together with the overlay's marks.
Compiled only with `-p:RouteOnMap=true`. The published build never sets it, GitHub Actions refuses it, and `FriendsAssemblyTests`
checks the built file of a normal build for its types and texts.

Build: `dotnet build XivForays.Plugin/XivForays.Plugin.csproj -c Release -p:Platform=x64 -p:XivForaysDev=false -p:RouteOnMap=true`.
Tests: the same two properties on `dotnet test`. `XivForaysDev` is independent: leave it false for a build without the local capture files.

## Using it

Settings, **Debug**, **Route on the map**:

- **Paste a route** takes the clipboard. **Newest from folder** reads `routes.json` in the folder of the box. **Keep** remembers the
  folder in `route-folder.txt` in the plugin's configuration folder on this PC; the code holds no folder.
- **Walk** chooses one when there are several. **Back one** and **Next one** move the next number by hand. **Clear** takes the walk away.

The map display (**Enable Collector Map Overlay** under **General**) has to be on, and the zone ticked under **Record in**.

## Format

```json
{"v":1,"name":"Walk A","territory":1346,"map":1135,
 "points":[{"x":10.0,"z":-20.5,"n":1,"text":"What to do here"}],
 "line":[[10.0,-20.5],[60.0,-20.5]]}
```

World coordinates in yalms. A list of such objects is a choice of walks. `n`, `text`, `name` and `line` may be missing.
Limits: 2,000,000 characters, 60 walks, 300 points and 4,000 line corners a walk, coordinates up to 4,096 yalms, 90 characters of text.
Anything else gets a message, and the walk on the map stays.

## Rules

- A number is passed within 30 yalms, in order. Coming within 30 yalms of one of the two after it passes the ones left out, unless
  the way to the next number leads past that place anyway.
- After **Back one**, the numbers the player stands at wait until the player has left them.
- Drawn on the map the player is on, when it is the walk's map. 1135 and 1244 (North Horn above and below the lake) count as one: same
  scale and offset in the game's Map sheet.
- No hook, listener or timer of its own: it runs in the overlay's timer and map pass (docs/WHERE_IT_RUNS.md), so only in ticked zones.
- Files are read and checked on a worker thread after a button press. Nothing is sent.
