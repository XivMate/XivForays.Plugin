# Matching capturers in the same Eureka instance

Not a release blocker: two friends reporting the same spawn are two independent confirmations, which is wanted.

## What the client exposes

There is no readable per-instance id in Eureka:

- `Director.DirectorStartTimestamp` of the active public content director reads 0 in Eureka (live, 2026-11-08).
- `Director.ContentId` is the content row (the same for every instance of a zone).
- `UIState.PublicInstance.InstanceId` is for numbered overworld instances; it is not expected to be set in forays
  (unverified: kind 19 sends it when non-zero, so the raw store will show it if it is).
- The number of the game server is in front of every message. See [zone server id](#zone-server-id).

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

## Zone server id

Kind 14 (`zoneServerId`) and kind 19 (`situation.zoneServerId`) can hold the number of the game server the visit runs on.

- **Different numbers: different instances.** The same number is no proof of the same instance: in the maintainer's own records
  visits to different zones share a number, so one server runs several. Use it to tell apart, and the rule below to join.
- **Absent is not "the same".** Fall back to the FATE starts.
- Revisions 32 to 67 read it from the message that brings the player into the zone, with a hook that was on everywhere. Revision 68
  does not have it. From 69 `Core/ServerNumber.cs` reads it inside the ticked zone, from the 16 bytes in front of an action message
  (kind 0x14, server number at 8, time in seconds at 12). It takes a number only when the kind and the time fit and two messages agree.
- Checked: the header number was the zone-in number in 20,098 of 20,098 messages of four visits, with one game version. That the
  game hands on the place 16 bytes behind the header was read in the game's file. Reading it through the action hook is not tried in the game yet.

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
by (`gameId`, `startedAt`) for FATEs and CEs. Before comparing times, line up the clocks with
`serverOffsetMs` (kinds 9, 13 and 36, from revision 51) or, for older records, kind 19 `eorzeaTime` against `observedAtMs`.
Both lag the server by about half a second; take middle values and allow 1 s either way (see `serverOffsetMs` in CAPTURE_SPEC.md).
`frameworkUtc` cannot do it: it is the PC's own clock.
