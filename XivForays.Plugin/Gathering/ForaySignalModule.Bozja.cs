using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using XivMate.DataGathering.Forays.Dalamud.Services;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

// Field notices keep their own context. Only numeric receipts count towards pickup totals.
internal sealed partial class ForaySignalModule
{
    private readonly HashSet<long> boundFieldDeaths = [];

    private static unsafe bool? FieldLevelSync()
    {
        var state = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
        return state == null ? null : state->IsLevelSynced;
    }

    // Keep field notices out of the general order-based matcher and visible-only fallback.
    private void RecordBozjaDefeat(ILogMessageEntity source, OwnCharacter player, uint? nameId, long mono, long tickUs)
    {
        PrepareExpScope();
        var context = BeginNotice(observations.GetContext(), mono);
        byte by = 0;
        byte? visible = null;
        BozjaDefeats.Candidate? candidate = null;
        try
        {
            by = BozjaCategory(source, player);
#if XIVFORAYS_DEV
            var meter = HookMeter.Start();
#endif
            // What stands around the player says nothing while the screen loads.
            var loading = forayService.IsLoading;
            using var scan = enemies.NewDefeatScan();
            var choice = loading ? null : scan.Choose(nameId, context.ObservedAtMs);
#if XIVFORAYS_DEV
            HookMeter.Stop("object scan for a defeat line", meter);
#endif
            visible = loading ? null : choice?.Candidates ?? 0;
            if (choice is { Candidates: 1, Match: EnemyMatch.WeakNameOnly } named)
                candidate = enemies.FieldCandidate(context.VisitId, named.Target);
        }
        catch (Exception)
        {
            // A missing roster or visible scan must not lose the numeric notice.
        }
        ObserveDefeat(LogNotices.DefeatRow, by);
        if (by != 0)
            containers.Defeat(context.VisitId, mono);
#if XIVFORAYS_DEV
        ObserverLog.Note((int)ObservationKind.SelfDefeat, "logmessage", LogNotices.DefeatRow,
            parameters: [(int)by], ordinal: context.NoticeOrdinal, nameId: nameId);
#endif
        var notice = WithNoticeSnapshot(BozjaDefeats.Notice(context, by, visible, ReadJournalSteps));
        try
        {
            var version = forayService.RecordingVersion;
            var local = player.Entity;
            var party = FieldParty();
            var deaths = bozja.WithOwners(ledger.FieldDeathsNear(context.VisitId, context.TerritoryId, version, tickUs));
            var alliance = partyList.IsAlliance;
            if (deaths is { Count: > 0 })
            {
                notice = BozjaDefeats.NameFromDeaths(notice, nameId, deaths, entity => enemies.SeenEntity(context.VisitId, entity));
                notice = BozjaDefeats.LinkByPacket(notice, deaths, nameId, alliance, bozja.ActorAtDeath,
                    boundFieldDeaths, track => enemies.ClaimFieldDefeat(track, by));
            }
            if (by == (byte)ObjectCategory.Self && notice.EnemyTrackId == null)
            {
                var groupSize = party?.Size ?? 0;
                if (candidate is { } enemy &&
                    bozja.WithOwner(ledger.SoleFieldDeath(context.VisitId, context.TerritoryId, version, tickUs)) is { } death &&
                    !boundFieldDeaths.Contains(death.Seq))
                    notice = BozjaDefeats.Link(notice, enemy, nameId, groupSize, alliance,
                        local, death, damage.AtDeath(death.Seq), enemies.ClaimFieldDefeat);
                if (notice.EnemyTrackId == null && deaths != null)
                    notice = BozjaDefeats.LinkByDeath(notice, deaths, local, nameId, groupSize, alliance,
                        entity => enemies.FieldCandidateByEntity(context.VisitId, entity),
                        packet => !boundFieldDeaths.Contains(packet), enemies.ClaimFieldDefeat, damage.AtDeath);
                if (notice.EnemyTrackId != null && notice.PktSeq is { } seq)
                    boundFieldDeaths.Add(seq);
            }
            if (party != null) notice = party.Stamp(notice, deaths);
            bozja.NoteNotice(notice, tickUs);
            if (party != null && deaths != null && BozjaDefeats.AwaitPickup(notice, deaths, local, alliance,
                    party, entity => enemies.SeenActor(context.VisitId, entity), nameId) is { } pending)
            {
                // Keep the notice's original sync context while the award pairing settles.
                syncWindow.Zone(context.TerritoryId);
                var sync = syncWindow.FieldAt(notice.ObservedAtMs, FieldLevelSync());
                bozja.Follow(context.VisitId, version, tickUs);
                bozja.HoldDefeat(pending with { Notice = notice with { SyncWindow = sync } }, tickUs);
                return;
            }
        }
        catch (Exception)
        {
            // Missing evidence leaves the structured notice intact.
        }
        Emit(notice);
    }

    private BozjaParty? FieldParty()
    {
        try
        {
            if (forayService.OwnEntity() is not (> 0 and var me)) return null;
            var size = partyList.Length;
            var party = new BozjaParty(me, size, partyList.Select(member => member.EntityId));
            return size == partyList.Length ? party : null;
        }
        catch (Exception)
        {
            // A failed roster read must not lose a receipt.
            return null;
        }
    }

    private byte BozjaCategory(ILogMessageEntity source, OwnCharacter player)
    {
        // SourceEntity is structured data, independent of how a chat tab prints the line.
        var name = source.Name.ExtractText();
        var home = source.HomeWorldId;
        if (home == 0 || player.World == 0 || string.IsNullOrWhiteSpace(player.Name) ||
            string.IsNullOrWhiteSpace(name))
            return 0;
        if (home == player.World && name == player.Name)
            return BozjaDefeats.Category(true, true, false, false);

        var size = partyList.Length;
        var members = new HashSet<uint>();
        var inParty = false;
        foreach (var member in partyList)
        {
            if (member.EntityId is 0 or 0xE0000000 || member.World.RowId == 0 ||
                string.IsNullOrWhiteSpace(member.Name.TextValue) || !members.Add(member.EntityId))
                return 0;
            inParty |= member.World.RowId == home && member.Name.TextValue == name;
        }
        var complete = size == partyList.Length && size == members.Count && (size == 0 || members.Contains(player.Entity));
        var other = false;
        if (complete && !inParty && !forayService.IsLoading)
            foreach (var actor in objects)
                if (actor is IPlayerCharacter seen && seen.EntityId is not (0 or 0xE0000000) &&
                    seen.EntityId != player.Entity && !members.Contains(seen.EntityId) &&
                    seen.HomeWorld.RowId == home && seen.Name.TextValue == name)
                {
                    other = true;
                    break;
                }
        return BozjaDefeats.Category(false, complete, inParty, other);
    }

    private BozjaPickups? bozjaRoute;
    private BozjaPickups bozja => bozjaRoute ??= actorDeath.Bozja =
        new BozjaPickups(SendBozjaRecord,
            territory => Enabled && forayService.IsContentEnabled(territory),
            (item, quantity, tick) => ledger.Guard(() => ledger.NoteLoot(checked((int)item), checked((int)quantity), tick)),
            () => forayService.BozjaOptOuts,
            seq => ledger.PathState == PacketPath.On && boundFieldDeaths.Add(seq),
            FieldParty, enemies.SeenActor, enemies.SummonOwner);

    private void RecordBozjaRow(uint row, uint itemId, uint? quantity, long mono, long tickUs)
    {
        PrepareExpScope();
        bozja.Follow(forayService.VisitId, forayService.RecordingVersion, tickUs);
        LootCounters.RowTaken();
        actorDeath.Awards.Read(forayService.VisitId, forayService.RecordingVersion, row, mono);
        var record = PacketLootRecords.StampChallenge(BozjaRecord(itemId, quantity, row, mono), tickUs, ledger);
        if (ForayZones.IsRaid(record.TerritoryId, record.MapId) && !forayService.IsLoading && objects.LocalPlayer is { } player)
            record = record with
            {
                RaidPay = RaidLoot.Pay(record.VisitId, itemId, row, tickUs, ledger, actorDeath.Fights, RaidCoffersNear(player.Position))
            };
        bozja.TakeRow(record, row, itemId, quantity, tickUs, party: FieldParty(),
            buffs: MettleBuffsNow());
    }

    private void RecordBozjaChat(bool own, IReadOnlyList<uint> items, string text, string? itemName, string? ownName,
        long mono)
    {
        PrepareExpScope();
        var nowUs = CaptureKey.TickUs();
        bozja.Follow(forayService.VisitId, forayService.RecordingVersion, nowUs);
        var result = LootIntake.ReadChat(own, items, text, itemName, ownName);
        if (result.Outcome == LootIntake.ChatOutcome.Refused)
            LootCounters.Refused();
        else
        {
            LootCounters.Taken();
            var record = BozjaRecord(result.ItemId, result.Quantity, null, mono) with { PartySize = FieldParty()?.Size };
            bozja.TakeChat(record, result.ItemId, result.Quantity, nowUs);
        }
    }

    /// <summary>The bare record: when, where, and what. No kill, FATE or engagement.</summary>
    private Observation BozjaRecord(uint itemId, uint? quantity, uint? row, long mono)
    {
        var context = BeginNotice(observations.GetContext(), mono);
        var record = context with
        {
            Kind = ObservationKind.Loot, GameId = itemId, Quantity = quantity, NoticeRow = row
        };
#if XIVFORAYS_DEV
        ObserverLog.Note((int)ObservationKind.Loot, row != null ? "logmessage" : "chat", row, itemId, quantity,
            ordinal: record.NoticeOrdinal);
#endif
        return QuestCapture.WithBozjaJournal(WithNoticeSnapshot(record), ReadJournalSteps);
    }

    private void DrainBozja()
    {
        var nowUs = CaptureKey.TickUs();
        bozja.Follow(forayService.VisitId, forayService.RecordingVersion, nowUs);
        bozja.Drain(nowUs);
    }

    /// <summary>Sharing was turned off: what is held is dropped, nothing leaves after the player opts out.</summary>
    private void FlushBozja()
    {
        try
        {
            bozja.Flush(CaptureKey.TickUs());
        }
        catch (Exception ex)
        {
            log.Warning($"Foray loot finishing failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Own mettle buffs now (High Morale), empty when none; null when the status list cannot be read.</summary>
    private int[][]? MettleBuffsNow()
    {
        try
        {
            if (objects.LocalPlayer is not { } player)
                return null;
            return ContextRules.MettleBuffs(player.StatusList.Where(s => s.StatusId != 0)
                .Select(s => (s.StatusId, (int)s.Param, s.RemainingTime)));
        }
        catch (Exception)
        {
            return null;
        }
    }

    // Also for a kill that its pickup named: every kill of the two fields passes here.
    private Observation FieldShares(Observation record)
    {
        var result = record;
        return ledger.Guard(() => result = DamageRecords.Gap(DamageRecords.Field(record, ledger, damage.AtDeath,
            record.VisitId == forayService.VisitId ? damage.Why : (byte)3), ledger)) ? result : record;
    }

    private void SendBozjaRecord(Observation record)
    {
        QueueSignal(record);
#if XIVFORAYS_ROUTE
        // A kill that is only tied to its enemy when the loot comes counts for the sign too.
        if (record is { Kind: ObservationKind.SelfDefeat, EnemyTrackId: { } track })
            enemies.ShowOwnKill(track);
#endif
        if (record.Kind == ObservationKind.Loot && record.NoticeRow.HasValue)
            LootCounters.BozjaRecord(record, IsFragment(record.GameId));
    }

    // Display only. Use the English sheet on every client and keep lookup failures out of capture.
    private bool IsFragment(uint? itemId)
    {
        if (itemId is not { } id || BozjaPickups.IsKeyItem(id))
            return false;
        try
        {
            return data.GetExcelSheet<Item>(ClientLanguage.English).TryGetRow(id, out var item) &&
                   item.Name.ExtractText().StartsWith("Forgotten Fragment of ", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
