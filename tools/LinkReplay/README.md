# Replay without the game

`LinkReplay` runs the plugin's own link code (the files in `XivForays.Plugin/Core`) on recorded or built cases. It needs
no game and no Dalamud. `check.py` plays the cases, compares the answers with the known truth and with another build.

```powershell
dotnet build tools/LinkReplay -c Release --artifacts-path <folder>
dotnet build tools/LinkReplay -c Release --artifacts-path <other folder> -p:Plugin=<other checkout>/XivForays.Plugin
python -B tools/LinkReplay/check.py <cases> --new <folder>/bin/LinkReplay/release/LinkReplay.dll --old <other folder>/bin/LinkReplay/release/LinkReplay.dll --max-wrong 0.5
```

- A change that makes links looser can stay under the limit. Always give `--old` too and look at the column "differ".
- Use `--only far2` for one kind of case, `--eureka` for experience, chain and item awards.
- The cases stay outside this repository. They hold numbers only: time, enemy type, item, and invented numbers for people.
- It covers the choice of the kill. It does not cover the hooks, the reading of game memory, the windows or the upload.
