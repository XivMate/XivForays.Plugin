# Kettle light (kind 20)

Records the light the Eurekan kettle gets in Pagos and Pyros ("frosted" and "smoldering" protean crystals), tied to the
kill or FATE that caused it. Only while Crowdsource data is on and the Eureka recording toggle is ticked. Read only.

## Where the numbers come from

| Part | Source |
| --- | --- |
| Grade of the light | LogMessage rows 9020 feeble, 9021 gentle, 9022 bright, 9023 brilliant, 9024 blinding, 9025 newborn star, 9026 exploding star. Row IDs are language independent; no notice text is read. |
| Kettle full | LogMessage row 9027 |
| Forge conversion | LogMessage row 3743; row 3741 insufficient aether is ignored |
| Packet amount | ActorControl 109 director update, sub 6: a3 yield, a4 bar, raw a5. Gain updates use a5 1, 2 or 3; 255 is forge; a5 0 with yield 0 bar 0 is full no change when the baseline is full; other values remain unclassified. |
| Initial baseline and local cross-check | Read-only yield/bar memory source, with its own version and sanity guards |
| Fallback | Existing 1 s memory readings and time-window links, flagged when no packet is usable |

### Packet amount: no sampling of the gain

The light notice pairs with the oldest unpaired kettle packet at or before it within 500 ms, with the same
forge flag. Multiple eligible packets mark pairing ambiguity. Kinds 20 and 22 share that pairing. Paired kind 22
notices bypass the 400 ms duplicate-notice filter, so close gains keep their separate amounts.

For each director, the baseline is the preceding kettle value packet. A forge's complete yield and residual
bar become the next baseline, rather than zero. The first packet may use a valid memory reading only when its
tick is strictly before the packet and no reset or gap intervenes. Later memory readings never replace an
existing packet baseline. Notice-handler reads and the 1 s timer are baseline/cross-check evidence, not a
substitute for the paired packet's gain amount.

Amount = `(yieldAfter - yieldBefore) * 100 + barAfter - barBefore`. Thus 0/85 to 1/2 gives 17 and 1/47 to 2/29
gives 82. At yield 9 bar 100, excess is lost and the computed step is an **at least** bound, never exact.
For example, 8/93 to 9/100 is at least **7**, the amount needed to reach yield 9 before the bar is set to 100. A further classified full-to-full update
is at least 0, not proof of a zero gain. A first packet without a baseline is unknown with no number. A negative
step is unknown for continuity loss and resets the baseline. Unclassified a5 values stay raw and unknown,
do not own a death reward, and provide their value as the next baseline, except for 0/0 a5 0 notifications,
which never establish a baseline. A forge has no gain amount or delta.

The packet path uses the existing guarded ActorControl hook while sharing is on, the territory is recordable
and the callback is on the framework thread. This path is separate from the memory version allow-list below:
a rejected memory build does not suppress a usable packet. Without an initial baseline its first gain is
unknown, and the next classified gain can use the preceding packet. A missing hook turns the path off; a gap
turns it off until the next scope reset, and a guard exception disables it for the session with one warning.
Visit, territory and recording-version changes reset the journal. Baseline retention is described below.

### Baseline across zone changes and the full kettle

Live evidence on 5 Dec showed a kettle value of 8/92 before leaving Pagos, followed by 9/100 after returning,
with no memory reading in the new visit. The kettle survives the zone change. Its packet baseline is now kept
for the same territory and director through visit and territory changes within the same recording session.
That first returning gain is at least 8. An eligible earlier memory reading takes priority over the carried
value; the next packet uses the current packet baseline. The carried set is bounded to 64 entries and clears
if that limit is exceeded. Recording changes, gaps, path resets, disable and plugin reload drop carried values.

The same live check showed 0/0 a5 0 packets with notice 9027 while the kettle was full. These are no-change
notifications, not empty-kettle values. With a known 9/100 baseline they use amount kind 5 (full, no change),
retain that baseline, link to their kill and pair with the full notice. They carry no gain amount, bound or
light delta. Without a known full baseline they stay unknown and unclassified. A 0/0 a5 0 packet never
replaces a baseline or the last kettle packet used to gate memory readings, including after history expires.

The regression tests cover scope changes, baseline invalidation, full notifications and expired-history
replay. Source tests do not replace the in-game checklist below; this change has no new in-game validation.

### Memory baseline and cross-check

`Services/KettleLightValueSource` reads the Eureka content director without changing game state:

    director = EventFramework.Instance()->DirectorModule.ActiveContentDirector (PublicContentEureka only)
    block    = pointer at director + 0x440 (read again each time, never cached)
    yield    = int32 at block + 0x78
    bar      = int32 at block + 0x1D8

`ReadProcessMemory` checks complete address ranges, including the initial director pointer and type. Every hop
has null and range checks (`Core/KettleLightChain`). A failed read returns no value; it makes no game call or
write. The source is polled every 1 s in Pagos and Pyros. Pyros screen matching was checked on 2026-11-18;
Pagos and new-build screen matching still need the in-game checks below.

These guards apply to memory readings independently of packet capture:

1. `KettleLightGuard.AllowedVersions` accepts builds `2026.11.03.0000.0000` and
   `2026.11.25.0000.0000`. Other builds return no memory value with one status log line. Paired
   packet records can still carry values; unpaired records are notice-only when memory is unavailable.
2. Sanity limits are bar 0 to 120 and yield 0 to 999. One impossible reading disables this source for the
   session. These defensive read limits are separate from the packet amount scale of 100 per yield and full
   kettle at 9/100. A missing director during loading is retried on the next tick; reader exceptions return no value.

On the unverified development allowance, each notice (including duplicates) and 1 s tick reads the chain again.
Local development diagnostics include director/block addresses and yield/bar with `unverified=1`; absent values
use `-`. These memory addresses are not uploaded. Debug says `kettle value read: unverified`. Recording opt-ins
and zone limits still apply. This allowance does not establish that the offsets match the new build.

To re-find offsets after a patch, use the developer structs scan in [DEV_SCANNER.md](DEV_SCANNER.md), confirm
against the screen, update `KettleLightChain`, then add a verified version only after checklist step 11 passes.

### Sampled fallback and record fields

When no packet is paired or the packet path is off, today's 1 s readings and existing holds continue. They can
share a window across several gains and cannot separate that burst into packet amounts. Records carry path 0
off or 2 unpaired, with no packet amount-kind marker. If the memory source is unavailable too, they retain the
notice without inventing a value. The sampled gain helper keeps its existing rollover and saturation bounds.

On a paired kind 20, `lightYieldBefore`/`lightBarBefore` are the packet baseline, `lightYieldAfter`/`lightBarAfter`
are the paired packet, and `lightDelta` is the step for an exact or at-least amount. `forgeEmptied` marks a forge
with no delta. On fallback these fields instead use the last pre-notice reading and the later reading.
Kind 22's `gainAmount` is present only for an exact packet amount; `gainAtLeast` holds a saturated bound instead.
Unknown, forge and full no-change packets supply neither. Full no-change packets also have no `lightDelta`.
Kind 22 retains its sampled yield/bar and EXP context separately.
Packet fields also keep the raw yield/bar/a5, baseline, amount kind/reason, paired hook tick, candidate death
ticks and FATE capture keys. See [CAPTURE_SPEC.md](CAPTURE_SPEC.md#packet-ledger-and-kettle-amounts) for the wire fields.

Development logs compare the sampled amount with the packet amount. The sampled fallback stays in an internal,
non-serialized carrier until the final enqueue decision. If the path has turned off, enqueue restores every
packet-replaced value and identity and strips packet metadata under the ledger lock. If On, it keeps packet
values. Already uploaded records are not revised. Release builds write none of these diagnostic files.

#### Developer build only

In a build made with `-p:DevScanner=true` (never in Release): one Dalamud log line per record, prefixed `[kettle]`, with
tier, notice row, yield/bar before and after, delta and link; and the `/xfkettle` command, which prints the last 5 records to
your own chat log (local echo only, nothing is sent). Both live in `Dev/KettleDevLog.cs` and the `DEV_SCANNER` guards in
`Gathering/ForaySignalModule.cs`. The log lines and the command appear only while Crowdsource data is on (records are only
built then).

## Linking

Packet ownership uses deaths in the 150 ms before the reward that have not already been linked to that reward
kind. Exactly one and no FATE packet links; several deaths stay grouped, and one death plus FATE evidence stays
grouped. With no death candidate, FATE evidence gives FATE-associated; without FATE evidence the verdict is open. Grouping never selects an enemy.
Links and pairings are derived again on late earlier-tick evidence; emitted snapshots are not rewritten.

The fallback candidates remain own/party kills and FATE completions in the 3.5 s before the light event, with
FATE completions observed up to 2 s later accepted because the table is polled every second. Several candidates
remain ambiguous. Kind 20 finishes after its existing 1.6 s hold and merges a notice/value change within 1 s.
These fallback link/source fields retain their meaning; packet verdicts and ownership keys are additional
fields. When usable, the packet owner supplies the light's kill identity and a grouped packet clears that identity.

## In-game test checklist (next Pagos session)

Needs a build installed by the maintainer; nothing here is done by the plugin for you.

1. Enter Pagos with Crowdsource data on and Eureka ticked. Open Debug tab; confirm no errors in the log.
2. Kill one level-appropriate mob alone with a chain. If the kettle gets light, expect one kind 20 record: `noticeRow`
   9020 to 9022, packet verdict Linked with one eligible death and no FATE packet, the mob's `gameId`, `chainNumber` at the kill, `groupSize` 1.
3. Kill a mutated or adapted mob: `isMutated` or `isAdapted` true and `form` 1 or 2 on the linked record.
4. Pull several mobs and AoE them together: competing packet deaths should stay grouped with capture keys and no selected enemy; check fallback link fields separately.
5. Kill an NM: expect grade 3 (bright) in Pagos, one kill link.
6. Complete a FATE you are inside: expect `fateRewardId` set and `lightFateCredit` 1 on a light record right after it; stand
   outside the radius and expect 0.
7. Join a party and repeat step 2: `groupSize` equals party size; a party member's kill gives `defeatBy` 2.
8. Fill the kettle and kill again: a 9027 record with `lightFull` true.
9. Convert at the Crystal Forge: a record with `forgeEmptied` true (row 3743). The paired packet supplies its after value and keeps any residual bar as the next baseline. Check memory separately when enabled.
10. Leave for Anemos or Hydatos: no kind 20 records. Untick Eureka: none either.
11. Check the Dalamud log first: expect "Kettle light value is on (game version 2026.11.03.0000.0000)" for the verified build. 2026.11.25.0000.0000 shows the same line with its own version; all other builds say the memory source is off and why. Packet capture can remain on independently. For an exact packet step, `lightBarBefore + lightDelta == lightBarAfter` when the yield did not change, and the delta matches the grade across kills. Relog and change zone once and confirm the numbers still match the screen. The cap is 100; confirm one rollover still gives a sensible amount. Unit tests check gating and safe reads only; new-build screen matching remains an in-game check.
