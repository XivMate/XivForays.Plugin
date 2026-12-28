# Repository operating guide

Scope: the opt-in friends plugin. Checked 23 Nov 2026 on `feature/collector-overlay`. This guide describes source and validation; it does not authorize publishing or operating the game.

## Read by topic

| Topic | Document |
|---|---|
| Product, privacy, setup and build | `README.md` |
| What is recorded and sent | `docs/WHAT_WE_COLLECT.md` |
| What only the maintainer's own build has (a new `#if` goes there, or the tests fail) | `docs/OWN_BUILD.md` |
| Exact capture fields, limits and evidence gaps | `docs/CAPTURE_SPEC.md` |
| Capture structure and reasoning | `docs/CAPTURE_DESIGN.md` |
| Instance matching and uncertainty | `docs/INSTANCE_MATCHING.md` |
| Overlay checks | `docs/COLLECTOR_OVERLAY_TEST.md` |
| Release reference | `docs/RELEASE_CHECKLIST.md`, `.github/workflows/release.yml` |

Answer from these first. Update the matching document in the same change when behavior, capture rules, privacy or a finding changes. Keep confirmed decisions separate from proposals and test evidence. Do not invent a local decision history.

## Source work and privacy

- Work only within the current brief, on an authorized side branch. Keep `master` and release branches untouched. No push, force operation, rebase, reset, stash or merge to master/main. Never stage unrelated work or change repository configuration. Commit only when explicitly authorized, with the existing identity and no attribution trailers.
- Keep public files self-contained. Include no private feedback, reviewer names, internal workstation paths, credentials, personal capture data or private operational history. Use maintainer and Contributor A/B in examples and results. Write ranges as 0 to 9 and use no em-dashes.
- Capture data, game data and configuration are read-only during source review. Never open secret-bearing configuration or print keys, tokens, request bodies, connection strings, player names, identifiers or worlds. Use numeric synthetic fixtures for tests.
- Preserve opt-in boundaries and the bounded in-memory retry design. No disk-backed upload queue. Development-only diagnostics must stay out of release builds. The current-world matching hint is weak evidence, not proof of an instance. Kugane lockbox capture remains separately opt-in and off by default. Check the capture documents and implementation before changing these rules.
- Do not touch the game process, send commands or write memory during source/documentation jobs. Pure-logic tests do not validate native hooks. The zone hook still needs the documented two-client validation before release; do not report it passed without evidence.
- Stop and report blocked if a needed action is refused by the execution environment. Never bypass a refusal. No dependency installation under a no-install brief; missing restored dependencies are a stop condition. End any job-owned helper processes.

## Verified build and test interfaces

Use .NET 10, stable Dalamud API 15 references and existing restored dependencies. Serialize heavy work with other jobs. Run from the repository root only when the brief permits build outputs there.

```powershell
dotnet build XivForays.Plugin/XivForays.Plugin.csproj -c Release -p:Platform=x64 --no-restore
dotnet test XivForays.Plugin.Tests/XivForays.Plugin.Tests.csproj -c Release -p:Platform=x64 --no-restore --filter <selection>
```

A development build loaded by Dalamud belongs in the maintainer-designated main checkout and must produce `XivForays.Plugin/bin/x64/Release/XivForays.Plugin.dll`. A source worktree is not an alternate loaded-output location. If that output location is outside the brief's writable scope, report the conflict before building. If the DLL is locked, stop for the maintainer rather than manipulating the game or copying it elsewhere.

A local Release configuration still defaults to development capture. Add `-p:XivForaysDev=false` to validate release behavior. The three development diagnostic files are compiled behind `XIVFORAYS_DEV`; release behavior must not write them. Leave the optional developer scanner disabled unless the brief specifically requires it.

The release workflow's build is `dotnet build XivForays.Plugin.sln -c Release -p:Platform=x64 -p:RestoreLockedMode=true -p:XivForaysDev=false`, followed by `dotnet test XivForays.Plugin.sln -c Release -p:Platform=x64 -p:XivForaysDev=false --no-build --no-restore`. These are capability references; the build can restore and is unsuitable for a no-install brief without an approved arrangement. Publishing tags, releases and repository listings is maintainer work and is not authorized by these commands.

Report changed behavior, the matching document, targeted test results and remaining evidence gaps. Record source validation separately from release and in-game validation.
