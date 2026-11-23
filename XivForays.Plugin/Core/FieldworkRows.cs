using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Field work capture (job 2356P): every LogMessage row id, parameter position, status name and threshold the P1, P2,
/// P3, P5 and P6 records rely on, in ONE place. Each value says where it comes from. Values marked
/// "ASSUMPTION, verify in game" are the most likely reading and are logged raw by the dev-only debug lines
/// (XIVFORAYS_DEV), so the in-game test (BestiaryGeneration analysis/reports/fieldwork-1122/PLUGIN-TEST-1123.md) can
/// confirm or correct them in minutes.
/// <para>Server evidence (RawIngest kind 23, read only, 22 Nov 23:58Z, counts and shapes only): row 9051 seen 307 times,
/// always 3 parameters: [0, amount 47 to 1,894,812, bonus percent 0 to 520]; row 9053 seen 7 times: [new level, old
/// level, 0]; row 9061 seen once with no parameters; rows 9052 and 9054 never seen. Kind 23 keeps 9051 only 307 times
/// against 8,153 own kills (its dedupe and throttle), which is why kind 25 takes these rows out of the notice net.</para>
/// </summary>
internal static class FieldworkRows
{
    /// <summary>"You gain N elemental experience points." Game data (LogMessage) plus server shape [0, amount, bonus%].</summary>
    public const uint ExpGainRow = 9051;

    /// <summary>"You lose N elemental experience points." ASSUMPTION, verify in game: same layout as 9051 (never seen on the server).</summary>
    public const uint ExpLossRow = 9052;

    /// <summary>"You attain elemental level N!" Server shape [new level, old level, 0].</summary>
    public const uint LevelUpRow = 9053;

    /// <summary>"You drop to elemental level N." ASSUMPTION, verify in game: same layout as 9053 (never seen on the server).</summary>
    public const uint LevelDownRow = 9054;

    /// <summary>"You are far below the recommended elemental level for this battle..." No parameters (server, once).</summary>
    public const uint FarBelowRow = 9061;

    public static readonly IReadOnlySet<uint> ExpRows = new HashSet<uint> { ExpGainRow, ExpLossRow, LevelUpRow, LevelDownRow, FarBelowRow };

    /// <summary>Rows 9051/9052: parameter index of the EXP amount (server: index 1; index 0 is always 0).</summary>
    public const int ExpAmountParam = 1;

    /// <summary>Row 9051: parameter index of the printed bonus percent (server: index 2, 0 to 520). ASSUMPTION, verify in game that it is the "(+N%)" bonus.</summary>
    public const int ExpBonusParam = 2;

    /// <summary>Rows 9053/9054: parameter index of the level after (server: index 0 for 9053).</summary>
    public const int LevelToParam = 0;

    /// <summary>Rows 9053/9054: parameter index of the level before (server: index 1 for 9053).</summary>
    public const int LevelFromParam = 1;

    /// <summary>How long after an EXP notice EXP is read again from memory (as kind 22 does).</summary>
    public const long ExpAfterDelayMs = 1000;

    /// <summary>An EXP notice within this time after a defeat notice is linked to that defeat (as the loot link).</summary>
    public const long ExpDefeatWindowMs = 3000;

    /// <summary>Top elemental level of each zone (Anemos 20, Pagos 35, Pyros 50, Hydatos 60): game knowledge.</summary>
    public static int? ZoneTopLevel(uint territory) => territory switch
    {
        732 => 20,
        763 => 35,
        795 => 50,
        827 => 60,
        _ => null
    };

    public const int ExpFlagZoneTop = 1, ExpFlagCapped = 2, ExpFlagChainMax = 4, ExpFlagPartySpread = 8,
        ExpFlagFateSynced = 16, ExpFlagLevelChanged = 32, ExpFlagReadMissing = 64;

    /// <summary>
    /// Bit 128: another EXP notice of the same visit came between this notice's before and after samples (both ends
    /// included), so the two memory reads also hold that notice. Bits 2 and 32 are then not set, since they compare the
    /// reads. Plugin rule (code review, job 2356P), not a game value.
    /// </summary>
    public const int ExpFlagSharedWindow = 128;

    /// <summary>Party level spread above which a record is flagged (bit 8). ASSUMPTION from the community "8 levels" rule, verify.</summary>
    public const int PartySpreadLevels = 8;

    /// <summary>Highest EXP chain number (game knowledge; the chain notice also says "maximum chain").</summary>
    public const int MaxChain = 30;

    /// <summary>
    /// Chain end (P2): the chain timer is UIState.Chain.RemainingTime (read for kind 19). It counts as ended when it
    /// reads 0 or below after it was running. ASSUMPTION, verify in game: the timer field drops to 0 (not to a negative
    /// or stale value) when the chain expires.
    /// </summary>
    public const float ChainEndedAtSeconds = 0f;

    /// <summary>
    /// Chain end (P2): after a chain notice with no known length (the maximum notice or the English fallback before
    /// any timer sample), a stopped timer counts as the end only this long after the notice, so a timer that has not
    /// caught up with the notice yet is not read as an end. ASSUMPTION, verify in game: the timer shows a new chain
    /// within 2 s of its notice.
    /// </summary>
    public const long ChainNoticeGraceMs = 2000;

    /// <summary>
    /// Death (P5): dead = local player IsDead or HP 0 (the kind 19 Dead flag); revive = the first sample after that
    /// with Dead false. ASSUMPTION, verify in game: a raise prompt shows the "Raise" status on the dead player, and
    /// Reraise shows "Reraise" (or "Reraiser"; "Lost Reraise" in Bozja and Zadnor) before the revive.
    /// </summary>
    public static readonly string[] RaiseStatusNames = ["Raise"];

    public static readonly string[] ReraiseStatusNames = ["Reraise", "Reraiser", "Lost Reraise"];

    /// <summary>
    /// Kind 28 RaiseSeen values: 0 none, 1 a Raise status, 2 a Reraise status (2 wins when both are seen while dead).
    /// The EXP and level "after" come from the sample AFTER the revive sample (about 2 s later, the kind 19 read
    /// interval), so a loss applied a moment after the revive is still caught. ASSUMPTION, verify in game: any EXP or
    /// level loss from a death shows in memory by then.
    /// </summary>
    public const byte RaiseSeenNone = 0, RaiseSeenRaise = 1, RaiseSeenReraise = 2;

    /// <summary>Kind 27 (P6): the allowed range of each integer typed after /xivforays mark.</summary>
    public const int MarkMin = 0, MarkMax = 9999;

    // Kind 26 container opened (field work P4, job 0056C). The pure matching is Core/ContainerOpen.cs.

    /// <summary>
    /// The Eureka lockboxes, by Item sheet row id (game data, BestiaryGeneration analysis/gamedata/Item.csv; checked
    /// against the sheet by XivForays.Plugin.Tests/ContainerOpenTests.cs when Lumina and a game install are present).
    /// The names are comments for readers only; the plugin never uses them.
    /// </summary>
    public static readonly IReadOnlySet<uint> Lockboxes = new HashSet<uint>
    {
        22508, // Anemos lockbox
        23142, // Pagos lockbox
        23379, // cold-warped lockbox
        24141, // Pyros lockbox
        24142, // heat-warped lockbox
        24848, // Hydatos lockbox
        24849  // moisture-warped lockbox
    };

    public static bool IsLockbox(uint itemId) => Lockboxes.Contains(itemId);

    /// <summary>Kugane (TerritoryType 628): with the opt-in on, kind 26 records are made there and nothing else.</summary>
    public const uint Kugane = 628;

    /// <summary>Kind 26 <c>place</c>: 1 a Eureka zone, 2 Kugane.</summary>
    public const byte PlaceEureka = 1, PlaceKugane = 2;

    /// <summary>Kind 26 <c>containerKind</c>: 1 a lockbox (inventory count drop), 2 a treasure coffer (object table).</summary>
    public const byte ContainerLockbox = 1, ContainerCoffer = 2;

    /// <summary>
    /// A loot notice up to this long BEFORE the opening counts for it. ASSUMPTION, verify in game: the order of the
    /// inventory change and the "You obtain" notices is not known, so both orders are allowed.
    /// </summary>
    public const long ContainerBeforeMs = 3000;

    /// <summary>A loot notice up to this long AFTER the opening counts for it. ASSUMPTION, verify in game.</summary>
    public const long ContainerAfterMs = 3000;

    /// <summary>
    /// Kind 26 <c>containerFlags</c>: 1 a matched notice was also inside the window of another opening (it went to the
    /// nearer one in time); 2 a defeat notice came inside the window, so a matched notice may be a kill drop instead.
    /// </summary>
    public const byte ContainerFlagShared = 1, ContainerFlagDefeatNear = 2;

    /// <summary>
    /// Coffer opened: the player targeted the coffer at most this long before it left the object table. ASSUMPTION,
    /// verify in game: an opened coffer leaves the table within a few seconds of the interaction.
    /// </summary>
    public const long CofferTargetMs = 5000;

    /// <summary>
    /// Coffer opened: the player stood at most this far (yalms, 3D, from the coffer's last seen position) when it left
    /// the table. ASSUMPTION, verify in game: a coffer's interact range is under 5 yalms.
    /// </summary>
    public const float CofferInteractRange = 5f;
}
