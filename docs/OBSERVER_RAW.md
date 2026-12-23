# Raw recording in the local observer file (job 2044C, dev builds only)

File: `%APPDATA%\XIVLauncher\pluginConfigs\XivForays.Plugin\observer-<date>.<n>.log`, `.gz` once closed. The first line names the build: `capture=cluster-capture-2044C.2 commit=...`. Nothing here is uploaded, and a release build has none of the code (FriendsAssemblyTests).

## Two fields on the other lines
- `msg=M`: the server message being handled when the line was written. 0: none was (a notice shown later, a sample). A line written after its message was handled belongs to the next one or to 0.
- `grp=G`: the group. **One group is one game update.** The game handles every waiting message in one go per update, so messages with one `grp` were handled together. It is not the server's own bundle: one group can hold several bundles, and a bundle can only be split by an update boundary.
- The first lines of a file, before the first game update, have neither.

## New lines
They have no `seq`. `after=N` is the last order number handed out before them.

| hook | Meaning |
|---|---|
| `msg` | One inbound message. `op` type, `size` length (`-`: the game does not give it), `tgt` target, `raw` bytes in hex |
| `special` | Counts kept outside the bags (Bozjan Cluster 31135): `qty` new, `oldQty` before |
| `cur`, `sym` | Currency and moved-item messages |
| `mettle` | Mettle `current` and `needed`, read at each reward and enemy death |
| `ui`, `toast` | Windows and toasts for 8 s after a reward, at most 400 lines. Numbers only; `x` is text that was left out |
| `stat` | Every minute with traffic, and at close: `dropped` lines, `messages` seen, `rawLost`, `failures`, whether a limit was hit |

`inv` and `invu` lines now end with `oldItem` and `oldQty`, and also cover containers 2000 to 2999 (currency, crystals, key items).

## When `msg` lines are written
In the Southern Front and Zadnor, from 1 s before to 1 s after each reward (control type 517 with row 1232, 1233 or 4576, type 378, type 2101) and each enemy death, whoever killed it. That includes every Legion death. They are written late, so sort by `tick` or `msg`.

## Reading `raw`
Bytes 0 to 15 are the header: `1400`, type (2 bytes), 4 bytes, 4 bytes, server time in whole seconds (4 bytes, little endian). The body starts at byte 16. In a control message to the player (type 846 or 639) the body is the control type (2 bytes), 2 bytes, then the arguments, 4 bytes each.
- With `size=-`, `raw` holds as many bytes as the game itself reads of that type, so a tail the game ignores is not there. Types without a known length have 8 body bytes.
- `withheld:type`: spawns, chat, social, party, inspect, market and similar, and all scrambled types. `withheld:text`: the bytes looked like a name or chat.
- The type numbers are for game version 2026.11.25.0000.0000. On any other version no bytes are written.

## Gaps in `seq`
A step of 2 after a notice is normal: the packet ledger also takes a number for the notice and writes no line. Lost lines show in `dropped`, not in `seq`.

## Limits
Ring 8,192 messages and 8 MB, fixed. Raw text 1.5 GB per load. All observer files together 20 GB. At a limit the writing stops, chat shows a red line, and nothing is deleted.
