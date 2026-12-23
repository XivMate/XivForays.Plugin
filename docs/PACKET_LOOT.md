# Language-free loot capture

## Current scope

From capture revision 31 all recorded forays accept personal item rows. Only Eureka uses the
packet links described here. Occult Crescent and Delubrum Reginae take the same IDs and amounts
but keep separate source rules. The two Bozja fields use their own intake. See the
[capture specification](CAPTURE_SPEC.md#defeat-exp-chain-and-loot-notice-linking).

## Eureka goal

Item loot (kind 9) and FATE reward items (kind 24 `receivedItems`) come from game ids and numbers only: no chat text,
no names, any client language, any Name Display Type. The chat line stays as the fallback, paired so nothing counts
twice. Every item is tied to its kill or FATE by packets (dying enemy, FATE id), not by time alone.

## Evidence (read-only)

- Observer logs from development sessions: every one of the 904 loot-channel item chat lines had a Dalamud
  LogMessage row with the same item within 300 ms: row 1232 (354), 1233 (263), 2072 (273), 2071 (14). Replaying the
  rows alone over two full sessions gives the same units per item as the chat records, exactly.
- Parameters (item first): 1232 `[item, 0]` quantity 1; 1233 `[item, quantity]`; 2071 `[item]` quantity 1; 2072
  `[item, quantity]`. The game's LogMessage sheet: 1232 and 1233 "You obtain ... (Limited-time bonus
  activated!)", LogKind 62, second person only (the player's own pickups). 2071/2072 are the FATE reward rows.
- Before revision 23 the plugin knew only rows 657, 3538, 3599 as loot (never seen for items), so these four rows landed in the kind
  23 notice net and the item came only from the chat line.
- The rows carry ids and numbers only, so client language and Name Display Type do not change them; only the chat line
  route depends on text. Whether they still arrive with the loot channel hidden in every chat tab is not yet tested.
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
   pickup is one record whichever path comes first. Eureka and, from capture revision 40, the Occult Crescent also pass the kill drop rows 1232 and 1233 to the ledger as notices.
2. **Kill link by packet.** The ledger pairs the row to its 517 (same row, same item, within the pair window) through
   the existing notice pairing (`IsPairable`, `Matches` in `PacketLedger.Link.cs`). The 517 joins `RewardKind` as kind 4,
   so `ComputeLink` gives it a link: exactly one death packet in the 150 ms before = Linked to that death, also when a FATE
   broadcast (2353, 2357) is in the span (the FATE packets stay listed; chain, EXP and kettle awards keep GroupedDeathAndFate
   there), and the dying enemy's entity gives the record's enemy, as for chain and EXP; several deaths = Grouped with every
   candidate (at most 8 listed), never guessed (D2); no death and a FATE packet = FATE associated. A Linked row keeps
   `expLinkMethod` open and carries `defeatTrackId` without `defeatBy`; verdicts 3 and 4 leave `defeatTrackId` empty. Kind 4 never consumes the death, so several award lines
   of one kill (crystal plus logogram) all link to it. The sub 1 twin gets no link and no record. The record carries
   the same `Pkt*` link fields chain and EXP records already upload, and one new field `pktOrderDeathSeq` (for area pulls): the death packet directly before the 517 in capture order with no other death between them, within the
   150 ms span, null when none; equal to the owner when Linked. In 62 of 62 multi-death bursts every award directly follows
   its death in packet order. The verdict and `OwnerDeathSeq` are unchanged (Grouped keeps every candidate and no owner).
3. **FATE id by packet.** For rows 2071/2072 the FATE is the unique 2357 of the same visit within 250 ms either side of the row
   (the record waits in the existing burst hold, 1 s, for a 2357 that comes after; the FATE id is decided when the record leaves the
   hold). The 2357 packets are kept in a small list of their own (visit, tick, FATE id; the last 30 s, at most 64) that a ledger
   scope reset does not clear, so a visit change cannot erase them before the record leaves the hold. One FATE id: the record's
   `fateRewardId`, which `FateRewardTracker` uses. Two or more ids, or none: no id and never the nearest by time. One assignment
   policy (`FateRewardTracker.Assign`): an item row is assigned only by a unique packet FATE id, never by time or by the reward
   window's item list. A row 2071 or 2072 with a FATE id goes only to the pending completion with exactly that id, and stays
   unassigned when there is none (evicted, or its period does not fit), never to another FATE. A row 2071 or 2072 without a
   unique FATE id is never assigned to any completion (it still uploads as kind 9, without `fateRewardId`), even when only one
   completion is pending. Evidence: in all 165 recorded FATE reward groups a 2357 was within 197 ms of the rows. The rows 1232
   and 1233 are kill and coffer drops, never FATE reward items. The reward window's item list is never used for row loot (the
   window shows only 3 item slots and stays the source of rank, title, EXP and Poetics). A chat-only record (no row, the fallback)
   keeps the older rules unchanged.
3a. **Chat line before the row.** The chat route can record a pickup before its row arrives. The pairing then remembers the
   record's notice ordinal; the row finds that record in the burst hold and sets its row id, row tick and, for a kill drop row, the
   award packet pairing and the enemy track (`PacketLootRecords.EnrichFromRow`), so the record ends up as if the row had come
   first (same kill link, FATE id and quantity). Known limit: if the record already left the hold (the row came more than 1 s after
   the chat line), the row is counted in Debug as "row after chat, record gone" and the record stays chat-only. In 904 of 904
   recorded pickups the row came before the chat line, within 300 ms, so this is not built further.
3b. **Facts are resolved at the row, not at the emit.** When a kill drop row pairs with its 517 (at the row, or when a held chat
   record is enriched), a Linked owner death is resolved to its enemy track right then, while the visit is current, and kept on the
   record (runtime only, never uploaded). At the emit nothing is looked up in the enemy tracking, so a visit or territory change
   inside the hold cannot lose the kill identity; the FATE id comes from the list in item 3. A recording toggle change still
   discards the hold, as before.
3c. **The tracker is told only when the record is final.** `FateRewardTracker.NoteLoot` runs at the single finalize point
   (`PacketLootRecords.Finalize`, where `SendSignal` runs it) for every loot record, chat and rows alike, so the tracker never sees
   a provisional receipt (a chat receipt waiting for its row, or a row waiting for its FATE end packet). A completion is sent
   1 s (the burst hold) plus the 0.5 s grace after its 10 s reward period ends, so a receipt at the end of the period that is
   still held reaches its completion. Both module ticks drain overdue held records first (the signal tick before the tracker's
   Tick and Flush, the resolve tick as before), so a frame pause cannot finish a completion ahead of a receipt that is due. A Record-in toggle discards the hold first, so no held receipt is finished across it.
3d. **Hold capacity.** The burst hold keeps 256 records. At capacity the oldest record leaves, unless it is a FATE reward row whose
   forward 250 ms packet window (row tick plus 250 ms) is still open: that record waits in an overflow list (at most 32) and is
   finalized once its window closes, or when its visit is left, so the FATE id always sees the packets after the row. If the
   overflow list is itself full, its oldest record is finalized at once with no row tick, which gives it no FATE id (never a
   guessed one); its item and quantity are kept.
4. **Overspill.** Late rewards: none seen; a row with no 2357 in its span is still recorded as kind 9 (never dropped)
   with no FATE id rather than a guessed one. Loot of kill A arriving after kill B's death: both deaths are in the
   award's 150 ms span, so it is Grouped [A, B], never given to B. Several award lines for one reward: each line is
   its own record with the same link or FATE id.
5. **Inventory check (diagnostic only).** Where Dalamud's inventory change event is already subscribed (Eureka, kind
   26), a loot row with a same-item bag gain within 500 ms counts as confirmed. Debug line only, nothing uploaded.
6. **Debug.** Technical details adds `Loot rows: taken T, paired with chat P, confirmed by inventory C of N, row after chat, record gone G`, beside the
   existing loot chat line. Outside the two Bozja fields T and P count only the four item rows. Field receipts also increase T, including gil.

## Upload changes

- Kind 9 from rows 1232/1233/2071/2072 carries `noticeRow` (row vs chat is already told apart by `noticeRow`), the
  `Pkt*` link fields, `pktOrderDeathSeq` (kill drop rows, capture-local like `pktCandidates`) and `fateRewardId` when the FATE id
  is unique. One new field name: `pktOrderDeathSeq`.
- Kind 23 records of those four rows stop (they become kind 9).
- Capture revision 23. Never uploaded: entity ids, names, text, containers, slots.

## Not in scope

Tomestones (row 2164 `[quantity, item]`), row 4592 and HQ flags. Whether the rows still fire with loot hidden in every chat tab is untested (field test in the result).

## As built

- `LootIntake` (Core) holds the row and chat decisions and the pairing, so the tests drive the real code; the module only
  supplies game values. `PacketLootRecords` (Core) stamps the row at receipt (pairing with the 517 for 1232 and 1233) and, when the
  record leaves the burst hold, sets `defeatTrackId` for a Linked kill drop and `fateRewardId` for a FATE reward row.
- `PacketLootRecords.Finalize` is the one sequence `SendSignal` runs for loot (packet values at the point the record leaves
  the hold, then `FateRewardTracker.NoteLoot`), and the tests call the same method. The tracker is not told of loot at `Emit`.
  A packet-linked kill drop and the kill and coffer rows are not passed to it at all.
- `IsUnmatchedPacket` no longer requires a pairing for kind 4: its balance is the item evidence (`NoteLoot`), as before.
  A row 1232 or 1233 with no award packet counts as an unmatched notice in the ledger alarms.
- The packet fallback restores `defeatTrackId` and `fateRewardId` if the packet path goes off before upload.
