using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Party;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;
using NativeCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using NativePartyMember = FFXIVClientStructs.FFXIV.Client.Game.Group.PartyMember;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// Kind 19 PlayerContext (task 2026-11-08-1300), sampled on the existing 1 s signal tick and recorded on change
/// (at most every 5 s) or every 60 s. READ-ONLY: static-address structs (PlayerState, UIState, Framework,
/// EventFramework, GroupManager party members) and the object table / party list; no game function calls, no hooks.
/// Group members are job / level / role / foray level / effective foray level / synced / tank stance only; own statuses
/// are allow-listed.
/// </summary>
public sealed class PlayerContextSampler(IObjectTable objectTable, IPartyList partyList, IDataManager dataManager, IPluginLog log)
{
    private readonly Lazy<HashSet<uint>> allowedStatusIds = new(() =>
        dataManager.GetExcelSheet<Status>(ClientLanguage.English)
            .Where(row => ContextRules.IsAllowedStatusName(row.Name.ExtractText()))
            .Select(row => row.RowId).ToHashSet());

    // Kind 28 (field work P5): the Raise and Reraise status ids, by name from the Status sheet (Core.FieldworkRows).
    private readonly Lazy<(HashSet<uint> Raise, HashSet<uint> Reraise)> raiseStatusIds = new(() =>
    {
        var sheet = dataManager.GetExcelSheet<Status>(ClientLanguage.English);
        HashSet<uint> Named(string[] names) => sheet
            .Where(row => names.Contains(row.Name.ExtractText(), StringComparer.OrdinalIgnoreCase))
            .Select(row => row.RowId).ToHashSet();
        return (Named(FieldworkRows.RaiseStatusNames), Named(FieldworkRows.ReraiseStatusNames));
    });

    private readonly DeathTracker death = new();

    private readonly Lazy<Dictionary<uint, byte>> roles = new(() =>
        dataManager.GetExcelSheet<ClassJob>().ToDictionary(row => row.RowId, row => row.Role));

    private PlayerContext? last;
    private Observation? lastTop;
    private long lastMs;
    private Guid visitId;
    private readonly ChainNow sampledChain = new();

    internal int Recorded { get; private set; }
    internal string LastLine { get; private set; } = "";

    /// <summary>The last group rows as text (numbers only), for the Debug tab: "job/level/role el eff/cur sync".</summary>
    internal string LastGroupLine { get; private set; } = "";

    internal void Reset()
    {
        last = null;
        lastTop = null;
        sampledChain.Clear();
        visitId = Guid.Empty;
        death.Clear();
    }

    /// <summary>Drops an open death without a record (a Record in toggle changed, job 2356P).</summary>
    internal void ClearDeath() => death.Clear();

    /// <summary>From the "EXP chain #n" game notice (system channel only).</summary>
    internal void NoteChain(Guid currentVisit, uint number, long atMs) => sampledChain.Note(currentVisit, number, atMs);

    internal void NoteChainEnd(Guid currentVisit, Guid endedVisit) => sampledChain.End(currentVisit, endedVisit);

    internal void ClearChain() => sampledChain.Clear();

    /// <summary>
    /// The last chain notice in this visit while the UIState timer runs. A stopped timer or a recorded end gives
    /// zero until the next chain notice (see <see cref="ChainNow"/>).
    /// </summary>
    internal unsafe (uint? Number, uint? AgeMs) ChainAt(Guid currentVisit, long nowMs)
    {
        var ui = UIState.Instance();
        var remaining = ui == null ? (float?)null : ui->Chain.RemainingTime;
        return sampledChain.At(currentVisit, remaining is { } seconds ? float.IsFinite(seconds) && seconds > 0 : null,
            nowMs);
    }

    internal void Tick(Observation context, Action<Observation> record)
    {
        if (visitId != context.VisitId)
        {
            // Kind 28: an open death of the old visit was already closed by CloseDeath (called before every tick).
            last = null;
            lastTop = null;
            death.Clear();
            visitId = context.VisitId;
        }

        sampledChain.Follow(context.VisitId);
        var current = Read(context);
        if (current == null)
            return;
        ObserveDeath(context, current, record);
        LastGroupLine = ContextLog.GroupLine(current.Group);
        var now = Environment.TickCount64;
        var changed = ContextRules.Diff(last, current, lastTop, context);
        var reason = ContextRules.Due(now, lastMs, last != null, changed);
        if (reason == 0)
            return;

        var observation = SignalRecords.Context(context, current, reason, changed);
        last = current;
        lastTop = context;
        lastMs = now;
        record(observation);
        Recorded++;
        LastLine = ContextLog.Line(observation);
        LogNotes.Note(log, LastLine);
    }

    /// <summary>Kind 28 (field work P5), on every signal tick before the recordable-zone gate (Core.DeathTracker.Close).</summary>
    internal void CloseDeath(Guid currentVisitId, Func<uint, bool> recordsTerritory, Action<Observation> record)
    {
        var open = death.Close(currentVisitId, recordsTerritory);
#if XIVFORAYS_DEV
        if (open != null)
            LogNotes.Note(log, $"[dev fieldwork] death visit end ko={open.KoAtMs} revive={open.ReviveAtMs?.ToString() ?? "-"} raise={open.RaiseSeen} after={open.DeathLevelAfter?.ToString() ?? "-"}/{open.DeathExpAfter?.ToString() ?? "-"} lost={open.ExpLost?.ToString() ?? "-"}{ObserverSeq.Stamp()}");
#endif
        if (open != null)
            record(open);
    }

    /// <summary>Kind 28 (field work P5): every read feeds the death tracker, before the kind 19 change check.</summary>
    private void ObserveDeath(Observation context, PlayerContext current, Action<Observation> record)
    {
        var ids = current.Statuses.Select(s => s[0]).ToArray();
        var raise = DeathTracker.RaiseKind(ids, raiseStatusIds.Value.Raise, raiseStatusIds.Value.Reraise);
        var sample = new DeathSample(context, current.Dead, current.HpPct, context.PlayerElementalLevel,
            current.Eureka?.Experience, current.GroupSize, ids, raise);
        var finished = death.Observe(sample, context.ObservedAtMs);
#if XIVFORAYS_DEV
        if (ObserverLog.Recording)
            ObserverLog.Note((int)ObservationKind.Death, "memory", quantity: sample.Exp,
                parameters: [sample.Dead ? 1 : 0, BitConverter.SingleToInt32Bits(sample.HpPct), sample.Raise]);
        if (death.LastEdge != 0 || finished != null)
            LogNotes.Note(log, death.DevLine(sample, finished));
        if (finished != null)
            finished = ObserverLog.NoteObservation(finished);
#endif
        if (finished != null)
            record(finished);
    }

    /// <summary>The player's own current job (ClassJob row id) and job level now; null when not readable. Numbers only.</summary>
    internal unsafe (byte Job, byte Level)? CurrentJob()
    {
        var state = PlayerState.Instance();
        if (state == null || state->CurrentClassJobId == 0)
            return null;
        return (state->CurrentClassJobId, (byte)Math.Clamp((int)state->CurrentLevel, 0, byte.MaxValue));
    }

    /// <summary>A fresh read of the player context now (light gain records), without recording it.</summary>
    internal PlayerContext? Snapshot(Observation context) => Read(context);

    private static unsafe int[] Row(uint territory, IPartyMember member, int role)
    {
        Span<(uint, uint)> values = stackalloc (uint, uint)[3];
        var count = 0;
        var party = (NativePartyMember*)member.Address;
        if (party != null)
            foreach (var pair in party->ContentKeyValueData)
                if (count < values.Length)
                    values[count++] = (pair.Item1, pair.Item2);
        return ContextRules.MemberRow(territory, (int)member.ClassJob.RowId, member.Level, role, values[..count]);
    }

    /// <summary>A member's job and the level EXP goes by (<see cref="ContextRules.PayLevel"/>), as the party list shows them.</summary>
    internal static (int Job, int Level) JobAndPayLevel(uint territory, IPartyMember member)
    {
        var row = Row(territory, member, 0);
        return (row[0], ContextRules.PayLevel(territory, row));
    }

    private unsafe PlayerContext? Read(Observation context)
    {
        var local = objectTable.LocalPlayer;
        var state = PlayerState.Instance();
        if (local == null || local.Address == IntPtr.Zero || state == null)
            return null;
        var native = (NativeCharacter*)local.Address;

        long? eorzea = null, utc = null;
        var framework = Framework.Instance();
        if (framework != null)
        {
            eorzea = framework->ClientTime.EorzeaTime;
            utc = framework->UtcTime.Timestamp;
        }

        float[]? chain = null;
        uint? publicInstance = null;
        var ui = UIState.Instance();
        if (ui != null)
        {
            var remaining = ui->Chain.RemainingTime;
            if (float.IsFinite(remaining) && remaining > 0)
                chain = [PoseMath.R2(remaining), PoseMath.R2(float.IsFinite(ui->Chain.MaxTime) ? ui->Chain.MaxTime : 0)];
            publicInstance = ui->PublicInstance.InstanceId == 0 ? null : ui->PublicInstance.InstanceId;
        }

        long? instanceStart = null;
        uint? directorRow = null;
        EurekaContext? eureka = null;
        uint[]? bozja = null;
        OccultContext? occult = null;
        var events = EventFramework.Instance();
        var director = events == null ? null : events->DirectorModule.ActiveContentDirector;
        if (director != null)
        {
            var common = (Director*)director;
            instanceStart = common->DirectorStartTimestamp == 0 ? null : common->DirectorStartTimestamp;
            directorRow = common->ContentId == 0 ? null : common->ContentId;
            // Inside a gated foray zone the active content director is its public content director; the type
            // field is checked too, so no struct is read under the wrong layout.
            var type = ((PublicContentDirector*)director)->Type;
            if (ForayZones.IsEureka(context.TerritoryId) && type == PublicContentDirectorType.Eureka)
            {
                var e = (PublicContentEureka*)director;
                eureka = new EurekaContext
                {
                    MaxElementalLevel = e->MaxElementalLevel,
                    Experience = e->State.CurrentExperience,
                    ExperienceNeeded = e->State.NeededExperience,
                    Board = [e->State.Fire, e->State.Ice, e->State.Wind, e->State.Earth, e->State.Lightning, e->State.Water],
                    Magicite = e->State.Magicite,
                    MagiaAether = e->State.MagiaAether,
                    MagiaAetherCharge = e->State.MagiaAetherCharge
                };
            }
            else if (ForayZones.IsBozja(context.TerritoryId) && type == PublicContentDirectorType.Bozja)
            {
                var b = (PublicContentBozja*)director;
                bozja = [b->State.CurrentExperience, b->State.NeededExperience];
            }
            else if (ForayZones.IsOccultCrescent(context.TerritoryId) && type == PublicContentDirectorType.OccultCrescent)
            {
                var o = (PublicContentOccultCrescent*)director;
                if (o->StateLoaded)
                {
                    var levels = new List<int>();
                    foreach (var level in o->State.SupportJobLevels)
                        levels.Add(level);
                    occult = new OccultContext
                    {
                        Knowledge = o->State.CurrentKnowledge,
                        KnowledgeNeeded = o->State.NeededKnowledge,
                        KnowledgeLevelSync = o->State.KnowledgeLevelSync,
                        SupportJob = o->State.CurrentSupportJob,
                        SupportJobLevels = levels.ToArray(),
                        Silver = o->State.Silver,
                        Gold = o->State.Gold
                    };
                }
            }
        }

        // Group: the OTHER members as numbers only (no names, content ids, object ids, worlds): job, level, role and
        // their foray level / effective level / sync flag, read from the GroupManager PartyMember content key/values
        // (a plain field read; the same data the party list shows in foray zones).
        var group = SignalRecords.Group(partyList, local.EntityId, member => member.EntityId, member =>
        {
            var row = Row(context.TerritoryId, member,
                roles.Value.TryGetValue(member.ClassJob.RowId, out var role) ? role : 0);
            return ContextRules.WithStance(row, member.Territory.RowId == context.TerritoryId, member.GameObject != null,
                member.Statuses.Select(s => s.StatusId));
        });

        var statuses = new List<int[]>();
        foreach (var status in local.StatusList)
        {
            if (status.StatusId == 0 || !allowedStatusIds.Value.Contains(status.StatusId))
                continue;
            statuses.Add([(int)status.StatusId, status.Param,
                float.IsFinite(status.RemainingTime) ? (int)MathF.Round(status.RemainingTime * 10) : 0]);
        }

        return new PlayerContext
        {
            CaptureRevision = ContextRules.CaptureRevision,
            EorzeaTime = eorzea,
            FrameworkUtc = utc,
            InstanceStartTs = instanceStart,
            DirectorRowId = directorRow,
            PublicInstanceId = publicInstance,
            ZoneServerId = ServerNumber.For(context.VisitId),
            CurrentWorldId = local.CurrentWorld.RowId == 0 ? null : local.CurrentWorld.RowId,
            ClassJobId = state->CurrentClassJobId,
            Level = state->CurrentLevel,
            SyncedLevel = state->SyncedLevel,
            LevelSynced = state->IsLevelSynced,
            HpPct = local.MaxHp > 0 ? PoseMath.R2(100f * local.CurrentHp / local.MaxHp) : 0,
            MpPct = local.MaxMp > 0 ? PoseMath.R2(100f * local.CurrentMp / local.MaxMp) : null,
            Dead = local.IsDead || local.CurrentHp == 0,
            Mounted = native->Mount.MountId != 0,
            InCombat = (local.StatusFlags & StatusFlags.InCombat) != 0,
            Eureka = eureka,
            Bozja = bozja,
            Occult = occult,
            Chain = chain,
            LastChainNumber = sampledChain.LastNumber,
            LastChainAtMs = sampledChain.LastAtMs,
            GroupSize = Math.Max(1, partyList.Length),
            Alliance = partyList.IsAlliance,
            Group = group,
            Statuses = statuses.OrderBy(s => s[0]).ToArray()
        };
    }
}
