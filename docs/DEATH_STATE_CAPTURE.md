# Enemy state on defeat records

Kind 13 keeps identity confidence (`enemyMatch`) separate from state confidence (`stateConfidence`).
The read-only ActorControl category 6 callback asks the optional enemy-state provider for the dying
enemy before the original game handler runs. The existing sharing, territory and framework-thread
guards apply. The provider validates the tracked object generation using the same entity, base row
and name row checks as death identity matching. It reads only numeric levels, mutation/adaptation
form bits and position. The hook stamps the death capture sequence and monotonic tick.

The bounded in-memory death evidence stores that snapshot alongside its runtime entity key. Only a
uniquely matched death can supply it. An overlapping, conflicting, expired or different entity's
death cannot supply the snapshot. Runtime entity keys and the snapshot container are never uploaded.
The existing anonymous enemy track and numeric state fields keep their wire representation.

| State confidence | State source | `stateAgeMs` |
| --- | --- | --- |
| 1 | Snapshot taken inside the death callback | 0 |
| 2 | Tracker cache when the object is unavailable or the resolve read fails | Milliseconds since the cached read |
| 3 | Numeric state read at defeat resolution | Milliseconds since the matched death packet; absent without packet timing |

The snapshot supplies all level fields, form bits and X/Y/Z together. Without it, a visible object
supplies a full numeric state read at resolution; if unavailable, the full retained tracker state is
used. No record mixes a cached level/form with a current position. A zero native foray level stays
unknown. Negative ages clamp to 0 and large ages clamp to the unsigned 32-bit limit.

Every managed exception in the provider is caught. One failure disables only the optional snapshot
path until plugin reload and logs one warning without values. The death evidence and packet ledger
continue. The detour also catches exceptions from an optional replacement provider. There is no new
queue, hold, game-memory write, configuration option or release diagnostic file.

Pure synthetic tests cover state selection, age calculations, absent snapshots, different entities,
open matches and a throwing provider. They do not validate native reads or callback order. The
supported-client death callback and the documented two-client hook validation remain live checks.
