# Matching capturers in the same Eureka instance

Not a release blocker: two friends reporting the same spawn are two independent confirmations, which is wanted.

## What the client exposes

There is no readable per-instance id in Eureka:

- `Director.DirectorStartTimestamp` of the active public content director reads 0 in Eureka (live, 2026-11-08).
- `Director.ContentId` is the content row (the same for every instance of a zone).
- `UIState.PublicInstance.InstanceId` is for numbered overworld instances; it is not expected to be set in forays
  (unverified: kind 19 sends it when non-zero, so the raw store will show it if it is).
- The zone server id is not in any static struct we read; it arrives only in the zone-in packet (see "What other
  plugins use" below).

Kind 19 still records all three raw (`instanceStartTs`, `directorRowId`, `publicInstanceId`) in case a patch fills
them in, plus `currentWorldId` (the local player's own current world). Checked on the server (job 2210P, 22 Nov):
of 30,693 kind 19 records in RawIngest, 30,618 carry `currentWorldId` (from 0.0.0.13 on; 0.0.0.12 had none),
all carry `directorRowId` (5 distinct values: one per content, not per instance), and none carries `instanceStartTs`
or `publicInstanceId` (both are 0 in forays and sent as null). The typed collection MongoForayObservationBatch keeps
no `situation`, so these fields exist only in RawIngest `Item.situation`.

A foray instance holds players from many worlds: all worlds of a data centre, and since same-region matching
(patch 7.58, 10 Nov 2026, NA and EU; Duty Finder content) possibly worlds of other data centres in the region (not
checked in game for Eureka). So `currentWorldId` is a weak hint only: two visits on different worlds can share an
instance. Rule 1 below no longer requires the same world.

What other plugins use: EurekaHelper (snorux, `EurekaHelper/System/ZoneManager.cs` lines 44 to 52) hooks the
game's InitZone handler and reads the first two bytes of the zone-in packet as a server id (then the territory id);
people in the same instance see the same server id. It is not in any static client struct we read
(FFXIVClientStructs GameMain has territory, map and content finder fields only) and reading it needs a hook, which
this plugin does not use (read only, no hooks). See analysis/reports/plugin-robust-1122 in BestiaryGeneration.

## Offline rule (exporter)

Two visits (`visitId`, different API keys) are the same instance when all hold:

1. Same `territoryId`, and their time ranges (first to last record) overlap. Not the same world: an instance mixes
   worlds (see above); `currentWorldId` may only rank candidates (same world first).
2. At least one **server-timed event** matches: a FATE with the same id and the same `startedAt` (kinds 5-8; `startedAt`
   is the server's start second, so different instances practically never share it), or a critical engagement with
   the same id and `startedAt` (kind 12, Bozja / Zadnor / Occult Crescent).
3. No conflict: no FATE with the same id that both saw at the same time with different `startedAt`.

Fallback when neither saw a FATE start: two or more deaths (kind 3) of the same `layoutId` within 2 s of each other in
both visits, or two or more respawn appearances (kind 1 with `respawn`) of the same `layoutId` within 2 s.

Once visits are matched, records are deduplicated per instance by (`layoutId`, kind, time within 2 s) for enemies and
by (`gameId`, `startedAt`) for FATEs and CEs. Server-side clock offsets are taken from kind 19 (`eorzeaTime`,
`frameworkUtc` vs `observedAtMs`) before comparing times.
