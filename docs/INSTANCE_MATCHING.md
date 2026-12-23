# Matching capturers in the same Eureka instance

Not a release blocker: two friends reporting the same spawn are two independent confirmations, which is wanted.

## What the client exposes

There is no readable per-instance id in Eureka:

- `Director.DirectorStartTimestamp` of the active public content director reads 0 in Eureka (live, 2026-11-08).
- `Director.ContentId` is the content row (the same for every instance of a zone).
- `UIState.PublicInstance.InstanceId` is for numbered overworld instances; it is not expected to be set in forays
  (unverified: kind 19 sends it when non-zero, so the raw store will show it if it is).
- The zone server number comes from the zone-in packet. See [zone server id](#zone-server-id-capture-revision-32).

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

## Zone server id (capture revision 32)

The earlier development hook used a signature scan and treated argument three as the packet pointer.
The installed API 15 ClientStructs binding for `PacketDispatcher.HandleZoneInitPacket` places the
packet second and a byte third. The original hook could miss the handler or read the wrong argument.
Both output paths already copied the cached number. Source inspection cannot establish which failure
occurred during a particular visit.

Both builds install the typed read-only hook as soon as configuration is available.
`Services/ZoneServerHook.cs` checks sharing and the incoming `TerritoryTypeId` before reading
`ZoneInitPacket.ServerId`. These are separate 16-bit packet fields. The dispatcher entity argument
passes straight through to the original and is never stored. `Core/ZoneServer.cs` supplies the nonzero
number to kind 19 (`situation.zoneServerId`) and kind 14 (`zoneServerId`) for the matching territory
across map changes. A new packet replaces the old pair. Opt-out and unload clear it.
If the address is unavailable the hook stays off and logs a warning. Loading or enabling sharing
after entry cannot recover a missed packet. No request is sent to the game.

### Two-client test before release

1. Start both clients with sharing enabled before entry. Check for "zone server hook on" in each
   Dalamud log. Include the release configuration and confirm `buildDev=false` on its batches.
2. Same instance: player A enters Anemos; player B joins A's party and enters through the same instance (party
   entry). Wait 2 minutes and note the clock time.
3. Different instance: B leaves and re-enters alone until B is in another instance (a different instance shows other
   NM timers or FATEs than A sees). Wait 2 minutes, note the time.
4. Repeat 2 and 3 in a second zone (Pagos) and once after a zone change inside the same run (leave to the base, come
   back).
5. Then a job checks RawIngest (counts only): in each "same" window both keys' kind 19 and 14 records have the same
   `zoneServerId`; in each "different" window they differ; no record carries it for a territory other than the client's last zone-in.
6. Repeat in the Southern Front and Zadnor. Confirm both kinds are populated after entry, absent
   after opt-out and re-enable until a fresh packet, and refreshed on re-entry. Check nearer and
   farther party members at the same defeat and pickup using the two recorder positions and counts.
7. Pass only if all shared windows have equal nonzero numbers and all separate windows differ.
   Missing values leave coverage unverified. Equal values in different instances rule out using the
   number alone. Until validated, use the offline rule below.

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
