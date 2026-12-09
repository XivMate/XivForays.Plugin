# Language-free loot capture (job 1508P)

Design v2, 9 Dec 2026 15:28, after an Opus design review (v1 NO-GO) and owner input at 15:10, 15:18 and 15:19.
Branch `feat/packet-loot-1508P`, based on `fix/own-name-loot-1432L-ship` at a8b6d41.

## Goal

Item loot (kind 9) and FATE reward items (kind 24 `receivedItems`) come from game ids and numbers only: no chat text,
no names, any client language, any Name Display Type. The chat line stays as the fallback, paired so nothing counts
twice. Every item is tied to its kill or FATE by packets (dying enemy, FATE id), not by time alone.

## Evidence (read-only)

- Dev observer logs (all 33 files, 25 Nov to 8 Dec): every one of the 904 loot-channel item chat lines had a Dalamud
  LogMessage row with the same item within 300 ms: row 1232 (354), 1233 (263), 2072 (273), 2071 (14). Replaying the
  rows alone over two full sessions (6 and 8 Dec) gives the same units per item as the chat records, exactly.
- Parameters (item first): 1232 `[item, 0]` quantity 1; 1233 `[item, quantity]`; 2071 `[item]` quantity 1; 2072
  `[item, quantity]`. Game sheet (analysis/gamedata/LogMessage.csv): 1232 and 1233 "You obtain ... (Limited-time bonus
  activated!)", LogKind 62, second person only (the player's own pickups). 2071/2072 are the FATE reward rows.
- The plugin today knows only rows 657, 3538, 3599 as loot (never seen for items), so these four rows land in the kind
  23 notice net and the item comes only from the chat line.
- Mongo (foray_dev, read-only, 5 to 9 Dec, users anonymised): the user with 0 item records on 0.0.0.21 (gil only) has
  kind 23 records of rows 1232 (30), 1233 (16) and 2072 (13). The plugin receives the rows; only the chat line route
  fails there. This route recovers those items from the next release.
- Kill drops also send ActorControl 517 (a1 = the same row 1232/1233, a2 item) about 6 ms before the row, and a director
  109 sub 1 twin. Award lag after the death packet: median 0.4 ms, 99 percent 10 ms, max 74 ms (822 awards).
- FATE rewards send no 517. All reward lines of one FATE arrive in one frame (within 13 microseconds). The FATE end
  packet 2357 (a1 = FATE id) comes before the rows in 94 of 165 FATEs (up to 197 ms) and after them in 71 (14 to 73 ms).
  No reward group came more than 5 s from its 2357.
- Row 789 ("is added to your inventory", LogKind 57) also fires for coffer items: not loot, kept out.

## Build

1. **Rows as the primary route.** `LogNotices.LootRows` gains 1232, 1233, 2071, 2072 with a per-row parameter layout
   (item first; a missing or 0 quantity reads as 1); 657/3538/3599 keep their layout. They go through the existing
   structured path in `OnLogMessage` and `LootPairing` (Structured vs chat Fallback, by visit, item and quantity), so a
   pickup is one record whichever path comes first. Eureka recordable zones only (where the rows were seen).
2. **Kill link by packet.** The ledger pairs the row to its 517 (same row, same item, within the pair window) through
   the existing notice pairing (`IsPairable`, `Matches` in `PacketLedger.Link.cs`). The 517 joins `RewardKind` as kind 4,
   so `ComputeLink` gives it a link: one death packet in the 150 ms before and no FATE packet = Linked to that death
   (the dying enemy's entity gives the record's enemy, as for chain and EXP); several deaths = Grouped with every
   candidate, never guessed (D2); FATE packet = FATE associated. Kind 4 never consumes the death, so several award lines
   of one kill (crystal plus logogram) all link to it. The sub 1 twin gets no link and no record. The record carries
   the same `Pkt*` link fields chain and EXP records already upload, and one new field `pktOrderDeathSeq` (owner addition
   15:3x, area pulls): the death packet directly before the 517 in capture order with no other death between them, within the
   150 ms span, null when none; equal to the owner when Linked. In 62 of 62 multi-death bursts every award directly follows
   its death in packet order. The verdict and `OwnerDeathSeq` are unchanged (Grouped keeps every candidate and no owner).
3. **FATE id by packet.** For rows 2071/2072 the FATE is the unique 2357 within 250 ms either side of the row (the
   record waits about 300 ms in the existing burst hold for a 2357 that comes after). One FATE id: the record's
   `fateRewardId` hint, which `FateRewardTracker` already prefers (FateRewards.cs, `NoteLoot` passes
   `lootNotice.FateRewardId`). Two or more ids, or none: no hint and never the nearest by time; the existing rules
   apply. Hinted loot never needs the reward window to list the item: the window shows only 3 item slots (owner 15:19)
   and stays the source of rank, title, EXP and Poetics only.
4. **Overspill.** Late rewards: none seen; a row with no 2357 in its span is still recorded as kind 9 (never dropped)
   with no FATE id rather than a guessed one. Loot of kill A arriving after kill B's death: both deaths are in the
   award's 150 ms span, so it is Grouped [A, B], never given to B. Several award lines for one reward: each line is
   its own record with the same link or FATE id.
5. **Inventory check (diagnostic only).** Where Dalamud's inventory change event is already subscribed (Eureka, kind
   26), a loot row with a same-item bag gain within 500 ms counts as confirmed. Debug line only, nothing uploaded.
6. **Debug.** Technical details adds `Loot rows: taken T, paired with chat P, confirmed by inventory C of N`, beside the
   existing loot chat line.

## Upload changes

- Kind 9 from rows 1232/1233/2071/2072 carries `noticeRow` (row vs chat is already told apart by `noticeRow`), the
  `Pkt*` link fields, `pktOrderDeathSeq` (kill drop rows, capture-local like `pktCandidates`) and `fateRewardId` when the FATE id
  is unique. One new field name: `pktOrderDeathSeq`.
- Kind 23 records of those four rows stop (they become kind 9).
- Capture revision 23. Never uploaded: entity ids, names, text, containers, slots.

## Not in scope

Tomestones (row 2164 `[quantity, item]`), row 4592, Bozja and Occult (chat as today until their rows are checked),
HQ flags. Whether the rows still fire with loot hidden in every chat tab is untested (field test in the result).

## As built

- `LootIntake` (Core) holds the row and chat decisions and the pairing, so the tests drive the real code; the module only
  supplies game values. `PacketLootRecords` (Core) stamps the row at receipt (pairing with the 517 for 1232 and 1233) and, when the
  record leaves the burst hold, sets `defeatTrackId` for a Linked kill drop and `fateRewardId` for a FATE reward row.
- `FateRewardTracker.NoteLoot` still runs at `Emit`; `ReviseLoot` runs after the final stamp and gives the noted loot its FATE
  id (no item evidence needed) or drops it when it turned out to be a packet-linked kill drop.
- `IsUnmatchedPacket` no longer requires a pairing for kind 4: its balance is the item evidence (`NoteLoot`), as before.
  A row 1232 or 1233 with no award packet counts as an unmatched notice in the ledger alarms.
- The packet fallback restores `defeatTrackId` and `fateRewardId` if the packet path goes off before upload.
