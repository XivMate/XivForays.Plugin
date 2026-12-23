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
    // Bunny notices from the English LogMessage sheet. The hint's direction parameter layout is unverified.
    public const uint EurekaCofferFoundRow = 9002, OccultCofferFoundRow = 10985;
    public const uint EurekaHintFirstRow = 9003, EurekaHintLastRow = 9006;
    public const uint OccultHintFirstRow = 10986, OccultHintLastRow = 10989;
    public const uint EurekaBunnyFirstRow = 9007, EurekaBunnyLastRow = 9012;
    public const uint OccultBunnyFirstRow = 10990, OccultBunnyLastRow = 10996;
    public const int CarrotNoticeMaxParams = 4;
    // Reuse the notice dedupe window. ASSUMPTION, verify the callbacks pair in this order or its reverse.
    public const long BunnyNoticePairMs = 3000;
    public const int BunnyNoticeCapacity = 64;

    // Seen live: the coffer appeared 2 s after row 9002, and matched-by-time loot followed 4 to 7 s after sighting.
    // ASSUMPTIONS, verify in game: the sighting, distance, loot and disappearance grace limits.
    public const long CofferPairBeforeMs = 2000, CofferPairAfterMs = 10000;
    public const float CofferPairMaxDistance = 40f;
    public const long CofferLootAfterMs = 30000, CofferGoneGraceMs = 3000;
    public const long CofferDefeatNearMs = ContainerDefeatNoticeMs;

    /// <summary>A coffer's gil comes at most this long behind its last item (0 to 8 ms in the records of 19 to 23 Dec 2026).</summary>
    public const long CofferGilAfterMs = 50;

    // A loot notice can precede a claim on a previously seen coffer. Allow the full time for that claim to settle.
    public const long CofferClaimHoldMs = CofferPairBeforeMs + CofferPairAfterMs;
    public const int CofferPendingCap = 16, CofferSightCap = 64, CofferEvidenceCap = 128, CofferClaimedIdCap = 1024;

    public const byte CofferFlagAmbiguous = 1, CofferFlagSharedLoot = 2, CofferFlagDefeat = 4,
        CofferFlagGoneBeforeLoot = 16, CofferFlagBeforeNotice = 32, CofferFlagPendingLimit = 64, CofferFlagEvidenceLimit = 128;

    // Eureka coffer object base IDs observed live.
    public const uint BunnyGoldCoffer = 2009530, BunnySilverCoffer = 2009531, BunnyBronzeCoffer = 2009532;

    public static byte? BunnyCofferGrade(uint id) => id switch
    {
        BunnyBronzeCoffer => 1,
        BunnySilverCoffer => 2,
        BunnyGoldCoffer => 3,
        OccultGoldCoffer => 3,
        OccultSilverCoffer => 2,
        OccultBronzeCoffer => 1,
        _ => null
    };

    /// <summary>The event object coffers a South Horn pot hunt reveals (EObjName "gold", "silver" and "bronze coffer").</summary>
    public const uint OccultGoldCoffer = 2014741, OccultSilverCoffer = 2014742, OccultBronzeCoffer = 2014743;

    /// <summary>The Occult Crescent carrot event object. The game names it only "destination".</summary>
    public const uint OccultCarrot = 2010139;

    public static byte? EventCofferGrade(uint id) => id == 2012936 ? (byte)3 : BunnyCofferGrade(id);

    public const uint GilItemId = 1;

    /// <summary>"You gain N elemental experience points." Game data (LogMessage) plus server shape [0, amount, bonus%].</summary>
    public const uint ExpGainRow = 9051;

    /// <summary>Challenge completion is correlated with nearby gains in either callback order.</summary>
    public const uint ChallengeCompletedRow = 3780;
    public const long ChallengeAwardMs = 1500;
    public const long CreditBlockMs = 1000;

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

    /// <summary>Lookback for defeat evidence on EXP and chain notices.</summary>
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
    /// Chain end (P2): after a chain notice with no known length (the maximum notice or a missing seconds parameter before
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

    public const string SpiritOfTheRemembered = "Spirit of the Remembered";

    public static readonly string[] ReraiseStatusNames = ["Reraise", "Reraiser", "Lost Reraise", SpiritOfTheRemembered];

    /// <summary>
    /// Kind 28 RaiseSeen values: 0 none, 1 a Raise status, 2 a Reraise status or Spirit of the Remembered (2 wins).
    /// The EXP and level "after" come from the sample AFTER the revive sample (about 2 s later, the kind 19 read
    /// interval), so a loss applied a moment after the revive is still caught. ASSUMPTION, verify in game: any EXP or
    /// level loss from a death shows in memory by then.
    /// </summary>
    public const byte RaiseSeenNone = 0, RaiseSeenRaise = 1, RaiseSeenReraise = 2;

    /// <summary>Kind 27 (P6): the allowed range of each integer typed after /xivforays mark.</summary>
    public const int MarkMin = 0, MarkMax = 9999;

    // Kind 26 container opened (field work P4, job 0056C). The pure matching is Core/ContainerOpen.cs.

    /// <summary>
    /// Eureka and Bozja lockboxes by Item sheet row id. ContainerOpenTests checks them against the sheet
    /// when Lumina and a game install are present.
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
        24849, // moisture-warped lockbox
        31357, // southern front lockbox
        33797  // Zadnor lockbox
    };

    public static bool IsLockbox(uint itemId) => Lockboxes.Contains(itemId);

    /// <summary>Kugane (TerritoryType 628), one of the quest zones and the separate lockbox opt-in territory.</summary>
    public const uint Kugane = 628;

    /// <summary>
    /// LogMessage rows recorded as kind 34 <c>questChange</c> 5 while quest recording is on. 3781 is "A new challenge log
    /// category has been unlocked": it follows row 3780 (challenge completed) and arrived between the type 57 chat lines at
    /// 19:01:35 on 6 Dec (observer seq 40701, parameters 0,0,0). Add the active help entry row here once it is read from a
    /// capture; none is known yet.
    /// </summary>
    public static readonly IReadOnlySet<uint> QuestProgressNoticeRows = new HashSet<uint> { 3781 };

    public const int QuestRepeatMs = 5000;
    public const int QuestPollMs = 1000;
    public const int ActiveQuestLimit = 30; // the whole journal (30 slots), never just the HUD-tracked ones
    public const int DialogueTextLimit = 300;

    /// <summary>Kind 26 <c>place</c>: 1 a Eureka zone, 2 Kugane, 3 a Bozja zone.</summary>
    public const byte PlaceEureka = 1, PlaceKugane = 2, PlaceBozja = 3;

    /// <summary>Kind 26 <c>containerKind</c>: 1 a lockbox (inventory count drop).</summary>
    public const byte ContainerLockbox = 1;

    /// <summary>
    /// An exchange notice up to this long BEFORE the opening counts for it. Both callback orders are allowed.
    /// </summary>
    public const long ContainerBeforeMs = 3000;

    /// <summary>An exchange notice up to this long AFTER the opening counts for it. ASSUMPTION, verify in game.</summary>
    public const long ContainerAfterMs = 3000;

    /// <summary>
    /// Kind 26 <c>containerFlags</c>: 1 a matched notice was also inside the window of another opening (it went to the
    /// nearer one in time); 2 a defeat notice came inside the opening's window; 4 a matched notice itself came within
    /// <see cref="ContainerDefeatNoticeMs"/> of a defeat notice; 8 the exchange item was discarded because inventory was full.
    /// </summary>
    public const byte ContainerFlagShared = 1, ContainerFlagDefeatNear = 2, ContainerFlagNoticeNearDefeat = 4;
    public const byte ContainerFlagInventoryFull = 8;

    /// <summary>Flag 4: a matched notice this close (either side) to a defeat notice. Plugin rule, same 3 s as the loot link.</summary>
    public const long ContainerDefeatNoticeMs = 3000;
}
