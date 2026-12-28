# Data capturing 1 to 60 checklist

The checklist window (`/xivforays checklist`) helps two players collect comparable elemental EXP samples at every Eureka level from 1 to 60 without doing the same test twice. Version 1 is local. Version 2 (design only, not built) lets a team share its ticks. Capture rules for every record kind stay in [CAPTURE_SPEC.md](CAPTURE_SPEC.md).

## Version 1 (built): local, auto-ticking

**Show the Eureka checklist** (Settings, General; on by default) turns the window off. Off, the command only says so; ticks stay and automatic ticks go on.

Everything below happens on your PC. The only thing that is sent is the numbers-only field mark of a manual button (kind 27, see below). Ticks are kept in the plugin settings under `ChecklistCounts`.

### Tasks at elemental level L

Wanted count: 3 for each kill row and each contribution row, 1 for the challenge log row.

| Task id | Row | How it ticks |
|---|---|---|
| 10 to 16 | Solo kill (not in a party, group size 1), enemy level L-1, L, L+1 to L+5 | Automatic |
| 20 to 26 | Duo kill (party of two, group size 2), same seven enemy levels | Automatic |
| 40 | Two solo players both hit one enemy for about 50 percent each, then one kills it | Button |
| 41 | The same with a tank stance on | Button |
| 42 | The same with only one player in stance | Button |
| 50 | Challenge log opened at this level and noted | Button |

Task id for a kill row is 10 (solo) or 20 (duo) plus the enemy level gap plus 1, so gap -1 is 10 or 20 and gap +5 is 16 or 26.

### Automatic ticks

A kill row ticks when the plugin has both of its own records for one kill:

1. Kind 13 own kill (`defeatBy` 1) with `enemyTrackId`, `enemyElementalLevel` and positive identity evidence (`enemyMatch` 6, or historical match 1).
2. Kind 25 elemental EXP gain with a clean link (`expSource` 1, `defeatBy` 1, `expLinkMethod` 1 or 2), the same enemy track in the same visit, and `groupSize`. Capture revision 16 leaves timing-only EXP links open, so they cannot tick a row.

The level L is `expLevelBefore` of the kind 25 record (else `playerElementalLevel`). The gap is the paired kind 13 enemy elemental level minus L. Only gaps -1 to 5 count, and only group sizes 1 (solo) and 2 (duo). Kind 13 itself has no group size, so the group size is taken from the linked kind 25 record. Either record may arrive first. One kill ticks once. Open links, weak single-name matches, fallback links, missing links, FATE and challenge rewards, and ambiguous or unknown EXP sources never tick.

### Manual ticks and marks

The four button rows tick by hand. A press records a kind 27 field mark and only then ticks, so the counts always match the records. If recording is off the window says so and changes nothing.

- Mark experiment: 40. Experiment 32 is the duo drop test and experiments 1 to 9 are older tests.
- Mark step: level * 100 + task id (level 1 to 60 gives 100 to 6099, inside the 0 to 9999 range).
- Example: the tank stance test at level 23 is `mark 40 2341`, the challenge log note at level 23 is `mark 40 2350`.

The same marks can be typed by hand with `/xivforays mark 40 <step>`.

## Version 2 (design only): team sync

Goal: both players see the team's ticks, so a row ticked by either player counts for both. Nothing here is built, and the server side is a separate job.

### Team code

Both players type the same short team code in the checklist window: 4 to 8 characters from A to Z and 0 to 9, chosen by the players. It is a shared label, not an account, and not a secret: anyone who guesses it can read and add ticks of that team, so the server must only ever hold numbers for it (no names, no text). The plugin upper-cases and validates the code locally and refuses anything else. The code is kept in the plugin settings only.

### New record kind 36: checklist tick

A tiny record sent through the existing observations upload (same batching, retry and opt-in), so no new send path is needed for uploading ticks.

| Field | Meaning |
|---|---|
| `kind` | 36 |
| `observedAtMs`, `visitId`, `territoryId` | Shared context, as for every kind |
| `checklistTeam` | The team code (the one new string field, 4 to 8 characters A to Z and 0 to 9; must be added to the payload privacy test list) |
| `checklistLevel` | Elemental level L, 1 to 60 |
| `checklistTask` | Task id from the table above |
| `checklistCount` | This player's count for that row after the change (an absolute count, not a delta, so a lost or repeated upload is harmless) |

One record per change. Kind 36 never replaces the kind 27 mark: a manual press still records its mark, and kind 36 follows. Capture revision rises by one when this ships.

### Server endpoint

Two routes next to `/observations`, same API key header and the same base URL:

- `POST /api/forays/checklist` with `{ team, level, task, count }` items (the batch of kind 36 records can serve as the source; a dedicated tiny body is simpler to rate limit). The server keeps, for each team code, level and task, the latest count per API key.
- `GET /api/forays/checklist/{team}` returns `{ items: [{ level, task, wanted?, byKey: [counts...] }] }` where each player appears only as a stable small index (0, 1, 2...) so no key is ever returned. The plugin adds the team's counts to its own and shows "you 2, team 3 of 3 wanted".

The plugin polls the GET once every 30 seconds while the window is open and the team code is set, and after each of its own changes. It needs a new method on `ApiService` that reads a response body (the current `Post` returns only an outcome).

### What a deploy needs

1. Server: the two routes on the friends branch of the web app, a Mongo collection (team, level, task, apiKeyHash, count, updatedAt) with a unique index on those first four and a time-to-live index on `updatedAt` (about 14 days), per-key rate limit, a cap on distinct teams per key, and rejection of any team code that is not 4 to 8 characters A to Z and 0 to 9.
2. Server: accept the new kind 36 and its fields in the observation ingest (unknown fields are kept raw today, so ingest works before the route exists).
3. Plugin: kind 36 and the new fields, the team code box, the GET method, capture revision plus one, documentation in CAPTURE_SPEC.md and WHAT_WE_COLLECT.md (state that the team code is shared with the server), tests (round trip, validation, privacy list), a release.
4. Order: deploy the server first (the plugin's GET returning 404 must simply leave the window local), then release the plugin.
5. Privacy check before release: the team code and the four numbers are the only new data; confirm the payload privacy test names the new string field and that the GET never returns API keys or player data.
