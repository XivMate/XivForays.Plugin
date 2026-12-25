using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using XivMate.DataGathering.Forays.Dalamud.Services;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

// Kind 22 takes its amount from the paired kettle packet at the notice. Memory sampling keeps the fallback and
// local cross-check running. Linked packet owners supply kill identity without guessing grouped rewards.
internal sealed partial class ForaySignalModule
{
    /// <summary>A light notice waits this long so the kettle value and EXP have updated and the kill is resolved.</summary>
    private const long GainHoldMs = 1800;

    /// <summary>A repeat of the same light row and parameters this close to a pending one is the same notice.</summary>
    private const long GainDedupeMs = 400;

    private readonly ChainNotices chainNotices = new();

    private readonly GainKills gainKills = new();
    private readonly GainFates gainFates = new();
    private readonly GainSamples gainSamples = new();
    private readonly NoticeNet noticeNet = new();
    private readonly List<PendingGain> pendingGains = [];

    // One light memory reader only: kind 20 and kind 22 share lightSource; LightTick stores the 1 s reading here.
    private KettleReading? lastLightReading;

    private KettleReading? ReadLight(Observation context, string source, uint? row = null, int[]? parameters = null)
    {
        var value = lightSource.Read(context.VisitId);
#if XIVFORAYS_DEV
        if (lightSource.IsUnverified)
        {
            var trace = lightSource.LastRead;
            // Append diagnostics to the normal record prefix; existing observer fields retain their order.
            ObserverLog.Note((int)ObservationKind.KettleLight, source, row, parameters: parameters,
                unverified: true, kettle: trace);
            ObserverLog.Note((int)ObservationKind.LightGain, source, row, parameters: parameters,
                unverified: true, kettle: trace);
            var line = FormattableString.Invariant($"kettle {source} row={row} director={trace?.Director} block={trace?.Block} yield={trace?.Yield} bar={trace?.Bar} unverified=1");
            lightLog.Add(line);
            log.Information(line);
        }
#endif
        return value;
    }


    private static int[] NoticeParameters(global::Dalamud.Game.Chat.ILogMessage message)
    {
        var list = new List<int>();
        for (var i = 0; i < NoticeNet.MaxParams; i++)
        {
            if (!message.TryGetIntParameter(i, out var value))
                break;
            list.Add(value);
        }

        return list.ToArray();
    }

    private void ClearGains()
    {
        pendingGains.Clear();
        gainKills.Clear();
        gainFates.Clear();
        gainSamples.Clear();
        chainNotices.Clear();
        noticeNet.Clear();
        ClearExp();
    }

    /// <summary>An "EXP chain #n" notice: kept by time so a light gain can take the chain number of its own kill.</summary>
    private void NoteChainNotice(uint number, long atMs)
    {
        chainNotices.Add(number, atMs);
        NoteOrder("chain #" + number, atMs);
    }

    private int orderLogged;

    /// <summary>Raw notice order for the first 60 events of a session (numbers only), to confirm the order of light, chain and defeat notices.</summary>
    private void NoteOrder(string what, long atMs)
    {
        if (orderLogged++ < 60)
            lightLog.Add("order t=" + atMs % 1_000_000 + " " + what);
    }

    /// <summary>A defeat notice (own or party): remembered at once, before the enemy is resolved, with the enemy name id.</summary>
    private void NoteDefeatNotice(Observation defeat, uint? nameId)
    {
        // Own and party kills only: a non-party kill (defeatBy 3) never takes a light gain (field work P3).
        if (!ForayZones.IsEureka(defeat.TerritoryId) || !LogNotices.IsOwnOrParty(defeat.DefeatBy))
            return;
        gainKills.Upsert(GainKill.From(defeat, nameId));
        NoteOrder("defeat by " + defeat.DefeatBy + " nameId " + nameId, defeat.ObservedAtMs);
    }

    /// <summary>A FATE completion (seen finishing in the FATE table, or its reward window opened): remembered for the light link.</summary>
    private void NoteGainFate(uint fateId, long atMs, byte? rank)
    {
        gainFates.Upsert(new GainFate(atMs, fateId, rank));
        NoteOrder("fate " + fateId + (rank is { } r ? " rank " + r : ""), atMs);
    }

    /// <summary>A kill record that has been resolved and is being recorded: remembered for the 3 s light link.</summary>
    private void NoteGainKill(Observation observation)
    {
        if (observation.Kind == ObservationKind.SelfDefeat && LogNotices.IsOwnOrParty(observation.DefeatBy) &&
            ForayZones.IsEureka(observation.TerritoryId))
            gainKills.Upsert(GainKill.From(observation));
    }

    /// <summary>Kind 23: an unmatched LogMessage row with its integer parameters (numbers only), throttled and deduped.</summary>
    private bool RecordNotice(uint row, int[] parameters, long now)
    {
        if (!noticeNet.Accept(row, parameters, now))
            return false;
        var context = observations.GetContext();
        if (!ForayZones.IsEureka(context.TerritoryId))
            return false;
#if XIVFORAYS_DEV
        ObserverLog.Note((int)ObservationKind.Notice, "logmessage", row, parameters: parameters);
#endif
        Emit(context with { Kind = ObservationKind.Notice, NoticeRow = row, NoticeParams = parameters });
        return true;
    }

    /// <summary>The game's own award to the player: a reward line, an exchange, or one that did not fit any more.</summary>
    private bool IsAwardRow(uint row) =>
        IsRewardRow(row) || LogNotices.IsExchange(row) || InventoryFullRows.IsFull(row) || EnglishNotices.IsCappedRow(row);

    private readonly Dictionary<uint, bool> rewardRows = [];

    private bool IsRewardRow(uint row)
    {
        if (!rewardRows.TryGetValue(row, out var reward))
            rewardRows[row] = reward = !EurekaQuests.NoticeRows.Contains(row) &&
                data.GetExcelSheet<Lumina.Excel.Sheets.LogMessage>(global::Dalamud.Game.ClientLanguage.English).TryGetRow(row, out var line) &&
                LogNotices.IsRewardNotice(line.LogKind.RowId, line.Text.ExtractText());
        return reward;
    }

    /// <summary>
    /// A reward line that no other route reads, in every recorded zone: kept raw with its numbers, never thinned out and
    /// never given a source. Another player's line is not the recorder's reward.
    /// </summary>
    private bool RecordUnlistedReward(global::Dalamud.Game.Chat.ILogMessage message, uint row, bool exchange, long tick)
    {
        if (!exchange && !IsRewardRow(row))
            return false;
        if (!IsOwnLine(message))
            return false;
        var notice = observations.GetContext() with
        {
            Kind = ObservationKind.Notice, NoticeRow = row,
            NoticeParams = LogNotices.RawParameters(message.ParameterCount, i => message.TryGetIntParameter(i, out var value) ? value : null)
        };
        ledger.Guard(() => notice = PacketLootRecords.StampRepeatedPay(notice, tick, ledger));
        Emit(notice);
        return true;
    }

    /// <summary>Another player's line is not the recorder's reward.</summary>
    private bool IsOwnLine(global::Dalamud.Game.Chat.ILogMessage message) =>
        message.SourceEntity is not { IsPlayer: true } source ||
        forayService.Own() is { } own && source.HomeWorldId == own.World && source.Name.ExtractText() == own.Name;

    private long levelExpAtMs = long.MinValue / 2;

    /// <summary>
    /// EXP for the job's level, in the Southern Front, Zadnor and the Occult Crescent: one kind 23 record with the amount, held for
    /// two seconds because the end of the engagement that paid it can be seen after it. Elsewhere it stays an unlisted reward.
    /// </summary>
    private bool RecordLevelExp(global::Dalamud.Game.Chat.ILogMessage message, uint row, bool field, long tick)
    {
        var occult = ForayZones.IsOccultCrescent(forayService.TerritoryId);
        if (!LogNotices.IsLevelExpRow(row) || !field && !occult || !IsOwnLine(message))
            return false;
        levelExpAtMs = Environment.TickCount64;
        var notice = observations.GetContext() with
        {
            Kind = ObservationKind.Notice, NoticeRow = row,
            NoticeParams = LogNotices.RawParameters(message.ParameterCount, i => message.TryGetIntParameter(i, out var value) ? value : null)
        };
        PrepareExpScope();
        if (field)
        {
            bozja.Follow(forayService.VisitId, forayService.RecordingVersion, tick);
            bozja.NoteLevelExp(notice, tick);
            return true;
        }
        ledger.NoteLevelExp(tick);
        linker.EventNotice(notice with { LootRowTickUs = tick }, Emit);
        return true;
    }

    /// <summary>True when the job stands at the highest level this account can reach. Null when it does not, or nobody can tell.</summary>
    private unsafe bool? ExpAtCapNow(uint territory)
    {
        if (!ForayZones.IsBozjaField(territory) && !ForayZones.IsOccultCrescent(territory))
            return null;
        var state = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
        // The EXP line of the same payout may have brought the last level.
        return state != null && LogNotices.AtLevelCap(state->CurrentLevel, state->MaxLevel, Environment.TickCount64 - levelExpAtMs) ? true : null;
    }

    private Observation WithExpCap(Observation context) => context with { ExpAtCap = ExpAtCapNow(context.TerritoryId) };

    /// <summary>
    /// Occult Crescent job EXP, knowledge and "cannot carry any more" rows as they came. Never thinned out: two equal
    /// payouts are two records.
    /// </summary>
    private void RecordOccultNotice(uint row, int[] parameters, long tick)
    {
        var context = observations.GetContext();
        if (!ForayZones.IsOccultCrescent(context.TerritoryId))
            return;
#if XIVFORAYS_DEV
        ObserverLog.Note((int)ObservationKind.Notice, "logmessage", row, parameters: parameters);
#endif
        var notice = WithExpCap(context) with { Kind = ObservationKind.Notice, NoticeRow = row, NoticeParams = parameters };
        ledger.Guard(() => notice = PacketLootRecords.StampJobExp(notice, tick, ledger));
        if (notice.PktSeq != null)
            linker.EventNotice(notice, Emit);
        else
            Emit(notice);
    }

    /// <summary>A light LogMessage row: remembered now, finished about 1 s later (<see cref="GainTick"/>).</summary>
    private void RecordGainNotice(uint row, byte type, int[] parameters, LightPairing? packet)
    {
        var context = observations.GetContext();
        if (!LightGainRows.InKettleZone(context.TerritoryId))
            return;
#if XIVFORAYS_DEV
        // Read on every notice as well as every tick, even when notice deduplication suppresses the finished gain.
        if (lightSource.IsUnverified)
            ReadLight(context, "logmessage", row, parameters);
#endif
        if (PacketLightRecords.Dedupe(pendingGains, row, parameters, context.ObservedAtMs, packet != null, GainDedupeMs))
            return;
        context = StampLightNotice(context, packet);
#if XIVFORAYS_DEV
        if (!lightSource.IsUnverified)
            ObserverLog.Note((int)ObservationKind.LightGain, "logmessage", row, parameters: parameters);
#endif
        NoteOrder("light row " + row, context.ObservedAtMs);
        var snapshot = playerContext.Snapshot(context);
        GainRecords.Enqueue(pendingGains, new PendingGain(context.ObservedAtMs, context.ObservedAtMs + GainHoldMs,
            context, snapshot, row, type, parameters), bufferWarnings);
    }

    /// <summary>Called every 1 s signal tick in Eureka: takes the sample and finishes light notices that are due.</summary>
    private void GainTick(Observation context, bool flushAll)
    {
        if (!ForayZones.IsEureka(context.TerritoryId))
        {
            FinishGains(null, true);
            ExpTick(context.VisitId, null);
            return;
        }

        var kettle = LightGainRows.InKettleZone(context.TerritoryId);
        var value = kettle ? lastLightReading : null;
        var snapshot = playerContext.Snapshot(context);
        var sample = new GainSample(context.ObservedAtMs, value?.Yield, value?.Bar, snapshot?.Eureka?.Experience,
            snapshot?.Eureka?.ExperienceNeeded, context.PlayerElementalLevel, context.PlayerEffectiveElementalLevel,
            context.PlayerElementalSynced);
        ObserveBurst(context, snapshot);
#if XIVFORAYS_DEV
        ObserverLog.Note((int)ObservationKind.ElementalExp, "memory", quantity: sample.Experience,
            actualLevel: sample.ElementalLevel, effectiveLevel: sample.EffectiveLevel, synced: sample.Synced);
#endif
        lightLog.Source = !kettle ? "not in Pagos or Pyros" :
#if XIVFORAYS_DEV
            lightSource.IsUnverified && lightSource.IsOn ? "kettle value read: unverified" :
#endif
            lightSource.IsOn ? "kettle value read: on" : "kettle value read: off (notices only)";
        FinishGains(sample, flushAll);
        ExpTick(context.VisitId, sample);
        gainSamples.Add(sample);
    }

    private void FinishGains(GainSample? after, bool all)
    {
        if (pendingGains.Count == 0)
            return;
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var due = pendingGains.Where(p => all || nowMs >= p.DueMs).ToList();
        foreach (var pending in due)
        {
            pendingGains.Remove(pending);
            var observation = BuildGain(pending, after);
            Emit(observation);
            var display = observation;
            if (observation.VisitId == forayService.VisitId)
                ledger.Guard(() => display = PacketChainRecords.ForDisplay(observation, ledger));
            var line = LightGainLog.Line(display);
#if XIVFORAYS_DEV
            line += lastPacketComparison;
            if (lightSource.IsUnverified)
                line += " unverified=1";
#endif
            lightLog.Add(line, MakeRow(display));
            log.Information(line);
        }
    }

    private Observation BuildGain(PendingGain pending, GainSample? after)
    {
        var kill = gainKills.Find(pending.NoticeMs);
        long? killGap = kill is { } kf ? kf.GapMs : null;
        if (kill == null && gainKills.FindAfter(pending.NoticeMs, 1800) is { } later)
        {
            kill = later;
            killGap = -(long)later.GapMs;
        }

        var before = gainSamples.Before(kill?.Kill.AtMs ?? pending.NoticeMs);
        var fate = gainFates.Find(pending.NoticeMs);
        var effective = ledger.PathState == PacketPath.Off
            ? pending with { Context = PacketLightRecords.WithoutPacket(pending.Context, ledger.Why) } : pending;
        var record = GainRecords.Build(effective, after, kill, before, fate);
#if XIVFORAYS_DEV
        lastPacketComparison = $" old={kill?.Kill.TrackId?.ToString() ?? "none"} pkt={record.PktVerdict.GetValueOrDefault()}";
#endif
        record = StampLightIdentity(record);
        if (ledger.PathState == PacketPath.Off)
            record = GainRecords.Build(pending with { Context = PacketLightRecords.WithoutPacket(pending.Context, ledger.Why) },
                after, kill, before, fate);
        var chain = chainNotices.Find(kill?.Kill.AtMs ?? pending.NoticeMs, pending.NoticeMs);
        lastGainExtra = (killGap, chain?.GapMs, kill?.Kill.NameId, kill?.Kill.Level);
        // A FATE source has no kill to take the chain from: its chain number would be the last kill's, so it is left out.
        if (kill == null && fate != null)
            return record with { ChainNumber = null, ChainAgeMs = null };
        return record with
        {
            ChainNumber = chain?.Number,
            ChainAgeMs = chain is { } c ? (uint)Math.Abs(c.GapMs) : null
        };
    }

    private (long? KillGap, long? ChainGap, uint? NameId, byte? Level) lastGainExtra;

    private void PrepareLedgerScope()
    {
        ledger.EnsureScope(forayService.VisitId, forayService.TerritoryId, forayService.RecordingVersion);
    }

    private string FateName(uint? id) =>
        id is { } fate && data.GetExcelSheet<Lumina.Excel.Sheets.Fate>().TryGetRow(fate, out var row) ? row.Name.ExtractText() : "";

    private string StatusName(int id) =>
        data.GetExcelSheet<Status>().TryGetRow((uint)id, out var row) ? row.Name.ExtractText() : "";

    /// <summary>The Debug table and CSV row of a finished gain. Names are enemy and status names only.</summary>
    private LightRow MakeRow(Observation o)
    {
        var (killGap, chainGap, nameId, level) = lastGainExtra;
        var enemy = nameId is { } n && data.GetExcelSheet<BNpcName>().TryGetRow(n, out var row) ? row.Singular.ExtractText() : "";
        if (enemy == "" && o.GameId != null)
            enemy = "id " + o.GameId;
        var ids = o.Situation is { } s ? s.Statuses.Select(x => x[0]).ToArray() : [];
        var names = ids.Where(ContextRules.IsElementalExpBuff).Select(StatusName).Where(name => name.Length != 0).ToArray();
        var amount = o.GainAmount;
        var wrapped = o.GainYieldBefore != null && o.GainYieldAfter != null && o.GainYieldBefore != o.GainYieldAfter;
        return new LightRow(DateTimeOffset.FromUnixTimeMilliseconds(o.ObservedAtMs), o.ChainNumber, chainGap, o.GainType ?? 0, amount,
            wrapped && amount == null, enemy, o.IsMutated == true, o.IsAdapted == true, o.GameId, level, o.Situation?.GroupSize ?? 0,
            string.Join(" + ", names), string.Join(" ", ids), o.GainBarBefore, o.GainBarAfter, o.GainYieldBefore, o.GainYieldAfter,
            o.GainExperienceBefore, o.GainExperienceAfter, o.GainExperienceNeededAfter, o.GainElementalLevelAfter, killGap, o.NoticeRow ?? 0,
            o.GainSource ?? 0, o.FateRewardId, o.GainFateRank, FateName(o.FateRewardId), o.GainAtLeast);
    }
}
