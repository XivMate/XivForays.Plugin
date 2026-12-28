using System;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Kind 19 PlayerContext rules (task 2026-11-08-1300), dependency-free for tests: what counts as a change, when a
/// record is due, and the player-status allow-list.
/// </summary>
internal static class ContextRules
{
    /// <summary>
    /// Capture logic revision, sent on every pose and context record. 1 = pose capture v2 + context; 2 = release 0.0.0.13
    /// (70 y tilt trust, closer re-takes, language-independent notices, legacy snapshots off); 3 = release 0.0.0.14
    /// (group rows carry each member's foray level, effective level and sync flag); 4 = release 0.0.0.15 (drop
    /// linking: defeat notices name the enemy, party defeats, loot and chain carry the defeat link, kind 3 the chain,
    /// FATE reward guard, heartbeat lootListening); 5 = release 0.0.0.18 (kettle light kind 20, portals kind 21, light gain kind 22, notice net kind 23, calculated weather); 6 = release 0.0.0.19 (FATE rewards, kind 24); 7 = release 0.0.0.20 (kind 22 light source: FATE completions, exact carry-over; every batch carries captureRevision); 8 = kind 25 elemental EXP source classification.
    /// Revision 10 records FATE elemental EXP in kind 24 and matches it to kind 25 gains. Bump on any capture change.
    /// Revision 30 adds independent numeric loot and defeat silence flags to kind 14 when known.
    /// </summary>
    public const int CaptureRevision = 95;
    // 95: the own tank stance is on the status list; a group row says it for each member (7th number).
    //     Kind 13 says who was near: partyNear. And who hit: partyDamage.
    //     Kind 14 says once a visit which of this PC's characters it is: characterNumber, characterNumbering.
    // 93: kind 14 says whether the zone's list from the server is there: listAsOfMs (the list's own date) or listNone (one word).
    // 92: Bozja and Zadnor: the own resistance rank (playerResistanceRank). A reward whose kill had another killer's kill within
    //     20 ms is linked to nothing and says so (dropMixed, dropAnswer 3).
    // 91: the extra records of Core.ExtraRecording (enemy casts and own effects, letting go, empty chest places, Libra without a
    //     result, Bozja stars coming back). On in every build.
    // 90: the maintainer's own builds only, every build from 0.0.0.31: in the Occult Crescent kinds 1 and 2 carry the weakness statuses on an enemy (weakness).
    //     Other builds send what 89 sent.
    // 89: no record or field changes. In Eureka and the Occult Crescent a known place has no sign and no count.
    // 88: no record or field changes. Signs instead of sentences in the game and on the map, and in Eureka the live count leaves out a kill
    //     below the synced level or more than 7 above the own one, as the counter does.
    // 87: the line with EXP for the job's level (588, 589, 7300) names the engagement, duel or encounter that paid it, and also comes
    //     through a loading screen. What an engagement paid says when the job stood at the level cap (expAtCap).
    // 86: an enemy that gave up and was whole again starts a new fight (fightAgainMs): earlier hits count neither in the shares nor in the proof.
    //     fightMissing leaves out what the last blow was too big. recordsLost keeps too large apart from refused. A drain is in fightHeals.
    // 85: the death record also has every single hit (fightHits: ms, attacker number for this fight only, side, how, amount), healing apart,
    //     and the own place. Kind 14 has the party's number and size and how many records the plugin had to drop. The dmg fields and
    //     hitProof no longer take a heal on an enemy for damage.
    // 84: every enemy death in every ticked zone (kind 36) says how the whole fight went: damage by side, with what came back to the
    //     enemy (Reflect, thorns) and what ticked, its health at first sight and healing. Loot (kind 9) keeps its gap in pktGapMs. No link changes.
    // 81: Bozja and Zadnor loot up to 20 ms behind a death counts as straight behind it, if no other death could have paid it
    //     (loot-gap.json; 2 ms before). With the damage by side of 79.
    // 79: Southern Front and Zadnor: a kill tied to its own death message says again who did how much damage, as sums per side;
    //     the death record too when you or the party damaged the enemy (kinds 13 and 36). The gap for loot stays 2 ms.
    // 78: a Bozja or Zadnor fragment straight behind its kill is linked also when the drop table lists other ones (linkTable 3).
    //     Table: Zadnor Wivre, Golem and Gagana pay Compassion, Zadnor Bhoot and Dullahan Preparation.
    // 77: the numbers, kinds and arrival of the messages of every payout run, of the one in front and the one behind (kind 37, fact 8).
    // 76: Bozja and Zadnor pickups carry the message order and the full purse mark of 75 too. Nothing is on in Delubrum Reginae (Savage).
    // 75: rewards that were not received (kind 23), purseFull, and the order of the messages around a payout.
    // 74: a pot coffer's items wait up to 0.1 s for its use message; a full purse's message holds the missing coin's place in
    // its block; awards "stored" counts only pickups that an award message came for.
    // 73: as 72; only the [hooks] log line changed (it counts listeners too, and follows parts added or taken out).
    // 72: partyKey on pickups, defeats and death packets.
    // 71: appraisalDiscarded is false only when a discard would have been seen; the checklist saving goes off at once on leaving.
    // 70: as 69, the read of zoneServerId stays inside one memory page.
    // 69: zoneServerId again, read inside the zone from the action messages.
    // 68: hooks, listeners and timers run only in the ticked zones; no zoneServerId, it needed a hook everywhere.
    // 67: kind 38, every appraisal of a forgotten fragment, also in Gangos.
    // 66: overlay only, the records are those of 64.
    // 65: overlay only, the records are those of 64.
    // 64: the extra kind 14 of a visit that ends carries sinceHeartbeatMs, so it is not taken for 30 s of watching.
    // 63: chain, EXP, defeat, "inventory full" and Delubrum mettle lines are kept during a loading screen too, a kill without its
    //     enemy. Kind 14 counts own mettle and EXP gains, and one more leaves when a visit ends.
    // 62: an award or own kill during a loading screen no longer counts as a missing chat line (lootSilent, defeatSilent).
    // 61: rewards and packets count while the screen loads inside the zone (a teleport). Such a record has no position. Until now
    //     they were lost, and the pickups beside them lost their packet. Kind 14 counts own awards and what became of them.
    // 60: while a member is away, an own Bozja or Zadnor item of another kill between a death and its award makes that award
    //     likely again. Revisions 58 and 59 called it linked.
    // 59: when the game replaces what it shows, enemies that come into view are not taken for newborn (seenSpawning false, no
    //     respawn). Kind 1 says how many came and went in that scan and how long ago the enemy was seen dying there (arrival).
    // 58: two different items right behind one Bozja or Zadnor kill are both linked to it when the drop table lists both.
    // 57: numbers of kind 23 that could be an actor's become -1, as in kind 37. No kind 37 path record during a loading screen, and
    //     counts never join two visits.
    // 56: kind 37 holds what the game said as it came: own award messages, FATE messages, director steps, coffers opened, objects
    //     used, changes of the packet path, and counts of messages that no record holds. Death packets carry hitProof and
    //     enemyTrackId. Mettle lost, ranks, levels and EXP lines are kept raw (kind 23) where no other record reads them.
    //     NPC speech (kind 33) has its text only when the game's own files hold that line.
    // 55: one rule for the coffers of Castrum Lacus Litore, the Dalriada and Delubrum Reginae: an item without an award packet
    //     names the won fight whose coffer is in reach (lootSource 6, fightPlaceId, objectId or cofferCandidates). Mettle at a won end too.
    // 54: a mettle gain in Delubrum Reginae is a kind 23 record of row 9635, with the fight that ended straight before it.
    //     53 was a test build on 52 with one more field; this build does not have that field.
    // 52: items of Delubrum Reginae are never tied to a kill by time. A coffer's items name the fight won last (lootSource 6,
    //     fightPlaceId), an item with an award packet its enemy only straight behind the death, the rest stay open (lootSource 0).
    // 51: pickups, defeats and death packets carry serverOffsetMs, pickups and defeats partyFarthest.
    //     Kind 14 counts the death packets of the visit (deathPackets). No rule changed.
    // 49: a Southern Front drop straight behind its death (2 ms, nothing between) of an enemy that the player or the party hit or
    //     killed is linked also while a party member is away. Likely drops carry hitProof too.
    //     Zadnor fragments, memories and clusters follow the same drop rule (link-v4, dropAnswer).
    // 50: a Eureka item goes to the death straight before it, also when several enemies died within 150 ms (pktVerdict 1 with
    //     several pktCandidates). A further item more than 2 ms behind a kill that already has its item stays open. Gil from the
    //     Challenge Log has lootSource 5 and challengeLogEntry in Eureka, Bozja and Zadnor.
    // 48: a reward names an enemy only when the player, the party or a pet of theirs hit that very enemy, or its death packet
    //     names one of them as the killer (hitProof). Everything else stays open with the death as a candidate.
    // 47: a FATE's own item lines (rows 2071, 2072) in the Occult Crescent name their FATE by its end packet, whatever died just
    // before, and in Eureka also when the game stalled. Kind 24 no longer lists a line that came, but stayed open, as not received.
    // Kind 23 keeps every reward line that no other route reads, in all zones, and every mettle gain without a source.
    // 46: a field coffer's silver, gold and items that come with an award packet name it (North Horn obols). Silver of a FATE or
    //     an engagement needs the phantom job EXP or tomestones that come with it.
    // 45: an engagement's phantom job EXP (kind 23, row 10953) names it, lootSource 3 with encounterId. A Bozja engagement
    //     that pays mettle and no item is a kind 23 record of row 9635.
    // 44: items, silver and gold of an Occult Crescent pot or carrot coffer name it (lootSource 4 with objectId, beside their
    //     award packet) and are in its kind 29 record. After several kills in 5 s the award packet's one death names
    //     the kill, an item whose award names no single death goes to
    //     no kill, and only own or party kills stand against a coffer pickup without an award.
    //     A Eureka coffer keeps items whose award packet has no death or FATE before it, and its gil, beside a kill.
    // 43: Bozja lockboxes, kind 26 place 3 (was 38 on its own branch). Contains 40, 41 and 42.
    // 42: Occult Crescent engagement payouts up to 1.5 s from the end seen, FATE items, coffer pickups (lootSource 4 with objectId),
    //     no source when two things could have paid, knowledge and phantom EXP out of notReceived and currencyPaid,
    //     North Horn pot FATEs. Contains 40 and 41 (job 0336-P).
    // 41: a skirmish end elsewhere in the zone no longer blocks an enemy link on Bozja rows 1232 and 1233,
    //     and an engagement end credits or blocks one only with its own reward block. A drop of a kill whose packet names no killer links through its only
    //     defeat notice, with the second killer field recorded beside it (job 2017K).
    //     Southern Front fragments, memories and clusters follow drop rule version 2 (link-v4), with its answer in dropAnswer.
    //     A kill by a summoned creature counts as its owner's for the pickup and the defeat notice too.
    // 40: Occult Crescent payouts and award order, and deathPacketSecondBy on kind 36 (release 0.0.0.27).
    // 39: Occult Crescent pot coffers (2014741 to 2014743) and carrots (2010139) recognised, pot FATE on coffer and hint records,
    //     listed quests on receipts, joined engagement ends (job 1826-B2). 37 and 38 belong to development branches.
    // 36: Quest activity names only the four Eureka quests, every other quest id, step and quest notice is dropped.
    //     Bozja links: a paid death blocks older ones, the memory quest excuses only its own items, one name with two enemy
    //     types stays unbound, High Morale is read when the reward arrives, defeatAgeMs on every linked pickup (job 1832R).
    // 35: Bozja skirmish, critical engagement and FATE rewards record the own High Morale buff (job 1720H).
    // 34: Match field notices by packet type and killer, link party clusters and include self in partyTotal.
    // 33: link-v3, party kills link (job 1630P)
    // 32: Death packets, notice positions and party counts, zone server in both builds.
    // 31: Numeric item, chain and defeat notices.
    // 29: Bozja pack kills bind by death packet.
    // 28: Bozja field enemy links use packet order (link-v2).
    // 27: Stop sending journalQuests (relic quest steps), activeRelicQuests only.
    // 26: Drop unknown NPC speakers and discard queued uploads on opt-out.
    // 25: Bozja field heartbeat revision and unresolved kill touches.
    // 24: Bozja field journal snapshots, current engagement on kills and key item pickups.
    // 23: item loot from the game message rows 1232, 1233, 2071 and 2072 in Eureka (any language), kill link by award packet, FATE id by FATE end packet, pktOrderDeathSeq (job 1508P). 22: item loot also from the own-name chat line (job 1432L). 21: item loot in any client language, own-level-only EXP level fields, challenge source 4, roster flag. 20: Outsider action touch flags (firstTouch, outsiderActions), sync window flag, outsider claim at death.

    /// <summary>A change is recorded at most this often.</summary>
    public const long MinChangeMs = 5000;

    /// <summary>A periodic record at least this often while recording.</summary>
    public const long PeriodicMs = 60_000;

    public const int LevelBit = 1, JobBit = 2, EurekaBit = 4, BoardBit = 8, ChainBit = 16, GroupBit = 32, StatusBit = 64,
        DeadBit = 128, InstanceBit = 256, OccultBit = 512, BozjaBit = 1024, CombatBit = 2048;

    /// <summary>Changed parts. Continuous values (timers, HP, EXP inside a level) are not changes on their own.</summary>
    public static int Diff(PlayerContext? a, PlayerContext b, Observation? aTop = null, Observation? bTop = null)
    {
        if (a == null)
            return 0;
        var bits = 0;
        if (a.Level != b.Level || a.SyncedLevel != b.SyncedLevel || a.LevelSynced != b.LevelSynced ||
            aTop?.PlayerElementalLevel != bTop?.PlayerElementalLevel ||
            aTop?.PlayerEffectiveElementalLevel != bTop?.PlayerEffectiveElementalLevel ||
            aTop?.PlayerElementalSynced != bTop?.PlayerElementalSynced ||
            aTop?.PlayerKnowledgeLevel != bTop?.PlayerKnowledgeLevel ||
            aTop?.PlayerEffectiveKnowledgeLevel != bTop?.PlayerEffectiveKnowledgeLevel ||
            aTop?.PlayerResistanceRank != bTop?.PlayerResistanceRank)
            bits |= LevelBit;
        if (a.ClassJobId != b.ClassJobId)
            bits |= JobBit;
        if (a.Eureka?.MaxElementalLevel != b.Eureka?.MaxElementalLevel)
            bits |= EurekaBit;
        if (!Same(a.Eureka?.Board, b.Eureka?.Board) || a.Eureka?.Magicite != b.Eureka?.Magicite ||
            a.Eureka?.MagiaAether != b.Eureka?.MagiaAether)
            bits |= BoardBit;
        if (ChainChanged(a.Chain, b.Chain) || a.LastChainNumber != b.LastChainNumber)
            bits |= ChainBit;
        if (a.GroupSize != b.GroupSize || a.Alliance != b.Alliance || !SameRows(a.Group, b.Group))
            bits |= GroupBit;
        if (!a.Statuses.Select(s => s[0]).Order().SequenceEqual(b.Statuses.Select(s => s[0]).Order()))
            bits |= StatusBit;
        if (a.Dead != b.Dead)
            bits |= DeadBit;
        if (a.InstanceStartTs != b.InstanceStartTs || a.PublicInstanceId != b.PublicInstanceId || a.DirectorRowId != b.DirectorRowId ||
            a.CurrentWorldId != b.CurrentWorldId || a.ZoneServerId != b.ZoneServerId)
            bits |= InstanceBit;
        if (a.Occult?.SupportJob != b.Occult?.SupportJob || !Same(a.Occult?.SupportJobLevels, b.Occult?.SupportJobLevels) ||
            a.Occult?.KnowledgeLevelSync != b.Occult?.KnowledgeLevelSync)
            bits |= OccultBit;
        if (a.InCombat != b.InCombat)
            bits |= CombatBit;
        return bits;
    }

    /// <summary>A chain starts (or is extended: the timer jumps up) or ends (the timer runs out).</summary>
    public static bool ChainChanged(float[]? a, float[]? b)
    {
        var ar = a is { Length: > 0 } ? a[0] : 0;
        var br = b is { Length: > 0 } ? b[0] : 0;
        return (ar > 0) != (br > 0) || br > ar + 0.5f;
    }

    /// <summary>1 start, 2 change, 3 periodic; 0 = not due.</summary>
    public static byte Due(long nowMs, long lastMs, bool hasLast, int changed)
    {
        if (!hasLast)
            return 1;
        if (changed != 0 && nowMs - lastMs >= MinChangeMs)
            return 2;
        return nowMs - lastMs >= PeriodicMs ? (byte)3 : (byte)0;
    }

    /// <summary>
    /// Player statuses that may be sent: movement and stealth, death/raise state, food, and the foray action buffs
    /// (Eureka logos actions end in " L", Bozja lost actions start with "Lost ", Occult phantom actions with "Phantom ").
    /// Everything else on the player is dropped.
    /// </summary>
    public static bool IsAllowedStatusName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        return AllowedNames.Contains(name, StringComparer.OrdinalIgnoreCase) ||
               name.EndsWith(" L", StringComparison.Ordinal) ||
               name.StartsWith("Lost ", StringComparison.Ordinal) ||
               name.StartsWith("Phantom ", StringComparison.Ordinal);
    }

    /// <summary>High Morale (Status sheet row 2365, no stacks): "Mettle earned is increased." Raises Bozja mettle rewards.</summary>
    public const uint HighMoraleStatusId = 2365;

    /// <summary>The mettle buffs among own statuses: [[statusId, param, timeLeftDs]], empty when none is active.</summary>
    public static int[][] MettleBuffs(System.Collections.Generic.IEnumerable<(uint Id, int Param, float Remaining)> own) =>
        own.Where(s => s.Id == HighMoraleStatusId)
            .Select(s => new[] { (int)s.Id, s.Param, float.IsFinite(s.Remaining) ? (int)MathF.Round(s.Remaining * 10) : 0 })
            .ToArray();

    public static bool IsElementalExpBuff(int id) => id is 1732 or 1461 or 1587;

    private static readonly string[] AllowedNames =
    [
        "Sprint", "Sneak", "Stealth", "Hide", "Hidden", "Invisible", "Weakness", "Brink of Death", "Transcendent",
        "Raise", "Reraise", "Reraiser", FieldworkRows.SpiritOfTheRemembered, "Well Fed", "Elemental Attunement", "Magia Aether",
        // Eureka EXP buffs (status ids 1732, 1461, 1587): they change the printed EXP bonus.
        "Elemental EXP Up", "Elemental Blessing: EXP", "Elemental Harmony",
        // Bozja mettle buff (status 2365): raises mettle from skirmishes and critical engagements.
        "High Morale",
        // Tank stances (status ids 79, 91, 743, 1833): to see how a party's EXP is shared.
        "Iron Will", "Defiance", "Grit", "Royal Guard"
    ];

    /// <summary>
    /// One other group member as numbers: [classJobId, level, role, forayLevel, effectiveForayLevel, synced].
    /// The foray columns come from the member's PartyMember content key/values (the same keys as PlayerState):
    /// Eureka: elemental level (key 4), effective elemental level (key 2), synced (key 3).
    /// Bozja/Zadnor/Delubrum: resistance rank (key 5); no effective rank or sync flag exists, so 0 and 0.
    /// Occult Crescent: knowledge level (key 7), effective knowledge level (key 6); synced is 1 when the effective
    /// level is below the current one (there is no separate sync key).
    /// Elsewhere, or when the game has not loaded the values for that member, the foray columns are 0.
    /// </summary>
    public static int[] MemberRow(uint territory, int job, int level, int role, ReadOnlySpan<(uint Key, uint Value)> values)
    {
        int foray = 0, effective = 0, synced = 0;
        if (ForayZones.IsEureka(territory))
        {
            foray = Value(values, 4);
            effective = Value(values, 2);
            synced = effective != 0 && Value(values, 3) != 0 ? 1 : 0;
        }
        else if (ForayZones.IsBozja(territory))
        {
            foray = Value(values, 5);
        }
        else if (ForayZones.IsOccultCrescent(territory))
        {
            foray = Value(values, 7);
            effective = Value(values, 6);
            synced = effective != 0 && foray != 0 && effective < foray ? 1 : 0;
        }

        return [job, level, role, foray, effective, synced];
    }

    private static int Value(ReadOnlySpan<(uint Key, uint Value)> values, uint key)
    {
        foreach (var (k, v) in values)
            if (k == key)
                return v > int.MaxValue ? 0 : (int)v;
        return 0;
    }

    /// <summary>The level of a group row that EXP goes by: resistance rank in Bozja, elsewhere the effective foray level. 0 unknown.</summary>
    public static int PayLevel(uint territory, int[] row) => ForayZones.IsBozja(territory) ? row[3] : row[4];

    /// <summary>
    /// A member's row with a 7th number: 1 a tank stance is on, 0 none is. The row stays at six numbers when that is not
    /// known: no stance listed, and the member is in another zone, or is out of sight with no status listed at all.
    /// </summary>
    public static int[] WithStance(int[] row, bool sameZone, bool inSight, System.Collections.Generic.IEnumerable<uint> statusIds)
    {
        var listed = false;
        foreach (var id in statusIds)
        {
            if (id is 79 or 91 or 743 or 1833) // Iron Will, Defiance, Grit, Royal Guard
                return [.. row, 1];
            listed |= id != 0;
        }
        return sameZone && (inSight || listed) ? [.. row, 0] : row;
    }

    /// <summary>Group rows sorted by every column, so the same group always gives the same order.</summary>
    public static int[][] SortRows(System.Collections.Generic.IEnumerable<int[]> rows) =>
        rows.OrderBy(r => r, RowOrder.Instance).ToArray();

    private sealed class RowOrder : System.Collections.Generic.IComparer<int[]>
    {
        public static readonly RowOrder Instance = new();

        public int Compare(int[]? x, int[]? y)
        {
            if (ReferenceEquals(x, y))
                return 0;
            if (x == null)
                return -1;
            if (y == null)
                return 1;
            for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
            {
                var c = x[i].CompareTo(y[i]);
                if (c != 0)
                    return c;
            }
            return x.Length.CompareTo(y.Length);
        }
    }

    internal static bool SameInts(int[]? a, int[]? b) => Same(a, b);

    private static bool Same(int[]? a, int[]? b) => a == null ? b == null : b != null && a.SequenceEqual(b);

    private static bool SameRows(int[][] a, int[][] b) =>
        a.Length == b.Length && a.Zip(b).All(p => p.First.SequenceEqual(p.Second));
}

/// <summary>Name-free one-line summary of a kind 19 record (numbers only).</summary>
internal static class ContextLog
{
    public static string Line(Observation o)
    {
        var c = o.Situation;
        if (c == null)
            return "context 19";
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return string.Format(inv,
            "context 19 reason {0} changed 0x{1:X3} job {2} lvl {3} el {4}/{5} kl {6}/{7} board {8} chain {9} #{10} group {11} statuses {12} dead {13} instance {14}",
            c.Reason, c.Changed, c.ClassJobId, c.Level, o.PlayerEffectiveElementalLevel ?? 0, o.PlayerElementalLevel ?? 0,
            o.PlayerEffectiveKnowledgeLevel ?? 0, o.PlayerKnowledgeLevel ?? 0,
            c.Eureka == null ? "-" : string.Join(",", c.Eureka.Board), c.Chain is { Length: > 0 } ch ? ch[0].ToString("0.0", inv) : "-",
            c.LastChainNumber ?? 0, c.GroupSize, c.Statuses.Length, c.Dead ? 1 : 0, c.InstanceStartTs ?? 0);
    }

    /// <summary>Group rows as "job/level/role foray effective/current sync" per member; numbers only.</summary>
    public static string GroupLine(int[][] group) =>
        group.Length == 0 ? "-" : string.Join("; ", group.Select(r => r.Length < 6
            ? string.Join("/", r)
            : $"{r[0]}/{r[1]}/{r[2]} foray {r[4]}/{r[3]}{(r[5] != 0 ? " synced" : "")}"));
}
